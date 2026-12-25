// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation;
using OpenIddict.Validation.AspNetCore;

using Veriqa.Core.AuthServer.Compatibility;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Configuration.Resolution;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.Data;
using Veriqa.Core.AuthServer.DeviceAuthorization;
using Veriqa.Core.AuthServer.Infrastructure;
using Veriqa.Core.Contracts;
using Veriqa.Core.Configuration;

namespace Veriqa.Core.AuthServer.DependencyInjection;

/// <summary>
/// Extensions for registering OpenIddict Core, Server, and Validation.
/// </summary>
internal static class VeriqaOpenIddictServerExtensions
{
    /// <summary>
    /// Separator the route constants of <see cref="OidcEndpoints"/> start with.
    /// </summary>
    private const char RoutePathSeparator = '/';

    /// <summary>
    /// The product's own set of scopes, in the order it is registered — what a deployment without a
    /// catalog of scopes serves (SPEC-041 R2: bit for bit what it served before the catalog existed).
    /// <list type="bullet">
    /// <item><c>email</c> gates the email/email_verified claims (OIDC Core §5.4);</item>
    /// <item><c>channel</c> gates the channel_type/channel_user_id claims (SPEC-003 CA-024) — without the
    /// registration a client requesting it gets invalid_scope;</item>
    /// <item><c>avatar</c> gates the picture claim (SPEC-002 §5.3); advertised in scopes_supported so a
    /// relying party can discover that the avatar is requested by scope.</item>
    /// </list>
    /// </summary>
    private static readonly string[] ProductScopes =
    [
        OpenIddictConstants.Scopes.OpenId,
        OpenIddictConstants.Scopes.Profile,
        OpenIddictConstants.Scopes.Email,
        OpenIddictConstants.Scopes.Phone,
        OpenIddictConstants.Scopes.OfflineAccess,
        VeriqaScopes.Channel,
        VeriqaScopes.Avatar
    ];

