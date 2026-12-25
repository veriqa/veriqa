// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// Names the transaction encryption as a reason the installation cannot run without the master key
/// (SPEC-046 R12, L33). The requirement does not look at the store: the setting is refused without the key
/// whichever store the host uses.
/// </summary>
internal sealed class TransactionEncryptionMasterKeyRequirement : IMasterKeyRequirement
{
    /// <summary>
    /// The switch of the transaction encryption.
    /// </summary>
    private readonly TransactionEncryptionSetting _setting;

    /// <summary>
    /// Creates the requirement.
    /// </summary>
    /// <param name="setting">The switch of the transaction encryption.</param>
    public TransactionEncryptionMasterKeyRequirement(TransactionEncryptionSetting setting)
    {
        _setting = setting;
    }

    /// <inheritdoc />
    public ValueTask<string?> DescribeAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>(
            _setting.IsEnabled
                ? $"the transaction encryption is enabled at '{TransactionEncryptionSetting.Address}'"
                : null);
}
