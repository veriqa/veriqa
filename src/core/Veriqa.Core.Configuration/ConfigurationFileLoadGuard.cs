// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Veriqa.Core.Configuration;

/// <summary>
/// Keeps the last successfully loaded content of every configuration FILE in effect while a reload of
/// that file fails (SPEC-012 §10.6). When a watched file is saved with a syntax error, the file provider
/// of .NET replaces its data with an empty set before it reports the failure, so every setting of the
/// file would answer with the product default until the file is corrected — and a binding over
/// <c>IOptionsMonitor</c> would lose the entries at the next reload of any other source.
/// <para>
/// The content is put back into the SAME provider rather than kept for the readers of the configuration:
/// the provider is what every reader reads through — the live reads of the resolver, the bindings of the
/// options and the accessor of the clients alike — so restoring it there closes all of them at once,
/// with no reader of its own to adjust and no second copy of the configuration to keep in step. The
/// signal is the documented <see cref="FileConfigurationSource.OnLoadException"/> hook, and the content
/// goes back through the public <see cref="IConfigurationProvider.Set"/>; the exception of the failed
/// load still reaches whoever called the load, exactly as without the guard.
/// </para>
/// <para>
/// What it does NOT change: a file that fails at the FIRST load stops the host, as .NET makes it do
/// before any hosted service runs; a file that is deleted is not a failed load — .NET reports no
/// failure and its settings are dropped; a handler of the integrator that ignores the failure wins over
/// the guard; and a provider created after the start of the host is not guarded. A restore racing a
/// successful load started by an explicit reload of the configuration may leave the old content mixed into
/// the new one until the next successful load of the file.
/// </para>
/// </summary>
internal sealed class ConfigurationFileLoadGuard : IHostedService, IDisposable
{
    /// <summary>
    /// Application configuration of the host; null — the container holds none, so there is no file to
    /// guard.
    /// </summary>
    private readonly IConfiguration? _configuration;

    /// <summary>
    /// Logger of the guard.
    /// </summary>
    private readonly ILogger<ConfigurationFileLoadGuard> _logger;

    /// <summary>
    /// Guarded files by their provider. Filled once by <see cref="StartAsync"/> BEFORE any load-failure
    /// handler is attached, and only read afterwards — so a failure reported from another thread finds
    /// the map complete.
    /// </summary>
    private readonly Dictionary<FileConfigurationProvider, GuardedFile> _files =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Sources whose load-failure handler the guard replaced, with the handler it found there.
    /// </summary>
    private readonly List<GuardedSource> _sources = [];

    /// <summary>
    /// Subscriptions to the reload of the guarded providers; disposed together with the guard.
    /// </summary>
    private readonly List<IDisposable> _subscriptions = [];

    /// <summary>
    /// Creates the guard.
    /// </summary>
    /// <param name="configuration">Application configuration of the host; null — the container holds none.</param>
    /// <param name="logger">Logger.</param>
    public ConfigurationFileLoadGuard(IConfiguration? configuration, ILogger<ConfigurationFileLoadGuard> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_configuration is null)
        {
            return Task.CompletedTask;
        }

        if (_configuration is not IConfigurationRoot root)
        {
            _logger.LogWarning(
                "The application configuration is not a configuration root, so its files cannot be reached: a "
                + "configuration file that fails to load after a change is not guarded, and its settings answer "
                + "with the product defaults until the file is corrected.");

            return Task.CompletedTask;
        }

        var providers = new List<FileConfigurationProvider>();
        CollectFileProviders(root, new HashSet<IConfigurationProvider>(ReferenceEqualityComparer.Instance), providers);

        foreach (var provider in providers)
        {
            var file = new GuardedFile(provider);
            _files.Add(provider, file);

            // Subscribed BEFORE the first snapshot is taken: a reload landing between the two would otherwise
            // leave the snapshot one load behind the file. A reload racing the first snapshot takes the same
            // content under the same lock, so the order costs nothing.
            _subscriptions.Add(ChangeToken.OnChange(provider.GetReloadToken, () => OnLoaded(file)));
            file.TakeSnapshot();
        }

        // Attached only once the map above is complete: a failure reported from the thread of a file
        // watcher looks its file up there, by the provider that failed — which is also why a source standing
        // behind several providers is wrapped once.
        var sources = providers
            .Select(provider => provider.Source)
            .Distinct<FileConfigurationSource>(ReferenceEqualityComparer.Instance);

