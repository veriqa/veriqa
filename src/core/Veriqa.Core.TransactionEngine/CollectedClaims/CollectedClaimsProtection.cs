// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Veriqa.Core.TransactionEngine.Identity;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// Whether the collected claims store is protected, and the protected key of a core subject (SPEC-046 R14).
/// The protection is in effect when the master key is set and the location of the encryption keys is stated
/// explicitly; otherwise the store keeps <c>channel_type:channel_user_id</c> and the values in the open, as
/// without the master key.
/// </summary>
/// <remarks>
/// The answer is taken once per process, on the first question, from what is already built: the master key
/// and the registered <see cref="IStoredValueProtector"/>. No setting is read here. The protection is asked
/// for from a scope of its own: the engine does not register it, and a host may register a scoped one.
/// </remarks>
internal sealed class CollectedClaimsProtection
{
    /// <summary>
    /// The master key of the installation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// The calculation of the record key of a user.
    /// </summary>
    private readonly UserRecordKeys _recordKeys;

    /// <summary>
    /// Whether the protection is in effect, taken once.
    /// </summary>
    private readonly Lazy<bool> _isActive;

    /// <summary>
    /// Creates the protection of the store.
    /// </summary>
    /// <param name="masterKey">The master key of the installation.</param>
    /// <param name="recordKeys">The calculation of the record key of a user.</param>
    /// <param name="scopeFactory">Factory of the scope the protection of stored values is taken from.</param>
    public CollectedClaimsProtection(
        MasterKeyProvider masterKey,
        UserRecordKeys recordKeys,
        IServiceScopeFactory scopeFactory)
    {
        _masterKey = masterKey;
        _recordKeys = recordKeys;
        _isActive = new Lazy<bool>(() => masterKey.IsConfigured && HasExplicitKeyLocation(scopeFactory));
    }

    /// <summary>
    /// Whether the protection is in effect: the master key is set, and an <see cref="IStoredValueProtector"/>
    /// is registered with the location of its keys stated explicitly.
    /// </summary>
    /// <exception cref="InvalidOperationException">The value of the master key setting is not a usable key.</exception>
    public bool IsActive => _isActive.Value;

    /// <summary>
    /// The protected key a core subject is kept under while the protection is in effect: the label of the
    /// master key and the record key of the user (SPEC-046 C24).
    /// </summary>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="coreSubject">Core subject, <c>channel_type:channel_user_id</c>.</param>
    /// <returns>The protected key; null — the protection is not in effect.</returns>
    public string? StoredKeyOf(string? tenantId, string coreSubject)
    {
        if (!IsActive
            || _masterKey.KeyLabel is not { } keyLabel
            || _recordKeys.Compute(tenantId, coreSubject) is not { } recordKey)
        {
            return null;
        }

        return CollectedClaimsRecordKey.Format(keyLabel, recordKey);
    }

    /// <summary>
    /// Whether the protection of stored values is registered with the location of its keys stated explicitly.
    /// </summary>
    /// <param name="scopeFactory">Factory of the scope the protection is taken from.</param>
    /// <returns><see langword="true"/> — registered, and the location is explicit.</returns>
    private static bool HasExplicitKeyLocation(IServiceScopeFactory scopeFactory)
    {
        using var scope = scopeFactory.CreateScope();

        return scope.ServiceProvider.GetService<IStoredValueProtector>() is { HasExplicitKeyLocation: true };
    }
}
