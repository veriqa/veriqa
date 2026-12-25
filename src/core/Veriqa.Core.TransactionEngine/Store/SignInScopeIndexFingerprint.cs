// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Cryptography;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.Store;

/// <summary>
/// The fingerprint of the sign-in subject scope the shipped EF Core and Redis stores index pending sign-ins by
/// (SPEC-046 R17) — the one place that computes it for them. With a master key set it is an HMAC-SHA-256 under
/// the key derived for <see cref="MasterKeyPurposes.SignInScopeIndex"/>, so the stored value cannot be
/// recomputed from the scope without the master key; without one it is the keyless
/// <see cref="SignInSubjectScope.ToFingerprint"/>. Both are 64 lowercase hexadecimal characters over the same
/// bytes.
/// </summary>
/// <remarks>
/// A permanent format: instances sharing a store find each other's pending sign-ins by it. A fingerprint already
/// stored is never recomputed (SPEC-046 E41): a row gets the new one on its next update, and an index set of
/// the earlier kind leaves by its own deadline — until then a new sign-in may not close a sign-in started
/// before the key was set or changed.
/// </remarks>
internal sealed class SignInScopeIndexFingerprint
{
    /// <summary>
    /// Length of the derived HMAC key, in bytes. A permanent format.
    /// </summary>
    private const int DerivedKeyLength = 32;

    /// <summary>
    /// The master key of the installation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// Creates the calculation.
    /// </summary>
    /// <param name="masterKey">The master key of the installation.</param>
    public SignInScopeIndexFingerprint(MasterKeyProvider masterKey)
    {
        _masterKey = masterKey;
    }

    /// <summary>
    /// Computes the fingerprint of a scope.
    /// </summary>
    /// <param name="scope">Sign-in subject scope.</param>
    /// <returns>64 lowercase hexadecimal characters.</returns>
    /// <exception cref="InvalidOperationException">The value of the master key setting is not a usable key.</exception>
    public string Compute(SignInSubjectScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        Span<byte> key = stackalloc byte[DerivedKeyLength];
        if (!_masterKey.TryDeriveKey(MasterKeyPurposes.SignInScopeIndex, key))
        {
            return scope.ToFingerprint();
        }

        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, scope.FingerprintInput(), hash);

        return Convert.ToHexStringLower(hash);
    }
}
