// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Claims;

using OpenIddict.Abstractions;

using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.Configuration;
using Veriqa.Core.Contracts;
using Veriqa.Core.TransactionEngine.Identity;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Decides whether a refresh token may be exchanged: its <c>sub</c> must be the one the application would
/// receive today (SPEC-046 R49). The decision is made by the mark of the token (<see cref="SubjectMark"/>)
/// and by the settings in effect; no pseudonym is calculated for it.
/// </summary>
/// <remarks>
/// <para>
/// A rejected token is not revoked: when the settings are put back, it can be exchanged again.
/// </para>
/// <para>
/// Scoped, because <see cref="SubjectPseudonymService"/> is.
/// </para>
/// </remarks>
internal sealed class RefreshSubjectCheck
{
    /// <summary>
    /// Says whether the shipped calculation of a pseudonym is the registered one.
    /// </summary>
    private readonly SubjectPseudonymService _pseudonyms;

    /// <summary>
    /// Pseudonym settings of the applications.
    /// </summary>
    private readonly SubjectPseudonymSettingsReader _settingsReader;

    /// <summary>
    /// The master key of the installation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// Creates the check.
    /// </summary>
    /// <param name="pseudonyms">Says whether the shipped calculation of a pseudonym is the registered one.</param>
    /// <param name="settingsReader">Pseudonym settings of the applications.</param>
    /// <param name="masterKey">The master key of the installation.</param>
    public RefreshSubjectCheck(
        SubjectPseudonymService pseudonyms,
        SubjectPseudonymSettingsReader settingsReader,
        MasterKeyProvider masterKey)
    {
        _pseudonyms = pseudonyms;
        _settingsReader = settingsReader;
        _masterKey = masterKey;
    }

    /// <summary>
    /// Decides on the exchange of one refresh token and logs a refusal.
    /// </summary>
    /// <param name="principal">Principal of the refresh token, validated by OpenIddict.</param>
    /// <param name="tenantId">Tenant of the application; null — the default one.</param>
    /// <param name="clientId">Identifier of the application (OIDC <c>client_id</c>).</param>
    /// <param name="logger">Logger of the calling endpoint.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision.</returns>
    /// <exception cref="ArgumentException">No application is named.</exception>
    public async Task<RefreshSubjectVerdict> CheckAsync(
        ClaimsPrincipal principal,
        string? tenantId,
        string clientId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrEmpty(clientId);
        ArgumentNullException.ThrowIfNull(logger);

        // The order of the conditions is the contract. A sub that does not depend on the settings passes
        // before they are read, so a broken setting does not stop its exchange. Settings that cannot be used
        // come before every refusal that relies on them: the token stays valid until they are corrected.
        var subject = ValueOf(principal, OpenIddictConstants.Claims.Subject) ?? string.Empty;
        var markValue = ValueOf(principal, SubjectMark.ClaimType);
        SubjectMark? mark = null;

        if (markValue is not null && !SubjectMark.TryRead(markValue, out mark))
        {
            return Reject(logger, clientId, subject, "the mark of the token cannot be read");
        }

        if (mark is SubjectMark.Own)
        {
            return RefreshSubjectVerdict.Accepted;
        }

        if (mark is null
            && !CoreSubject.CanBe(
                subject,
                ValueOf(principal, VeriqaClaimTypes.ChannelType),
                ValueOf(principal, VeriqaClaimTypes.ChannelUserId)))
        {
            return RefreshSubjectVerdict.Accepted;
        }

        var settings = await _settingsReader.ReadAsync(tenantId, clientId, cancellationToken);

        if (settings.State is SubjectPseudonymState.Invalid)
        {
            return Unavailable(logger, clientId, subject, OidcErrorCodes.SubjectPseudonymSettingsInvalid);
        }

        if (settings.State is SubjectPseudonymState.Enabled && !_masterKey.IsConfigured)
        {
            return Unavailable(logger, clientId, subject, OidcErrorCodes.SubjectPseudonymKeyMissing);
        }

        return DescribeDifference(mark, settings, clientId) is { } difference
            ? Reject(logger, clientId, subject, difference)
            : RefreshSubjectVerdict.Accepted;
    }

    /// <summary>
    /// The value of a claim of the token; the first one where the claim is repeated. A substituted mapper may
    /// repeat a claim, which the accessor of OpenIddict answers with an exception.
    /// </summary>
    /// <param name="principal">Principal of the refresh token.</param>
    /// <param name="claimType">Name of the claim.</param>
    /// <returns>The value; null — the token has no such claim.</returns>
    private static string? ValueOf(ClaimsPrincipal principal, string claimType) =>
        principal.Claims
            .FirstOrDefault(claim => string.Equals(claim.Type, claimType, VeriqaClaimTypes.NameComparison))
            ?.Value;

