// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// The one formula of the core subject (SPEC-003 CA-248): <c>channel_type:channel_user_id</c> of the channel
/// snapshot. The built-in identity resolution resolves it as the subject; an application with subject
/// pseudonyms enabled receives a pseudonym in <c>sub</c> instead (SPEC-046 R1). The collected claims store keys
/// its records by it (SPEC-041 C37) — before the confirmation, when no identity is resolved yet, and whatever
/// subject a substituted resolution or claims mapper later hands to the application; while the core protects
/// the store, the record key is a protected key <c>pk1.…</c> derived from it instead (SPEC-046 R14).
/// </summary>
internal static class CoreSubject
{
    /// <summary>
    /// The core subject of a channel snapshot.
    /// </summary>
    /// <param name="snapshot">Channel snapshot of the confirmation.</param>
    /// <returns>The subject <c>channel_type:channel_user_id</c>.</returns>
    public static string From(ChannelIdentitySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return From(snapshot.ChannelType, snapshot.ChannelUserId);
    }

    /// <summary>
    /// The core subject of a user of a channel.
    /// </summary>
    /// <param name="channelType">Type of the channel.</param>
    /// <param name="channelUserId">Identifier of the user in the channel.</param>
    /// <returns>The subject <c>channel_type:channel_user_id</c>.</returns>
    public static string From(string channelType, string channelUserId) => $"{channelType}:{channelUserId}";

    /// <summary>
    /// Whether a subject can be the core subject, by what is known of the user. A part that is not known
    /// contradicts nothing, so an answer of true is not a proof.
    /// </summary>
    /// <param name="subject">Subject to judge.</param>
    /// <param name="channelType">Type of the channel; null — not known.</param>
    /// <param name="channelUserId">Identifier of the user in the channel; null — not known.</param>
    /// <returns>false — the subject is certainly not the core subject.</returns>
    public static bool CanBe(string subject, string? channelType, string? channelUserId)
    {
        ArgumentNullException.ThrowIfNull(subject);

        if (channelType is not null && channelUserId is not null)
        {
            return string.Equals(subject, From(channelType, channelUserId), StringComparison.Ordinal);
        }

        // The formula over an empty part gives what is left of it: the beginning "type:", the end ":id", or
        // the separator alone when neither part is known.
        return subject.Contains(From(string.Empty, string.Empty), StringComparison.Ordinal)
            && (channelType is null || subject.StartsWith(From(channelType, string.Empty), StringComparison.Ordinal))
            && (channelUserId is null || subject.EndsWith(From(string.Empty, channelUserId), StringComparison.Ordinal));
    }
}
