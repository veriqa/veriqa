// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.AuthServer.Configuration.Enums;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// Settings for a single OIDC client.
/// </summary>
public sealed class OidcClientOptions
{
    /// <summary>
    /// Client identifier (client_id).
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// Client secret (client_secret). Null for public clients.
    /// </summary>
    public string? ClientSecret { get; set; }

    /// <summary>
    /// Application type of the client — one of <c>OpenIddictConstants.ApplicationTypes</c>
    /// (<c>native</c> or <c>web</c>, case-sensitive). Null or empty — the entry states no type, and
    /// redirect URIs are compared exactly.
    /// <para>
    /// <c>native</c> is meant for an application installed on the user's device that signs in through the
    /// system browser (RFC 8252). It opens one relaxation, applied by OpenIddict: a loopback redirect URI
    /// registered WITHOUT a port (<c>http://127.0.0.1/cb</c>) matches a request with any port
    /// (RFC 8252 §7.3), so the application may listen on whatever port the operating system hands it. The
    /// default port of the scheme (<c>http://127.0.0.1:80/cb</c>) counts as no port. The rest of the URI is
    /// still compared exactly, and so are a loopback URI registered with any other port and redirect URIs
    /// of any other form.
    /// </para>
    /// <para>
    /// A native client must be public: a secret shipped inside an installed application is not a secret
    /// (RFC 8252 §8.4, §8.5). An entry stating <c>native</c> together with <see cref="ClientSecret"/>, like an
    /// entry stating an unknown type, is refused, and its client is unavailable.
    /// </para>
    /// </summary>
    public string? ApplicationType { get; set; }

    /// <summary>
    /// Client display name.
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Allowed redirect URIs.
    /// </summary>
    public IReadOnlyList<string> AllowedRedirectUris { get; set; } = [];

    /// <summary>
    /// Allowed scopes.
    /// </summary>
    public IReadOnlyList<string> AllowedScopes { get; set; } = [];

    /// <summary>
    /// Allow issuing refresh tokens.
    /// </summary>
    public bool AllowRefreshTokens { get; set; }

    /// <summary>
    /// Allow the OAuth 2.0 Client Credentials Grant (RFC 6749 §4.4) for this client — the
    /// authentication of the server-to-server confirmation entry (SPEC-039 R2). Default: disabled, so
    /// a deployment opens the entry by a deliberate act rather than by upgrading.
    /// <para>
    /// A client stating it must be confidential: the grant proves the client by its secret alone, so a
    /// public client would let anyone holding the client identifier act as the application. The
    /// requirement is a rule of the entry, not a silent downgrade.
    /// </para>
    /// <para>
    /// Such a client needs neither a redirect URI nor an OIDC scope — it never drives a browser — so
    /// the two rules demanding them are narrowed for it. Everything else about the entry stays as it
    /// was for every other client.
    /// </para>
    /// </summary>
    public bool AllowClientCredentials { get; set; }

    /// <summary>
    /// Allow the confirmation token grant for this client (SPEC-039 R50, C51): once a confirmation
    /// transaction this client created has ended as confirmed, the client exchanges its identifier a
    /// single time for the identity token of the confirming party. Default: disabled.
    /// <para>
    /// This is the integrator's permission, not the relying party's: nothing in a request widens what
    /// is disclosed. The claims are bounded by <see cref="AllowedScopes"/> of this same entry, and the
    /// subject is the channel identity of the person who confirmed (SPEC-039 N96) — or, when the client
    /// has subject pseudonyms enabled, the pseudonym this client receives at sign-in (SPEC-046 R1).
    /// </para>
    /// <para>
    /// The flag requires <see cref="AllowClientCredentials"/> — only a client credentials client
    /// creates the transaction the grant redeems — and <c>openid</c> in <see cref="AllowedScopes"/>,
    /// without which no identity token can be issued. Either gap refuses the entry, and its client is
    /// unavailable.
    /// </para>
    /// </summary>
    public bool AllowConfirmationTokenGrant { get; set; }

    /// <summary>
    /// Allow the Device Authorization Grant (RFC 8628) for this client: a device without a browser of its
    /// own — a TV, a console, a terminal — shows a QR code and a short code, the person signs in on a phone,
    /// and the device receives the tokens by polling. Default: disabled.
    /// <para>
    /// The grant involves no redirect, so an entry stating it may leave <see cref="AllowedRedirectUris"/>
    /// empty; <see cref="AllowedScopes"/> is still required. The flag does not close the authorization code
    /// flow: an entry with both the flag and redirect URIs may use either.
    /// </para>
    /// <para>
    /// A client installed on the device has nowhere to keep a secret and is usually public, but a
    /// confidential client may hold the grant as well.
    /// </para>
    /// </summary>
    public bool AllowDeviceAuthorization { get; set; }

    /// <summary>
    /// Allow this client to call the token introspection endpoint (RFC 7662). Default: disabled.
    /// <para>
    /// The introspection response names the subject and the client of ANY token the caller presents,
    /// not only of tokens issued to that caller: the issued tokens carry no audience, so OpenIddict has
    /// no authorized party to restrict the answer to. The permission is therefore meant only for the
    /// integrator's own confidential clients. A client stating it must have a secret — a public client
    /// cannot authenticate to the endpoint — and a public entry stating it is refused, its client unavailable.
    /// </para>
    /// </summary>
    public bool AllowIntrospection { get; set; }

