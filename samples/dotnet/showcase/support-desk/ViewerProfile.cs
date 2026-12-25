// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;

using Veriqa.Core.Contracts;

namespace Veriqa.Sample.DotNet.Showcase.SupportDesk;

/// <summary>
/// The card of the customer, built from the claims Veriqa issued for them. Which fields a
/// card carries depends on the channel the person signed in through — Telegram gives a picture and
/// a username, say — and a field the channel did not give stays null so the page can leave the line
/// out instead of drawing an empty one. The two contacts are different: the sign-in asks for
/// neither, and each appears only once the session has accepted it from a contact request.
/// </summary>
/// <param name="DisplayName">The <c>name</c> claim, or <see cref="NamelessDisplayName"/> when the
/// channel gave no name.</param>
/// <param name="GivenName">The <c>given_name</c> claim, or null.</param>
/// <param name="FamilyName">The <c>family_name</c> claim, or null.</param>
/// <param name="ChannelType">The <c>channel_type</c> claim: the channel this session came through.</param>
/// <param name="Avatar">The <c>picture</c> claim — an image data URI, or null.</param>
/// <param name="PhoneMasked">The phone number this session accepted, already masked, or null.</param>
/// <param name="Email">The e-mail address this session accepted, or null.</param>
/// <param name="Username">The <c>preferred_username</c> claim — the Telegram @username — or null.</param>
/// <param name="ChannelUserIdMasked">The Telegram user id from <c>channel_user_id</c>, already masked, or
/// null for any other channel: there the identifier is the phone number or the address, which the
/// card shows as a contact once it is confirmed.</param>
public sealed record ViewerProfile(
    string DisplayName,
    string? GivenName,
    string? FamilyName,
    string? ChannelType,
    string? Avatar,
    string? PhoneMasked,
    string? Email,
    string? Username,
    string? ChannelUserIdMasked)
{
    /// <summary>What the page calls the customer when the channel gave no name.</summary>
    private const string NamelessDisplayName = "Customer";

    /// <summary>
    /// Shortest number that keeps any digit visible. A number with fewer digits than this is masked
    /// whole: on a short number the country code and the last two digits are most of it, so showing
    /// them would show the number.
    /// </summary>
    private const int ShortestPartiallyMaskedDigits = 6;

    /// <summary>How many trailing digits stay readable — enough to recognise one's own number.</summary>
    private const int VisibleTrailingDigits = 2;

    /// <summary>How many characters stay readable at each end of a masked channel user id.</summary>
    private const int VisibleIdentifierEdge = 2;

    /// <summary>The character a hidden digit is replaced with.</summary>
    private const char MaskCharacter = '*';

    /// <summary>The character an international number starts with.</summary>
    private const char PlusSign = '+';

    /// <summary>
    /// Builds the card from the claims of the signed-in person. The phone number and the Telegram
    /// user id are masked HERE, on the server: the browser is never handed either in full, so no
    /// script of the page can leak one. The full <c>channel_user_id</c> addresses the step-up and
    /// stays on the server.
    /// </summary>
    /// <param name="user">The signed-in person.</param>
    /// <returns>The card, or null when the person is not signed in.</returns>
    public static ViewerProfile? FromClaims(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (user.Identity?.IsAuthenticated is not true)
        {
            return null;
        }

        // Veriqa issues a name only when the channel gave one; the card is never nameless.
        var displayName = Value(user, VeriqaClaimTypes.Name) ?? user.Identity.Name ?? NamelessDisplayName;
        var channelType = Value(user, VeriqaClaimTypes.ChannelType);
        var isTelegram = channelType is not null
            && SampleIdentityTypes.ForChannel(channelType) == SampleIdentityTypes.TelegramUserId;

        return new ViewerProfile(
            displayName,
            Value(user, VeriqaClaimTypes.GivenName),
            Value(user, VeriqaClaimTypes.FamilyName),
            channelType,
            Value(user, VeriqaClaimTypes.Picture),
            MaskPhone(Value(user, SampleContacts.Phone.SessionClaimType)),
            Value(user, SampleContacts.Email.SessionClaimType),
            Value(user, VeriqaClaimTypes.PreferredUsername),
            isTelegram ? MaskIdentifier(Value(user, VeriqaClaimTypes.ChannelUserId)) : null);
    }

    /// <summary>
    /// Masks an identifier: the first and last <see cref="VisibleIdentifierEdge"/> characters stay
    /// readable, everything between becomes <see cref="MaskCharacter"/>, so <c>123456789</c> reads as
    /// <c>12*****89</c>. An identifier too short to keep both edges and still hide something is
    /// masked whole.
    /// </summary>
    /// <param name="identifier">The identifier as the channel gave it, or null.</param>
    /// <returns>The masked identifier, or null when there was none.</returns>
    public static string? MaskIdentifier(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return null;
        }

        if (identifier.Length < ShortestPartiallyMaskedDigits)
        {
            return new string(MaskCharacter, identifier.Length);
        }

        var hidden = identifier.Length - (2 * VisibleIdentifierEdge);

        return string.Concat(
            identifier.AsSpan(0, VisibleIdentifierEdge),
            new string(MaskCharacter, hidden),
            identifier.AsSpan(identifier.Length - VisibleIdentifierEdge));
    }

    /// <summary>
    /// Reads a claim, treating an empty value as an absent one: a channel that has no value for a
    /// field is the same case as a channel that issued no claim at all.
    /// </summary>
    /// <param name="user">The signed-in person.</param>
    /// <param name="claimType">Claim name.</param>
    /// <returns>The value, or null.</returns>
    public static string? Value(ClaimsPrincipal user, string claimType)
    {
        ArgumentNullException.ThrowIfNull(user);

        var value = user.FindFirstValue(claimType);

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// Masks a phone number: the leading country-code digit and the last two digits stay readable,
    /// every other digit becomes <see cref="MaskCharacter"/>, and the separators of the original are
    /// kept, so <c>+7 999 123 45 34</c> reads as <c>+7 *** *** ** 34</c>.
    /// <para>
    /// Only the FIRST digit of the country code is kept when the number is written without
    /// separators: telling a one-digit code from a three-digit one needs a numbering-plan table, and
    /// a sample carries none. Erring towards the shorter code hides more of the number rather than
    /// less, which is the right way to be wrong about a mask.
    /// </para>
    /// </summary>
    /// <param name="phoneNumber">The number as the channel gave it, or null.</param>
    /// <returns>The masked number, or null when there was none.</returns>
    public static string? MaskPhone(string? phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            return null;
        }

        var digitCount = phoneNumber.Count(char.IsDigit);

        // A number too short to mask partially: every digit goes, and only the separators remain.
        var visibleLeadingDigits = digitCount < ShortestPartiallyMaskedDigits
            ? 0
            : LeadingCountryCodeDigits(phoneNumber);
        var visibleTrailingDigits = digitCount < ShortestPartiallyMaskedDigits ? 0 : VisibleTrailingDigits;

        var masked = new StringBuilder(phoneNumber.Length);
        var digitsSeen = 0;

        foreach (var character in phoneNumber)
        {
            if (!char.IsDigit(character))
            {
                masked.Append(character);
                continue;
            }

            var isVisible = digitsSeen < visibleLeadingDigits
                || digitsSeen >= digitCount - visibleTrailingDigits;
            masked.Append(isVisible ? character : MaskCharacter);
            digitsSeen++;
        }

        return masked.ToString();
    }

    /// <summary>
    /// How many leading digits belong to the country code: the digits before the first separator of
    /// an international number, and a single digit when the number is written as one run.
    /// </summary>
    /// <param name="phoneNumber">The number as the channel gave it.</param>
    /// <returns>Number of leading digits to keep readable.</returns>
    private static int LeadingCountryCodeDigits(string phoneNumber)
    {
        if (phoneNumber[0] is not PlusSign)
        {
            return 0;
        }

        var leadingDigits = 0;
        for (var index = 1; index < phoneNumber.Length && char.IsDigit(phoneNumber[index]); index++)
        {
            leadingDigits++;
        }

        // The whole number is one run of digits: keep the first one and no more.
        return leadingDigits == phoneNumber.Length - 1 ? 1 : leadingDigits;
    }
}
