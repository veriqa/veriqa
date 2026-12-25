// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Configuration.Resolution;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.HopMode;
using Veriqa.Core.AuthServer.Infrastructure;
using Veriqa.Core.AuthServer.UI;
using Veriqa.Core.AuthServer.UI.Services;
using Veriqa.Core.ChannelAdapter.Abstractions;
using Veriqa.Core.ChannelAdapter.Constants;
using Veriqa.Core.ChannelAdapter.UI;
using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;
using Veriqa.Core.TransactionEngine.Store;

namespace Veriqa.Core.AuthServer.Endpoints;

/// <summary>
/// OIDC authorization endpoint (GET /connect/authorize).
/// Handles the Authorization Request: if the user is authenticated it issues an authorization code,
/// otherwise it creates a transaction and returns a placeholder page.
/// </summary>
public static class AuthorizeEndpoint
{
    /// <summary>
    /// Closing sentence of the warning about a subject that could not be recorded: the authorization
    /// code is issued whether or not the record was made.
    /// </summary>
    private const string IssuedSubjectStoreFailureOutcome = "the code is issued.";

    /// <summary>
    /// <c>error_description</c> of the <c>login_required</c> answer to a <c>prompt=none</c> request.
    /// </summary>
    private const string LoginRequiredDescription =
        "The user must sign in: the server keeps no sign-in session to answer prompt=none.";

