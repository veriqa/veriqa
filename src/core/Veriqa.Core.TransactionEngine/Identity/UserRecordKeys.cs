// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Buffers.Text;
using System.Security.Cryptography;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// The record key of a user (SPEC-046 C24): a value that stands for the user of one tenant and does not
/// disclose the identifier in the channel. It is an HMAC-SHA-256 whatever the algorithm of the <c>sub</c>
/// calculation is.
/// </summary>
/// <remarks>
/// The input of the HMAC is a <see cref="KeyedHashInput"/> of two text parts: the tenant as
/// <see cref="TenantKey.Segment"/> spells it, then the core subject. The HMAC key is derived from the
/// master key for <see cref="MasterKeyPurposes.UserRecordKey"/>. A permanent format: stored records and
/// issued pseudonyms depend on it.
/// </remarks>
internal sealed class UserRecordKeys
{
    /// <summary>
    /// The master key of the installation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// Creates the calculation.
    /// </summary>
    /// <param name="masterKey">The master key of the installation.</param>
    public UserRecordKeys(MasterKeyProvider masterKey)
    {
        _masterKey = masterKey;
    }

    /// <summary>
    /// Computes the record key of a user.
    /// </summary>
    /// <param name="tenantId">Tenant of the user; null — none is stated.</param>
    /// <param name="coreSubject">Core subject of the user, as <see cref="CoreSubject"/> writes it.</param>
    /// <returns>43 base64url characters without padding; null — no master key is set.</returns>
    public string? Compute(string? tenantId, string coreSubject)
    {
        ArgumentException.ThrowIfNullOrEmpty(coreSubject);

        Span<byte> key = stackalloc byte[HMACSHA256.HashSizeInBytes];
        if (!_masterKey.TryDeriveKey(MasterKeyPurposes.UserRecordKey, key))
        {
            return null;
        }

        var input = new KeyedHashInput()
            .Append(TenantKey.Segment(tenantId))
            .Append(coreSubject);

        return Base64Url.EncodeToString(HMACSHA256.HashData(key, input.Bytes));
    }
}
