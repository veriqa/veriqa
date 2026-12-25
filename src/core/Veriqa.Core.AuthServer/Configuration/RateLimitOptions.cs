// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.ChannelAdapter.Pipeline;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// Rate limiting settings (configuration section Veriqa:RateLimit).
/// SPEC-007 §6.1.
/// </summary>
/// <remarks>
/// Read a limit below as the budget of ONE BUCKET SHARED BY ALL CALLERS unless the member says whose
/// budget it is. The endpoint policies are registered by name and, except the ones named next, are not
/// partitioned, so their limit counts every request to the route together; the ones with a key of their
/// own — the channel webhooks (per tenant segment of the route), the two confirmation s2s surfaces (per
/// authenticated client) and the per-user authentication limiter — name that key in their own summary.
/// The core sets no per-IP key: that layer belongs to the edge of the deployment (SPEC-007 §6.1).
/// </remarks>
public sealed class RateLimitOptions
{
    /// <summary>
    /// Configuration section name.
    /// </summary>
    public const string SectionName = "Veriqa:RateLimit";

    /// <summary>
    /// Policy name for the authorize endpoint.
    /// </summary>
    public const string AuthorizePolicyName = "authorize";

    /// <summary>
    /// Policy name for SignalR connections.
    /// </summary>
    public const string SignalRPolicyName = "signalr";

    /// <summary>
    /// Policy name for webhook endpoints. Partitioned by the tenant segment of the route: each tenant gets
    /// the limit apart, and the route without a segment is a partition of its own. Up to
    /// <see cref="WebhookMaxPartitions"/> partitions; new segments beyond it share one overflow partition.
    /// </summary>
    public const string WebhookPolicyName = "webhook";

    /// <summary>
    /// Policy name for the Token Endpoint (POST /connect/token).
    /// </summary>
    public const string TokenPolicyName = "token";

    /// <summary>
    /// Policy name for the Callback Endpoint (GET /connect/authorize/callback).
    /// </summary>
    public const string CallbackPolicyName = "callback";

    /// <summary>
    /// Policy name for the Polling Endpoint (GET /api/transaction/{id}/status).
    /// SPEC-007 §5.4.
    /// </summary>
    public const string PollingPolicyName = "polling";

    /// <summary>
    /// Policy name for the Email Start Endpoint (POST /auth/email/start).
    /// Limits the magic link send rate to prevent spam.
    /// </summary>
    public const string EmailStartPolicyName = "email-start";

    /// <summary>
    /// Policy name for the sign-in routes of the web provider channels (their start, their address of
    /// return, and the answer and the press sent from their page; the page itself and the state its script
    /// reads are not limited). A bucket of its own and global, like the endpoint policies above: a sign-in
    /// through a web provider spending the budget of <see cref="EmailStartPolicyName"/> would stop the
    /// mails of the Email channel.
    /// </summary>
    public const string WebProviderPagesPolicyName = "web-provider-pages";

    /// <summary>
    /// Policy name for the pages the links of the Email mails open (the magic-link page and the page of a
    /// link of the claims-completion mail, with their confirmations). A bucket of its own and global: the
    /// request carries only the token of the link, and the limit is what keeps a stream of guessed tokens
    /// from reaching the store.
    /// </summary>
    public const string EmailLinkPagesPolicyName = "email-link-pages";

    /// <summary>
    /// Policy name for the server-to-server confirmation creation endpoint
    /// (POST /api/transaction/confirmation). Unlike every policy above, this one partitions by the
    /// AUTHENTICATED CLIENT rather than globally: the callers are relying parties, and one of them
    /// exhausting a shared budget would stop the others (SPEC-039 N33).
    /// </summary>
    public const string ConfirmationCreatePolicyName = "confirmation-create";

    /// <summary>
    /// Policy name for the authenticated result surface of a confirmation transaction
    /// (GET /api/transaction/{id}/result). Partitioned by the AUTHENTICATED CLIENT, the same key as
    /// the creation entry (SPEC-039 N33/N36) — and a budget of its own, so that reading results and
    /// creating transactions cannot exhaust each other.
    /// </summary>
    public const string ConfirmationResultPolicyName = "confirmation-result";

