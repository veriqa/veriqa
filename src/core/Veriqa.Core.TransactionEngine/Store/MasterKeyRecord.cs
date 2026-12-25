// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Store;

/// <summary>
/// What a transaction store keeps about the master key the installation started with (SPEC-046 C51). It
/// tells an accidental replacement of the key or of the <c>sub</c> algorithm from a deliberate one.
/// </summary>
/// <remarks>
/// Nothing in the record is secret, and the values mean nothing to the store: it compares them and gives
/// them back unchanged.
/// </remarks>
/// <param name="KeyLabel">Label derived from the master key; the key cannot be recovered from it.</param>
/// <param name="SubjectAlgorithm">Algorithm of the built-in <c>sub</c> calculation.</param>
/// <param name="EffectiveFrom">Moment the key and the algorithm took effect: UTC, in whole minutes.</param>
public sealed record MasterKeyRecord(
    string KeyLabel,
    string SubjectAlgorithm,
    DateTimeOffset EffectiveFrom);
