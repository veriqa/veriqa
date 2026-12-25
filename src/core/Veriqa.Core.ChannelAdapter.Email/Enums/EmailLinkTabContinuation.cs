// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.ChannelAdapter.Email.Enums;

/// <summary>
/// Whether the tab a link of a sign-in letter is opened in goes on with the sign-in itself when it is the
/// browser the sign-in was started in (SPEC-016 EM-218): it then goes to the callback of the sign-in, and the
/// sign-in window stays where it is. A sign-in only: a confirmation already goes on in the browser of its
/// link.
/// </summary>
public enum EmailLinkTabContinuation
{
    /// <summary>
    /// The tab of the link never goes on with the sign-in: it sends the user back to the sign-in window.
    /// </summary>
    Never = 0,

    /// <summary>
    /// The tab of the link goes on with the sign-in of a client whose application type is not native — a
    /// client stating no type is a web one (OpenID Connect Dynamic Client Registration §2).
    /// </summary>
    WebClients = 1,

    /// <summary>
    /// The tab of the link goes on with the sign-in of any client.
    /// </summary>
    Always = 2
}
