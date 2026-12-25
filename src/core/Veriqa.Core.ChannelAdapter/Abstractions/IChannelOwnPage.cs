// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.ChannelAdapter.Abstractions;

/// <summary>
/// Optional capability of a channel adapter whose chat is a page of the core itself — the page of a web
/// provider channel. A page the core opens from such a chat (the claims completion of the device that
/// confirmed the sign-in) sends the browser back to that page when it is done instead of ending on a
/// receipt of its own: the chat is where the menu and the outcome are shown, and a messenger chat is
/// returned to by closing the browser over it, while a page that replaced the chat in its tab is not.
/// <para>
/// Such a chat lives in the browser, so the sign-in window and the confirmation page open it in their own
/// tab when it is served from the same origin as they are, and the page of the channel then goes on in
/// that tab where they would have gone — on to the callback of the window or to the confirming question,
/// back to them when the provider refuses or a sign-in is no longer live. A page that sends the browser
/// back to the page of the channel therefore leads it on as well: the page of the channel takes the next
/// step once it is back. Otherwise their script opens it in a new tab, since the mark they leave for it
/// lives in session storage, which is bound to the origin, and the page of the channel behaves as without
/// the mark.
/// </para>
/// </summary>
internal interface IChannelOwnPage
{
    /// <summary>
    /// Address of the page of the channel, rooted and without the path base of the application.
    /// </summary>
    /// <returns>The rooted path.</returns>
    string PagePath();
}
