// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Configuration.Resolution;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.DeviceAuthorization;
using Veriqa.Core.AuthServer.Infrastructure;
using Veriqa.Core.ChannelAdapter.Abstractions;
using Veriqa.Core.Configuration;
using Veriqa.Core.Contracts;
using Veriqa.Core.TransactionEngine.Common;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.Endpoints;

/// <summary>
/// OIDC token exchange endpoint (POST /connect/token).
/// Handles the authorization_code, refresh_token and client_credentials grant types, the device code
/// grant (RFC 8628) and the confirmation token grant (SPEC-039 C51).
/// </summary>
public static class TokenEndpoint
{
    /// <summary>
    /// The single description of every refusal of the confirmation token grant that concerns the
    /// transaction itself. Deliberately one text for "not parsable", "no such transaction", "not a
    /// confirmation", "another client's", "not completed" and "already redeemed": separate answers would
    /// let a caller enumerate identifiers and learn whether a transaction was redeemed (SPEC-039 E53).
    /// </summary>
    private const string ConfirmationGrantInvalidDescription =
        "The transaction cannot be exchanged for a token.";

    /// <summary>
    /// Description of the refusal of a confirmation token request whose scope lacks openid or asks for
    /// offline_access.
    /// </summary>
    private const string ConfirmationGrantScopeDescription =
        "The scope must contain 'openid' and must not contain 'offline_access'.";

    /// <summary>
    /// Description of the refusal of a confirmation token request without a transaction identifier.
    /// </summary>
    private const string ConfirmationGrantMissingTransactionDescription =
        "The 'transaction_id' parameter is required.";

    /// <summary>
    /// Description of the refusal when the claims of the person could not be built, when the tenant of the
    /// calling client could not be resolved, or when the settings a refresh token is checked against cannot
    /// be used.
    /// </summary>
    private const string TokenIssuanceFailedDescription =
        "The token could not be issued. Try again later.";

    /// <summary>
    /// Description of the refusal of a device code whose sign-in can no longer be turned into tokens.
    /// </summary>
    private const string DeviceGrantInvalidDescription =
        "The sign-in of this device code is no longer available.";

    /// <summary>
    /// The single description of a refusal of a refresh token whose <c>sub</c> the application would not
    /// receive today (SPEC-046 R49). The reason is in the log.
    /// </summary>
    private const string RefreshSubjectRejectedDescription =
        "The refresh token is no longer valid. The user has to sign in again.";

    /// <summary>
    /// Closing sentence of the warning about a subject that could not be recorded: the tokens of a
    /// confirmation or of a device are issued whether or not the record was made.
    /// </summary>
    private const string IssuedSubjectStoreFailureOutcome = "the tokens are issued.";