    /// <summary>
    /// Policy name for the BROWSER pages of the confirmation vertical: the entry page
    /// (GET /auth/transaction, SPEC-039 C15) and the page that asks the question together with its two
    /// answers (GET/POST /auth/transaction/confirm, SPEC-039 R37). One policy over both, because they
    /// are one path a user walks and a budget per page would describe neither of them.
    /// <para>
    /// Its own bucket rather than one of the endpoint policies above: those belong to the sign-in path,
    /// and confirmation traffic spending their budget would slow down signing in. Global like them —
    /// these routes are anonymous and browser-facing, so the authenticated client key of
    /// <see cref="ConfirmationCreatePolicyName"/> has nothing to read here.
    /// </para>
    /// </summary>
    public const string ConfirmationPagesPolicyName = "confirmation-pages";

    /// <summary>
    /// Policy name for the hop resolve endpoint (GET {HopPath}/{hop_token}, SPEC-025 HOP-061): the link a
    /// phone opens after scanning the QR code of a channel. A bucket of its own and global, like
    /// <see cref="ConfirmationPagesPolicyName"/>: the request carries nothing but an opaque token, and
    /// the transaction it names is known only once the token is decoded — which is what the limit
    /// protects. A limit by the address of the scanner belongs to the edge of the deployment; a key of
    /// "address + token" is not used, since every guessed token would open a fresh bucket.
    /// </summary>
    public const string HopResolvePolicyName = "hop-resolve";

    /// <summary>
    /// Policy name for the receiver of client signals of the launch page (POST {HopPath}/{hop_token},
    /// SPEC-025 HOP-061, HOP-066b). Its own bucket, apart from <see cref="HopResolvePolicyName"/>: an
    /// interstitial presentation costs up to two signals on top of the page itself, so a shared bucket would
    /// have to be sized by a multiplier that silently stops holding when the redirect style or the set of
    /// signals changes, and an exhausted budget of the receiver refuses signals only, never presentations.
    /// Global, with the same kind of key as the presentation: no address key and no "address + token" key.
    /// </summary>
    public const string HopSignalPolicyName = "hop-signal";

    /// <summary>
    /// Policy name for the device authorization endpoint (POST /connect/device, RFC 8628 §3.1): every
    /// accepted request creates a sign-in transaction, so it is limited the way <see cref="AuthorizePolicyName"/>
    /// limits the browser sign-in — one bucket for the whole instance, and a bucket of its own.
    /// <para>
    /// It is applied inside the OpenIddict pipeline and not by the rate limiting middleware: OpenIddict
    /// answers the request while the authentication middleware runs, before the rate limiter is reached.
    /// </para>
    /// </summary>
    public const string DeviceAuthorizationPolicyName = "device-authorization";

    /// <summary>
    /// Policy name for the verification address of a device sign-in (GET and POST /auth/device, RFC 8628
    /// §3.3). One bucket for the whole instance: the codes are short, and the limit is what keeps them from
    /// being guessed, so the form and the address carrying the code spend the same budget.
    /// </summary>
    public const string DeviceVerificationPolicyName = "device-verification";

    /// <summary>
    /// Message shown when the request limit is exceeded.
    /// </summary>
    public const string RateLimitExceededMessage = "Too many requests";

    /// <summary>
    /// RFC 6749 §5.2-compliant JSON error body for the Token Endpoint (Content-Type: application/json).
    /// Used in OnRejected when the endpoint-level rate limit fires on /connect/token.
    /// </summary>
    public const string TokenRateLimitErrorJson =
        "{\"error\":\"temporarily_unavailable\",\"error_description\":\"Too many requests. Please retry later.\"}";

