// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Veriqa.Core.Configuration;
using Veriqa.Core.Contracts;
using Veriqa.Core.TransactionEngine.CollectedClaims;
using Veriqa.Core.TransactionEngine.Configuration;
using Veriqa.Core.TransactionEngine.Store;

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// The one place of the start-up checks of the master key (SPEC-046 L33), the same for the shipped
/// host and for a host embedding the engine.
/// </summary>
/// <remarks>
/// The checks run at two moments. <see cref="StartingAsync"/> comes before any hosted service starts:
/// a value that is not a key refuses the start before anything runs on it, and the logs get their key
/// before the first record of a channel. <see cref="StartAsync"/> follows the registration order: the
/// engine registers this service after the hosted services of the store, so the migrations are applied
/// by then, and before everything the host registers after the engine. The later moment compares the
/// settings with the record of the master key, asks the registered requirements whether the installation
/// can run without the key, and changes the record only after every check has passed: a refused start
/// leaves the record as it was.
/// <para>
/// A transaction store that does not answer — the read of the record or its change fails — does not refuse
/// the start: a store on Redis with <c>abortConnect=false</c> lets the host come up and leaves the failure to
/// readiness (SPEC-012 CFG-260). The comparison and the change are then repeated in the background, on the same
/// rules, until the store answers; a mismatch found then stops the running host instead of refusing its start.
/// Until the check is over, <see cref="MasterKeyRecordCheckCompletion"/> is not completed.
/// </para>
/// </remarks>
internal sealed class MasterKeyStartupCheck : IHostedLifecycleService, IDisposable
{
    /// <summary>
    /// Length of the key of the log fingerprints, in bytes — the output of the HMAC it serves.
    /// </summary>
    private const int LogFingerprintKeyLength = HMACSHA256.HashSizeInBytes;

    /// <summary>
    /// What the confirmation of a change starts with; the date of the stored record follows.
    /// </summary>
    private const string ConfirmationPrefix = "replace-key-from-";

    /// <summary>
    /// Format of the date in the confirmation of a change, in UTC. The date of a record is kept in whole
    /// minutes, so the text names one record.
    /// </summary>
    private const string ConfirmationDateFormat = "yyyy-MM-dd-HHmm";

    /// <summary>
    /// Pause before a repeated attempt to check the record, after the transaction store did not answer.
    /// </summary>
    private static readonly TimeSpan RecordCheckRetryInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Every how many failed repeated attempts the failure of the store is logged as a Warning again, with the
    /// attempts in between at Debug: about every five minutes, so a store that never answers stays visible.
    /// </summary>
    private const int RepeatedFailureWarningEvery = 30;

    /// <summary>
    /// Master key of the installation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// Transaction store, the keeper of the record of the master key.
    /// </summary>
    private readonly ITransactionStore _store;

    /// <summary>
    /// Configuration resolver.
    /// </summary>
    private readonly IConfigurationResolver _configurationResolver;

    /// <summary>
    /// Components that may need the master key.
    /// </summary>
    private readonly IEnumerable<IMasterKeyRequirement> _requirements;

    /// <summary>
    /// Removal of the collected claims kept under a master key the installation moved away from.
    /// </summary>
    private readonly CollectedClaimsKeyChangeCleanup _collectedClaimsCleanup;

    /// <summary>
    /// Clock the date of a new record comes from.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// End of the check of the record, awaited by what must not run before it.
    /// </summary>
    private readonly MasterKeyRecordCheckCompletion _completion;

    /// <summary>
    /// Container the lifetime of the host is taken from when a mismatch found after the start stops it. Taken
    /// then rather than injected: the hosted services of the engine are also resolved from a container without
    /// a host, which has no lifetime and never runs the repeated check.
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<MasterKeyStartupCheck> _logger;

    /// <summary>
    /// Cancels the repeated check when the host stops.
    /// </summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// Confirmation of a change stated in the configuration, read once at the start; null — none.
    /// </summary>
    private string? _confirmation;

    /// <summary>
    /// The check repeated after the start; null — the check ended at the start.
    /// </summary>
    private Task? _repeatedCheck;

