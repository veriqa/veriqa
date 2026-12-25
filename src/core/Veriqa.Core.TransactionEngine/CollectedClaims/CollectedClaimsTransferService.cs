// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Veriqa.Core.Contracts;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// The transfer of the open records of the collected claims store into the protected form (SPEC-046 E40): once
/// per start, every key of the open form of every tenant is moved under its protected key, its values protected.
/// The transfer cannot be undone, so it runs only while the protection is in effect (R14), and only for a store
/// that lists its keys and moves records — the shipped EF Core one (N46).
/// </summary>
/// <remarks>
/// The pass begins once the host has started and the record of the master key is checked (SPEC-046 L52), so a
/// start the checks of the master key refuse moves nothing, nor does a host whose check waits for the transaction
/// store and then finds a mismatch; the start does not wait for it. It may run on several instances at once and
/// be repeated: a key another instance has moved is simply gone. A failed key is logged and the pass goes on; a
/// failed listing ends the pass, and the next start goes on from what is left. Stopping the host cancels it.
/// </remarks>
internal sealed class CollectedClaimsTransferService : BackgroundService
{
    /// <summary>
    /// Factory of the scope the store is taken from for the pass.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Lifetime of the host, whose start the pass waits for.
    /// </summary>
    private readonly IHostApplicationLifetime _lifetime;

    /// <summary>
    /// End of the check of the record of the master key, which the pass waits for as well.
    /// </summary>
    private readonly MasterKeyRecordCheckCompletion _recordCheck;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<CollectedClaimsTransferService> _logger;

    /// <summary>
    /// Creates the transfer.
    /// </summary>
    /// <param name="scopeFactory">Factory of the scope the store is taken from.</param>
    /// <param name="lifetime">Lifetime of the host.</param>
    /// <param name="recordCheck">End of the check of the record of the master key.</param>
    /// <param name="logger">Logger.</param>
    public CollectedClaimsTransferService(
        IServiceScopeFactory scopeFactory,
        IHostApplicationLifetime lifetime,
        MasterKeyRecordCheckCompletion recordCheck,
        ILogger<CollectedClaimsTransferService> logger)
    {
        _scopeFactory = scopeFactory;
        _lifetime = lifetime;
        _recordCheck = recordCheck;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (await WaitForHostStartAsync(stoppingToken) && await WaitForRecordCheckAsync(stoppingToken))
            {
                await RunPassAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown: what is left is moved by the next start.
        }
    }

    /// <summary>
    /// Waits until the host has started, or until it stops. A start refused by a check never signals.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token of the host shutdown.</param>
    /// <returns>
    /// <see langword="true"/> once the host has started; <see langword="false"/> when it stops first.
    /// </returns>
    private async Task<bool> WaitForHostStartAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Fires at once when the host has already started.
        await using var registration = _lifetime.ApplicationStarted.Register(() => started.TrySetResult());

        try
        {
            await started.Task.WaitAsync(stoppingToken);

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Waits until the check of the record of the master key is over, or until the host stops. A check that
    /// finds a mismatch after the start stops the host and never signals.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token of the host shutdown.</param>
    /// <returns>
    /// <see langword="true"/> once the check is over; <see langword="false"/> when the host stops first.
    /// </returns>
    private async Task<bool> WaitForRecordCheckAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _recordCheck.WaitAsync(stoppingToken);

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Runs the one pass of this start over every tenant of the store.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token of the host shutdown.</param>
    /// <returns>Task representing the completion of the pass.</returns>
    private async Task RunPassAsync(CancellationToken stoppingToken)
    {
        var transferred = 0;

        // A failure outside one key — the store, the listing of tenants or keys — ends the pass; it never stops
        // the host.
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();

            // The port is the layer of the core unless a host replaced it after choosing the store; then there is
            // nothing of the core's to move records with.
            if (scope.ServiceProvider.GetRequiredService<ICollectedClaimsStore>()
                    is not ProtectingCollectedClaimsStore store
                || !store.CanTransferOpenRecords)
            {
                return;
            }

            foreach (var tenantId in await store.ListTenantsAsync(stoppingToken))
            {
                await foreach (var subject in CollectedClaimsSubjectListing.ListAllSubjectsAsync(
                    store, tenantId, stoppingToken))
                {
                    if (!CollectedClaimsRecordKey.TryParse(subject, out _, out _)
                        && await TryMoveKeyAsync(store, tenantId, subject, stoppingToken))
                    {
                        transferred++;
                    }
                }
            }
        }
        catch (Exception exception)
            when (!(exception is OperationCanceledException && stoppingToken.IsCancellationRequested))
        {
            _logger.LogWarning(
                exception,
                "Moving the open records of the collected claims store into the protected form failed; the records "
                + "left are moved at the next start");
        }

        if (transferred > 0)
        {
            _logger.LogInformation(
                "{TransferredCount} open record key(s) of the collected claims store moved into the protected form",
                transferred);
        }
    }

    /// <summary>
    /// Moves one key; a failure is logged with the fingerprint of the key, and the pass goes on.
    /// </summary>
    /// <param name="store">The layer of the core over the store.</param>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="subject">Key of the open form.</param>
    /// <param name="stoppingToken">Cancellation token of the host shutdown.</param>
    /// <returns><see langword="true"/> — moved by this call.</returns>
    private async Task<bool> TryMoveKeyAsync(
        ProtectingCollectedClaimsStore store,
        string? tenantId,
        string subject,
        CancellationToken stoppingToken)
    {
        try
        {
            return await store.TransferOpenRecordAsync(tenantId, subject, stoppingToken);
        }
        catch (Exception exception)
            when (!(exception is OperationCanceledException && stoppingToken.IsCancellationRequested))
        {
            _logger.LogWarning(
                exception,
                "Moving record key {RecordKeyFingerprint} of the collected claims store into the protected form "
                + "failed; the pass goes on, and the key is moved at the next start",
                LogMasking.Fingerprint(subject));

            return false;
        }
    }
}
