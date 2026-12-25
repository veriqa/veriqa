// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// Moves the records of a key under another key — the transfer of the open records of a collected claims store
/// into the protected form (SPEC-046 E40). Implemented by the shipped store only: a store of an integrator's
/// own moves its records itself (N46). Called only by <see cref="ProtectingCollectedClaimsStore"/>.
/// </summary>
internal interface ICollectedClaimsRecordTransfer
{
    /// <summary>
    /// Moves the content of <paramref name="fromSubject"/> under <paramref name="toSubject"/> as one atomic
    /// operation, creating <paramref name="toSubject"/> when it does not exist, and deletes
    /// <paramref name="fromSubject"/>.
    /// </summary>
    /// <remarks>
    /// Per claim the record with the later <c>RecordedAt</c> stays, the one of <paramref name="toSubject"/> on a
    /// tie; a non-empty value taken from <paramref name="fromSubject"/> is replaced with
    /// <paramref name="protectValue"/> of it. The issued subjects of both keys are joined, and the last sign-in
    /// time is the later of the two.
    /// </remarks>
    /// <param name="tenantId">Tenant of both keys; null — the implicit tenant.</param>
    /// <param name="fromSubject">Key the records are moved from.</param>
    /// <param name="toSubject">Key the records are moved under.</param>
    /// <param name="protectValue">Protection of a value taken from <paramref name="fromSubject"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// True — the records were moved; false — there is no <paramref name="fromSubject"/>, or it was deleted
    /// before the move was saved, and nothing changed.
    /// </returns>
    Task<bool> TransferAsync(
        string? tenantId,
        string fromSubject,
        string toSubject,
        Func<string, string> protectValue,
        CancellationToken cancellationToken);
}
