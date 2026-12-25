// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// A reason the installation cannot run without the master key, stated by the component that has it
/// (SPEC-046 L33). <see cref="MasterKeyStartupCheck"/> asks every registered requirement at each start —
/// with the key set as well — and refuses the start where the key is missing and a reason is named.
/// </summary>
internal interface IMasterKeyRequirement
{
    /// <summary>
    /// Says what needs the master key.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The reason as a phrase of the message refusing the start, without a full stop; null — the key is not
    /// needed.
    /// </returns>
    ValueTask<string?> DescribeAsync(CancellationToken cancellationToken);
}
