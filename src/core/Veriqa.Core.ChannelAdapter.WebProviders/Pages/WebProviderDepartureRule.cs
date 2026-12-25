// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.ChannelAdapter.UI;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.ChannelAdapter.WebProviders.Pages;

/// <summary>
/// The way a page of the channel takes a tab that came to it from the sign-in window or the
/// confirmation page (<see cref="WebProviderDeparture"/>). That page left for the channel in its own
/// tab and is no longer under it, so the page of the channel goes where that page would have gone: the
/// rule repeats the states on which the sign-in window and the confirmation page leave, and the mark of
/// the tab names the addresses (the callback of the window or the confirming question, and the page
/// itself). The page of the direct way into the channel leaves the same mark with no page under the tab;
/// its mark also names the cancel of the transaction, which a refusal of the provider takes
/// (<see cref="WebProviderDeparture.Refused"/>). A tab without the mark — the channel opened on the phone
/// after the QR code of another device — reads no way and ends on the page.
/// <para>
/// A sign-in and a confirmation go one way; they differ only where the mechanics of OIDC differ. A
/// sign-in answers an authorization request: its window has a callback that tells the client the end
/// either way, and the window shown again repeats the authorization request, which gets a live
/// transaction. A confirmation has no authorization request and no callback: its page goes on only to
/// the confirming question, its end is a receipt, and its page shows no transaction that is over. A
/// sign-in started by a device (RFC 8628) has neither of the two either and goes the way of a
/// confirmation; its missing claims are asked where its question is.
/// </para>
/// </summary>
internal static class WebProviderDepartureRule
{
    /// <summary>
    /// The way of the page of a session. On: a sign-in completed, failed for a reason other than a
    /// newer sign-in, waiting for the answer on the core page, or waiting for the claims on the phone
    /// step or on the page of the device it was started on; a confirmation waiting for the answer on the
    /// core page. A sign-in waiting for the claims on the device that confirmed it, or with no surface
    /// chosen yet, stays: the form comes to this page and sends the browser back here, which goes on once
    /// the sign-in completes. Back: a transaction that is gone, and a sign-in that is no longer live —
    /// expired or replaced by a newer one.
    /// </summary>
    /// <param name="transaction">The transaction of the page; <c>null</c> — it is gone.</param>
    /// <param name="now">The server's current moment.</param>
    /// <returns>The way.</returns>
    public static WebProviderDeparture ForSessionPage(Transaction? transaction, DateTimeOffset now)
    {
        if (Continues(transaction, now))
        {
            return WebProviderDeparture.Continue;
        }

        return Returns(transaction, now)
            ? WebProviderDeparture.Return
            : WebProviderDeparture.None;
    }

    /// <summary>
    /// The way of a page of one line that a known transaction is answered with — an unknown or ended
    /// request, a refusal of the provider. A refusal of the provider of a live transaction is
    /// <see cref="WebProviderDeparture.Refused"/>, whatever its type: the page the tab came from takes it
    /// back, and a tab the direct way into the channel sent here cancels the transaction. Any other line
    /// goes back by <see cref="Returns"/>. A failure of the channel, a browser without the mark and an
    /// out-of-date form get no way and are not answered through here.
    /// </summary>
    /// <param name="transaction">The transaction as the store holds it; <c>null</c> — it is gone.</param>
    /// <param name="providerRefused">Whether the provider refused the account.</param>
    /// <param name="now">The server's current moment.</param>
    /// <returns><see cref="WebProviderDeparture.Refused"/>, <see cref="WebProviderDeparture.Return"/> or
    /// <see cref="WebProviderDeparture.None"/>.</returns>
    public static WebProviderDeparture ForNotice(Transaction? transaction, bool providerRefused, DateTimeOffset now)
    {
        if (providerRefused && transaction is not null && IsLive(transaction, now))
        {
            return WebProviderDeparture.Refused;
        }

        return Returns(transaction, now) ? WebProviderDeparture.Return : WebProviderDeparture.None;
    }