    /// <summary>
    /// The policies of the core for every kind of channel route — the one set the auth server and its host
    /// hand to the channel endpoints. A host that maps the channel endpoints itself starts from this set
    /// (<c>RateLimitOptions.ChannelEndpointPolicies with { … }</c>), so a kind of route added later gets the
    /// policy of the core rather than none.
    /// </summary>
    public static ChannelEndpointPolicies ChannelEndpointPolicies { get; } = new()
    {
        WebhookPolicyName = WebhookPolicyName,
        PagePolicyName = WebProviderPagesPolicyName,
        MessageLinkPolicyName = EmailLinkPagesPolicyName,
        MessageSendPolicyName = EmailStartPolicyName
    };

    /// <summary>
    /// Maximum authorize requests per period.
    /// Default: 200 — the bucket is one for the whole instance, not one per browser, and every sign-in
    /// spends one of its requests.
    /// </summary>
    public int AuthorizePermitLimit { get; set; } = 200;

    /// <summary>
    /// Window period for authorize requests (seconds).
    /// Default: 60.
    /// </summary>
    public int AuthorizeWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum SignalR connections per period.
    /// Default: 400 — a sign-in page spends two of its requests (the negotiation and the connection).
    /// </summary>
    public int SignalRPermitLimit { get; set; } = 400;

    /// <summary>
    /// Window period for SignalR connections (seconds).
    /// Default: 60.
    /// </summary>
    public int SignalRWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum webhook requests per period, counted per tenant segment of the route.
    /// Default: 600.
    /// </summary>
    public int WebhookPermitLimit { get; set; } = 600;

    /// <summary>
    /// Window period for webhook requests (seconds).
    /// Default: 60.
    /// </summary>
    public int WebhookWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum number of CONCURRENTLY ACTIVE tenant segments of the webhook routes, each counted apart
    /// against <see cref="WebhookPermitLimit"/>. A segment not seen for a whole window leaves the registry
    /// and frees its place; a new segment arriving while the registry is full of segments active within
    /// the window shares one overflow partition with every other such segment. The route without a
    /// segment always has a partition of its own.
    /// Default: 1000.
    /// </summary>
    public int WebhookMaxPartitions { get; set; } = 1000;

    /// <summary>
    /// Maximum Token Endpoint requests per period.
    /// Default: 250 — the bucket is one for the whole instance, and it serves the code exchanges of the
    /// sign-ins and the refreshes of the tokens of every session alike.
    /// </summary>
    public int TokenPermitLimit { get; set; } = 250;

    /// <summary>
    /// Window period for the Token Endpoint (seconds).
    /// Default: 60.
    /// </summary>
    public int TokenWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum Callback Endpoint requests per period.
    /// Default: 200 — the bucket is one for the whole instance, not one per browser, and a single sign-in
    /// spends several of its requests (the callback itself and the actions of its page).
    /// </summary>
    public int CallbackPermitLimit { get; set; } = 200;

    /// <summary>
    /// Window period for the Callback Endpoint (seconds).
    /// Default: 60.
    /// </summary>
    public int CallbackWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum transaction status polling requests per period.
    /// Default: 2000 requests per minute — the bucket is one for the whole instance, and a hop sign-in
    /// polls the status from the phone page every few seconds.
    /// </summary>
    public int PollingPermitLimit { get; set; } = 2000;

    /// <summary>
    /// Window period for polling requests (seconds).
    /// Default: 60.
    /// </summary>
    public int PollingWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum Email Start requests per period.
    /// Limits the magic link send rate (spam protection).
    /// Default: 600 — the bucket is one for the whole instance, and a sign-in spends up to three of its
    /// requests (the form, the send and the code). The mails of one address and of one transaction are
    /// bounded apart by the mail limits of the Email channel.
    /// </summary>
    public int EmailStartPermitLimit { get; set; } = 600;

    /// <summary>
    /// Window period for Email Start requests (seconds).
    /// Default: 60.
    /// </summary>
    public int EmailStartWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum requests to the sign-in routes of the web provider channels per period.
    /// Default: 800.
    /// </summary>
    public int WebProviderPagesPermitLimit { get; set; } = 800;

    /// <summary>
    /// Window period for the sign-in routes of the web provider channels (seconds).
    /// Default: 60.
    /// </summary>
    public int WebProviderPagesWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum requests to the pages the links of the Email mails open per period.
    /// Default: 400.
    /// </summary>
    public int EmailLinkPagesPermitLimit { get; set; } = 400;

