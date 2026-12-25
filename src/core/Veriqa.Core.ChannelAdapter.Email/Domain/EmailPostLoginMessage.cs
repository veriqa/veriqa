// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.ChannelAdapter.Email.Templates;

namespace Veriqa.Core.ChannelAdapter.Email.Domain;

/// <summary>
/// A mail of the post-completion action of a sign-in (SPEC-016 EM-220): the welcome message, or the
/// redirect with its link button, sent to the mailbox the user has just signed in with. Unlike the
/// sign-in mail it carries a ready body: its text was rendered by the core from the message of its kind,
/// so a delivery provider only transports it.
/// </summary>
/// <param name="ToAddress">Recipient address — the mailbox of the completed sign-in.</param>
/// <param name="Body">The ready mail: subject, HTML part and plain-text part; it references no image.</param>
public sealed record EmailPostLoginMessage(
    string ToAddress,
    EmailBodyContent Body);
