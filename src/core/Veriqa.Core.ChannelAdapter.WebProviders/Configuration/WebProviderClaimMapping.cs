// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Frozen;

using Veriqa.Core.ChannelAdapter.WebProviders.Identity;
using Veriqa.Core.Contracts;

namespace Veriqa.Core.ChannelAdapter.WebProviders.Configuration;

/// <summary>
/// One entry of <c>WebProvider:Claims</c>: a value of the answer of the provider the channel hands the
/// core under a claim name Veriqa issues.
/// </summary>
/// <param name="Source">Path of the value in the answer of the provider.</param>
/// <param name="Claim">Name of the claim Veriqa issues — one of <see cref="ProfileFieldClaims"/>, one of the
/// standard profile claims, or one prefixed with the channel.</param>
/// <param name="Scopes">Scopes asked of the provider for a sign-in with a requirement to the claim.</param>
internal sealed record WebProviderClaimMapping(
    WebProviderClaimPath Source,
    string Claim,
    IReadOnlyList<string> Scopes)
{
    /// <summary>
    /// The names of the profile an entry fills a typed field of the identity snapshot with, rather than an
    /// additional claim: <c>name</c> the display name, <c>given_name</c> the first name, <c>family_name</c>
    /// the last name, <c>preferred_username</c> the username, <c>picture</c> the avatar and <c>locale</c>
    /// the locale. The value of such an entry takes precedence over the one OpenIddict mapped from the
    /// answer of the provider — the integrator points a provider that states the login in a field of its
    /// own at <c>preferred_username</c>. Taken in this spelling only: the core reserves these names in any
    /// letter case. The email is left to the answer of the provider, and the phone number to the
    /// <c>PhoneNumber</c> block.
    /// </summary>
    public static readonly FrozenSet<string> ProfileFieldClaims = new[]
    {
        VeriqaClaimTypes.Name,
        VeriqaClaimTypes.GivenName,
        VeriqaClaimTypes.FamilyName,
        VeriqaClaimTypes.PreferredUsername,
        VeriqaClaimTypes.Picture,
        VeriqaClaimTypes.Locale
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Whether the entry fills a typed field of the identity snapshot (<see cref="ProfileFieldClaims"/>).
    /// </summary>
    public bool FillsProfileField => ProfileFieldClaims.Contains(Claim);
}