    private static ILogger GetLogger(HttpContext httpContext)
        => httpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(TokenEndpoint));

    /// <summary>
    /// Registers the token endpoint.
    /// </summary>
    /// <param name="endpoints">Endpoint router.</param>
    /// <param name="rateLimitPolicyName">Rate limiting policy name (null — no limiting).</param>
    /// <returns>Router for chaining.</returns>
    public static IEndpointRouteBuilder MapTokenEndpoint(this IEndpointRouteBuilder endpoints, string? rateLimitPolicyName = null)
    {
        var builder = endpoints.MapPost(OidcEndpoints.Token, (Delegate)HandleTokenAsync);
        if (!string.IsNullOrEmpty(rateLimitPolicyName))
        {
            builder.RequireRateLimiting(rateLimitPolicyName);
        }
        return endpoints;
    }

    /// <summary>
    /// Handles the token exchange request.
    /// </summary>
    private static async Task<IResult> HandleTokenAsync(HttpContext httpContext)
    {
        // The method handles exchanging an authorization code / refresh token for an access_token + id_token

        var request = httpContext.GetOpenIddictServerRequest();
        if (request is null)
        {
            return Results.BadRequest(OidcErrorCodes.OidcRequestInvalid);
        }

        if (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType())
        {
            return await HandleCodeOrRefreshGrantAsync(httpContext, request);
        }

        if (request.IsClientCredentialsGrantType())
        {
            return HandleClientCredentialsGrant(request);
        }

        if (request.IsDeviceCodeGrantType())
        {
            return await HandleDeviceCodeGrantAsync(httpContext, request);
        }

        if (string.Equals(request.GrantType, ConfirmationTokenGrant.GrantType, StringComparison.Ordinal))
        {
            return await HandleConfirmationTokenGrantAsync(httpContext, request);
        }

        return Results.Forbid(
            authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    /// <summary>
    /// Handles the confirmation token grant (SPEC-039 C51, E53): exchanges a completed confirmation
    /// transaction the calling client created, a single time, for the identity token of the person who
    /// confirmed it.
    /// </summary>
    /// <param name="httpContext">HTTP context.</param>
    /// <param name="request">OpenIddict request, already authenticated by the server: the client, its
    /// secret, its permission for this grant and its scope permissions were all checked before the
    /// passthrough handed the request over.</param>
    /// <returns>SignIn result via OpenIddict, or an OIDC error through the server scheme.</returns>
    private static async Task<IResult> HandleConfirmationTokenGrantAsync(
        HttpContext httpContext,
        OpenIddictRequest request)
    {
        // The order is the contract: every refusal is decided before the issuance mark is written, the
        // claims are built before it too, and the token is signed only by the call that won the mark.

        // The server rejects a token request that authenticates no client long before the passthrough.
        // Said out loud rather than redeeming a transaction for an unnamed caller.
        if (string.IsNullOrEmpty(request.ClientId))
        {
            return ConfirmationGrantInvalid();
        }

        // An identity token needs openid; offline_access would bring a refresh token that issues a new
        // identity token again and again, past the single redemption. A scope outside the client's
        // AllowedScopes does not reach this point: the server's scope-permission check covers every
        // token request made by an identified client, this grant included.
        if (!request.HasScope(OpenIddictConstants.Scopes.OpenId)
            || request.HasScope(OpenIddictConstants.Scopes.OfflineAccess))
        {
            return GrantError(
                OpenIddictConstants.Errors.InvalidScope,
                ConfirmationGrantScopeDescription);
        }

        var rawTransactionId = (string?)request.GetParameter(ConfirmationTokenGrant.TransactionIdParameter);
        if (string.IsNullOrEmpty(rawTransactionId))
        {
            return GrantError(
                OpenIddictConstants.Errors.InvalidRequest,
                ConfirmationGrantMissingTransactionDescription);
        }

        // From here on every refusal about the transaction is the same answer (E53).
        var transactionId = SessionIdMapper.ToTransactionId(rawTransactionId);
        if (transactionId is null)
        {
            return ConfirmationGrantInvalid();
        }

        var transactionService = httpContext.RequestServices.GetRequiredService<ITransactionService>();
        var found = await transactionService.GetTransactionAsync(transactionId.Value, httpContext.RequestAborted);
        if (found.IsFailure)
        {
            return ConfirmationGrantInvalid();
        }

        var transaction = found.Value;

        // A login transaction would hand out the identity past the code flow and its PKCE.
        if (!string.Equals(transaction.Type, TransactionTypes.Confirmation, StringComparison.Ordinal))
        {
            return ConfirmationGrantInvalid();
        }

        // The transaction belongs to the client it is attributed to. A foreign client gets the answer of
        // a transaction that does not exist, and the fact goes to the log (as on the result surface).
        if (!string.Equals(transaction.GetApplicationId(), request.ClientId, StringComparison.Ordinal))
        {
            GetLogger(httpContext).LogWarning(
                "A confirmation token was requested for a transaction attributed to another application. "
                + "ClientId: {ClientId}, RequestId: {RequestId}",
                request.ClientId,
                httpContext.TraceIdentifier);

            return ConfirmationGrantInvalid();
        }

        // Completed is the only outcome that has a confirming party. matched_type, null included, is not
        // a condition: a verdict is not a gate (SPEC-039 E43). The mark is checked here as well, so an
        // already redeemed transaction costs no claims mapping; the write below is what decides a race.
        if (transaction is not
            {
                State: TransactionState.Completed,
                ResolvedIdentitySnapshot: { } resolvedIdentity,
                CompletionSnapshot: { } completion
            }
            || transaction.IdentityMatch?.IdentityTokenIssuedAt is not null)
        {
            return ConfirmationGrantInvalid();
        }

        // The claims are bounded by the scope of this request. With openid among the scopes the server issues
        // the identity token next to the access token on its own; without offline_access it issues no refresh
        // token.
        var principalResult = await BuildTransactionPrincipalAsync(
            httpContext, transaction, resolvedIdentity, completion, request.GetScopes());
        if (principalResult.IsFailure)
        {
            GetLogger(httpContext).LogError(
                "Claims mapping failed on the confirmation token grant. ClientId: {ClientId}, ErrorCode: {ErrorCode}",
                request.ClientId,
                principalResult.Error.Code);

            return GrantError(
                OpenIddictConstants.Errors.ServerError,
                TokenIssuanceFailedDescription);
        }

        // The application learns the subject of a confirmation here, as it learns the one of a sign-in with
        // its code. Recorded before the mark, as there: the mark is the last step of the issuance.
        await IssuedSubjectRecorder.RecordAsync(
            httpContext,
            transaction,
            principalResult.Value.Subject,
            GetLogger(httpContext),
            IssuedSubjectStoreFailureOutcome);

        // Of two simultaneous exchanges exactly one wins the mark; the other is told what any redeemed
        // transaction is told.
        if (!await transactionService.TryMarkIdentityTokenIssuedAsync(transactionId.Value, httpContext.RequestAborted))
        {
            return ConfirmationGrantInvalid();
        }

        GetLogger(httpContext).LogDebug(
            "Confirmation token issued. TransactionId: {TransactionId}, SubHash: {SubHash}",
            transactionId.Value.ToString(),
            LogMasking.Fingerprint(resolvedIdentity.Subject));

        return Results.SignIn(
            principalResult.Value.Principal,
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Handles the device code grant (RFC 8628 §3.4): issues the tokens of a sign-in a device started, from
    /// the claims of its transaction.
    /// </summary>
    /// <remarks>
    /// Only an approved device code gets here: a pending, rejected, expired or already redeemed one was
    /// answered by OpenIddict before the passthrough (see <c>DeviceCodeOutcomeHandler</c>). The tokens are
    /// issued once because OpenIddict redeems the device code while it signs them, and of two simultaneous
    /// requests only one redeems it; a failure before that point leaves the code approved, so the next poll
    /// of the device succeeds.
    /// </remarks>
    /// <param name="httpContext">HTTP context.</param>
    /// <param name="request">OpenIddict request.</param>
    /// <returns>SignIn result via OpenIddict, or an OIDC error through the server scheme.</returns>
    private static async Task<IResult> HandleDeviceCodeGrantAsync(HttpContext httpContext, OpenIddictRequest request)
    {
        var authResult = await httpContext.AuthenticateAsync(
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

        if (authResult.Principal is not { } devicePrincipal
            || DeviceCodePrincipal.GetTransactionId(devicePrincipal) is not { } transactionId)
        {
            return GrantError(OpenIddictConstants.Errors.InvalidGrant, DeviceGrantInvalidDescription);
        }

        var found = await httpContext.RequestServices.GetRequiredService<ITransactionService>()
            .GetTransactionAsync(transactionId, httpContext.RequestAborted);

        // The transaction completed when the code was approved; it can only be missing here when its retention
        // ran out between two attempts to redeem the code.
        if (found.IsFailure
            || found.Value is not
            {
                State: TransactionState.Completed,
                ResolvedIdentitySnapshot: { } resolvedIdentity,
                CompletionSnapshot: { } completion
            } transaction)
        {
            return GrantError(OpenIddictConstants.Errors.InvalidGrant, DeviceGrantInvalidDescription);
        }

        // The scopes are those the device asked for when the sign-in was started: the token request of this
        // grant has none of its own, and OpenIddict put the validated set into the code.
        var principalResult = await BuildTransactionPrincipalAsync(
            httpContext, transaction, resolvedIdentity, completion, devicePrincipal.GetScopes());

        if (principalResult.IsFailure)
        {
            GetLogger(httpContext).LogError(
                "Claims mapping failed on the device code grant. ClientId: {ClientId}, ErrorCode: {ErrorCode}",
                request.ClientId,
                principalResult.Error.Code);

            return GrantError(OpenIddictConstants.Errors.ServerError, TokenIssuanceFailedDescription);
        }

        // The application learns the subject here, as it does when the code of a browser sign-in is issued.
        await IssuedSubjectRecorder.RecordAsync(
            httpContext,
            transaction,
            principalResult.Value.Subject,
            GetLogger(httpContext),
            IssuedSubjectStoreFailureOutcome);

        GetLogger(httpContext).LogDebug(
            "Device sign-in tokens issued. TransactionId: {TransactionId}, SubHash: {SubHash}",
            transactionId.ToString(),
            LogMasking.Fingerprint(resolvedIdentity.Subject));

        return Results.SignIn(
            principalResult.Value.Principal,
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Builds the principal the tokens of a completed transaction are issued over: the claims of the person
    /// from the transaction, the granted scopes and the destinations of every claim.
    /// </summary>
    /// <param name="httpContext">HTTP context.</param>
    /// <param name="transaction">Completed transaction.</param>
    /// <param name="resolvedIdentity">Identity of the person, taken off the transaction.</param>
    /// <param name="completion">Completion snapshot of the transaction.</param>
    /// <param name="scopes">Granted scopes.</param>
    /// <returns>The principal and the subject it carries, or the failure of the claims mapping.</returns>
    private static async Task<Result<IssuedPrincipal>> BuildTransactionPrincipalAsync(
        HttpContext httpContext,
        Transaction transaction,
        ResolvedIdentitySnapshot resolvedIdentity,
        CompletionSnapshot completion,
        IReadOnlyCollection<string> scopes)
    {
        var scopeSet = new HashSet<string>(scopes, StringComparer.Ordinal);

        // The avatar of the channel is asked for as /connect/authorize asks for it when it issues the code of
        // a sign-in: only for the scopes granted here, and the supplemented identity is never stored.
        var issuedIdentity = await httpContext.RequestServices.GetRequiredService<ChannelAvatarSupplement>()
            .SupplementAsync(transaction, resolvedIdentity, completion, scopeSet, httpContext.RequestAborted);

        var claimsResult = await httpContext.RequestServices.GetRequiredService<TransactionClaimsIssuer>()
            .IssueAsync(transaction, issuedIdentity, completion, scopeSet, httpContext.RequestAborted);

        if (claimsResult.IsFailure)
        {
            return Result<IssuedPrincipal>.Failure(claimsResult.Error);
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claimsResult.Value.PrincipalClaims,
            TokenValidationParameters.DefaultAuthenticationType,
            OpenIddictConstants.Claims.Name,
            OpenIddictConstants.Claims.Role));

        principal.SetScopes(scopes);

        var claimScopes = await CatalogClaimScopes.ResolveAsync(
            httpContext.RequestServices.GetRequiredService<IConfigurationResolver>(),
            transaction.GetTenantId(),
            transaction.GetApplicationId(),
            httpContext.RequestAborted);

        foreach (var claim in principal.Claims)
        {
            claim.SetDestinations(ClaimDestinationsHelper.GetDestinations(claim, scopeSet, claimScopes));
        }

        return Result<IssuedPrincipal>.Success(new IssuedPrincipal(principal, claimsResult.Value.Subject));
    }

    /// <summary>
    /// The single refusal of the confirmation token grant about the transaction (SPEC-039 E53).
    /// </summary>
    /// <returns>The invalid_grant answer.</returns>
    private static IResult ConfirmationGrantInvalid() =>
        GrantError(OpenIddictConstants.Errors.InvalidGrant, ConfirmationGrantInvalidDescription);

    /// <summary>
    /// An OIDC error of the token endpoint, returned the standard way: a challenge of the server scheme
    /// carrying the error and its description.
    /// </summary>
    /// <param name="error">OIDC error code.</param>
    /// <param name="description">Error description.</param>
    /// <returns>The error answer.</returns>
    private static IResult GrantError(string error, string description) =>
        Results.Forbid(
            properties: new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description
            }),
            authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    /// <summary>
    /// Handles the client_credentials grant type (RFC 6749 §4.4, SPEC-039 R2).
    /// </summary>
    /// <param name="request">OpenIddict request, already authenticated by the server: the client
    /// identifier, its secret and its permission for this grant were all checked before the
    /// passthrough handed the request over.</param>
    /// <returns>SignIn result via OpenIddict.</returns>
    private static IResult HandleClientCredentialsGrant(OpenIddictRequest request)
    {
        // The method issues a token representing the calling client itself, with no user behind it

        // The client identifier cannot be absent here: OpenIddict rejects a client_credentials request
        // that does not authenticate a client long before the passthrough. Said out loud rather than
        // silently issuing a token for an unnamed client.
        if (string.IsNullOrEmpty(request.ClientId))
        {
            return Results.Forbid(
                authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        // The per-user rate limit of the code/refresh branch does not apply: there is no user to
        // partition by. This grant is limited per client at the routes that accept its token.
        return Results.SignIn(
            ClientCredentialsToken.Create(request.ClientId, request.GetScopes()),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Handles the authorization_code and refresh_token grant types.
    /// </summary>
    /// <param name="httpContext">HTTP context.</param>
    /// <param name="request">OpenIddict request.</param>
    /// <returns>SignIn result via OpenIddict, or an OIDC error through the server scheme.</returns>
    private static async Task<IResult> HandleCodeOrRefreshGrantAsync(HttpContext httpContext, OpenIddictRequest request)
    {
        // The method extracts the validated principal, checks the sub of a refresh token against the settings
        // in effect and sets the claim destinations

        var authResult = await httpContext.AuthenticateAsync(
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

        if (authResult?.Principal is null)
        {
            return Results.Forbid(
                authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        var claimsPrincipal = authResult.Principal;

        // Per-user rate limiting keyed by sub (TASK-016, SPEC-002).
        // Protection against excessive token exchange by a single user (e.g. refresh spam).
        // The key is the sub of the token as it was issued: the identifier of the user in the channel
        // (CA-248), a pseudonym or a subject of the integrator's own. Pseudonyms differ between applications,
        // so under them the limit counts per application or group of applications (SPEC-046 R1).
        // The partition is scoped to the token-exchange operation so this check does not share
        // the budget with the channel auth-start/confirm checks (see UserAuthRateLimitOperations).
        var sub = claimsPrincipal.GetClaim(OpenIddictConstants.Claims.Subject);
        if (sub is not null)
        {
            var userAuthRateLimiter = httpContext.RequestServices.GetService<IUserAuthRateLimiter>();
            if (userAuthRateLimiter is not null)
            {
                var rateLimitResult = await userAuthRateLimiter.TryAcquireAsync(
                    UserAuthRateLimitOperations.TokenExchange + sub, httpContext.RequestAborted);
                if (!rateLimitResult.IsAllowed)
                {
                    var logger = GetLogger(httpContext);
                    logger.LogWarning(
                        "Per-user token rate limit exceeded. SubHash: {SubHash}",
                        LogMasking.Fingerprint(sub));

                    // Take the actual wait time from the limiter result.
                    // Fall back to the window length only when the metadata is unavailable.
                    var retryAfterSeconds = (int)Math.Ceiling(rateLimitResult.RetryAfter.TotalSeconds);
                    if (retryAfterSeconds <= 0)
                    {
                        var rateLimitOptions = httpContext.RequestServices
                            .GetService<Microsoft.Extensions.Options.IOptions<RateLimitOptions>>();
                        retryAfterSeconds = rateLimitOptions?.Value.UserAuthWindowSeconds ?? 60;
                    }

                    // Written directly rather than through Results.Forbid, which cannot guarantee a 429.
                    await OAuthRateLimitResponse.WriteAsync(httpContext, retryAfterSeconds);

                    return new AlreadyWrittenResult();
                }
            }
        }

        // No transaction is left to read the tenant off, so it is resolved from the client, as
        // /connect/authorize resolves it. A resolver that failed refuses the exchange before the subject check
        // and before the SignIn below: no token is issued without the tenant, and a refresh token answered
        // with a server error stays valid for the next attempt.
        var clientId = request.ClientId;
        var tenantResolution = await ClientTenantLookup.ResolveWithOutcomeAsync(
            httpContext, clientId, GetLogger(httpContext));
        if (tenantResolution.Failed)
        {
            return GrantError(OpenIddictConstants.Errors.ServerError, TokenIssuanceFailedDescription);
        }

        var tenantId = tenantResolution.TenantId;

        // A refresh token may carry a sub made under other settings (SPEC-046 R49). An authorization code is
        // not checked: the refresh token issued for it is, at its first exchange. Both refusals are answered
        // before the SignIn below: OpenIddict redeems the token only when it issues the new ones, so a token
        // answered with a server error stays valid.
        if (request.IsRefreshTokenGrantType())
        {
            // OpenIddict lets no token request without a client_id reach the passthrough.
            var verdict = await httpContext.RequestServices.GetRequiredService<RefreshSubjectCheck>()
                .CheckAsync(claimsPrincipal, tenantId, clientId!, GetLogger(httpContext), httpContext.RequestAborted);

            if (verdict is RefreshSubjectVerdict.Rejected)
            {
                return GrantError(OpenIddictConstants.Errors.InvalidGrant, RefreshSubjectRejectedDescription);
            }

            if (verdict is RefreshSubjectVerdict.Unavailable)
            {
                return GrantError(OpenIddictConstants.Errors.ServerError, TokenIssuanceFailedDescription);
            }
        }

        // Compute the destinations taking into account the scopes from the principal and the catalog of the
        // calling client — the tokens of a code or a refresh are issued here, so the gate of the catalog
        // (SPEC-041 R21) has to hold here too.
        var scopes = claimsPrincipal.GetScopes();
        var scopeSet = new HashSet<string>(scopes, StringComparer.Ordinal);

        var claimScopes = await CatalogClaimScopes.ResolveAsync(
            httpContext.RequestServices.GetRequiredService<IConfigurationResolver>(),
            tenantId,
            clientId,
            httpContext.RequestAborted);

        foreach (var claim in claimsPrincipal.Claims)
        {
            claim.SetDestinations(ClaimDestinationsHelper.GetDestinations(claim, scopeSet, claimScopes));
        }

        return Results.SignIn(
            claimsPrincipal,
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// What the tokens of a completed transaction are issued over.
    /// </summary>
    /// <param name="Principal">The principal handed to OpenIddict.</param>
    /// <param name="Subject">The subject the principal carries.</param>
    private sealed record IssuedPrincipal(ClaimsPrincipal Principal, IssuedSubject Subject);

    /// <summary>
    /// Stub result: the response has already been written to <see cref="HttpContext.Response"/>.
    /// ExecuteAsync does nothing, so the status code and body are not overwritten.
    /// </summary>
    private sealed class AlreadyWrittenResult : IResult
    {
        /// <inheritdoc/>
        public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
    }
}
