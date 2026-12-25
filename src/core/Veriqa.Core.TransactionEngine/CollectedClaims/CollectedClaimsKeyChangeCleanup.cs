// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// Removes the records of the collected claims store kept under a master key the installation moved away from
/// (SPEC-046 L52, E54): their record keys were computed under that key, and the current one cannot find them.
/// Called by the start-up check of the master key once a change of the key or its removal is accepted, before
/// the record of the key is replaced.
/// </summary>
/// <remarks>
/// Only keys of the protected form carrying the given label are deleted, each with its records and issued
/// subjects; open keys and keys under any other label stay. Whether the protection is in effect now does not
/// matter. A failure of the store leaves as an exception: the start is refused — or the host is stopped, when the
/// check of the record runs after the start because the transaction store did not answer at it — the record of
/// the key stays as it was, and the next start with the same confirmation accepts the change again and finishes
/// the removal.
/// </remarks>
internal sealed class CollectedClaimsKeyChangeCleanup
{
    /// <summary>
    /// Factory of the scope the store is taken from.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<CollectedClaimsKeyChangeCleanup> _logger;

    /// <summary>
    /// Creates the removal.
    /// </summary>
    /// <param name="scopeFactory">Factory of the scope the store is taken from.</param>
    /// <param name="logger">Logger.</param>
    public CollectedClaimsKeyChangeCleanup(
        IServiceScopeFactory scopeFactory,
        ILogger<CollectedClaimsKeyChangeCleanup> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <summary>
    /// Deletes every key of the protected form kept under a label of the master key, in every tenant. Without a
    /// collected claims store nothing is done; with a store that does not list its keys one Warning says that
    /// the records stay.
    /// </summary>
    /// <param name="keyLabel">Label of the master key the installation moved away from.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task representing the completion of the removal.</returns>
    public async Task RemoveRecordsOfKeyAsync(string keyLabel, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyLabel);

        await using var scope = _scopeFactory.CreateAsyncScope();

        if (scope.ServiceProvider.GetService<ICollectedClaimsStore>() is not { } store)
        {
            return;
        }

        if (!store.SupportsSubjectListing)
        {
            _logger.LogWarning(
                "The collected claims store does not list its keys, so the records kept under the previous master "
                + "key are not removed: they stay in the store, no sign-in reads them, and only the automatic "
                + "removal of unused keys or a deletion by a subject an application received reaches them.");

            return;
        }

        var removed = 0;

        foreach (var tenantId in await store.ListTenantsAsync(cancellationToken))
        {
            await foreach (var subject in CollectedClaimsSubjectListing.ListAllSubjectsAsync(
                store, tenantId, cancellationToken))
            {
                // A key deleted meanwhile by another instance removing the same records answers false.
                if (CollectedClaimsRecordKey.TryParse(subject, out var label, out _)
                    && string.Equals(label, keyLabel, StringComparison.Ordinal)
                    && await store.DeleteAsync(tenantId, subject, unusedBefore: null, cancellationToken))
                {
                    removed++;
                }
            }
        }

        if (removed > 0)
        {
            _logger.LogWarning(
                "{RemovedCount} record key(s) of the collected claims store kept under the previous master key "
                + "were removed with their records and issued subjects: the current key cannot find them",
                removed);
        }
    }
}
