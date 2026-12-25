// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics.CodeAnalysis;

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// Reversible protection of the values the core stores (SPEC-039 C23, SPEC-046 R13, R15): the expectations
/// a relying party states about who is going to confirm, and the fields of a transaction record. The engine
/// decides what is protected, but the means of protection comes from the host, so the contract is declared
/// here and implemented by the composition that owns a key ring.
/// </summary>
/// <remarks>
/// The implementation is a standard platform facility (ASP.NET Core Data Protection) and never hand-written
/// cryptography (<c>core-rules §3</c>). Every use names a purpose of its own: a value protected under one
/// purpose cannot be restored under another. From the store's point of view a protected value is an opaque
/// string, and neither it nor the value it protects reaches a log, an event or any surface.
/// </remarks>
public interface IStoredValueProtector
{
    /// <summary>
    /// Whether the application stated explicitly where the key ring is kept. It reflects the actual setup of
    /// the protection, not the settings a particular host reads it from. Without an explicit location the
    /// keys live where the platform puts them by default: once they are lost, and on another instance, the
    /// protected values cannot be restored.
    /// </summary>
    bool HasExplicitKeyLocation { get; }

    /// <summary>
    /// Turns a value into the protected representation that is stored. The result does not expire.
    /// </summary>
    /// <param name="purpose">Purpose of the value; the same one restores it.</param>
    /// <param name="value">Value to protect; lives in memory only and is never logged.</param>
    /// <returns>Protected representation to store.</returns>
    /// <exception cref="ArgumentException">The purpose is null or empty.</exception>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    string Protect(string purpose, string value);

    /// <summary>
    /// Restores a stored value.
    /// </summary>
    /// <remarks>
    /// A refusal is expected and is not an error of the operation: a key ring rotated without access to the
    /// previous keys, a value protected under another purpose and a value that was never protected all leave
    /// nothing to restore, and the caller decides what that means for its operation (SPEC-039 E43,
    /// SPEC-046 E38). The question carries no message of its own, which is why it is a <c>Try</c> and not a
    /// <c>Result</c>: there is nothing to tell the caller beyond yes or no, and the reason belongs in the
    /// implementation's own log, without the value.
    /// </remarks>
    /// <param name="purpose">Purpose the value was protected under.</param>
    /// <param name="protectedValue">Value as it was stored.</param>
    /// <param name="value">The restored value.</param>
    /// <returns><see langword="true"/> when the value was restored.</returns>
    /// <exception cref="ArgumentException">The purpose is null or empty.</exception>
    /// <exception cref="ArgumentNullException">The protected value is null.</exception>
    bool TryUnprotect(string purpose, string protectedValue, [NotNullWhen(true)] out string? value);
}
