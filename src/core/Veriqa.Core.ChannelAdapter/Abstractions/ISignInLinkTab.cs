// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore.Http;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.ChannelAdapter.Abstractions;

/// <summary>
/// Whether the tab a link of a sign-in letter is opened in may go on with the sign-in itself, and where to
/// (SPEC-016 EM-218): the page of the link lives in the Email adapter, while the cookie of the browser of the
/// sign-in, the record of its client and its callback belong to the auth server, and the two do not
/// reference each other — so the question lives here, where both see it, and the auth server answers it.
/// A host without the auth server registers no answer, and the tab of a link goes on as before.
/// </summary>
internal interface ISignInLinkTab
{
    /// <summary>
    /// Answers where the tab of the link goes on with the sign-in: its callback, when the transaction is a
    /// sign-in started in a browser, the request comes from that very browser — it carries the cookie of
    /// the tab of a letter, naming this sign-in and its browser nonce — and the client of the sign-in is one
    /// the setting admits.
    /// </summary>
    /// <param name="httpContext">The request of the page of the link.</param>
    /// <param name="transaction">The transaction of the letter, as the store holds it.</param>
    /// <param name="webClientsOnly">true — only a client whose application type is not native is admitted;
    /// a client the server does not know is not admitted then. false — any client.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The address of the callback of the sign-in, path base included; null — the tab of the link
    /// does not go on with it.</returns>
    ValueTask<string?> ContinuationAsync(
        HttpContext httpContext,
        Transaction transaction,
        bool webClientsOnly,
        CancellationToken cancellationToken);

    /// <summary>
    /// The sign-in the cookie of the tab of a letter names — for a request whose letter no longer names it:
    /// a spent letter is gone from the store. Only a lead: whether the tab goes on with that sign-in is
    /// answered by <see cref="ContinuationAsync"/>, which checks the cookie against the sign-in itself.
    /// </summary>
    /// <param name="httpContext">The request of the page of the link.</param>
    /// <returns>The sign-in; null — the request carries no such cookie.</returns>
    TransactionId? TransactionOfTab(HttpContext httpContext);
}
