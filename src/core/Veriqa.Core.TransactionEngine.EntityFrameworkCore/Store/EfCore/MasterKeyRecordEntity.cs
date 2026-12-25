// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Store.EfCore;

/// <summary>
/// The one row of the master key record (SPEC-046 C51). The stored form of <see cref="MasterKeyRecord"/>.
/// </summary>
internal sealed class MasterKeyRecordEntity
{
    /// <summary>
    /// Primary key of the row. It is the same for every writer, so of two concurrent inserts the database
    /// accepts one.
    /// </summary>
    public const int SingleRowId = 1;

    /// <summary>
    /// Primary key; always <see cref="SingleRowId"/>.
    /// </summary>
    public int Id { get; set; } = SingleRowId;

    /// <summary>
    /// Label of the master key.
    /// </summary>
    public string KeyLabel { get; set; } = string.Empty;

    /// <summary>
    /// Algorithm of the built-in <c>sub</c> calculation.
    /// </summary>
    public string SubjectAlgorithm { get; set; } = string.Empty;

    /// <summary>
    /// Moment the key and the algorithm took effect (UTC).
    /// </summary>
    public DateTimeOffset EffectiveFrom { get; set; }
}
