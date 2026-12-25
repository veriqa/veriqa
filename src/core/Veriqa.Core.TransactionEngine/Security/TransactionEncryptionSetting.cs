// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Configuration;
using Veriqa.Core.TransactionEngine.Configuration;

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// The switch of the transaction encryption (SPEC-046 C22). The only reader of the setting: the value is
/// taken once, on the first use, so a configuration reload does not switch the encryption of a running host.
/// The startup checks and the shipped stores ask this reader.
/// </summary>
internal sealed class TransactionEncryptionSetting
{
    /// <summary>
    /// Address of the setting in the host configuration, as the messages name it.
    /// </summary>
    public const string Address = SecurityConfigKeys.TransactionEncryptionAddress;

    /// <summary>
    /// Value of the setting. The reading happens once for a refused value too: every consumer then gets the
    /// same exception.
    /// </summary>
    private readonly Lazy<bool> _isEnabled;

    /// <summary>
    /// Creates the reader. The setting is not read here but on the first use.
    /// </summary>
    /// <param name="configuration">Application configuration the engine was registered with.</param>
    public TransactionEncryptionSetting(IConfiguration configuration)
    {
        _isEnabled = new Lazy<bool>(() => Read(configuration));
    }

    /// <summary>
    /// Whether the transaction encryption is on.
    /// </summary>
    /// <exception cref="InvalidOperationException">The value of the setting is neither true nor false.</exception>
    public bool IsEnabled => _isEnabled.Value;

    /// <summary>
    /// Reads the setting. A blank value is the same as an absent one. The start of a host refuses any other
    /// value by the domain of the key; the exception here keeps the encryption from being taken as off when
    /// the reader is asked before that check has run.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The value stated, or false when none is.</returns>
    /// <exception cref="InvalidOperationException">The value of the setting is neither true nor false.</exception>
    private static bool Read(IConfiguration configuration)
    {
        var stated = configuration[Address];
        if (string.IsNullOrWhiteSpace(stated))
        {
            return false;
        }

        return bool.TryParse(stated, out var isEnabled)
            ? isEnabled
            : throw new InvalidOperationException(
                $"The setting of the transaction encryption at '{Address}' is neither true nor false. "
                + "State one of the two values.");
    }
}