    /// <summary>
    /// Window period for the pages the links of the Email mails open (seconds).
    /// Default: 60.
    /// </summary>
    public int EmailLinkPagesWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum confirmation creation requests per authenticated client per period.
    /// Default: 200.
    /// </summary>
    public int ConfirmationCreatePermitLimit { get; set; } = 200;

    /// <summary>
    /// Window period for confirmation creation requests (seconds).
    /// Default: 60.
    /// </summary>
    public int ConfirmationCreateWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum confirmation result reads per authenticated client per period.
    /// Default: 400.
    /// </summary>
    public int ConfirmationResultPermitLimit { get; set; } = 400;

    /// <summary>
    /// Window period for confirmation result reads (seconds).
    /// Default: 60.
    /// </summary>
    public int ConfirmationResultWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum requests to the browser pages of the confirmation vertical per period.
    /// Default: 800 — one confirmation costs three to four requests of this budget (the entry page, the
    /// question, the answer and, at times, the cancel), and the bucket is one for the whole instance.
    /// </summary>
    public int ConfirmationPagesPermitLimit { get; set; } = 800;

    /// <summary>
    /// Window period for the browser pages of the confirmation vertical (seconds).
    /// Default: 60.
    /// </summary>
    public int ConfirmationPagesWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum requests to the hop resolve endpoint per period.
    /// Default: 400 — one or two presentations per sign-in (a reissued QR code presents again), and the
    /// bucket is one for the whole instance.
    /// </summary>
    public int HopResolvePermitLimit { get; set; } = 400;

    /// <summary>
    /// Window period for the hop resolve endpoint (seconds).
    /// Default: 60.
    /// </summary>
    public int HopResolveWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum requests to the receiver of client signals of the launch page per period.
    /// Default: 400 — up to two signals per sign-in, and the bucket is one for the whole instance.
    /// </summary>
    public int HopSignalPermitLimit { get; set; } = 400;

    /// <summary>
    /// Window period for the receiver of client signals of the launch page (seconds).
    /// Default: 60.
    /// </summary>
    public int HopSignalWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum device authorization requests (RFC 8628) per period.
    /// Default: 200 — one request per sign-in of a device, and the bucket is one for the whole instance.
    /// </summary>
    public int DeviceAuthorizationPermitLimit { get; set; } = 200;

    /// <summary>
    /// Window period for device authorization requests (seconds).
    /// Default: 60.
    /// </summary>
    public int DeviceAuthorizationWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum requests to the verification address of a device sign-in per period, with a code or without.
    /// Default: 400 — twice the device authorization requests: a sign-in by a typed code opens the page and
    /// sends the form.
    /// </summary>
    public int DeviceVerificationPermitLimit { get; set; } = 400;

    /// <summary>
    /// Window period for requests to the verification address of a device sign-in (seconds).
    /// Default: 60.
    /// </summary>
    public int DeviceVerificationWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum authentication attempts per user per period.
    /// Default: 5.
    /// </summary>
    public int UserAuthPermitLimit { get; set; } = 5;

    /// <summary>
    /// Window period for per-user authentication rate limiting (seconds).
    /// Default: 60.
    /// </summary>
    public int UserAuthWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Waiting queue size (0 — reject immediately).
    /// Default: 0.
    /// </summary>
    public int UserAuthQueueLimit { get; set; } = 0;

    /// <summary>
    /// Maximum number of CONCURRENTLY ACTIVE users in the per-user rate limiter — not of all users seen
    /// over the lifetime of the process. A user not seen for a whole limit window (the effective
    /// <see cref="UserAuthWindowSeconds"/>) leaves the registry and frees its place. Protects against
    /// unbounded memory growth with a large number of unique users: only a new user arriving while the
    /// registry is full of users active within the window falls into a shared "overflow" partition.
    /// Default: 50000.
    /// TASK-016, SPEC-007 §6.1.
    /// </summary>
    public int UserAuthMaxPartitions { get; set; } = 50_000;
}