    /// <summary>
    /// Registers the authorization endpoint with rate limiting (SPEC-007 §6.1).
    /// </summary>
    /// <param name="endpoints">Endpoint router.</param>
    /// <returns>Router for chaining.</returns>
    public static IEndpointRouteBuilder MapAuthorizeEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(OidcEndpoints.Authorize, HandleAuthorizeAsync)
            .RequireRateLimiting(RateLimitOptions.AuthorizePolicyName);
        return endpoints;
    }

    /// <summary>
    /// Handles the authorization request.
    /// </summary>
    private static async Task<IResult> HandleAuthorizeAsync(
        HttpContext httpContext,
        ITransactionService transactionService,
        ITransactionStore transactionStore,
        TransactionClaimsIssuer claimsIssuer,
        SignInTransactionCreator transactionCreator,
        IChannelDisplayService channelDisplayService,
        IAuthPageRenderer authPageRenderer,
        AuthPageSettingsResolver pageSettingsResolver,
        TimeProvider timeProvider,
        IHostEnvironment environment)
    {
        // The method handles the OIDC authorization request

        var request = httpContext.GetOpenIddictServerRequest();
        if (request is null)
        {
            return Results.BadRequest(OidcErrorCodes.OidcRequestInvalid);
        }

        // Check whether the user is authenticated (via the intermediate cookie)
        var cookieResult = await httpContext.AuthenticateAsync(OidcConstants.CookieAuthScheme);
        if (cookieResult.Succeeded && cookieResult.Principal is not null)
        {
            var signedInTransaction = await FindSignedInTransactionAsync(
                httpContext, cookieResult.Principal, transactionStore);

            if (signedInTransaction is not null
                && !string.Equals(signedInTransaction.GetApplicationId(), request.ClientId, StringComparison.Ordinal))
            {
                // The cookie is shared by every authorization request of the browser, but the sign-in it
                // refers to belongs to the client that started it: another client gets neither its code
                // nor its identity. The cookie and the transaction stay in place, so the sign-in of their
                // own client still completes, and this request is treated as an unauthenticated one.
                var logger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(AuthorizeEndpoint));
                logger.LogWarning(
                    "An authorization request carried the sign-in cookie of a transaction attributed to "
                    + "another application. ClientId: {ClientId}, RequestId: {RequestId}",
                    request.ClientId,
                    httpContext.TraceIdentifier);
            }
            else
            {
                // Remove the intermediate cookie — it is single-use, whether or not it still leads anywhere
                await httpContext.SignOutAsync(OidcConstants.CookieAuthScheme);

                if (signedInTransaction is not null)
                {
                    if (IsRequestOfSignedInTransaction(request, signedInTransaction.OidcContext!))
                    {
                        // The user is already authenticated — issue an authorization code
                        var issued = await IssueAuthorizationCodeAsync(
                            httpContext, signedInTransaction, claimsIssuer, transactionService);
                        if (issued is not null)
                        {
                            return issued;
                        }

                        // The sign-in was redeemed by a parallel request carrying the same cookie, or its
                        // transaction left the store in between: no code for this one, and it goes on as
                        // an unauthenticated request.
                    }
                    else
                    {
                        // SPEC-002 §4.2: the cookie was set for one authorization request of its client,
                        // and this is another one of the same client — its code would reach a request the
                        // user never signed in for. The cookie is gone (removed above), the transaction is
                        // left to its TTL, and this request is treated as an unauthenticated one. The
                        // parameter values stay out of the log.
                        var logger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                            .CreateLogger(typeof(AuthorizeEndpoint));
                        logger.LogWarning(
                            "An authorization request carried the sign-in cookie of a transaction started by "
                            + "another authorization request of the same application. "
                            + "ClientId: {ClientId}, RequestId: {RequestId}",
                            request.ClientId,
                            httpContext.TraceIdentifier);
                    }
                }

                // The cookie leads to no sign-in that can still issue a code — its transaction was reaped,
                // has already issued its code, or is stored by another instance without a shared store:
                // the request is treated as an unauthenticated one.
            }
        }

        // SPEC-002 §4.2: Veriqa keeps no sign-in session — the intermediate cookie is single-use and only
        // carries the return leg of a sign-in that has just completed — so a request that must not show
        // any UI (prompt=none, OIDC Core §3.1.2.1) and got no code above can only be answered
        // login_required, before a transaction or a page exists. OpenIddict itself rejects "none"
        // combined with other prompt values.
        if (request.HasPromptValue(OpenIddictConstants.PromptValues.None))
        {
            return LoginRequiredError();
        }

        // The user is not authenticated — create a transaction.
        return await CreateTransactionAndRespondAsync(
            httpContext, request, transactionCreator, channelDisplayService, authPageRenderer,
            pageSettingsResolver, timeProvider, environment);
    }

    /// <summary>
    /// Checks that the authorization request is the one the signed-in transaction was started for: its
    /// <c>redirect_uri</c>, <c>state</c>, <c>nonce</c> and <c>code_challenge</c> match the OIDC context of
    /// the transaction (ordinal comparison). The callback rebuilds the request from that context and
    /// leaves out the parameters it holds as null, so an absent parameter and an empty one are equal.
    /// </summary>
    /// <param name="request">The current authorization request.</param>
    /// <param name="oidcContext">OIDC context of the signed-in transaction.</param>
    /// <returns>True when all four parameters match.</returns>
    private static bool IsRequestOfSignedInTransaction(OpenIddictRequest request, OidcContext oidcContext)
    {
        return IsSameParameter(request.RedirectUri, oidcContext.RedirectUri)
            && IsSameParameter(request.State, oidcContext.State)
            && IsSameParameter(request.Nonce, oidcContext.Nonce)
            && IsSameParameter(request.CodeChallenge, oidcContext.CodeChallenge);
    }

    /// <summary>
    /// Compares a parameter of the request with the value stored on the transaction: ordinal, with an
    /// absent value equal to an empty one.
    /// </summary>
    /// <param name="requested">Value of the current request.</param>
    /// <param name="stored">Value stored on the transaction.</param>
    /// <returns>True when the values are the same.</returns>
    private static bool IsSameParameter(string? requested, string? stored)
    {
        return string.IsNullOrEmpty(requested)
            ? string.IsNullOrEmpty(stored)
            : string.Equals(requested, stored, StringComparison.Ordinal);
    }

    /// <summary>
    /// Finds the transaction the intermediate cookie refers to, provided it can still issue a code.
    /// </summary>
    /// <remarks>
    /// The cookie written by the callback carries the session identifier of the transaction and no
    /// claims (SPEC-002 §4.3). A usable transaction is a completed sign-in with its OIDC context and
    /// both completion snapshots that has not issued its code yet; anything else — no identifier, no
    /// transaction, another state, a code already issued — yields null, and the caller treats the
    /// request as unauthenticated instead of failing it.
    /// <para>
    /// The transaction stays in the store after its code is issued, for as long as any completed one,
    /// so a repeated cookie is turned away here by the mark and not by a missing record. This read
    /// only spares a redeemed cookie the claims mapping: of two simultaneous requests both may pass
    /// it, and the conditional write of the mark decides between them
    /// (<see cref="IssueAuthorizationCodeAsync"/>).
    /// </para>
    /// </remarks>
    /// <param name="httpContext">HTTP context.</param>
    /// <param name="principal">Principal of the intermediate cookie.</param>
    /// <param name="transactionStore">Transaction store.</param>
    /// <returns>The transaction to issue the code for, or null.</returns>
    private static async Task<Transaction?> FindSignedInTransactionAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        ITransactionStore transactionStore)
    {
        var transactionId = SessionIdMapper.ToTransactionId(
            principal.FindFirstValue(OidcConstants.SessionIdParameterName));
        if (transactionId is null)
        {
            return null;
        }

        var transaction = await transactionStore.GetByIdAsync(transactionId.Value, httpContext.RequestAborted);

        return transaction is
        {
            State: TransactionState.Completed,
            OidcContext: not null,
            ResolvedIdentitySnapshot: not null,
            CompletionSnapshot: not null
        }
            && !AuthorizeCallbackEndpoint.HasIssuedAuthorizationCode(transaction)
            ? transaction
            : null;
    }

    /// <summary>
    /// Issues an authorization code for a completed sign-in: builds the claims from the transaction,
    /// marks the transaction as having issued its code and hands the principal to OpenIddict.
    /// </summary>
    /// <remarks>
    /// The transaction is kept: it lives out the retention of any completed transaction, and the mark is
    /// what makes the sign-in redeemable once. The mark is the last step before the principal is handed
    /// over — everything that can refuse (the claims mapping, the scopes of the catalog) runs before it,
    /// so a refusal does not spend the sign-in. A failure of the store while writing the mark is not
    /// caught: the request fails and no code is issued.
    /// </remarks>
    /// <param name="httpContext">HTTP context.</param>
    /// <param name="transaction">Completed sign-in transaction the intermediate cookie referred to.</param>
    /// <param name="claimsIssuer">Issuer of the claims of a transaction.</param>
    /// <param name="transactionService">Transaction service — writes the mark.</param>
    /// <returns>
    /// SignIn result via OpenIddict, or the claims mapping failure; null — the mark was not won (another
    /// request redeemed the sign-in, or the transaction is no longer stored) and no code is issued.
    /// </returns>
    private static async Task<IResult?> IssueAuthorizationCodeAsync(
        HttpContext httpContext,
        Transaction transaction,
        TransactionClaimsIssuer claimsIssuer,
        ITransactionService transactionService)
    {
        // The method builds the principal for OpenIddict and issues an authorization code

        // The scopes are those of the stored authorization request — the set the sign-in was started
        // with — so the mapping and the destinations below read the same value.
        var scopeSet = new HashSet<string>(
            (transaction.OidcContext!.Scope ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);

        // The avatar of the channel is asked for here, when the code is issued and only for these scopes;
        // the supplemented identity goes to the mapping and is never stored.
        var resolvedIdentity = await httpContext.RequestServices.GetRequiredService<ChannelAvatarSupplement>()
            .SupplementAsync(
                transaction,
                transaction.ResolvedIdentitySnapshot!,
                transaction.CompletionSnapshot!,
                scopeSet,
                httpContext.RequestAborted);

        var claimsResult = await claimsIssuer.IssueAsync(
            transaction,
            resolvedIdentity,
            transaction.CompletionSnapshot!,
            scopeSet,
            httpContext.RequestAborted);

        if (claimsResult.IsFailure)
        {
            var logger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AuthorizeEndpoint));

            // transaction.Id.ToString() — a Base62 string (alphabet 0-9, a-z, A-Z), log injection is excluded
            logger.LogError(
                "Claims mapping error. TransactionId: {TransactionId}, ErrorCode: {ErrorCode}",
                transaction.Id.ToString(),
                claimsResult.Error.Code);

            return Results.Problem(
                detail: "Failed to complete authentication. Try again later.",
                statusCode: StatusCodes.Status500InternalServerError,
                title: OidcErrorCodes.ClaimsMappingFailed);
        }

        await IssuedSubjectRecorder.RecordAsync(
            httpContext,
            transaction,
            claimsResult.Value.Subject,
            httpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthorizeEndpoint)),
            IssuedSubjectStoreFailureOutcome);

        var identity = new ClaimsIdentity(
            claimsResult.Value.PrincipalClaims,
            TokenValidationParameters.DefaultAuthenticationType,
            OpenIddictConstants.Claims.Name,
            OpenIddictConstants.Claims.Role);

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(scopeSet);

        // Set destinations for each claim — a substituted mapper is not required to state them. The gate of
        // the catalog applies to its claims as well (SPEC-041 R21).
        var claimScopes = await CatalogClaimScopes.ResolveAsync(
            httpContext.RequestServices.GetRequiredService<IConfigurationResolver>(),
            transaction.GetTenantId(),
            transaction.GetApplicationId(),
            httpContext.RequestAborted);

        foreach (var claim in principal.Claims)
        {
            claim.SetDestinations(ClaimDestinationsHelper.GetDestinations(claim, scopeSet, claimScopes));
        }

        // Hand the sign-in language and tenant on to a page of THIS request that is not handed the
        // transaction: the form_post auto-posting page, which the OpenIddict pipeline writes while applying
        // the response below and reaches through the same HTTP context alone (SPEC-007 UI-102). The tenant
        // is set always, null included: the page then takes it from the transaction instead of asking the
        // resolver again, which could fail after the code is issued.
        httpContext.Items[AuthPageConstants.TransactionTenantItemKey] = transaction.GetTenantId();

        var uiLocale = transaction.GetUiLocale();
        if (!string.IsNullOrWhiteSpace(uiLocale))
        {
            httpContext.Items[AuthPageConstants.TransactionUiLocaleItemKey] = uiLocale;
        }

        // Of two simultaneous requests carrying the same cookie exactly one wins the mark; the other is
        // answered as an unauthenticated request. The token is the request's own: the mark is a condition
        // of the issuance, not a cleanup that has to outlive the request.
        if (!await transactionService.TryMarkAuthorizationCodeIssuedAsync(transaction.Id, httpContext.RequestAborted))
        {
            // transaction.Id.ToString() — a Base62 string (alphabet 0-9, a-z, A-Z), log injection is excluded
            httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AuthorizeEndpoint))
                .LogInformation(
                    "The sign-in has already issued its authorization code or is no longer stored; "
                    + "no code is issued for this request. TransactionId: {TransactionId}",
                    transaction.Id.ToString());

            return null;
        }

        return Results.SignIn(
            principal,
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// The attributes of a cookie carrying the browser nonce of a sign-in: <c>HttpOnly</c>, unconditional
    /// <c>Secure</c> (SPEC-002 §12.2), <c>SameSite=Strict</c>, alive as long as the transaction it binds, and
    /// scoped to one path of the core. The path includes the path base: under a sub-path (for example,
    /// <c>/demo</c>) the browser matches it against the full request path.
    /// </summary>
    /// <param name="httpContext">Current request.</param>
    /// <param name="transaction">The sign-in the nonce binds.</param>
    /// <param name="timeProvider">Clock the remaining lifetime of the transaction is measured against.</param>
    /// <param name="path">The path of the core the cookie is sent to, without the path base.</param>
    /// <returns>The options of the cookie.</returns>
    private static CookieOptions BrowserNonceCookieOptions(
        HttpContext httpContext,
        Transaction transaction,
        TimeProvider timeProvider,
        string path) => new()
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = $"{httpContext.Request.PathBase}{path}",
            MaxAge = transaction.ExpiresAt - timeProvider.GetUtcNow()
        };

    /// <summary>
    /// Creates a transaction and returns the authentication page with QR codes and a deep link.
    /// </summary>
    /// <param name="httpContext">HTTP context.</param>
    /// <param name="request">OIDC request.</param>
    /// <param name="transactionCreator">Creator of sign-in transactions.</param>
    /// <param name="channelDisplayService">Service that prepares channel data.</param>
    /// <param name="authPageRenderer">Authentication page renderer.</param>
    /// <param name="pageSettingsResolver">Resolver of the level-owned sign-in page settings.</param>
    /// <param name="timeProvider">Clock the transaction's remaining lifetime is measured against.</param>
    /// <param name="environment">Host environment (decides whether a plain http entry point is admissible).</param>
    /// <returns>Authentication HTML page with QR codes and a deep link.</returns>
    private static async Task<IResult> CreateTransactionAndRespondAsync(
        HttpContext httpContext,
        OpenIddictRequest request,
        SignInTransactionCreator transactionCreator,
        IChannelDisplayService channelDisplayService,
        IAuthPageRenderer authPageRenderer,
        AuthPageSettingsResolver pageSettingsResolver,
        TimeProvider timeProvider,
        IHostEnvironment environment)
    {
        // The method creates a transaction, binds it to this browser and renders the sign-in window

        var uiConfigLogger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(AuthorizeEndpoint));

        // Everything a sign-in is made of, up to the stored transaction, is shared with the device
        // authorization (RFC 8628); what follows — the cookie of the nonce and the window — is this entry's own.
        var created = await transactionCreator.CreateAsync(
            httpContext, request, SignInOrigin.Browser, uiConfigLogger);
        if (created.IsFailure)
        {
            return created.Error.Code switch
            {
                OidcErrorCodes.UiConfigInvalid => UiConfigInvalidError(created.Error.Message),
                OidcErrorCodes.NoChannelForRequiredPhone => NoChannelForRequiredPhoneError(created.Error.Message),
                OidcErrorCodes.TransactionCreationFailed => Results.Problem(
                    detail: created.Error.Message,
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: OidcErrorCodes.TransactionCreationFailed),
                _ => Results.BadRequest(OidcErrorCodes.OidcRequestInvalid)
            };
        }

        var (transaction, resolution, pageSettings, language) = created.Value;
        var oidcContext = transaction.OidcContext!;
        var sessionId = SessionIdMapper.ToSessionId(transaction.Id);

        // Store the browser nonce in a SameSite=Strict cookie.
        // The cookie lives exactly as long as the transaction it binds: the callback and the cancel
        // route both read it, so a cookie that expired first would turn a live sign-in into a
        // browser_nonce_mismatch. The transaction's expiry is fixed at creation and never extended.
        // The cookie Path includes PathBase: when the issuer is hosted under a sub-path (for example,
        // /demo) the browser matches Path against the full request path — without the prefix the cookie is not sent.
        httpContext.Response.Cookies.Append(
            OidcConstants.BrowserNonceCookieName,
            oidcContext.BrowserNonce!,
            BrowserNonceCookieOptions(httpContext, transaction, timeProvider, OidcEndpoints.AuthorizeCallback));

        // Per-request channel display override (SPEC-002 §4.6, CFG-211): it can only narrow the global
        // display set/order/mode.
        var displayOverride = ChannelDisplayOverride.Of(pageSettings);

        // State the effective external stylesheet and script of this page for its CSP: a
        // CustomCss/JsPath owned by a level above the global section must not be blocked by a policy
        // computed from the global design alone (SPEC-007 UI-054, UI-040). The paths are already the
        // effective ones, and SecurityHeadersMiddleware turns them into origins when it writes the
        // header at the start of the response.
        httpContext.RequestServices.GetRequiredService<CorePageResourceScope>()
            .Declare(pageSettings.Design.CustomCssPath, pageSettings.Design.CustomJsPath);

        // Prepare channel data: deep link + QR codes (SPEC-007 §3, §4)
        var channelDataResult = await channelDisplayService.GetChannelDisplayDataAsync(
            transaction.Id,
            transaction.ExpiresAt,
            transaction.AllowedChannelTypes,
            resolution,
            displayOverride,
            ChannelQrSurface.CorePage,
            httpContext.RequestAborted);

        if (channelDataResult.IsFailure)
        {
            var logger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AuthorizeEndpoint));
            logger.LogError(
                "Failed to prepare channel data for transaction {TransactionId}: {Error}",
                transaction.Id,
                channelDataResult.Error.Message);

            return Results.Problem(
                detail: "Failed to prepare authentication channel data",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: OidcErrorCodes.ChannelDisplayFailed);
        }

        // The same nonce on the page a link of a letter opens, when the window offers Email (SPEC-016 EM-218):
        // the tab of the link is then recognised as this browser and may go on with the sign-in itself. A cookie
        // of its own, scoped to that page: the path of the cookie above is not widened, because the core lives
        // inside the application of the integrator, and a wider path would send the nonce to its pages. Its value
        // names the sign-in beside the nonce, so that the page finds the sign-in of a letter already spent. The
        // attributes are the same: a link followed from a web mail is a cross-site navigation and does not
        // carry the cookie, while the request the page of the link makes itself — its automatic submit, the
        // press of "Continue" — does.
        if (channelDataResult.Value.Any(channel => channel.ChannelType is ChannelTypes.Email))
        {
            httpContext.Response.Cookies.Append(
                OidcConstants.EmailLinkTabCookieName,
                SignInLinkTab.CookieValue(transaction.Id, oidcContext.BrowserNonce!),
                BrowserNonceCookieOptions(httpContext, transaction, timeProvider, EmailEndpointPaths.Confirm));
        }

        // The callback of the transaction — where the window goes on, and the direct way into the channel too
        var callbackUrl = $"{OidcEndpoints.AuthorizeCallback}?{OidcConstants.SessionIdParameterName}={Uri.EscapeDataString(sessionId)}";

        // The relying party asked to take the browser straight into the channel, and the window would offer
        // one channel that is a page of the core: the window is not drawn, and the tab goes to the channel
        // from a page that leaves it the record the window leaves on a tap — on to the callback, back to this
        // request, or, on a refusal of the provider, the cancel of the sign-in and then the callback. The
        // browser nonce above is set either way: the callback checks it.
        if (DirectChannelPage.IsRequested(request.GetParameter(OidcConstants.DirectChannelParameterName)?.ToString())
            && DirectChannelPage.SoleOwnPageChannel(channelDataResult.Value) is { } directChannel)
        {
            return await DirectChannelPage.RespondAsync(
                httpContext,
                transaction,
                resolution,
                directChannel,
                language,
                $"{httpContext.Request.PathBase}{callbackUrl}",
                httpContext.RequestAborted);
        }

        // The one QR code of the transaction when the unified hop mode applies for this page (SPEC-025
        // HOP-183, HOP-187) — decided and drawn by the function the channel choice page of a
        // confirmation shares; null keeps the per-channel QR codes.
        var unifiedPageQr = httpContext.RequestServices.GetRequiredService<HopUnifiedPageQr>();
        var unifiedQr = await unifiedPageQr.RenderAsync(
            transaction.Id,
            transaction.ExpiresAt,
            channelDataResult.Value,
            resolution,
            pageSettings.QrVisibility,
            httpContext.RequestAborted);

        // The page language was already detected above (ui_locales → Accept-Language); what the
        // transaction carries is the tag of THAT language as stated, with the subtags it was stated with —
        // a region among them only when one was asked for (OidcContext.UiLocale)

        // Render the authentication page (SPEC-007 §7)
        // CSP nonce from SecurityHeadersMiddleware (SPEC-007 §6.3)
        var cspNonce = httpContext.Items[SecurityHeaderConstants.CspNonceItemKey] as string;

        // Where an expired window sends the user to start over. Only this surface has such a target
        // at all — the request that produced the page can simply be made again — so it is built here
        // and never inside the renderer.
        var restartUrl = await ResolveRestartUrlAsync(
            httpContext, pageSettingsResolver, resolution, request.ClientId, environment, uiConfigLogger);

        // The texts of the window the levels of this request override, resolved once over the same context
        // as the rest of the page: the renderer is synchronous and only applies them.
        var texts = await httpContext.RequestServices.GetRequiredService<CorePageTextResolver>()
            .ResolveAsync(resolution, httpContext.RequestAborted);

        // The lines the window shows for its channels — messages resolved over the levels of the transaction
        // and handed to the renderer ready, like the texts.
        var channelLines = await httpContext.RequestServices.GetRequiredService<CorePageChannelLineResolver>()
            .ForWindowAsync(transaction, channelDataResult.Value, texts, language, httpContext.RequestAborted);

        // The "Cancel sign-in" button, where the levels of this request leave it on. Where the refusal goes
        // is the surface's to know — this one returns it to the client — so the form is built here and never
        // inside the renderer.
        var cancelForm = BuildCancelForm(httpContext, pageSettings.CancelEnabled, oidcContext.RedirectUri);

        // The colors the levels state for the buttons of the channels this window shows.
        var channelButtonColors = await httpContext.RequestServices.GetRequiredService<CorePageBrandingResolver>()
            .ResolveChannelButtonColorsAsync(
                resolution,
                [.. channelDataResult.Value.Select(channel => channel.ChannelType)],
                httpContext.RequestAborted);

        var renderContext = new AuthPageRenderContext
        {
            SessionId = sessionId,
            CallbackUrl = callbackUrl,
            ExpiresAt = transaction.ExpiresAt,
            // What the countdown of the page actually runs on: the time LEFT by the server's clock.
            // The moment above stays for the readers that need a moment; comparing it against the
            // browser's clock is what used to end live transactions on a device running fast.
            RemainingSeconds = Math.Max(0, (transaction.ExpiresAt - timeProvider.GetUtcNow()).TotalSeconds),
            RestartUrl = restartUrl,
            CancelForm = cancelForm,
            Channels = channelDataResult.Value,
            ChannelLines = channelLines.Lines,
            FallbackChannelLaunchedLine = channelLines.FallbackLaunched,
            Language = language,
            CspNonce = cspNonce,
            // The design, the title and the instruction arrive ALREADY RESOLVED: a renderer — including
            // an integrator's own — merges no levels and therefore cannot silently lose one.
            Design = pageSettings.Design,
            Title = pageSettings.Title,
            Instruction = pageSettings.Instruction,
            InstructionWithoutQr = pageSettings.InstructionWithoutQr,
            InstructionWithoutButton = pageSettings.InstructionWithoutButton,
            ChannelButtonColors = channelButtonColors,
            Texts = texts,
            // The application path base — used to prefix root-relative page URLs
            // (issuer under an origin sub-path, for example veriqa.app/demo)
            PathBase = httpContext.Request.PathBase.Value ?? string.Empty,
            // The QR visibility arrives already resolved as well (SPEC-007 UI-020), and the visibility
            // of the channel buttons with it — the one reconciled with the QR visibility, not the stated.
            QrVisibility = pageSettings.QrVisibility,
            ChannelButtonVisibility = pageSettings.EffectiveChannelButtonVisibility,
            // The layout of the channels as the levels state it; whether this page has anything to
            // arrange is the renderer's to tell.
            ChannelLayout = pageSettings.ChannelLayout,
            // Both switches of remembering the channel, as the levels state them; which page has a
            // choice to put the channel forward in, or a unified QR code to offer the checkbox under, is
            // the renderer's to tell.
            RememberChannelHint = pageSettings.RememberChannelHint,
            RememberChannelCheckbox = pageSettings.RememberChannelCheckbox,
            UnifiedQrCodeBase64 = unifiedQr?.QrCodeBase64,
            UnifiedQrExpiresAt = unifiedQr?.ExpiresAt,
            UnifiedQrWithChannelQrCodes = unifiedQr is { WithChannelQrCodes: true },
            AnyChannelTabShowsChannelButtons = unifiedQr?.AnyChannelTabShowsChannelButtons ?? true,
            TransactionType = transaction.Type,
            // The login_hint fills the address field of the Email form; only a hint the relying party pushed
            // with its credentials lets the window send the form by itself.
            EmailLoginHint = EmailLoginHintAddress.Of(
                httpContext.RequestServices.GetServices<IChannelAdapter>(), transaction),
            LoginHintTrusted = transaction.IsLoginHintTrusted()
        };

        var html = authPageRenderer.RenderAuthPage(renderContext);

        // The window is not cached, with the cancel button or without it: it holds the session identifier
        // of the transaction, the QR code and the links into the channels. The directive is the one the
        // anti-forgery tokens of the cancel form already wrote, so Cache-Control reads the same with the button
        // or without it.
        CorePageCaching.Forbid(httpContext.Response);

        return Results.Content(html, AuthPageConstants.HtmlContentType, Encoding.UTF8);
    }

    /// <summary>
    /// Builds the form behind the "Cancel sign-in" button of the sign-in window and lets the response of
    /// the window post along the path that button takes.
    /// </summary>
    /// <remarks>
    /// The button posts to the core, and the answer to that post is a redirect to the client's
    /// <c>redirect_uri</c>. A browser applies the <c>form-action</c> directive of the page to the whole
    /// chain of redirects after a form post, so a window carrying the form is the third response that
    /// allows the validated <c>redirect_uri</c> as a form target (SPEC-007 UI-091). The source is stated
    /// only together with the form: a window without the button keeps <c>form-action 'self'</c>.
    /// <para>
    /// A <c>redirect_uri</c> no CSP source can be derived from leaves the window without the button —
    /// the post could not reach the client, and no wider source is ever stated in its place.
    /// </para>
    /// </remarks>
    /// <param name="httpContext">HTTP context — the response the AntiForgery token is issued for.</param>
    /// <param name="enabled">Whether the levels of the request leave the button on.</param>
    /// <param name="redirectUri">The <c>redirect_uri</c> OpenIddict validated for this request.</param>
    /// <returns>The form, or null when the window carries no such button.</returns>
    private static AuthPageCancelForm? BuildCancelForm(HttpContext httpContext, bool enabled, string? redirectUri)
    {
        if (!enabled)
        {
            return null;
        }

        var formActionSource = SecurityHeadersMiddleware.GetFormActionSource(redirectUri);
        if (string.IsNullOrEmpty(formActionSource))
        {
            return null;
        }

        var cancelForm = AuthPageCancelForm.Issue(httpContext, OidcEndpoints.AuthorizeCallbackCancel);
        if (cancelForm is null)
        {
            return null;
        }

        httpContext.Items[SecurityHeaderConstants.FormActionTargetItemKey] = formActionSource;

        return cancelForm;
    }

    /// <summary>
    /// Resolves the address an expired sign-in window offers as the way to start over.
    /// </summary>
    /// <remarks>
    /// Two targets, in this order. FIRST — the client's own <c>initiate_login_uri</c> (OIDC Dynamic
    /// Client Registration 1.0 §2): the entry point the relying party itself publishes for starting a
    /// sign-in, and therefore the one place that can begin a fresh flow with parameters of its own.
    /// SECOND — this very request repeated: the window IS the answer to
    /// <c>GET /connect/authorize</c>, so its own URL creates a new transaction with no new machinery.
    /// The fallback has a known limit, and it is a limit of the relying party's side rather than of
    /// this code: after enough time the RP may refuse the callback by the age of its own
    /// <c>state</c>/<c>nonce</c>/PKCE (the stock ASP.NET handler allows 15 minutes).
    /// <para>
    /// Which stated values are taken is not decided here: the rule is
    /// <see cref="InitiateLoginUriRule"/>, shared with the callback's "session expired" page.
    /// </para>
    /// </remarks>
    /// <param name="httpContext">HTTP context (source of the request's own URL).</param>
    /// <param name="pageSettingsResolver">Resolver of the level-owned sign-in page settings.</param>
    /// <param name="resolution">Ownership context of this request.</param>
    /// <param name="clientId">Client the address is resolved for — named in the log entry.</param>
    /// <param name="environment">Host environment.</param>
    /// <param name="logger">Logger of the endpoint.</param>
    /// <returns>The address to offer; never null on this surface.</returns>
    private static async Task<string> ResolveRestartUrlAsync(
        HttpContext httpContext,
        AuthPageSettingsResolver pageSettingsResolver,
        ResolutionContext resolution,
        string? clientId,
        IHostEnvironment environment,
        ILogger logger)
    {
        var stated = await InitiateLoginUriRule.ResolveAdmissibleAsync(
            pageSettingsResolver, resolution, clientId, environment, logger, httpContext.RequestAborted);

        return stated ?? httpContext.Request.GetEncodedUrl();
    }

    /// <summary>
    /// Builds a 400 ui_config_invalid response (RFC-compliant, code OidcErrorCodes.UiConfigInvalid).
    /// </summary>
    /// <param name="detail">Description of the refusal.</param>
    private static IResult UiConfigInvalidError(string detail) =>
        Results.Problem(
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest,
            title: OidcErrorCodes.UiConfigInvalid);

    /// <summary>
    /// Builds the <c>login_required</c> answer to a <c>prompt=none</c> request: a forbid of the server
    /// scheme, which OpenIddict returns to the client's <c>redirect_uri</c> in the response mode of the
    /// request, with its <c>state</c> and <c>iss</c>.
    /// </summary>
    /// <returns>The error answer.</returns>
    private static IResult LoginRequiredError() =>
        Results.Forbid(
            properties: new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.LoginRequired,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = LoginRequiredDescription
            }),
            authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    /// <summary>
    /// Builds a 400 no_channel_for_required_phone response (SPEC-041 L48): the phone number is required and
    /// no channel of the request can provide it. The detail names no claim value.
    /// </summary>
    /// <param name="detail">Description of the refusal.</param>
    /// <returns>The problem response.</returns>
    private static IResult NoChannelForRequiredPhoneError(string detail) =>
        Results.Problem(
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest,
            title: OidcErrorCodes.NoChannelForRequiredPhone);
}