        foreach (var source in sources)
        {
            Attach(source);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();

        // The handler found on a source is put back only while the guard's own handler is still the one
        // there: a handler attached after the guard belongs to someone else and is left alone.
        foreach (var guarded in _sources)
        {
            if (ReferenceEquals(guarded.Source.OnLoadException, guarded.Handler))
            {
                guarded.Source.OnLoadException = guarded.Previous;
            }
        }

        _sources.Clear();
    }

    /// <summary>
    /// Collects the file providers of a configuration root, descending into a chained configuration that
    /// is itself a root — the shape a generic host gives the host configuration inside the application one.
    /// </summary>
    /// <param name="root">Configuration root to walk.</param>
    /// <param name="visited">Providers already walked; a provider reached twice is walked once.</param>
    /// <param name="providers">Collected file providers.</param>
    private static void CollectFileProviders(
        IConfigurationRoot root,
        HashSet<IConfigurationProvider> visited,
        List<FileConfigurationProvider> providers)
    {
        foreach (var provider in root.Providers)
        {
            if (!visited.Add(provider))
            {
                continue;
            }

            switch (provider)
            {
                case FileConfigurationProvider file:
                    providers.Add(file);
                    break;
                case ChainedConfigurationProvider { Configuration: IConfigurationRoot chained }:
                    CollectFileProviders(chained, visited, providers);
                    break;
            }
        }
    }

    /// <summary>
    /// Puts the guard's handler on a source, keeping the handler found there and calling it FIRST, so the
    /// decision of the integrator — to ignore the failure — is known before the guard acts on it.
    /// </summary>
    /// <param name="source">Source of a guarded file.</param>
    private void Attach(FileConfigurationSource source)
    {
        var previous = source.OnLoadException;
        Action<FileLoadExceptionContext> handler = context =>
        {
            try
            {
                previous?.Invoke(context);
            }
            finally
            {
                OnLoadFailed(context);
            }
        };

        _sources.Add(new GuardedSource(source, previous, handler));
        source.OnLoadException = handler;
    }

    /// <summary>
    /// Answers a failed load of a guarded file. By the time .NET reports the failure of a reload it has
    /// already replaced the data of the provider with an empty set, so the last snapshot is written back
    /// into the provider here, before the exception leaves the load. A failure the integrator chose to
    /// ignore is left as .NET leaves it: .NET then publishes the empty data with a reload notification,
    /// and that notification is not taken for a successful load.
    /// </summary>
    /// <param name="context">Context of the failed load.</param>
    private void OnLoadFailed(FileLoadExceptionContext context)
    {
        // A provider the guard did not see at start — one created later from the same source — has no
        // snapshot to restore.
        if (!_files.TryGetValue(context.Provider, out var file))
        {
            return;
        }

        if (context.Ignore)
        {
            file.SkipNextLoadNotification();

            return;
        }

        file.Restore();

        // The exception goes as .NET built it: for JSON its messages give the place of the error, not the
        // values; a line-based format (INI) quotes the line it could not read, value included.
        _logger.LogError(
            context.Exception,
            "Configuration file '{ConfigurationFile}' could not be loaded after a change; its last successfully "
            + "loaded content stays in effect until the file is corrected.",
            file.Name);
    }

    /// <summary>
    /// Answers the reload notification of a guarded provider — a successful load of its file.
    /// </summary>
    /// <param name="file">The guarded file.</param>
    private void OnLoaded(GuardedFile file)
    {
        if (file.AcceptLoad())
        {
            _logger.LogInformation(
                "Configuration file '{ConfigurationFile}' loaded successfully again; its current content is in "
                + "effect.",
                file.Name);
        }
    }

    /// <summary>
    /// A source whose load-failure handler the guard replaced.
    /// </summary>
    /// <param name="Source">The source.</param>
    /// <param name="Previous">Handler found on the source; null — none.</param>
    /// <param name="Handler">Handler of the guard put in its place.</param>
    private sealed record GuardedSource(
        FileConfigurationSource Source,
        Action<FileLoadExceptionContext>? Previous,
        Action<FileLoadExceptionContext> Handler);

