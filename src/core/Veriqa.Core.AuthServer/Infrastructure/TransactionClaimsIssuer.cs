// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Claims;

using OpenIddict.Abstractions;

using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.Configuration;
using Veriqa.Core.Contracts;
using Veriqa.Core.TransactionEngine.Common;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Identity;
using Veriqa.Core.TransactionEngine.Security;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// The one place the claims of a completed transaction are issued at. Every surface that hands them to the
/// application — the authorization code, the link handle exchange, the confirmation token and the tokens of
/// a device — takes them from here, so one application receives one person under one <c>sub</c> everywhere
/// (SPEC-046 R4).
/// </summary>
/// <remarks>
/// <para>
/// A pseudonym is put in place of the subject in the input of the registered <see cref="IClaimsMapper"/>,
/// whichever it is, in a copy of the resolved identity: the transaction keeps the real identifier, and the copy
/// carries the claims of the identity it received unchanged — the built-in identity resolution puts the real
/// identifier there (<c>channel_type</c>, <c>channel_user_id</c>). A pseudonym that is due and cannot be
/// calculated fails the issuance with a code of its own before the mapper is called, and the surface answers as
/// it does to any failure of the claims mapping (SPEC-046 L53).
/// </para>
/// <para>
/// The issued <c>sub</c> is the pseudonym of the core only when it equals the calculated one exactly: the
/// shipped mapper and one that carries its input over issue it. A mapper that sets a <c>sub</c> of its own is
/// issued as it returns it, marked as an own subject (SPEC-046 E43).
/// </para>
/// <para>
/// Scoped: the mapper and the calculation of an integrator may be.
/// </para>
/// </remarks>
internal sealed class TransactionClaimsIssuer
{
    /// <summary>
    /// Registered claims mapper.
    /// </summary>
    private readonly IClaimsMapper _claimsMapper;

    /// <summary>
    /// Decides the subject the mapper receives.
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
    /// Creates the issuer.
    /// </summary>
    /// <param name="claimsMapper">Registered claims mapper.</param>
    /// <param name="pseudonyms">Decides the subject the mapper receives.</param>
    /// <param name="settingsReader">Pseudonym settings of the applications.</param>
    /// <param name="masterKey">The master key of the installation.</param>
    public TransactionClaimsIssuer(
        IClaimsMapper claimsMapper,
        SubjectPseudonymService pseudonyms,
        SubjectPseudonymSettingsReader settingsReader,
        MasterKeyProvider masterKey)
    {
        _claimsMapper = claimsMapper;
        _pseudonyms = pseudonyms;
        _settingsReader = settingsReader;
        _masterKey = masterKey;
    }