    /// <summary>
    /// Tells whether the tab goes on where the page it came from would go on the same state.
    /// </summary>
    /// <param name="transaction">The transaction; <c>null</c> — it is gone.</param>
    /// <param name="now">The server's current moment.</param>
    /// <returns><c>true</c> — it goes on.</returns>
    private static bool Continues(Transaction? transaction, DateTimeOffset now)
    {
        if (transaction is null)
        {
            return false;
        }

        // A confirmation has no callback to tell a client its end, and neither has a sign-in started by a
        // device: its page goes on only to the question page — for the question or for the form of the missing
        // claims that page opens — and every other end is the receipt on this page.
        if (!IsBrowserSignIn(transaction))
        {
            return !transaction.HasRunOutOfTime(now)
                && (transaction.IsAwaitingWebConfirmation()
                    || (transaction.IsCompletingClaims()
                        && transaction.ClaimCompletion?.Surface is WebStepSurface.InitiatingPage));
        }

        // A sign-in tells the client its end through the callback of its window, a failure as much as a
        // success. A sign-in replaced by a newer one has no end to tell: its window shows it expired.
        if (transaction.State is TransactionState.Completed)
        {
            return true;
        }

        if (transaction.State is TransactionState.Failed)
        {
            return !string.Equals(transaction.StateReasonCode, TransactionErrorCodes.SupersededByNewSignIn, StringComparison.Ordinal);
        }

        if (transaction.HasRunOutOfTime(now))
        {
            return false;
        }

        if (transaction.IsAwaitingWebConfirmation())
        {
            return true;
        }

        // The page of the claims completion lives at the callback for the phone step and for the web step
        // on the device the sign-in was started on. On the device that confirmed it the form comes to this
        // page instead, and the callback would only show the page that waits for the form.
        return transaction.GetCurrentClaimCompletionStep() is { } step
            && (step is ClaimCompletionStep.Phone || transaction.ClaimCompletion?.Surface is WebStepSurface.InitiatingPage);
    }

    /// <summary>
    /// Tells whether the tab goes back to the page it came from on anything but a refusal of the provider
    /// of a live transaction, which <see cref="ForNotice"/> answers itself. No transaction — back whatever
    /// its type, which can no longer be read: the window repeats its request, and the confirmation page
    /// shows that the request is unavailable, the same end the page of the channel would show.
    /// </summary>
    /// <param name="transaction">The transaction; <c>null</c> — it is gone.</param>
    /// <param name="now">The server's current moment.</param>
    /// <returns><c>true</c> — back.</returns>
    private static bool Returns(Transaction? transaction, DateTimeOffset now)
    {
        if (transaction is null)
        {
            return true;
        }

        // The window of a sign-in shown again repeats its authorization request and gets a live
        // transaction, so an expired or replaced sign-in goes back to it. A confirmation has no
        // authorization request to repeat, and its page shows no transaction that is over: it stays on
        // this page.
        return IsBrowserSignIn(transaction) && !IsLive(transaction, now);
    }

    /// <summary>
    /// Whether the transaction is still open: not ended and within its deadline.
    /// </summary>
    /// <param name="transaction">The transaction.</param>
    /// <param name="now">The server's current moment.</param>
    /// <returns><c>true</c> — live.</returns>
    private static bool IsLive(Transaction transaction, DateTimeOffset now) =>
        !transaction.IsTerminal() && !transaction.HasRunOutOfTime(now);

    /// <summary>
    /// Whether the transaction is a sign-in of a browser, the one that answers an authorization request: a
    /// sign-in started by a device has no window and no callback.
    /// </summary>
    /// <param name="transaction">The transaction.</param>
    /// <returns><c>true</c> — a sign-in of a browser.</returns>
    private static bool IsBrowserSignIn(Transaction transaction) =>
        string.Equals(transaction.Type, TransactionTypes.Login, StringComparison.Ordinal)
        && !CoreQuestionPage.IsDeviceSignIn(transaction);
}
