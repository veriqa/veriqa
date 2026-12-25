// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// Algorithm of the built-in <c>sub</c> calculation (SPEC-046 C22). The names of the members are the
/// values of the setting and of the stored record of the master key, so a released name never changes.
/// </summary>
internal enum SubjectHashAlgorithm
{
    /// <summary>
    /// HMAC-SHA-256, the shipped value.
    /// </summary>
    HmacSha256 = 0,

    /// <summary>
    /// HMAC-SHA-384.
    /// </summary>
    HmacSha384 = 1,

    /// <summary>
    /// HMAC-SHA-512.
    /// </summary>
    HmacSha512 = 2
}