    /// <summary>
    /// Issues the claims of a transaction to its application.
    /// </summary>
    /// <param name="transaction">Completed transaction.</param>
    /// <param name="resolvedIdentity">Identity of the person, supplemented for this issuance.</param>
    /// <param name="completion">Completion snapshot of the transaction.</param>
    /// <param name="scopes">Scopes of this issuance.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The claims; or a failure — the mapping failed, it produced no <c>sub</c>, or a pseudonym is due and
    /// cannot be calculated.
    /// </returns>
    public async Task<Result<IssuedClaims>> IssueAsync(
        Transaction transaction,
        ResolvedIdentitySnapshot resolvedIdentity,
        CompletionSnapshot completion,
        IReadOnlySet<string> scopes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(resolvedIdentity);
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentNullException.ThrowIfNull(scopes);

        // Decided before the mapper runs, whichever mapper it is: what it does with its input is unknown, and
        // the real identifier in place of a pseudonym would be issued by one that carries the input over.
        var outcome = await _pseudonyms.ResolveAsync(transaction, resolvedIdentity.Subject, cancellationToken);

        if (outcome is SubjectPseudonymOutcome.Refused refused)
        {
            return Result<IssuedClaims>.Failure(ToError(refused.Reason));
        }

        var pseudonym = outcome as SubjectPseudonymOutcome.Pseudonym;

        // The attribution of the calling relying party is read through the context accessors: a transaction
        // carries it either on the OIDC context or on the request-context container, and reading one of the
        // two directly would make the issuance blind to the other.
        var claimsResult = await _claimsMapper.MapToClaimsAsync(
            pseudonym is null ? resolvedIdentity : WithSubject(resolvedIdentity, pseudonym.Subject),
            completion,
            new ClaimsMappingContext(
                transaction.GetApplicationId(),
                transaction.GetTenantId(),
                scopes,
                transaction.GetUiTimeZone()),
            cancellationToken);

        if (claimsResult.IsFailure)
        {
            return Result<IssuedClaims>.Failure(claimsResult.Error);
        }

        // The mark of the sub is the statement of the core alone: a claim of its name that a channel adapter
        // or a substituted mapper supplied would let a token past the check of its exchange.
        var claims = Without(claimsResult.Value, SubjectMark.ClaimType);
        var subject = claims
            .FirstOrDefault(claim => string.Equals(claim.Type, OpenIddictConstants.Claims.Subject, StringComparison.Ordinal))
            ?.Value;

        if (string.IsNullOrEmpty(subject))
        {
            return Result<IssuedClaims>.Failure(
                OidcErrorCodes.ClaimsMappingFailed,
                "The claims mapper returned no subject (sub).");
        }

        // A subject issued as it is says nothing about the settings: it may be the own subject of a
        // substituted identity resolution or mapper at an application with pseudonyms on.
        var hasPseudonyms = pseudonym is not null || await HasPseudonymsAsync(transaction, cancellationToken);

        var principalClaims = hasPseudonyms && !scopes.Contains(VeriqaScopes.Channel)
            ? Without(claims, VeriqaClaimTypes.ChannelUserId)
            : claims;

        // Only an exact pseudonym is the core's: a sub of the mapper's own, whatever its form, is the integrator's.
        // Own whatever its form follows the outcome above, not the second reading of the settings alone: when the
        // resolved subject is the identifier in the channel, the outcome to issue it as it is means the settings
        // had pseudonyms off when it was decided.
        var issuedSubject = pseudonym is not null && string.Equals(subject, pseudonym.Subject, StringComparison.Ordinal)
            ? new IssuedSubject(
                subject,
                pseudonym.IsBuiltIn ? IssuedSubjectKind.BuiltInPseudonym : IssuedSubjectKind.IntegratorPseudonym,
                pseudonym.Scope)
            : new IssuedSubject(
                subject,
                KindOf(
                    transaction,
                    subject,
                    isOwnWhateverItsForm: pseudonym is not null
                        || (hasPseudonyms && !IsCoreSubject(transaction, resolvedIdentity.Subject))),
                Scope: null);

        if (MarkOf(issuedSubject, hasPseudonyms) is { } mark)
        {
            principalClaims = [.. principalClaims, new Claim(SubjectMark.ClaimType, mark.Write())];
        }

        return Result<IssuedClaims>.Success(new IssuedClaims(claims, principalClaims, issuedSubject));
    }

    /// <summary>
    /// The mark of how the issued <c>sub</c> was made (SPEC-046 C50).
    /// </summary>
    /// <param name="subject">The issued <c>sub</c>.</param>
    /// <param name="hasPseudonyms">
    /// Whether the application has pseudonyms on. Asked for an own subject only: a pseudonym is marked as one
    /// whatever the settings are read as afterwards.
    /// </param>
    /// <returns>The mark; null — the <c>sub</c> carries none.</returns>
    private SubjectMark? MarkOf(IssuedSubject subject, bool hasPseudonyms) => subject.Kind switch
    {
        // A pseudonym exists only under a master key, and it always has a scope.
        IssuedSubjectKind.BuiltInPseudonym => new SubjectMark.BuiltIn(
            _masterKey.KeyLabel!,
            _masterKey.SubjectAlgorithm.ToToken(),
            subject.Scope!.Value),
        IssuedSubjectKind.IntegratorPseudonym => new SubjectMark.Integrator(),
        IssuedSubjectKind.OwnSubject when hasPseudonyms => new SubjectMark.Own(),
        _ => null
    };

