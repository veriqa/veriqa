// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Startup step deleting from the OpenIddict store the clients removed from the
/// <c>Veriqa:OpenIddict:Clients</c> section (SPEC-002 §8.3). Runs after <see cref="ClientSeeder"/>, so every
/// client with an entry already carries the <see cref="ConfiguredClientMark"/>.
/// <para>
/// Deletion is housekeeping, not the protection: a removed client is refused by
/// <see cref="RemovedClientRequestHandler"/> whether or not its record is still there. That is why a failure
/// here never stops the host and is simply retried at the next start.
/// </para>
/// <para>
/// Registered only for a store the host configured. The built-in volatile store is empty at every start of
/// the process, so there is nothing to delete, and it is shared by all hosts of one process — a record
/// without an entry there belongs to a neighbouring host.
/// </para>
/// </summary>
internal sealed class RemovedClientCleanupService : IHostedService
{
    /// <summary>
    /// How many client identifiers one log line names. The rest go to further lines: an installation may
    /// register any number of clients of its own, and every one has to be found in the log.
    /// </summary>
    private const int ClientsPerLogLine = 20;

    /// <summary>
    /// Scope factory: the OpenIddict managers are scoped.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Entries of the clients section.
    /// </summary>
    private readonly ConfiguredClientEntries _clientEntries;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<RemovedClientCleanupService> _logger;

    /// <summary>
    /// Creates the startup step.
    /// </summary>
    /// <param name="scopeFactory">Scope factory.</param>
    /// <param name="clientEntries">Entries of the clients section.</param>
    /// <param name="logger">Logger.</param>
    public RemovedClientCleanupService(
        IServiceScopeFactory scopeFactory,
        ConfiguredClientEntries clientEntries,
        ILogger<RemovedClientCleanupService> logger)
    {
        _scopeFactory = scopeFactory;
        _clientEntries = clientEntries;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Splits the records without an entry by the mark: the marked ones are removed clients and are
        // deleted, the others are only reported.
        try
        {
            var (removed, unmarked) = await FindClientsWithoutEntryAsync(cancellationToken);

            if (unmarked.Count > 0)
            {
                _logger.LogWarning(
                    "OIDC clients of the OpenIddict store without an entry in the Clients section and without "
                    + "the mark of that section: {Count}, listed below. They were registered by other code or "
                    + "removed from the section before this version was installed; they are left as they are and "
                    + "can still sign users in. To delete one that was removed, return its entry to the "
                    + "section, restart the host, remove the entry and restart the host again",
                    unmarked.Count);
                LogClientIds(unmarked);
            }

            if (removed.Count is 0)
            {
                return;
            }

            if (!_clientEntries.ListEveryClient())
            {
                _logger.LogWarning(
                    "The Clients section is empty or has an entry without a ClientId, so the OIDC clients "
                    + "registered from it earlier are not deleted from the OpenIddict store: {Count}, listed "
                    + "below. Their requests are refused until the section has their entries again",
                    removed.Count);
                LogClientIds(removed);

                return;
            }

            foreach (var clientId in removed)
            {
                await DeleteAsync(clientId, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                ex,
                "The OpenIddict store could not be checked for clients removed from the Clients section; "
                + "the check runs again at the next start");
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Lists the clients of the store the section states no entry for.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Identifiers of the removed clients and of the clients without the mark.</returns>
    private async Task<(List<string> Removed, List<string> Unmarked)> FindClientsWithoutEntryAsync(
        CancellationToken cancellationToken)
    {
        var removed = new List<string>();
        var unmarked = new List<string>();

        await using var scope = _scopeFactory.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        await foreach (var application in manager.ListAsync(cancellationToken: cancellationToken))
        {
            var clientId = await manager.GetClientIdAsync(application, cancellationToken);
            if (string.IsNullOrEmpty(clientId) || _clientEntries.Contains(clientId))
            {
                continue;
            }

            var properties = await manager.GetPropertiesAsync(application, cancellationToken);
            (ConfiguredClientMark.IsSetIn(properties) ? removed : unmarked).Add(clientId);
        }

        return (removed, unmarked);
    }

    /// <summary>
    /// Deletes one removed client; OpenIddict deletes its tokens and authorizations with it.
    /// </summary>
    /// <param name="clientId">Client identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private async Task DeleteAsync(string clientId, CancellationToken cancellationToken)
    {
        try
        {
            // A scope per client: a failed deletion leaves its database context unusable for the next one.
            await using var scope = _scopeFactory.CreateAsyncScope();
            var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

            var application = await manager.FindByClientIdAsync(clientId, cancellationToken);
            if (application is null)
            {
                // Another instance starting at the same time has already deleted it.
                return;
            }

            await manager.DeleteAsync(application, cancellationToken);

            _logger.LogInformation(
                "Client {ClientId} deleted from the OpenIddict store with its tokens and authorizations: "
                + "it was removed from the Clients section",
                clientId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Two instances starting together may delete the same record at once; the loser lands here.
            _logger.LogWarning(
                ex,
                "Client {ClientId} was removed from the Clients section but could not be deleted from the "
                + "OpenIddict store. Its requests are refused; the deletion is retried at the next start",
                clientId);
        }
    }

    /// <summary>
    /// Logs the identifiers the preceding warning speaks of, <see cref="ClientsPerLogLine"/> to a line.
    /// </summary>
    /// <param name="clientIds">Client identifiers.</param>
    private void LogClientIds(List<string> clientIds)
    {
        foreach (var chunk in clientIds.Chunk(ClientsPerLogLine))
        {
            _logger.LogWarning("OIDC clients: {ClientIds}", string.Join(", ", chunk));
        }
    }
}