    /// <summary>
    /// Registers OpenIddict with Authorization Code Flow, Refresh Token Flow, Device Authorization Grant,
    /// PKCE, scopes, token endpoints, and certificate settings.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="environment">Host environment (used to select certificates).</param>
    /// <returns>Service collection for chaining.</returns>
    internal static IServiceCollection AddVeriqaOpenIddictServer(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        // The method registers the full OpenIddict stack

        // Read the server settings
        var serverOptions = configuration
            .GetSection(OidcServerOptions.SectionName)
            .Get<OidcServerOptions>() ?? new OidcServerOptions();

        // The core catalog of scopes and claims (SPEC-041 R2) — read here for the same reason the
        // server settings are: the registration of scopes happens once, before the container exists.
        // Only the list is bound: a flag of the section the binder cannot convert must stop the host in
        // the validation of the options, with its address, and not here.
        IReadOnlyList<ScopeDefinition> scopeCatalog = configuration
            .GetSection(ScopesClaimsOptions.SectionName + ":" + nameof(ScopesClaimsOptions.Scopes))
            .Get<List<ScopeDefinition>>() ?? [];

        // Re-leveling of token settings (CFG-220/224): the value comes from the declared key, not from
        // a direct serverOptions.X read scattered over the callback.
        // LIMITATION: the OpenIddict server is configured ONCE, by a SYNCHRONOUS callback that runs
        // before the DI container exists, so only the Core level is available here — and it is pure
        // memory, which is why it can be read without awaiting anything (see ConfigCoreValues).
        // A per-tenant/per-app override of these global settings at startup is unattainable (global
        // server configuration) — it requires multi-tenant OpenIddict, which is not supported.
        // For self-hosted (N=1) this is the core value 1:1.
        var startupCore = ConfigCoreValues.Declare(core =>
        {
            core.RegisterCore(AuthServerConfigKeys.AccessTokenLifetimeSeconds, () => serverOptions.AccessTokenLifetimeSeconds);
            core.RegisterCore(AuthServerConfigKeys.RefreshTokenLifetimeSeconds, () => serverOptions.RefreshTokenLifetimeSeconds);
            core.RegisterCore(AuthServerConfigKeys.AuthorizationCodeLifetimeSeconds, () => serverOptions.AuthorizationCodeLifetimeSeconds);
            core.RegisterCore(AuthServerConfigKeys.EnableRefreshTokenRotation, () => serverOptions.EnableRefreshTokenRotation);
            core.RegisterCore(AuthServerConfigKeys.EnableRevocation, () => serverOptions.EnableRevocation);
            core.RegisterCore(AuthServerConfigKeys.EnablePushedAuthorization, () => serverOptions.EnablePushedAuthorization);
            core.RegisterCore(AuthServerConfigKeys.Issuer, () => serverOptions.Issuer);
            core.RegisterCore(AuthServerConfigKeys.TrustedBackchannelNetworks, () => serverOptions.TrustedBackchannelNetworks);
            core.RegisterCore(ScopesClaimsConfigKeys.ScopeCatalog, () => scopeCatalog);
        });

        var accessTokenLifetimeSeconds = startupCore.Read(AuthServerConfigKeys.AccessTokenLifetimeSeconds);
        var refreshTokenLifetimeSeconds = startupCore.Read(AuthServerConfigKeys.RefreshTokenLifetimeSeconds);
        var authorizationCodeLifetimeSeconds = startupCore.Read(AuthServerConfigKeys.AuthorizationCodeLifetimeSeconds);
        var enableRefreshTokenRotation = startupCore.Read(AuthServerConfigKeys.EnableRefreshTokenRotation);
        var enableRevocation = startupCore.Read(AuthServerConfigKeys.EnableRevocation);
        var enablePushedAuthorization = startupCore.Read(AuthServerConfigKeys.EnablePushedAuthorization);
        var issuer = startupCore.Read(AuthServerConfigKeys.Issuer);
        var trustedBackchannelNetworks = startupCore.Read(AuthServerConfigKeys.TrustedBackchannelNetworks);

        // Parsed once and shared by the transport rule of the OIDC endpoints and that of the server APIs.
        var trustedNetworks = TrustedNetworkSet.Parse(trustedBackchannelNetworks);

        // A catalog outside the domain of its key reads as no value; the startup validation stops such a
        // host with the address of every broken rule, and until then the product's own set is registered.
        var scopesToRegister = ScopesToRegister(startupCore.Read(ScopesClaimsConfigKeys.ScopeCatalog) ?? []);

        // The entries of the clients section as the two rules on a removed or broken client below, the
        // seeding of the store and the deletion of a removed client's record read them (SPEC-002 §8.3).
        // Handed the configuration instance the entries are bound from — the one the integrator supplied —
        // rather than whatever the container resolves for IConfiguration. Singleton: it holds the accessor
        // of the clients snapshot.
        services.AddSingleton(provider => new ConfiguredClientEntries(
            configuration,
            provider.GetRequiredService<OidcClientsOptionsAccessor>(),
            provider.GetRequiredService<ConfigSnapshotEffect>()));

        services.AddOpenIddict()
            .AddCore(options =>
            {
                // EF Core store for OpenIddict
                options.UseEntityFrameworkCore()
                       .UseDbContext<OpenIddictDbContext>();
            })
            .AddServer(options =>
            {
                // Authorization Code Flow + Refresh Token Flow
                options.AllowAuthorizationCodeFlow();
                options.AllowRefreshTokenFlow();

                // Client Credentials Grant (RFC 6749 §4.4) — the authentication of the
                // server-to-server confirmation entry (SPEC-039 R2). Enabling it server-wide opens
                // nothing on its own: a token is issued only to a confidential client whose own entry
                // was granted the matching permission (ClientSeeder.BuildDescriptor), and the entry
                // ships disabled.
                options.AllowClientCredentialsFlow();

                // Confirmation token grant (SPEC-039 C51) — an extension grant (RFC 6749 §4.5)
                // exchanging a completed confirmation transaction for the identity token of the
                // confirming party. Enabled server-wide for the same reason as the grant above: only a
                // client whose entry states AllowConfirmationTokenGrant holds the permission
                // (ClientSeeder.BuildDescriptor), and the entry ships disabled.
                options.AllowCustomFlow(ConfirmationTokenGrant.GrantType);

                // Device Authorization Grant (RFC 8628) — the sign-in of a device that has no browser of
                // its own. Enabled server-wide for the same reason as the grants above: only a client whose
                // entry states AllowDeviceAuthorization holds the permissions (ClientSeeder.BuildDescriptor),
                // and the flag is off by default.
                options.AllowDeviceAuthorizationFlow();

                // The sign-in transaction of the device is created by the device authorization request, and
                // its outcome is carried over to the device code by the poll of the token endpoint: right
                // before the built-in handler that reads the status of the code and answers the device.
                options.AddEventHandler<OpenIddictServerEvents.HandleDeviceAuthorizationRequestContext>(builder =>
                    builder.UseScopedHandler<DeviceAuthorizationRequestHandler>());

                options.AddEventHandler<OpenIddictServerEvents.ValidateTokenContext>(builder =>
                    builder.AddFilter<OpenIddictServerHandlerFilters.RequireDegradedModeDisabled>()
                           .AddFilter<OpenIddictServerHandlerFilters.RequireTokenStorageEnabled>()
                           .AddFilter<OpenIddictServerHandlerFilters.RequireTokenIdResolved>()
                           .UseScopedHandler<DeviceCodeOutcomeHandler>()
                           .SetOrder(OpenIddictServerHandlers.Protection
                               .ValidateTokenEntry.Descriptor.Order - 1));

                // A client removed from the Clients section is refused at once, while its record is still in
                // the store (SPEC-002 §8.3). The order places the rule right after the built-in check that
                // the client exists, before its secret and the tokens of the request are looked at.
                options.AddEventHandler<OpenIddictServerEvents.ProcessAuthenticationContext>(builder =>
                    builder.AddFilter<OpenIddictServerHandlerFilters.RequireDegradedModeDisabled>()
                           .UseScopedHandler<RemovedClientRequestHandler>()
                           .SetOrder(OpenIddictServerHandlers.ValidateClientId.Descriptor.Order + 1));

                // PKCE is mandatory for public clients (SPEC-002 §10.2). The requirement lives in the
                // server pipeline and reads the CLIENT TYPE of the application record, so it holds for
                // every public client, including one an integrator registers through
                // IOpenIddictApplicationManager without any per-record requirement. The server-wide
                // RequireProofKeyForCodeExchange() is not used: it would demand PKCE from confidential
                // clients too, which the spec leaves optional. For them PKCE is still recommended — a
                // client secret does not protect against a substituted authorization code — and an
                // integrator can demand it per record with Requirements.Features.ProofKeyForCodeExchange,
                // which OpenIddict's own handler keeps enforcing.
                // The order places the rule right after that built-in handler, once the client identifier,
                // redirect URI and permissions have been validated.
                options.AddEventHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(builder =>
                    builder.AddFilter<OpenIddictServerHandlerFilters.RequireDegradedModeDisabled>()
                           .UseScopedHandler<PublicClientProofKeyRequirementHandler>()
                           .SetOrder(OpenIddictServerHandlers.Authentication
                               .ValidateProofKeyForCodeExchangeRequirement.Descriptor.Order + 1));

                // Only S256 is accepted: plain offers no protection, because a code challenge equal
                // to its verifier is disclosed by the authorization request itself (SPEC-002 §10.2).
                options.Configure(openIddictServerOptions =>
                    openIddictServerOptions.CodeChallengeMethods.Remove(OpenIddictConstants.CodeChallengeMethods.Plain));

                // Register the supported scopes — the core catalog, or the product's own set without one
                // (see ScopesToRegister). OpenIddict builds scopes_supported of discovery from this.
                options.RegisterScopes(scopesToRegister);

                // picture in claims_supported: together with the avatar scope it is the signal to the
                // relying party that the avatar exists and is read from userinfo.
                options.RegisterClaims(OpenIddictConstants.Claims.Picture);

                // Endpoint configuration. The introspection endpoint (RFC 7662) is answered by OpenIddict
                // itself and only to a client holding the introspection permission (ClientSeeder).
                // The addresses are handed over relative to the base address of the request (see
                // RelativeToBaseAddress), so a deployment under a path base keeps it in every one of them.
                options.SetAuthorizationEndpointUris(RelativeToBaseAddress(OidcEndpoints.Authorize))
                       .SetTokenEndpointUris(RelativeToBaseAddress(OidcEndpoints.Token))
                       .SetUserInfoEndpointUris(RelativeToBaseAddress(OidcEndpoints.UserInfo))
                       .SetIntrospectionEndpointUris(RelativeToBaseAddress(OidcEndpoints.Introspect))
                       .SetDeviceAuthorizationEndpointUris(RelativeToBaseAddress(OidcEndpoints.DeviceAuthorization))
                       .SetEndUserVerificationEndpointUris(RelativeToBaseAddress(OidcEndpoints.DeviceVerification));

                // Reference tokens, unconditionally: the access and refresh tokens a relying party
                // receives are opaque identifiers, and their payload stays in the OpenIddict token store.
                // The access token may carry an image (the picture claim), which must not end up in a
                // client-side store such as an authentication cookie. The local validation below enables
                // the token entry validation by itself; the identity token is not affected.
                options.UseReferenceAccessTokens()
                       .UseReferenceRefreshTokens();

                // Revocation Endpoint (RFC 7009). The value is read via the resolver.
                if (enableRevocation)
                {
                    options.SetRevocationEndpointUris(RelativeToBaseAddress(OidcEndpoints.Revoke));
                }

                // Pushed authorization request endpoint (RFC 9126), off by default: the OpenID Connect
                // handler of ASP.NET Core pushes the request by itself once discovery announces the
                // endpoint, so announcing it is the integrator's decision. Enabled, it is answered by
                // OpenIddict itself (no passthrough), pushing stays optional, and ClientSeeder grants the
                // permission of the endpoint to every configured client.
                if (enablePushedAuthorization)
                {
                    options.SetPushedAuthorizationEndpointUris(RelativeToBaseAddress(OidcEndpoints.PushedAuthorization));
                }

                // Token lifetimes — via the resolver (CFG-220, tenant ceiling → application stricter)
                options.SetAccessTokenLifetime(
                    TimeSpan.FromSeconds(accessTokenLifetimeSeconds));
                options.SetRefreshTokenLifetime(
                    TimeSpan.FromSeconds(refreshTokenLifetimeSeconds));
                options.SetAuthorizationCodeLifetime(
                    TimeSpan.FromSeconds(authorizationCodeLifetimeSeconds));

                // Refresh token rotation — enabled by default in OpenIddict.
                // If the configuration explicitly disables it — turn it off (value via the resolver).
                if (!enableRefreshTokenRotation)
                {
                    options.DisableRollingRefreshTokens();
                }

                // Explicit Issuer via the resolver (CFG-224, tenant level)
                if (!string.IsNullOrEmpty(issuer))
                {
                    options.SetIssuer(new Uri(issuer));
                }

                // Signing and encryption certificates
                if (environment.IsDevelopment())
                {
                    // Dev certificates are only acceptable in Development
                    options.AddDevelopmentEncryptionCertificate()
                           .AddDevelopmentSigningCertificate();
                }
                else
                {
                    // Production: load X.509 certificates from PFX files
                    options.AddSigningCertificate(serverOptions.LoadSigningCertificate());
                    options.AddEncryptionCertificate(serverOptions.LoadEncryptionCertificate());
                }

                // Client compatibility quirks: the extraction-stage handler is registered
                // UNCONDITIONALLY — whether a relaxation applies is decided at runtime from the effective
                // quirk set of the calling client, and a conditional registration would move that decision
                // to startup where the client is not yet known. The order puts the handler after the
                // ASP.NET Core extraction handlers (Basic credentials parsing included), so ClientId is
                // already available.
                options.AddEventHandler<OpenIddictServerEvents.ExtractTokenRequestContext>(builder =>
                    builder.UseSingletonHandler<DropScopeOnCodeExchangeHandler>()
                           .SetOrder(int.MaxValue - 100_000));

                // The resource quirk covers BOTH extraction events: RFC 8707 §2 defines the parameter
                // for the authorization request and the token request alike, and a client carrying a
                // foreign provider's dialect sends it wherever that provider took it. Registered
                // unconditionally and ordered exactly like the quirk above, for the same reasons.
                options.AddEventHandler<OpenIddictServerEvents.ExtractAuthorizationRequestContext>(builder =>
                    builder.UseSingletonHandler<DropResourceParameterHandler>()
                           .SetOrder(int.MaxValue - 100_000));

                options.AddEventHandler<OpenIddictServerEvents.ExtractTokenRequestContext>(builder =>
                    builder.UseSingletonHandler<DropResourceParameterHandler>()
                           .SetOrder(int.MaxValue - 100_000));

                // form_post response mode: the page OpenIddict ships holds an inline script without a
                // nonce, which our content security policy refuses — and <noscript> does not cover for
                // it, because that fallback shows only when scripts are DISABLED, not when one is
                // blocked by policy. The shipped handler is removed and ours takes its place at the
                // very same order, so query and fragment keep being answered by OpenIddict untouched.
                options.RemoveEventHandler(
                    OpenIddictServerAspNetCoreHandlers.Authentication.ProcessFormPostResponse.Descriptor);

                options.AddEventHandler<OpenIddictServerEvents.ApplyAuthorizationResponseContext>(builder =>
                    builder.UseSingletonHandler<FormPostResponseHandler>()
                           .SetOrder(OpenIddictServerAspNetCoreHandlers.Authentication
                               .ProcessFormPostResponse.Descriptor.Order));

                // HTTP from the trusted back-channel networks (SPEC-002 §12.1): OpenIddict can only switch its
                // transport requirement off for every endpoint at once, so its handler is replaced, at the same
                // order and with the same filters, by one that relaxes it for the server-to-server endpoints
                // only; discovery then states the browser endpoint from the Issuer. Registered only with the
                // list set: without it the pipeline stays exactly the one OpenIddict ships.
                if (trustedBackchannelNetworks.Count > 0)
                {
                    options.RemoveEventHandler(
                        OpenIddictServerAspNetCoreHandlers.ValidateTransportSecurityRequirement.Descriptor);

                    options.AddEventHandler<OpenIddictServerEvents.ProcessRequestContext>(builder =>
                        builder.AddFilter<OpenIddictServerAspNetCoreHandlerFilters.RequireHttpRequest>()
                               .AddFilter<OpenIddictServerAspNetCoreHandlerFilters.RequireTransportSecurityRequirementEnabled>()
                               .UseSingletonHandler(new TrustedNetworkTransportSecurityHandler(trustedNetworks))
                               .SetOrder(OpenIddictServerAspNetCoreHandlers
                                   .ValidateTransportSecurityRequirement.Descriptor.Order));

                    options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(builder =>
                        builder.UseSingletonHandler<IssuerAuthorizationEndpointHandler>()
                               .SetOrder(OpenIddictServerHandlers.Discovery.AttachIssuer.Descriptor.Order + 1));
                }

                // ASP.NET Core integration with passthrough for manual handling
                options.UseAspNetCore()
                       .EnableAuthorizationEndpointPassthrough()
                       .EnableTokenEndpointPassthrough()
                       .EnableUserInfoEndpointPassthrough()
                       .EnableEndUserVerificationEndpointPassthrough();
                // The revocation, introspection, pushed authorization and device authorization endpoints are
                // handled by OpenIddict itself (no passthrough)
            })
            .AddValidation(options =>
            {
                // Local token validation
                options.UseLocalServer();
                options.UseAspNetCore();

                // Transport of the server APIs of the core (SPEC-002 §12.1): HTTPS, or HTTP from a trusted
                // back-channel network, checked right before the access token is read — so a request over
                // HTTP is refused on its transport with or without a token, and — in the pipeline of
                // UseVeriqaAuthServer, which authenticates before the rate limiter — before the rate limiter.
                // Registered UNCONDITIONALLY: without the list the same handler keeps the APIs HTTPS-only.
                // It touches only the endpoints marked as server APIs of the core.
                options.AddEventHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>(builder =>
                    builder.AddFilter<OpenIddictValidationAspNetCoreHandlerFilters.RequireHttpRequest>()
                           .UseSingletonHandler(provider => new ServerApiTransportSecurityHandler(
                               trustedNetworks,
                               provider.GetRequiredService<IOptionsMonitor<OpenIddictServerAspNetCoreOptions>>()))
                           .SetOrder(OpenIddictValidationAspNetCoreHandlers
                               .ExtractAccessTokenFromAuthorizationHeader.Descriptor.Order - 1));

                // The same rule on a removed client for the tokens it calls the server APIs with
                // (SPEC-002 §8.3), so that a confirmation is refused at once as a sign-in is. Right after
                // the token is validated, when the client it represents is known.
                options.AddEventHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>(builder =>
                    builder.UseScopedHandler<RemovedClientAccessTokenHandler>()
                           .SetOrder(OpenIddictValidationHandlers.ValidateAccessToken.Descriptor.Order + 1));
            });

        return services;
    }