    /// <summary>
    /// Creates the check.
    /// </summary>
    /// <param name="masterKey">Master key of the installation.</param>
    /// <param name="store">Transaction store.</param>
    /// <param name="configurationResolver">Configuration resolver.</param>
    /// <param name="requirements">Components that may need the master key.</param>
    /// <param name="collectedClaimsCleanup">Removal of the collected claims kept under a previous master key.</param>
    /// <param name="timeProvider">Time provider.</param>
    /// <param name="completion">End of the check of the record.</param>
    /// <param name="services">Container the lifetime of the host is taken from.</param>
    /// <param name="logger">Logger.</param>
    public MasterKeyStartupCheck(
        MasterKeyProvider masterKey,
        ITransactionStore store,
        IConfigurationResolver configurationResolver,
        IEnumerable<IMasterKeyRequirement> requirements,
        CollectedClaimsKeyChangeCleanup collectedClaimsCleanup,
        TimeProvider timeProvider,
        MasterKeyRecordCheckCompletion completion,
        IServiceProvider services,
        ILogger<MasterKeyStartupCheck> logger)
    {
        _masterKey = masterKey;
        _store = store;
        _configurationResolver = configurationResolver;
        _requirements = requirements;
        _collectedClaimsCleanup = collectedClaimsCleanup;
        _timeProvider = timeProvider;
        _completion = completion;
        _services = services;
        _logger = logger;
    }

    /// <summary>
    /// Refuses a value that is not a usable key and hands the log fingerprints the key derived for them.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="InvalidOperationException">The value of the setting is not a usable key.</exception>
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        Span<byte> logFingerprintKey = stackalloc byte[LogFingerprintKeyLength];

