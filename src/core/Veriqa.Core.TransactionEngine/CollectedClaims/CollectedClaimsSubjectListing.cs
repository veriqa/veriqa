// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Runtime.CompilerServices;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// Every key of a tenant in a collected claims store, read page by page through
/// <see cref="ICollectedClaimsStore.ListSubjectsAsync"/> — for the transfer of the open records (SPEC-046 E40)
/// and the removal of the records of a master key moved away from (L52, E54).
/// </summary>
internal static class CollectedClaimsSubjectListing
{
    /// <summary>
    /// Number of keys read at once.
    /// </summary>
    private const int PageSize = 100;

    /// <summary>
    /// Lists every key of a tenant. The store must list its keys
    /// (<see cref="ICollectedClaimsStore.SupportsSubjectListing"/>).
    /// </summary>
    /// <remarks>
    /// The next page follows the last key of the previous one, whether that key is still stored or not: keys
    /// deleted or moved while the listing goes on do not stop it.
    /// </remarks>
    /// <param name="store">Collected claims store.</param>
    /// <param name="tenantId">Tenant of the keys; null — the implicit tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys as they are stored.</returns>
    public static async IAsyncEnumerable<string> ListAllSubjectsAsync(
        ICollectedClaimsStore store,
        string? tenantId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? after = null;
        IReadOnlyList<string> page;

        do
        {
            page = await store.ListSubjectsAsync(tenantId, after, PageSize, cancellationToken);

            foreach (var subject in page)
            {
                yield return subject;
            }

            if (page.Count > 0)
            {
                after = page[^1];
            }
        }
        while (page.Count == PageSize);
    }
}
