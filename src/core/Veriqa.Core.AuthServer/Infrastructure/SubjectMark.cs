// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

using Veriqa.Core.TransactionEngine.Identity;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// How the <c>sub</c> of a token was made (SPEC-046 C50). An authorization code and a refresh token of an
/// application with pseudonyms carry the mark in an internal claim, and the exchange of the refresh token
/// compares it with the settings in effect. A token issued with pseudonyms off carries none.
/// </summary>
/// <remarks>
/// <para>
/// The claim has no destinations, so it reaches neither an access token nor an identity token. Nothing in
/// the mark is secret.
/// </para>
/// <para>
/// Value of the claim, a permanent format: refresh tokens outlive an upgrade of the host.
/// </para>
/// <list type="bullet">
/// <item><description><c>own</c> — <see cref="Own"/>;</description></item>
/// <item><description><c>integrator</c> — <see cref="Integrator"/>;</description></item>
/// <item><description>
/// <c>built_in:&lt;key label&gt;:&lt;algorithm&gt;:&lt;app or group&gt;:&lt;name&gt;</c> —
/// <see cref="BuiltIn"/>. The label is hexadecimal and the algorithm is a token of letters, digits and
/// underscores, so neither contains a colon. The name is everything after the fourth colon, written as it
/// is, whatever characters it has.
/// </description></item>
/// </list>
/// </remarks>
internal abstract record SubjectMark
{
    /// <summary>
    /// Claim carrying the mark. Only the core writes it: <see cref="TransactionClaimsIssuer"/> drops a claim
    /// of this name that came from anywhere else.
    /// </summary>
    public const string ClaimType = "veriqa_sub_mark";

    /// <summary>
    /// Separator of the parts of the value.
    /// </summary>
    private const char Separator = ':';

    /// <summary>
    /// Number of parts in the value of <see cref="BuiltIn"/>.
    /// </summary>
    private const int BuiltInPartCount = 5;

    /// <summary>
    /// Value of <see cref="Own"/>.
    /// </summary>
    private const string OwnKind = "own";

    /// <summary>
    /// Value of <see cref="Integrator"/>.
    /// </summary>
    private const string IntegratorKind = "integrator";

    /// <summary>
    /// First part of the value of <see cref="BuiltIn"/>.
    /// </summary>
    private const string BuiltInKind = "built_in";

    /// <summary>
    /// Scope of a single application.
    /// </summary>
    private const string ApplicationScope = "app";

    /// <summary>
    /// Scope of a group of applications.
    /// </summary>
    private const string GroupScope = "group";

    /// <summary>
    /// The <c>sub</c> is a pseudonym of the shipped calculation.
    /// </summary>
    /// <param name="KeyLabel">Label of the master key it was calculated under.</param>
    /// <param name="Algorithm">Token of the algorithm it was calculated with.</param>
    /// <param name="Scope">Application or group it was calculated for.</param>
    public sealed record BuiltIn(string KeyLabel, string Algorithm, SubjectPseudonymScope Scope) : SubjectMark;

    /// <summary>
    /// The <c>sub</c> is a pseudonym the calculation of the integrator returned.
    /// </summary>
    public sealed record Integrator : SubjectMark;

    /// <summary>
    /// The <c>sub</c> comes from a substituted identity resolution or claims mapper (SPEC-046 E43).
    /// </summary>
    public sealed record Own : SubjectMark;

    /// <summary>
    /// Writes the mark as the value of the claim.
    /// </summary>
    /// <returns>Value of the claim.</returns>
    public string Write() => this switch
    {
        Own => OwnKind,
        Integrator => IntegratorKind,
        BuiltIn builtIn => string.Join(
            Separator,
            BuiltInKind,
            builtIn.KeyLabel,
            builtIn.Algorithm,
            builtIn.Scope.IsGroup ? GroupScope : ApplicationScope,
            builtIn.Scope.Name),
        _ => throw new UnreachableException()
    };

    /// <summary>
    /// Reads the mark from the value of the claim.
    /// </summary>
    /// <param name="value">Value of the claim.</param>
    /// <param name="mark">The mark; null — the value is not one.</param>
    /// <returns>false — the value is not a mark.</returns>
    public static bool TryRead(string value, [NotNullWhen(true)] out SubjectMark? mark)
    {
        ArgumentNullException.ThrowIfNull(value);

        // The limit on the parts leaves the colons of the name inside the last one.
        mark = value.Split(Separator, BuiltInPartCount) switch
        {
            [OwnKind] => new Own(),
            [IntegratorKind] => new Integrator(),
            [BuiltInKind, var keyLabel, var algorithm, ApplicationScope, var name] =>
                new BuiltIn(keyLabel, algorithm, new SubjectPseudonymScope(IsGroup: false, name)),
            [BuiltInKind, var keyLabel, var algorithm, GroupScope, var name] =>
                new BuiltIn(keyLabel, algorithm, new SubjectPseudonymScope(IsGroup: true, name)),
            _ => null
        };

        return mark is not null;
    }
}
