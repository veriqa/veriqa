// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.ChannelAdapter.Abstractions;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.UI;

/// <summary>
/// The address the <c>login_hint</c> of a transaction names for the Email form of its pages
/// (<see cref="AuthPageRenderContext.EmailLoginHint"/>). What an address is, is the Email channel's to say
/// (<see cref="IEmailLoginHint"/>): the auth server parses no address of its own.
/// </summary>
internal static class EmailLoginHintAddress
{
    /// <summary>
    /// The address of the hint of a transaction, as the Email channel takes it.
    /// </summary>
    /// <param name="adapters">The registered channel adapters.</param>
    /// <param name="transaction">The transaction of the page.</param>
    /// <returns>The address; null — no hint, no Email channel to ask, or a hint that is not an address.</returns>
    public static string? Of(IEnumerable<IChannelAdapter> adapters, Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.GetLoginHint() is { } loginHint
            && adapters.OfType<IEmailLoginHint>().FirstOrDefault() is { } email
                ? email.AddressOf(loginHint)
                : null;
    }
}
