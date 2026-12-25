// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.ChannelAdapter.WebProviders.Pages;

/// <summary>
/// Where a page of the channel takes a tab that came to the channel from the sign-in window or the
/// confirmation page (<see cref="WebProviderDepartureRule"/>). The page reads the way only in such a tab:
/// the script finds the mark that page left in the tab, and without the mark the page stays as it is.
/// </summary>
internal enum WebProviderDeparture
{
    /// <summary>
    /// The page stays: the request goes on here, or its outcome is shown here.
    /// </summary>
    None,

    /// <summary>
    /// On to where the page the tab came from would go on the same state of the transaction.
    /// </summary>
    Continue,

    /// <summary>
    /// Back to the page the tab came from.
    /// </summary>
    Return,

    /// <summary>
    /// The provider refused the account of a live transaction. A tab the direct way into the channel sent
    /// here has no page under it to go back to: its mark names the cancel of the transaction, and the tab
    /// cancels it. Any other tab with the mark goes back to the page it came from, as by <see cref="Return"/>.
    /// </summary>
    Refused
}

/// <summary>
/// The way a page of one line takes a tab that holds the mark of its transaction
/// (<see cref="WebProviderDepartureRule.ForNotice"/>).
/// </summary>
/// <param name="TransactionId">The transaction, as the mark names it.</param>
/// <param name="Way">The way: <see cref="WebProviderDeparture.Return"/> or <see cref="WebProviderDeparture.Refused"/>.</param>
internal readonly record struct WebProviderNoticeDeparture(string TransactionId, WebProviderDeparture Way);
