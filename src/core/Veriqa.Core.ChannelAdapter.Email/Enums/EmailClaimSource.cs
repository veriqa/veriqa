// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.ChannelAdapter.Email.Enums;

/// <summary>
/// What the Email adapter puts into a profile claim of the identity — <c>name</c> or
/// <c>preferred_username</c> — set per sign-in mode by the settings of the channel. A source that yields
/// no value leaves the claim out: there is no fallback to another source.
/// </summary>
public enum EmailClaimSource
{
    /// <summary>
    /// The claim is not issued.
    /// </summary>
    None = 0,

    /// <summary>
    /// The whole normalized address.
    /// </summary>
    Email = 1,

    /// <summary>
    /// The part of the normalized address before the <c>@</c>.
    /// </summary>
    LocalPart = 2,

    /// <summary>
    /// The display name of the sender from the <c>From</c> header of a Push mail — taken only from a header
    /// whose address is the verified sender, after sanitization. Pull has no mail from the user, so the
    /// source is not admitted there.
    /// </summary>
    SenderName = 3
}
