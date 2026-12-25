// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.ChannelAdapter.Email.Configuration;
using Veriqa.Core.ChannelAdapter.Email.Enums;
using Veriqa.Core.Configuration;

namespace Veriqa.Core.ChannelAdapter.Email.Services;

/// <summary>
/// The name fields of an Email identity snapshot — <c>DisplayName</c> (the <c>name</c> claim) and
/// <c>Username</c> (the <c>preferred_username</c> claim) — as the sources set for the sign-in mode say.
/// Both modes build them here, so the identity of one mailbox is named by one rule whichever mode proved it.
/// </summary>
/// <param name="DisplayName">Value of the source of <c>name</c>; null — the claim is not issued.</param>
/// <param name="Username">Value of the source of <c>preferred_username</c>; null — the claim is not issued.</param>
internal readonly record struct EmailIdentityNames(string? DisplayName, string? Username)
{
    /// <summary>
    /// Resolves the two sources of the mode in the ownership context of the transaction and takes their values.
    /// The kind of the transaction — a sign-in or a confirmation — does not take part: both are one process
    /// for the user.
    /// </summary>
    /// <param name="resolver">Canonical layer resolver.</param>
    /// <param name="context">Ownership context of the transaction the snapshot answers.</param>
    /// <param name="mode">Mode that proved the mailbox; it picks the pair of keys.</param>
    /// <param name="normalizedAddress">Normalized address of the mailbox.</param>
    /// <param name="senderName">
    /// Sanitized display name of the verified sender; null — the mail carries none, or the mode is Pull.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The name fields of the snapshot.</returns>
    public static async ValueTask<EmailIdentityNames> ResolveAsync(
        IConfigurationResolver resolver,
        ResolutionContext context,
        EmailMode mode,
        string normalizedAddress,
        string? senderName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(context);

        var (nameKey, usernameKey) = mode == EmailMode.Push
            ? (EmailConfigKeys.PushNameSource, EmailConfigKeys.PushPreferredUsernameSource)
            : (EmailConfigKeys.PullNameSource, EmailConfigKeys.PullPreferredUsernameSource);

        using var scope = new ConfigResolutionScope(context);

        var nameSource = (await resolver.ResolveAsync(
            nameKey, scope, ConfigDimensionValues.None, cancellationToken)).Value;
        var usernameSource = (await resolver.ResolveAsync(
            usernameKey, scope, ConfigDimensionValues.None, cancellationToken)).Value;

        return new EmailIdentityNames(
            ValueOf(nameSource, normalizedAddress, senderName),
            ValueOf(usernameSource, normalizedAddress, senderName));
    }

    /// <summary>
    /// The value a source yields. There is no fallback to another source: a source without a value leaves the
    /// claim out, and a required claim is then asked for by the claims completion.
    /// </summary>
    /// <param name="source">Source set for the claim.</param>
    /// <param name="normalizedAddress">Normalized address of the mailbox.</param>
    /// <param name="senderName">Sanitized display name of the verified sender; null — there is none.</param>
    /// <returns>The value; null — the source yields none.</returns>
    private static string? ValueOf(EmailClaimSource source, string normalizedAddress, string? senderName) =>
        source switch
        {
            EmailClaimSource.Email => normalizedAddress,
            EmailClaimSource.LocalPart => EmailAddressHelper.GetLocalPart(normalizedAddress),
            EmailClaimSource.SenderName => senderName,
            _ => null
        };
}
