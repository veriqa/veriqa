// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;

using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Reversible protection of the stored values over ASP.NET Core Data Protection (SPEC-039 C23,
/// SPEC-046 R15). The platform's own facility, not cryptography of ours (<c>core-rules §3</c>): the key
/// ring — Redis or the file system — is configured by the host, and key rotation is supported by Data
/// Protection itself, values written under an earlier key staying readable while that key is in the ring.
/// </summary>
/// <remarks>
/// The implementation lives here rather than in the engine because the key ring belongs to the host: the
/// engine states the port and decides what is protected, the composition that has a key ring supplies the
/// means. No value ever reaches a log — a failure is reported as the fact and the purpose alone.
/// </remarks>
internal sealed class DataProtectionStoredValueProtector : IStoredValueProtector
{
    /// <summary>
    /// Data Protection provider of the host.
    /// </summary>
    private readonly IDataProtectionProvider _dataProtectionProvider;

    /// <summary>
    /// Key management options of the host: where the key ring is kept.
    /// </summary>
    private readonly IOptions<KeyManagementOptions> _keyManagementOptions;

    /// <summary>
    /// Protectors by purpose. The purposes are constants of the core, so the set stays small.
    /// </summary>
    private readonly ConcurrentDictionary<string, IDataProtector> _protectors = new(StringComparer.Ordinal);

    /// <summary>
    /// Logger. Never carries a value — only the fact that one could not be restored, and its purpose.
    /// </summary>
    private readonly ILogger<DataProtectionStoredValueProtector> _logger;

    /// <summary>
    /// Creates the protector from the Data Protection setup of the host.
    /// </summary>
    /// <param name="dataProtectionProvider">Data Protection provider (the key ring is the host's).</param>
    /// <param name="keyManagementOptions">Key management options of the host.</param>
    /// <param name="logger">Logger.</param>
    public DataProtectionStoredValueProtector(
        IDataProtectionProvider dataProtectionProvider,
        IOptions<KeyManagementOptions> keyManagementOptions,
        ILogger<DataProtectionStoredValueProtector> logger)
    {
        _dataProtectionProvider = dataProtectionProvider
            ?? throw new ArgumentNullException(nameof(dataProtectionProvider));
        _keyManagementOptions = keyManagementOptions
            ?? throw new ArgumentNullException(nameof(keyManagementOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Every <c>PersistKeysTo…</c> call of Data Protection sets the repository of the key ring; without one
    /// the platform picks its default location at run time and leaves the option unset.
    /// </remarks>
    public bool HasExplicitKeyLocation => _keyManagementOptions.Value.XmlRepository is not null;

    /// <inheritdoc />
    public string Protect(string purpose, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        ArgumentNullException.ThrowIfNull(value);

        return ProtectorOf(purpose).Protect(value);
    }

    /// <inheritdoc />
    public bool TryUnprotect(string purpose, string protectedValue, [NotNullWhen(true)] out string? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        ArgumentNullException.ThrowIfNull(protectedValue);

        try
        {
            value = ProtectorOf(purpose).Unprotect(protectedValue);

            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A key ring rotated without the previous keys, a value written under another purpose, or a value
            // that was never protected. The exception carries no value of ours, and the message names none.
            _logger.LogWarning(
                exception,
                "A stored value of purpose {Purpose} could not be restored.",
                purpose);

            value = null;

            return false;
        }
    }

    /// <summary>
    /// Takes the protector of a purpose; the purpose goes to Data Protection as it is.
    /// </summary>
    /// <param name="purpose">Purpose of the value.</param>
    /// <returns>Protector of the purpose.</returns>
    private IDataProtector ProtectorOf(string purpose) =>
        _protectors.GetOrAdd(purpose, _dataProtectionProvider.CreateProtector);
}
