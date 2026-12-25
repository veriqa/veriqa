// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// Purposes the core protects stored values under (<see cref="IStoredValueProtector"/>). A purpose isolates
/// its values from every other use of the protection, so a value of one purpose cannot be read as one of
/// another. The values already stored were protected under these names, so the value of a released constant
/// never changes: a new use gets a constant of its own.
/// </summary>
internal static class StoredValuePurposes
{
    /// <summary>
    /// The expectations a relying party states about who is going to confirm (SPEC-039 C23).
    /// </summary>
    public const string IdentityMatchExpectations = "Veriqa.Core.IdentityMatch.Expectations.v1";

    /// <summary>
    /// The fields of a transaction record in the shipped stores (SPEC-046 R13).
    /// </summary>
    public const string TransactionRecord = "Veriqa.Core.TransactionEngine.Record.v1";

    /// <summary>
    /// The values of the collected claims store kept under a protected key (SPEC-046 R14).
    /// </summary>
    public const string CollectedClaimValue = "Veriqa.Core.CollectedClaims.Value.v1";
}