    /// <summary>
    /// Whether the application of the transaction has pseudonyms on. Settings that cannot be used count as
    /// on: taking them for "off" would disclose the real identifier (SPEC-046 C21).
    /// </summary>
    /// <param name="transaction">Transaction the claims are issued for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>true — pseudonyms are on, or the settings cannot be used.</returns>
    private async ValueTask<bool> HasPseudonymsAsync(Transaction transaction, CancellationToken cancellationToken)
    {
        var applicationId = transaction.GetApplicationId();

        if (string.IsNullOrWhiteSpace(applicationId))
        {
            return false;
        }

        var settings = await _settingsReader.ReadAsync(transaction.GetTenantId(), applicationId, cancellationToken);

        return settings.State is SubjectPseudonymState.Enabled or SubjectPseudonymState.Invalid;
    }

    /// <summary>
    /// What a subject other than the pseudonym of the core is.
    /// </summary>
    /// <param name="transaction">Transaction the claims are issued for.</param>
    /// <param name="subject">Issued subject.</param>
    /// <param name="isOwnWhateverItsForm">
    /// Whether the subject is the integrator's even when it equals the identifier of the user in the channel. So
    /// it is at an application with pseudonyms on: the mapper either received a pseudonym and returned another
    /// <c>sub</c>, or the outcome was to issue the subject as it is — the resolved subject is not the identifier
    /// in the channel then, and the <c>sub</c> comes from the integrator's resolution or mapper.
    /// </param>
    /// <returns>The kind of the subject.</returns>
    private static IssuedSubjectKind KindOf(Transaction transaction, string subject, bool isOwnWhateverItsForm) =>
        !isOwnWhateverItsForm && IsCoreSubject(transaction, subject)
            ? IssuedSubjectKind.CoreSubject
            : IssuedSubjectKind.OwnSubject;

    /// <summary>
    /// Whether a subject is the identifier of the user in the channel of the transaction.
    /// </summary>
    /// <param name="transaction">Transaction the claims are issued for.</param>
    /// <param name="subject">Subject to compare.</param>
    /// <returns>true — the subject is <c>{channel}:{channel_user_id}</c> of the transaction.</returns>
    private static bool IsCoreSubject(Transaction transaction, string subject) =>
        transaction.ChannelIdentitySnapshot is { } snapshot
        && string.Equals(subject, CoreSubject.From(snapshot), StringComparison.Ordinal);

    /// <summary>
    /// The claims without those of one name.
    /// </summary>
    /// <param name="claims">Claims.</param>
    /// <param name="claimType">Name of the claims to leave out.</param>
    /// <returns>The remaining claims.</returns>
    private static IReadOnlyList<Claim> Without(IReadOnlyList<Claim> claims, string claimType) =>
        claims
            .Where(claim => !string.Equals(claim.Type, claimType, VeriqaClaimTypes.NameComparison))
            .ToList()
            .AsReadOnly();

    /// <summary>
    /// A copy of the resolved identity under another subject. The copy names every property of
    /// <see cref="ResolvedIdentitySnapshot"/>: a property added there is to be added here as well.
    /// </summary>
    /// <param name="resolvedIdentity">Identity of the person.</param>
    /// <param name="subject">Subject of the copy.</param>
    /// <returns>The copy.</returns>
    private static ResolvedIdentitySnapshot WithSubject(ResolvedIdentitySnapshot resolvedIdentity, string subject) =>
        new()
        {
            Subject = subject,
            Claims = resolvedIdentity.Claims
        };

    /// <summary>
    /// The error a refusal fails the issuance with. The surfaces log its code; the application is not told
    /// the reason.
    /// </summary>
    /// <param name="reason">Why the pseudonym cannot be calculated.</param>
    /// <returns>The error.</returns>
    private static TransactionError ToError(SubjectPseudonymRefusal reason) => reason switch
    {
        SubjectPseudonymRefusal.InvalidSettings => new TransactionError(
            OidcErrorCodes.SubjectPseudonymSettingsInvalid,
            "The pseudonym settings of the application cannot be used."),
        SubjectPseudonymRefusal.MasterKeyMissing => new TransactionError(
            OidcErrorCodes.SubjectPseudonymKeyMissing,
            "Pseudonyms are enabled for the application, but the master key is not set."),
        SubjectPseudonymRefusal.CalculatorFailed => new TransactionError(
            OidcErrorCodes.SubjectPseudonymCalculationFailed,
            "The calculation of the pseudonym failed."),
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown refusal of a pseudonym.")
    };
}