    /// <summary>
    /// Allow this client to call the token revocation endpoint (RFC 7009) — for example, to revoke its refresh
    /// token when the user signs out. Default: disabled. The flag has effect only while the endpoint itself is
    /// enabled (<see cref="OidcServerOptions.EnableRevocation"/>).
    /// <para>
    /// A public client may state it as well: RFC 7009 lets a public client revoke its own tokens without a
    /// secret. OpenIddict accepts a refresh token only from the client it was issued to; an access token
    /// issued without an audience it revokes for any permitted client that presents the token's value.
    /// </para>
    /// </summary>
    public bool AllowRevocation { get; set; }

    /// <summary>
    /// Allow this client to delete the collected claims of a subject through
    /// <c>DELETE /api/collected-claims</c> (SPEC-041 C82, N87). Default: disabled.
    /// <para>
    /// The right is a deletion of personal data of any subject of the tenant the client belongs to, so it is
    /// granted to one client of the integrator explicitly, and the endpoint applies no rate limit of its own.
    /// The flag requires <see cref="AllowClientCredentials"/> — the endpoint accepts only a client credentials
    /// token — and the gap refuses the entry, leaving its client unavailable.
    /// </para>
    /// </summary>
    public bool AllowCollectedClaimsDeletion { get; set; }

    /// <summary>
    /// Tenant this application belongs to. Null or blank — the entry states no tenant, and the
    /// transaction is created without one, which is what a self-hosted installation with a single
    /// tenant means. The shipped <see cref="Veriqa.Core.TransactionEngine.Services.IClientTenantResolver"/>
    /// reads it once per request on these HTTP paths: the sign-in (the authorization endpoint and the
    /// device authorization) stores it on the transaction's OIDC context, the confirmation transaction
    /// endpoint on the transaction's request context, and the token endpoint reads it at every exchange of
    /// a code or a refresh token. The form-post response carrying a code takes it from the transaction; one
    /// carrying an error, which never had a transaction, reads it again for branding. Readers of a
    /// transaction take it from the transaction, not from configuration.
    /// <para>
    /// The field states a fact about a client and nothing more: it is not a tenant catalog and
    /// carries no isolation. Isolation is provided by <c>client_id</c>, which sits above the tenant,
    /// so an installation cannot reach another tenant through it by construction. What the tenant
    /// buys is the level at which tenant-scoped configuration keys resolve.
    /// </para>
    /// <para>
    /// It stays whatever a later tenant model does. An installation that comes to derive the tenant
    /// some other way keeps this entry as the compatibility answer, and a deployment that never
    /// states it is unaffected either way.
    /// </para>
    /// </summary>
    public string? TenantId { get; set; }

    /// <summary>
    /// Default UI configuration.
    /// </summary>
    public string? DefaultUiConfig { get; set; }

    /// <summary>
    /// Allowed UI configurations.
    /// </summary>
    public IReadOnlyList<string>? AllowedUiConfigs { get; set; }

    /// <summary>
    /// Per-application set of displayed initiator context fields (SPEC-017 ICC-081).
    /// Null — tenant/core default (global InitiatorContextOptions.DisplayFields). Resolved
    /// through the shared resolver (narrowing: an application may only narrow the top-level set).
    /// </summary>
    public IReadOnlyList<string>? InitiatorContextDisplayFields { get; set; }

    /// <summary>
    /// Per-application flag for displaying the initiator context in the confirmation.
    /// Null — tenant/core default. Controls specifically the DISPLAY of the context in the confirmation,
    /// not snapshot collection (collection is governed globally, decision No. 8).
    /// </summary>
    public bool? InitiatorContextEnabled { get; set; }

    /// <summary>
    /// Per-application value of the bot-rejection policy (CFG-222, TransactionEngine.RejectBots).
    /// Null — the level is not set (tenant/core default applies). A relaxation (false) takes effect only
    /// when the tenant/core gate <c>TransactionEngineOptions.RejectBotsAllowApplicationOverride</c> is open;
    /// otherwise the resolver keeps the stricter upper-level value (protective ceiling, CFG-212).
    /// </summary>
    public bool? RejectBots { get; set; }

    /// <summary>
    /// Per-application requirement of the phone_number claim (SPEC-041 C30, key
    /// <c>ScopesClaims.RequirePhone</c>). Null — the level is not set. The application may only make the
    /// requirement stricter: <c>false</c> does not lift a requirement a level above states (protective
    /// ceiling).
    /// </summary>
    public bool? RequirePhone { get; set; }

    /// <summary>
    /// Per-application requirement of the email claim — the same rule as <see cref="RequirePhone"/>
    /// (key <c>ScopesClaims.RequireEmail</c>).
    /// </summary>
    public bool? RequireEmail { get; set; }