        // The derivation is the first use of the master key, so this is where a refused value throws.
        if (_masterKey.TryDeriveKey(MasterKeyPurposes.LogFingerprint, logFingerprintKey))
        {
            LogMasking.UseFingerprintKey(logFingerprintKey);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Compares the settings with the stored record of the master key, refuses the start when the key is not
    /// set but needed, warns when it is not set, and then makes the change of the record the comparison ended
    /// in. When the transaction store does not answer, the comparison and the change are left to a repeated
    /// check after the start.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task of the check.</returns>
    /// <exception cref="InvalidOperationException">
    /// The key or the algorithm is not the recorded one, or the key is gone, and the change is not confirmed;
    /// or the key is not set, and a component of the installation needs it; or the store does not recognize
    /// the record it returned itself.
    /// </exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Taken here whatever follows: where the store keeps no record nothing below asks for the algorithm,
        // and its first use would come on a running host, after a possible reload of the configuration.
        _ = _masterKey.SubjectAlgorithm;

        _confirmation = (await _configurationResolver.ResolveAsync(
            SecurityConfigKeys.KeyChangeConfirmation,
            ResolutionContext.Core,
            ConfigDimensionValues.None,
            cancellationToken)).Value;

        var (change, storeFailure) = await CompareWithRecordAsync(cancellationToken);

        await RefuseMissingRequiredKeyAsync(cancellationToken);

        if (!_masterKey.IsConfigured)
        {
            _logger.LogWarning(
                "The master key is not set at '{Address}'. The fingerprints of identifiers in the logs are "
                + "computed under a random key of this process, so they do not match between restarts and "
                + "between instances. Set the same key, at least {MinimumKeyLength} random bytes in base64, "
                + "on every instance.",
                SecurityConfigKeys.MasterKeyAddress,
                MasterKeyProvider.MinimumKeyLength);
        }

        // The change of the record is the last action of the start.
        storeFailure ??= await ChangeRecordAsync(change, cancellationToken);

        if (storeFailure is null)
        {
            _completion.MarkCompleted();

            return;
        }

        _logger.LogWarning(
            storeFailure,
            "The transaction store did not answer, so the settings are not compared with the record of the master "
            + "key yet. The host starts, but is not ready until the check is over; it is repeated every "
            + "{RetryInterval}, and a mismatch found then stops the host.",
            RecordCheckRetryInterval);

        _repeatedCheck = RepeatRecordCheckAsync(_stopping.Token);
    }

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Ends the repeated check, if one is running.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task completed once the repeated check has ended.</returns>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_repeatedCheck is null)
        {
            return;
        }

        await _stopping.CancelAsync();

        // The repeated check handles every outcome itself, so only the wait can end in an exception.
        await _repeatedCheck.WaitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Ends the repeated check, if one is still running — a host disposed without being stopped — and releases
    /// its cancellation.
    /// </summary>
    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    /// <summary>
    /// Repeats the comparison and the change of the record until the transaction store answers. A mismatch, a
    /// failed removal of the collected claims or a store that does not recognize its own record — the outcomes
    /// that refuse a start — log an Error and stop the host.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token of the host shutdown.</param>
    /// <returns>Task of the repeated check; it never fails.</returns>
    private async Task RepeatRecordCheckAsync(CancellationToken stoppingToken)
    {
        var failedAttempts = 0;

        try
        {
            while (true)
            {
                await Task.Delay(RecordCheckRetryInterval, _timeProvider, stoppingToken);

                var (change, storeFailure) = await CompareWithRecordAsync(stoppingToken);
                storeFailure ??= await ChangeRecordAsync(change, stoppingToken);

                if (storeFailure is null)
                {
                    _completion.MarkCompleted();
                    _logger.LogInformation(
                        "The transaction store answered, and the settings match the record of the master key; "
                        + "the check of the record is over.");

                    return;
                }

                failedAttempts++;
                _logger.Log(
                    failedAttempts % RepeatedFailureWarningEvery == 0 ? LogLevel.Warning : LogLevel.Debug,
                    storeFailure,
                    "The transaction store still does not answer after {FailedAttempts} repeated attempt(s); the "
                    + "check of the record of the master key is repeated in {RetryInterval}, and the host is not "
                    + "ready until it is over.",
                    failedAttempts,
                    RecordCheckRetryInterval);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stops: the next start checks the record again.
        }
        catch (Exception refusal)
        {
            _logger.LogError(
                refusal,
                "The check of the record of the master key, repeated after the start, stops the host: {Refusal}",
                refusal.Message);
            _services.GetService<IHostApplicationLifetime>()?.StopApplication();
        }
    }

    /// <summary>
    /// Asks every requirement whether the installation can run without the master key, and refuses the start
    /// when the key is not set and a reason is named (SPEC-046 R12, E36). The requirements are asked with the
    /// key set as well: what they read of the settings at the start is what later reads fall back on.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task of the check.</returns>
    /// <exception cref="InvalidOperationException">The key is not set, and a component needs it.</exception>
    private async Task RefuseMissingRequiredKeyAsync(CancellationToken cancellationToken)
    {
        var reasons = new List<string>();

        foreach (var requirement in _requirements)
        {
            if (await requirement.DescribeAsync(cancellationToken) is { } reason)
            {
                reasons.Add(reason);
            }
        }

        if (!_masterKey.IsConfigured && reasons.Count > 0)
        {
            throw new InvalidOperationException(
                $"The master key is not set at '{SecurityConfigKeys.MasterKeyAddress}', but the installation "
                + $"needs it: {string.Join("; ", reasons)}. Set the same key, at least "
                + $"{MasterKeyProvider.MinimumKeyLength} random bytes in base64, on every instance.");
        }
    }

    /// <summary>
    /// Reads the record of the master key and compares the settings with it. A store that keeps no record
    /// is not asked, and nothing is compared then.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// Change the record needs, null — none; and the failure of the store, null — the store answered.
    /// </returns>
    /// <exception cref="InvalidOperationException">The settings differ, and the change is not confirmed.</exception>
    private async Task<(RecordChange? Change, Exception? StoreFailure)> CompareWithRecordAsync(
        CancellationToken cancellationToken)
    {
        if (!_store.KeepsMasterKeyRecord)
        {
            return (null, null);
        }

        MasterKeyRecord? stored;

        try
        {
            stored = await _store.GetMasterKeyRecordAsync(cancellationToken);
        }
        catch (Exception failure) when (IsStoreFailure(failure, cancellationToken))
        {
            return (null, failure);
        }

        return (DecideRecordChange(stored, _confirmation), null);
    }

    /// <summary>
    /// Makes the change of the record the comparison ended in. A change not made means that another instance
    /// was first, so the settings are compared again, with the record it left. The same record read again
    /// means that no instance was first: the store would refuse every further attempt too.
    /// </summary>
    /// <param name="change">Change of the record; null — none.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The failure of the store; null — the store answered every call.</returns>
    /// <exception cref="InvalidOperationException">
    /// The record another instance left does not match the settings, and the change is not confirmed; or the
    /// store does not recognize the record it returned itself.
    /// </exception>
    private async Task<Exception?> ChangeRecordAsync(RecordChange? change, CancellationToken cancellationToken)
    {
        while (change is not null)
        {
            var (changed, storeFailure) = await TryChangeRecordAsync(change, cancellationToken);

            if (storeFailure is not null || changed)
            {
                return storeFailure;
            }

            var refused = change;
            (change, storeFailure) = await CompareWithRecordAsync(cancellationToken);

            if (storeFailure is not null)
            {
                return storeFailure;
            }

            if (change is not null && change.Stored == refused.Stored)
            {
                throw new InvalidOperationException(
                    refused.Stored is null
                        ? "The transaction store refused to create the record of the master key, but a repeated "
                            + "read still finds no record. The store refuses a record it does not have: fix the "
                            + "store's implementation of "
                            + $"{nameof(ITransactionStore.TryReplaceMasterKeyRecordAsync)}."
                        : "The transaction store refused to change the record of the master key, but a repeated "
                            + "read returned the same record the change was based on. The store does not recognize "
                            + "the record it returned itself: fix the store's implementation of "
                            + $"{nameof(ITransactionStore.TryReplaceMasterKeyRecordAsync)}.");
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an exception of a call of the transaction store is its failure to answer, which a later attempt
    /// may not meet again. Not such a failure: the cancellation the caller asked for, and the exceptions a
    /// repeated call would throw just the same — a store whose implementation lacks the members of the record
    /// (<see cref="NotSupportedException"/>), a stored record it cannot read (<see cref="FormatException"/>), an
    /// argument it refuses (<see cref="ArgumentException"/>). These refuse the start as before.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <param name="cancellationToken">Cancellation token of the call.</param>
    /// <returns>true — the store did not answer.</returns>
    private static bool IsStoreFailure(Exception exception, CancellationToken cancellationToken) =>
        exception switch
        {
            OperationCanceledException when cancellationToken.IsCancellationRequested => false,
            NotSupportedException or FormatException or ArgumentException => false,
            _ => true
        };

    /// <summary>
    /// Decides what becomes of the record (SPEC-046 L52, E54): created when there is none, kept when it
    /// matches the settings, replaced or removed when they differ and the change is confirmed.
    /// </summary>
    /// <param name="stored">Stored record; null — there is none.</param>
    /// <param name="confirmation">Confirmation stated in the configuration; null — none.</param>
    /// <returns>Change the record needs; null — none.</returns>
    /// <exception cref="InvalidOperationException">The settings differ, and the change is not confirmed.</exception>
    private RecordChange? DecideRecordChange(MasterKeyRecord? stored, string? confirmation)
    {
        var current = DescribeSettings(stored);

        if (stored is null)
        {
            return current is null ? null : new RecordChange(Stored: null, current, Difference: null);
        }

        if (DescribeDifference(stored, current) is not { } difference)
        {
            return null;
        }

        var expectedConfirmation = ConfirmationPrefix
            + stored.EffectiveFrom.ToUniversalTime().ToString(ConfirmationDateFormat, CultureInfo.InvariantCulture);

        if (!string.Equals(confirmation, expectedConfirmation, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The settings do not match the record of the master key in the transaction store: {difference}. "
                + "If this is a mistake, restore the previous settings. To accept a deliberate change, stop "
                + $"every instance, set '{SecurityConfigKeys.KeyChangeConfirmationAddress}' to "
                + $"'{expectedConfirmation}' and start again.");
        }

        return new RecordChange(stored, current, difference);
    }

    /// <summary>
    /// Builds the record of the current settings. Its date is the current minute, but always later than
    /// the date of the record it would replace: a confirmation names that date, so a repeated one would
    /// let the same confirmation accept the next change as well.
    /// </summary>
    /// <param name="stored">Stored record; null — there is none.</param>
    /// <returns>Record of the current settings; null — no master key is set.</returns>
    private MasterKeyRecord? DescribeSettings(MasterKeyRecord? stored)
    {
        if (_masterKey.KeyLabel is not { } keyLabel)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        var effectiveFrom = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));

        if (stored?.EffectiveFrom.ToUniversalTime().AddMinutes(1) is { } earliest && effectiveFrom < earliest)
        {
            effectiveFrom = earliest;
        }

        return new MasterKeyRecord(keyLabel, _masterKey.SubjectAlgorithm.ToToken(), effectiveFrom);
    }

    /// <summary>
    /// Says in words what differs between the stored record and the settings. Neither the key nor its
    /// label is part of the text.
    /// </summary>
    /// <param name="stored">Stored record.</param>
    /// <param name="current">Record of the current settings; null — no master key is set.</param>
    /// <returns>The difference; null — the key and the algorithm are the recorded ones.</returns>
    private static string? DescribeDifference(MasterKeyRecord stored, MasterKeyRecord? current)
    {
        if (current is null)
        {
            return $"the master key at '{SecurityConfigKeys.MasterKeyAddress}' is no longer set";
        }

        var differences = new List<string>();

        if (!string.Equals(stored.KeyLabel, current.KeyLabel, StringComparison.Ordinal))
        {
            differences.Add($"the master key at '{SecurityConfigKeys.MasterKeyAddress}' is another key");
        }

        if (!string.Equals(stored.SubjectAlgorithm, current.SubjectAlgorithm, StringComparison.Ordinal))
        {
            differences.Add(
                $"the algorithm at '{SecurityConfigKeys.SubjectAlgorithmAddress}' is '{current.SubjectAlgorithm}' "
                + $"instead of '{stored.SubjectAlgorithm}'");
        }

        return differences.Count > 0 ? string.Join(", and ", differences) : null;
    }

    /// <summary>
    /// Makes the change in the store and reports it. A change away from the master key of the record — another
    /// key, or none — first removes the collected claims kept under that key (SPEC-046 L52, E54); a change of the
    /// algorithm alone keeps them, their record keys do not depend on it.
    /// </summary>
    /// <param name="change">Change of the record.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// Whether the record is changed, false — the stored record is no longer the one the change was decided on;
    /// and the failure of the store, null — it answered.
    /// </returns>
    private async Task<(bool Changed, Exception? StoreFailure)> TryChangeRecordAsync(
        RecordChange change,
        CancellationToken cancellationToken)
    {
        // Before the record is replaced: a removal that fails refuses the start — or stops the host, when the check
        // runs after the start — with the record as it was, so the next start accepts the same change again and
        // finishes the removal. Repeated after a refused change too.
        if (change.Stored is { } stored
            && !string.Equals(stored.KeyLabel, _masterKey.KeyLabel, StringComparison.Ordinal))
        {
            await _collectedClaimsCleanup.RemoveRecordsOfKeyAsync(stored.KeyLabel, cancellationToken);
        }

        try
        {
            if (!await _store.TryReplaceMasterKeyRecordAsync(change.Stored, change.Replacement, cancellationToken))
            {
                return (false, null);
            }
        }
        catch (Exception failure) when (IsStoreFailure(failure, cancellationToken))
        {
            return (false, failure);
        }

        if (change.Stored is null)
        {
            _logger.LogInformation(
                "The transaction store now keeps the record of the master key, in effect from {EffectiveFrom:u}. "
                + "Later starts compare the key and the algorithm of the settings with it.",
                change.Replacement?.EffectiveFrom);
        }
        else
        {
            _logger.LogWarning(
                "A change confirmed at '{Address}' is accepted: {Difference}. The previous record of the master "
                + "key was in effect from {PreviousEffectiveFrom:u}.",
                SecurityConfigKeys.KeyChangeConfirmationAddress,
                change.Difference,
                change.Stored.EffectiveFrom);
        }

        return (true, null);
    }

    /// <summary>
    /// Change of the stored record the comparison ended in.
    /// </summary>
    /// <param name="Stored">Record the decision was made on; null — there was none.</param>
    /// <param name="Replacement">Record to store; null — the stored one is removed.</param>
    /// <param name="Difference">What the settings changed, in words; null — there was nothing to compare.</param>
    private sealed record RecordChange(MasterKeyRecord? Stored, MasterKeyRecord? Replacement, string? Difference);
}
