// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.Store;

/// <summary>
/// The stored text of a protected field of a transaction record in the shipped stores (SPEC-046 R13, E39).
/// With the transaction encryption on, a field is written as <see cref="ProtectedPrefix"/> followed by the
/// value protected under <see cref="StoredValuePurposes.TransactionRecord"/>; with it off, as the value
/// itself, and a value that begins with one of the two prefixes gets <see cref="OpenPrefix"/> in front.
/// The form of a stored field is read off the text, never off the setting, so a record written under either
/// value of the setting — or partly under each — reads back under both.
/// </summary>
/// <remarks>
/// The protection is asked for once per operation, from a scope of its own, and only when the operation
/// needs it: the engine does not register it, and a host taking the engine alone with the encryption off
/// legitimately has none.
/// </remarks>
internal sealed class TransactionFieldProtection
{
    /// <summary>
    /// Prefix of a protected field. A permanent format: records written under it are read across releases.
    /// </summary>
    public const string ProtectedPrefix = "enc:v1:";

    /// <summary>
    /// Prefix of an open field whose text itself begins with one of the two prefixes.
    /// </summary>
    public const string OpenPrefix = "raw:";

    /// <summary>
    /// The switch of the transaction encryption.
    /// </summary>
    private readonly TransactionEncryptionSetting _setting;

    /// <summary>
    /// Factory of the scope the protection is taken from: a host may register a scoped one.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Creates the protection of the fields.
    /// </summary>
    /// <param name="setting">The switch of the transaction encryption.</param>
    /// <param name="scopeFactory">Factory of the scope the protection is taken from.</param>
    public TransactionFieldProtection(TransactionEncryptionSetting setting, IServiceScopeFactory scopeFactory)
    {
        _setting = setting;
        _scopeFactory = scopeFactory;
    }

    /// <summary>
    /// Opens the fields of one operation. Dispose it when the operation is done with them.
    /// </summary>
    /// <returns>The fields of the operation.</returns>
    public Fields Open() => new(this);

    /// <summary>
    /// The fields of one operation: writes and reads their stored text, holding the protection for as long
    /// as the operation runs.
    /// </summary>
    internal sealed class Fields : IDisposable
    {
        /// <summary>
        /// The protection of the fields the operation belongs to.
        /// </summary>
        private readonly TransactionFieldProtection _owner;

        /// <summary>
        /// Scope the protection was taken from; null — not asked for yet.
        /// </summary>
        private IServiceScope? _scope;

        /// <summary>
        /// The protection; null — not asked for yet, or none is registered.
        /// </summary>
        private IStoredValueProtector? _protector;

        /// <summary>
        /// Creates the fields of one operation.
        /// </summary>
        /// <param name="owner">The protection of the fields.</param>
        internal Fields(TransactionFieldProtection owner)
        {
            _owner = owner;
        }

        /// <summary>
        /// Turns the value of a field into its stored text.
        /// </summary>
        /// <param name="value">Value of the field; null stays null.</param>
        /// <returns>Stored text of the field.</returns>
        /// <exception cref="InvalidOperationException">
        /// The encryption is on, and no <see cref="IStoredValueProtector"/> is registered — the start of a
        /// host refuses that combination, so it is reached only past the startup checks.
        /// </exception>
        public string? Write(string? value)
        {
            if (value is null)
            {
                return null;
            }

            if (!_owner._setting.IsEnabled)
            {
                return HasPrefix(value) ? string.Concat(OpenPrefix, value) : value;
            }

            var protector = Protector()
                ?? throw new InvalidOperationException(
                    $"The transaction encryption is enabled at '{TransactionEncryptionSetting.Address}', but no "
                    + $"implementation of {nameof(IStoredValueProtector)} is registered.");

            return string.Concat(ProtectedPrefix, protector.Protect(StoredValuePurposes.TransactionRecord, value));
        }

        /// <summary>
        /// Restores the value of a field from its stored text, whatever the setting is now.
        /// </summary>
        /// <param name="stored">Stored text of the field; null stays null.</param>
        /// <param name="value">The value of the field.</param>
        /// <returns>
        /// false — the field is protected and cannot be restored here: the keys it was protected with are not
        /// in the key ring, or no protection is registered.
        /// </returns>
        public bool TryRead(string? stored, out string? value)
        {
            if (stored is null || !HasPrefix(stored))
            {
                value = stored;

                return true;
            }

            if (stored.StartsWith(OpenPrefix, StringComparison.Ordinal))
            {
                value = stored[OpenPrefix.Length..];

                return true;
            }

            if (Protector() is { } protector
                && protector.TryUnprotect(StoredValuePurposes.TransactionRecord, stored[ProtectedPrefix.Length..], out var restored))
            {
                value = restored;

                return true;
            }

            value = null;

            return false;
        }

        /// <inheritdoc />
        public void Dispose() => _scope?.Dispose();

        /// <summary>
        /// Whether a text begins with one of the two prefixes of the stored form.
        /// </summary>
        /// <param name="text">Text of a field.</param>
        /// <returns>true — the text begins with a prefix.</returns>
        private static bool HasPrefix(string text) =>
            text.StartsWith(ProtectedPrefix, StringComparison.Ordinal)
            || text.StartsWith(OpenPrefix, StringComparison.Ordinal);

        /// <summary>
        /// Takes the protection, asking for it the first time only.
        /// </summary>
        /// <returns>The protection, or null when none is registered.</returns>
        private IStoredValueProtector? Protector()
        {
            if (_scope is null)
            {
                _scope = _owner._scopeFactory.CreateScope();
                _protector = _scope.ServiceProvider.GetService<IStoredValueProtector>();
            }

            return _protector;
        }
    }
}
