// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore.Http;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.ChannelAdapter.UI;

/// <summary>
/// Which transactions the core asks about on its own question page
/// (<see cref="CoreConfirmPageAnswerMark.PagePath"/>) rather than on the callback of a browser that started
/// them. The one answer both the auth server and the channels ask, so the page, the pages that lead to it
/// and the channels that hand a user over to it cannot part on it.
/// </summary>
/// <remarks>
/// A confirmation is created server-to-server, and a sign-in started by a device is requested by the device
/// itself (RFC 8628): neither has a browser that started it, so both are answered on the page a person holds
/// by the session identifier. A browser sign-in is asked on the OIDC callback, because that callback returns
/// the authorization code to the client.
/// </remarks>
internal static class CoreQuestionPage
{
    /// <summary>
    /// Query parameter the page is told its transaction by.
    /// </summary>
    private const string SessionIdParameter = "session_id";

    /// <summary>
    /// The path of the question page of a transaction, for a channel that sends the browser there. The page
    /// lives in this same application, so the path carries its path base.
    /// </summary>
    /// <param name="pathBase">Path base of the request.</param>
    /// <param name="transactionId">The transaction.</param>
    /// <returns>The path with its query.</returns>
    public static string PathOf(PathString pathBase, TransactionId transactionId) =>
        $"{pathBase}{CoreConfirmPageAnswerMark.PagePath}"
        + $"?{SessionIdParameter}={Uri.EscapeDataString(transactionId.ToString())}";

    /// <summary>
    /// Whether the question of a transaction is asked on the question page of the core.
    /// </summary>
    /// <param name="transaction">The transaction.</param>
    /// <returns>true — the question page asks; false — the callback of the browser that started it does.</returns>
    public static bool Asks(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return string.Equals(transaction.Type, TransactionTypes.Confirmation, StringComparison.Ordinal)
            || IsDeviceSignIn(transaction);
    }

    /// <summary>
    /// Whether the transaction is a sign-in started by a device, for the channels that cannot read the
    /// context of the transaction themselves.
    /// </summary>
    /// <param name="transaction">The transaction.</param>
    /// <returns>true — a device started the sign-in, and no browser is bound to it.</returns>
    public static bool IsDeviceSignIn(Transaction transaction) => transaction.IsStartedByDevice();

    /// <summary>
    /// The type of the device whose browser the user can go back to once the transaction is over — what a
    /// receipt and the close button word the way back by. A sign-in started by a device has no such browser,
    /// whatever its request looked like: an application on a television may well name itself a tablet.
    /// </summary>
    /// <param name="transaction">The transaction.</param>
    /// <returns>The type of the device; null — unknown, or there is no browser to go back to.</returns>
    public static string? ReturnDeviceType(Transaction transaction) =>
        IsDeviceSignIn(transaction) ? null : transaction.InitiatorContextSnapshot?.DeviceType;
}
