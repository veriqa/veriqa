// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Claims;

using Veriqa.Core.TransactionEngine.Identity;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Claims of a completed transaction as <see cref="TransactionClaimsIssuer"/> issues them to the application.
/// </summary>
/// <param name="Claims">
/// Every claim the mapping produced, except one named as the mark of the core
/// (<see cref="SubjectMark.ClaimType"/>).
/// </param>
/// <param name="PrincipalClaims">
/// The claims an authorization code and the tokens are built from. They differ from <paramref name="Claims"/>
/// only for an application with pseudonyms. The mark of how the <c>sub</c> was made
/// (<see cref="SubjectMark"/>) is added. Without the <c>channel</c> scope <c>channel_user_id</c> is left out:
/// the content of a code and of a token keeps every claim whatever its destinations (SPEC-046 R5).
/// </param>
/// <param name="Subject">The issued <c>sub</c> and what it is.</param>
internal sealed record IssuedClaims(
    IReadOnlyList<Claim> Claims,
    IReadOnlyList<Claim> PrincipalClaims,
    IssuedSubject Subject);

/// <summary>
/// The <c>sub</c> an application receives. It may be the real identifier of the user, so it must not be
/// written to a log.
/// </summary>
/// <param name="Value">Value of the claim.</param>
/// <param name="Kind">What the value is.</param>
/// <param name="Scope">Application or group a pseudonym is for; null — the value is not a pseudonym.</param>
internal sealed record IssuedSubject(string Value, IssuedSubjectKind Kind, SubjectPseudonymScope? Scope);

/// <summary>
/// What the issued <c>sub</c> is.
/// </summary>
internal enum IssuedSubjectKind
{
    /// <summary>
    /// The identifier of the user in the channel, <c>channel_type:channel_user_id</c>.
    /// </summary>
    CoreSubject = 0,

    /// <summary>
    /// A pseudonym of the shipped calculation.
    /// </summary>
    BuiltInPseudonym = 1,

    /// <summary>
    /// A pseudonym the calculation of the integrator returned.
    /// </summary>
    IntegratorPseudonym = 2,

    /// <summary>
    /// A subject of a substituted identity resolution or claims mapper. For an application with pseudonyms
    /// every subject other than the pseudonym the core calculated is one, whatever it looks like: the integrator
    /// answers for it (SPEC-046 E43).
    /// </summary>
    OwnSubject = 3
}