    /// <summary>
    /// Says in words why the <c>sub</c> would be another one today.
    /// </summary>
    /// <param name="mark">Mark of the token; null — there is none, and the <c>sub</c> may be the core subject.</param>
    /// <param name="settings">Usable settings of the application.</param>
    /// <param name="clientId">Identifier of the application.</param>
    /// <returns>The difference; null — the <c>sub</c> is still the one the application would receive.</returns>
    private string? DescribeDifference(SubjectMark? mark, SubjectPseudonymSettings settings, string clientId)
    {
        var isEnabled = settings.State is SubjectPseudonymState.Enabled;

        return mark switch
        {
            null => isEnabled ? "pseudonyms are on, but the sub of the token is not one" : null,
            _ when !isEnabled => "pseudonyms are off, but the sub of the token is one",
            SubjectMark.BuiltIn builtIn => DescribeDifference(builtIn, settings.ScopeOf(clientId)),
            SubjectMark.Integrator when _pseudonyms.IsBuiltInCalculator =>
                "the calculation of the integrator was replaced with the shipped one",

            // The integrator answers for its own calculation, so its scope is not compared.
            _ => null
        };
    }

    /// <summary>
    /// Says in words what differs between a pseudonym of the shipped calculation and the one calculated today.
    /// </summary>
    /// <param name="mark">Mark of the token.</param>
    /// <param name="scope">Scope a pseudonym of the application is calculated for today.</param>
    /// <returns>The difference; null — the pseudonym is the same.</returns>
    private string? DescribeDifference(SubjectMark.BuiltIn mark, SubjectPseudonymScope scope)
    {
        if (!_pseudonyms.IsBuiltInCalculator)
        {
            return "the shipped calculation was replaced with the one of the integrator";
        }

        if (!string.Equals(mark.KeyLabel, _masterKey.KeyLabel, StringComparison.Ordinal))
        {
            return "the master key is another one";
        }

        if (!string.Equals(mark.Algorithm, _masterKey.SubjectAlgorithm.ToToken(), StringComparison.Ordinal))
        {
            return "the algorithm is another one";
        }

        return mark.Scope != scope
            ? "the pseudonym was calculated for another application or group"
            : null;
    }

    /// <summary>
    /// Rejects the token and logs why. Neither the mark nor the <c>sub</c> itself is part of the record.
    /// </summary>
    /// <param name="logger">Logger of the calling endpoint.</param>
    /// <param name="clientId">Identifier of the application.</param>
    /// <param name="subject">The <c>sub</c> of the token.</param>
    /// <param name="reason">Why the token is rejected.</param>
    /// <returns>The decision.</returns>
    private static RefreshSubjectVerdict Reject(ILogger logger, string clientId, string subject, string reason)
    {
        logger.LogInformation(
            "The refresh token is rejected: {Reason}. ClientId: {ClientId}, SubHash: {SubHash}",
            reason,
            clientId,
            LogMasking.Fingerprint(subject));

        return RefreshSubjectVerdict.Rejected;
    }

    /// <summary>
    /// Leaves the token undecided and logs the code of the reason.
    /// </summary>
    /// <param name="logger">Logger of the calling endpoint.</param>
    /// <param name="clientId">Identifier of the application.</param>
    /// <param name="subject">The <c>sub</c> of the token.</param>
    /// <param name="errorCode">Code of the reason.</param>
    /// <returns>The decision.</returns>
    private static RefreshSubjectVerdict Unavailable(
        ILogger logger,
        string clientId,
        string subject,
        string errorCode)
    {
        logger.LogError(
            "The refresh token cannot be checked, and no tokens are issued; it stays valid. "
            + "ClientId: {ClientId}, ErrorCode: {ErrorCode}, SubHash: {SubHash}",
            clientId,
            errorCode,
            LogMasking.Fingerprint(subject));

        return RefreshSubjectVerdict.Unavailable;
    }
}

/// <summary>
/// Decision of <see cref="RefreshSubjectCheck"/>.
/// </summary>
internal enum RefreshSubjectVerdict
{
    /// <summary>
    /// The <c>sub</c> of the token is still the one the application would receive: the exchange goes on.
    /// </summary>
    Accepted = 0,

    /// <summary>
    /// The application would receive another <c>sub</c> today: the person has to sign in again.
    /// </summary>
    Rejected = 1,

    /// <summary>
    /// The settings cannot be used, so there is nothing to compare with. The token stays valid.
    /// </summary>
    Unavailable = 2
}