    /// <summary>
    /// Turns a route constant into the form OpenIddict resolves against the base address of the request —
    /// scheme, host and <c>Request.PathBase</c>. An address with a leading separator is resolved from the
    /// root of the host instead and loses the path base, both in the discovery document and when the
    /// incoming request is matched to an endpoint. With an empty path base the two forms give the same
    /// address, which is why a deployment at the root of the host is not affected.
    /// </summary>
    /// <param name="routePath">Route constant, starting with the separator.</param>
    /// <returns>The same path without the leading separator.</returns>
    private static string RelativeToBaseAddress(string routePath) => routePath.TrimStart(RoutePathSeparator);

    /// <summary>
    /// Scopes the OpenIddict server registers (SPEC-041 R2): the product's own set when the catalog is
    /// empty, otherwise the scopes of the catalog in its order — the catalog replaces the product's set
    /// as a whole. <c>openid</c> is registered in either case (SPEC-012 CFG-065), first when the
    /// catalog does not name it.
    /// </summary>
    /// <param name="catalog">Core catalog of scopes and claims.</param>
    /// <returns>Scope names to register.</returns>
    private static string[] ScopesToRegister(IReadOnlyList<ScopeDefinition> catalog)
    {
        if (catalog.Count is 0)
        {
            return ProductScopes;
        }

        var names = catalog.Select(scope => scope.Name).ToList();

        if (!names.Contains(OpenIddictConstants.Scopes.OpenId, StringComparer.Ordinal))
        {
            names.Insert(0, OpenIddictConstants.Scopes.OpenId);
        }

        return [.. names];
    }
}