    /// <summary>
    /// State of one guarded file: the snapshot of its last successful load and whether it is answering
    /// from that snapshot right now. The state is touched only by the load of the file — never by a read of
    /// the configuration — so the lock below stays off the path of every reader.
    /// </summary>
    private sealed class GuardedFile
    {
        /// <summary>
        /// Guards the state below against two loads of the same file running at once (a file watcher and
        /// an explicit reload of the configuration).
        /// </summary>
        private readonly Lock _gate = new();

        /// <summary>
        /// Pairs "key + value" of the last successful load, keys with a null value included. Never changed
        /// in place: a new load replaces it as a whole.
        /// </summary>
        private KeyValuePair<string, string?>[] _snapshot = [];

        /// <summary>
        /// Whether the file answers from the snapshot because its last load failed.
        /// </summary>
        private bool _restored;

        /// <summary>
        /// Whether the next reload notification follows a failure the integrator ignored, and therefore
        /// carries no content of the file.
        /// </summary>
        private bool _skipNextLoadNotification;

        /// <summary>
        /// Creates the state of a guarded file.
        /// </summary>
        /// <param name="provider">Provider of the file.</param>
        public GuardedFile(FileConfigurationProvider provider)
        {
            Provider = provider;
        }

        /// <summary>
        /// Provider of the file.
        /// </summary>
        public FileConfigurationProvider Provider { get; }

        /// <summary>
        /// Name of the file for the log: its physical path, or the path of the source where the file
        /// provider gives none.
        /// </summary>
        public string Name
        {
            get
            {
                var path = Provider.Source.Path ?? string.Empty;

                return Provider.Source.FileProvider?.GetFileInfo(path).PhysicalPath ?? path;
            }
        }

        /// <summary>
        /// Takes the snapshot of what the provider holds now.
        /// </summary>
        public void TakeSnapshot()
        {
            lock (_gate)
            {
                _snapshot = SnapshotOf(Provider);
            }
        }

        /// <summary>
        /// Writes the last snapshot back into the provider — the same snapshot on every failure until the
        /// file loads again, not what a previous restore left there — and marks the file as answering from it.
        /// </summary>
        public void Restore()
        {
            lock (_gate)
            {
                foreach (var pair in _snapshot)
                {
                    Provider.Set(pair.Key, pair.Value);
                }

                _restored = true;
            }
        }

        /// <summary>
        /// Marks the next reload notification as one that follows an ignored failure.
        /// </summary>
        public void SkipNextLoadNotification()
        {
            lock (_gate)
            {
                _skipNextLoadNotification = true;
            }
        }

        /// <summary>
        /// Takes a reload notification: the content now in the provider becomes the snapshot, unless the
        /// notification follows an ignored failure.
        /// </summary>
        /// <returns>True — the file had been answering from the snapshot and is now in effect again.</returns>
        public bool AcceptLoad()
        {
            lock (_gate)
            {
                if (_skipNextLoadNotification)
                {
                    _skipNextLoadNotification = false;

                    return false;
                }

                _snapshot = SnapshotOf(Provider);

                var recovered = _restored;
                _restored = false;

                return recovered;
            }
        }

        /// <summary>
        /// Every pair "key + value" a provider holds, read through its public surface: the child segments
        /// at each level of the tree, and the value at each key that has one.
        /// </summary>
        /// <param name="provider">Provider to read.</param>
        /// <returns>The pairs, keys with a null value included.</returns>
        private static KeyValuePair<string, string?>[] SnapshotOf(IConfigurationProvider provider)
        {
            var pairs = new List<KeyValuePair<string, string?>>();
            CollectBelow(provider, parentPath: null, pairs);

            return [.. pairs];
        }

        /// <summary>
        /// Collects the pairs below a node of the tree of a provider.
        /// </summary>
        /// <param name="provider">Provider to read.</param>
        /// <param name="parentPath">Path of the node; null — the root.</param>
        /// <param name="pairs">Collected pairs.</param>
        private static void CollectBelow(
            IConfigurationProvider provider,
            string? parentPath,
            List<KeyValuePair<string, string?>> pairs)
        {
            // A provider returns one segment per key below the node, so a segment shared by several keys
            // comes back several times; keys of the configuration compare case-insensitively.
            var segments = provider.GetChildKeys([], parentPath).Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var segment in segments)
            {
                var path = parentPath is null ? segment : ConfigurationPath.Combine(parentPath, segment);

                if (provider.TryGet(path, out var value))
                {
                    pairs.Add(new KeyValuePair<string, string?>(path, value));
                }

                CollectBelow(provider, path, pairs);
            }
        }
    }
}
