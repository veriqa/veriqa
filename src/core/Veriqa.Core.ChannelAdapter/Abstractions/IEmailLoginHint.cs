// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.ChannelAdapter.Abstractions;

/// <summary>
/// Whether the <c>login_hint</c> of a transaction is an address the Email channel takes (OIDC Core §3.1.2.1):
/// such a hint fills the address field of the Pull form, and a trusted one lets the page send that form by
/// itself. The hint may be anything — an address, the subject of an account — and only the channel knows what
/// an address of its own is. The auth server and the Email adapter do not reference each other, so the
/// question lives here, beside <see cref="IEmailPullAvailability"/>, and the Email adapter answers it with the
/// rule its start takes an address by. An adapter that does not answer is asked nothing.
/// </summary>
internal interface IEmailLoginHint
{
    /// <summary>
    /// The address a hint names, in the form the start of Pull takes it.
    /// </summary>
    /// <param name="loginHint">The login hint of the transaction. Personal data: never written to a log.</param>
    /// <returns>The address; null — the hint is not an address the start would take.</returns>
    string? AddressOf(string loginHint);
}