    /// <summary>
    /// Per-application requirement levels of claims, keyed by the claim name (SPEC-041 C30, key
    /// <c>ScopesClaims.ClaimLevel</c>). Null — the application raises nothing. The application may only
    /// RAISE the level the catalog row states: the levels are combined by seniority, so a lower value
    /// here changes nothing. A level above <c>IfAvailable</c> on a claim without a completion path
    /// refuses the entry, and its client is unavailable (SPEC-041 L92).
    /// </summary>
    public IReadOnlyDictionary<string, ClaimRequirementLevel>? ClaimLevels { get; set; }

    /// <summary>
    /// Per-application switch of the claims completion form of Veriqa (SPEC-041 C34, key
    /// <c>ClaimCompletion.FormEnabled</c>). Null — the level is not set, the core value applies. The
    /// application overrides freely: a relying party with a profile completion form of its own turns
    /// the form of Veriqa off with <c>false</c>, and every missing claim but <c>phone_number</c> and
    /// <c>email</c> then stops blocking the sign-in (SPEC-041 R16).
    /// </summary>
    public bool? ClaimCompletionFormEnabled { get; set; }

    /// <summary>
    /// Per-application surface of the claims completion form (SPEC-041 C34, L53, key
    /// <c>ClaimCompletion.FormSurface</c>). Null — the level is not set, the core value applies. The
    /// application overrides freely: where the user fills the form is the integrator's choice.
    /// </summary>
    public ClaimFormSurface? ClaimCompletionFormSurface { get; set; }

    /// <summary>
    /// Per-application login confirmation surface (CFG-042: the key is declared at the core, tenant and
    /// application levels, with no user step and no gate) for every channel that has no entry in
    /// <see cref="LoginConfirmationModeByChannel"/> (<c>LoginConfirmationModeByChannel:{channel}</c> of
    /// the same client entry). Null — the level is not set, the tenant or core
    /// value applies. The application
    /// overrides freely: unlike <see cref="RejectBots"/> this key has no protective ceiling — the
    /// surface is the deploying party's policy, and the clamp that can still change it is the channel
    /// routing of CFG-049a, not a level above. The level outranks the channel (CFG-238): stated alone,
    /// this member decides the surface of every channel, whatever per-channel map the tenant or the core
    /// level carries.
    /// <para>
    /// This is NOT reachable through <c>ui_config</c>: the client-selectable surface must not carry
    /// the confirmation policy (CFG-049), so the value comes from the client's own configuration entry.
    /// </para>
    /// </summary>
    public LoginConfirmationMode? LoginConfirmationMode { get; set; }

    /// <summary>
    /// Per-application, per-channel overrides of <see cref="LoginConfirmationMode"/>, keyed by channel
    /// type: for example <c>LoginConfirmationModeByChannel:telegram = InChannel</c> asks the question of a
    /// Telegram sign-in in the chat while every other channel of the application keeps
    /// <see cref="LoginConfirmationMode"/> (CFG-237). Null — the level states no per-channel mode. The
    /// record of a tenant states the same member under the same name. Like the plain member, it is not
    /// reachable through <c>ui_config</c> (CFG-049).
    /// </summary>
    public IReadOnlyDictionary<string, LoginConfirmationMode>? LoginConfirmationModeByChannel { get; set; }

    /// <summary>
    /// Per-application set of enabled compatibility quirk keys — named relaxations of the request form
    /// (the closed registry is <c>ClientCompatibilityQuirks</c>). Null — the level is not set, so the
    /// effective set is the empty core-level one. Enabling is two-step: a quirk listed here takes effect
    /// only when the deployment gate
    /// <see cref="OidcClientsOptions.CompatibilityQuirksAllowApplicationOverride"/> is open — otherwise
    /// the resolver intersects this set with the empty core set and the relaxation does not apply
    /// (protective ceiling). The flag lives in the client configuration rather than in the OpenIddict
    /// entity Properties: clients are seeded from configuration on every start, so Properties would be
    /// overwritten each time.
    /// </summary>
    public IReadOnlyList<string>? CompatibilityQuirks { get; set; }

    /// <summary>
    /// Compatibility profile of this application — a name from the closed registry
    /// <c>ClientCompatibilityProfiles</c>, addressed by the engine-and-plugin pair the integrator runs
    /// (for example <c>wordpress-openid-connect-generic</c>). The post-configure step expands it into
    /// the quirk keys it holds and unions them with <see cref="CompatibilityQuirks"/>, so a profile is
    /// a shorthand and not a second mechanism: the resulting keys pass the same validation, the same
    /// deployment gate and the same protective ceiling as keys written out by hand. Null or blank —
    /// no profile; an unknown name refuses the entry with the list of allowed names, exactly as an
    /// unknown quirk key does, and the client is unavailable.
    /// </summary>
    public string? CompatibilityProfile { get; set; }

    // The sign-in page settings an entry may state — the logo, the primary color and their themed
    // maps, the custom stylesheet and script with their SRI hashes, the QR section — carry NO property
    // here (SPEC-012 §10.6). Their keys state the address of this level themselves and are read inside
    // the entry by path, so the shape of the entry does not grow a member per setting and the names an
    // already deployed installation writes stay exactly what they were.
}
