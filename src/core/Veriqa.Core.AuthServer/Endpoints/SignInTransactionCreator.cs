// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Configuration.Resolution;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.InitiatorContext;
using Veriqa.Core.AuthServer.Infrastructure;
using Veriqa.Core.AuthServer.UI;
using Veriqa.Core.ChannelAdapter.MultiTenancy;
using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Common;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.Endpoints;

/// <summary>
/// Who started a sign-in.
/// </summary>
internal enum SignInOrigin
{
    /// <summary>
    /// A browser at /connect/authorize. The sign-in is bound to it by a nonce and returns to the client
    /// through it.
    /// </summary>
    Browser,

    /// <summary>
    /// A device at /connect/device (RFC 8628). No browser is bound to the sign-in: the request has no
    /// redirect URI, state, nonce or PKCE, and the device polls for the outcome.
    /// </summary>
    Device
}

/// <summary>
/// A created sign-in transaction together with what its creation resolved.
/// </summary>
/// <param name="Transaction">The stored transaction; its OIDC context is always present.</param>
/// <param name="Resolution">Ownership context of the request.</param>
/// <param name="PageSettings">Effective settings of the sign-in page over that context.</param>
/// <param name="Language">Language of the pages of this request.</param>
internal sealed record SignInTransaction(
    Transaction Transaction,
    ResolutionContext Resolution,
    AuthPageSettings PageSettings,
    string Language);

/// <summary>
/// The one place a sign-in transaction is created from an OIDC request: the browser sign-in
/// (/connect/authorize) and the device authorization (RFC 8628) go through the same resolution of the
/// tenant, the <c>ui_config</c> record, the claim requirements, the language and the lifetime, and differ
/// only in what binds the sign-in to the party that started it.
/// </summary>
internal sealed class SignInTransactionCreator
{
    /// <summary>
    /// Browser nonce length in bytes.
    /// </summary>
    private const int BrowserNonceByteLength = 32;

    /// <summary>
    /// Longest language preference list taken into account (protection against a malformed header) —
    /// the same bound the language detector applies to the value it is given.
    /// </summary>
    private const int MaxLanguagePreferenceLength = 256;

    /// <summary>
    /// Letters of an alphabetic region subtag of a language tag — RFC 5646 §2.2.4 (<c>"en-GB"</c>).
    /// </summary>
    private const int RegionLetterCount = 2;

    /// <summary>
    /// Digits of a numeric region subtag of a language tag — RFC 5646 §2.2.4 (<c>"es-419"</c>).
    /// </summary>
    private const int RegionDigitCount = 3;

    /// <summary>
    /// Message of a sign-in the server could not create — the tenant of the client could not be resolved or
    /// the transaction could not be stored; it reaches the client, so it names no cause.
    /// </summary>
    private const string CreationFailedMessage = "Failed to initiate authentication. Try again later.";

    /// <summary>
    /// Transaction service.
    /// </summary>
    private readonly ITransactionService _transactionService;

    /// <summary>
    /// Guarded accessor of the live OIDC clients snapshot.
    /// </summary>
    private readonly OidcClientsOptionsAccessor _clientsAccessor;

    /// <summary>
    /// Resolver of the level-owned sign-in page settings.
    /// </summary>
    private readonly AuthPageSettingsResolver _pageSettingsResolver;

    /// <summary>
    /// Builder of the claim requirements of the transaction.
    /// </summary>
    private readonly ClaimRequirementsBuilder _claimRequirementsBuilder;

    /// <summary>
    /// Initiator context collector (SPEC-017).
    /// </summary>
    private readonly IInitiatorContextCollector _initiatorContextCollector;

    /// <summary>
    /// Registry of the supported page languages.
    /// </summary>
    private readonly IAuthPageLanguageRegistry _languageRegistry;

    /// <summary>
    /// Veriqa options — the configured default language.
    /// </summary>
    private readonly IOptions<VeriqaOptions> _veriqaOptions;

    /// <summary>
    /// Creates the creator of sign-in transactions.
    /// </summary>
    /// <param name="transactionService">Transaction service.</param>
    /// <param name="clientsAccessor">Guarded accessor of the live OIDC clients snapshot.</param>
    /// <param name="pageSettingsResolver">Resolver of the level-owned sign-in page settings.</param>
    /// <param name="claimRequirementsBuilder">Builder of the claim requirements of the transaction.</param>
    /// <param name="initiatorContextCollector">Initiator context collector.</param>
    /// <param name="languageRegistry">Registry of the supported page languages.</param>
    /// <param name="veriqaOptions">Veriqa options.</param>
    public SignInTransactionCreator(
        ITransactionService transactionService,
        OidcClientsOptionsAccessor clientsAccessor,
        AuthPageSettingsResolver pageSettingsResolver,
        ClaimRequirementsBuilder claimRequirementsBuilder,
        IInitiatorContextCollector initiatorContextCollector,
        IAuthPageLanguageRegistry languageRegistry,
        IOptions<VeriqaOptions> veriqaOptions)
    {
        _transactionService = transactionService ?? throw new ArgumentNullException(nameof(transactionService));
        _clientsAccessor = clientsAccessor ?? throw new ArgumentNullException(nameof(clientsAccessor));
        _pageSettingsResolver = pageSettingsResolver ?? throw new ArgumentNullException(nameof(pageSettingsResolver));
        _claimRequirementsBuilder = claimRequirementsBuilder
            ?? throw new ArgumentNullException(nameof(claimRequirementsBuilder));
        _initiatorContextCollector = initiatorContextCollector
            ?? throw new ArgumentNullException(nameof(initiatorContextCollector));
        _languageRegistry = languageRegistry ?? throw new ArgumentNullException(nameof(languageRegistry));
        _veriqaOptions = veriqaOptions ?? throw new ArgumentNullException(nameof(veriqaOptions));
    }

    /// <summary>
    /// Creates the transaction of a sign-in.
    /// </summary>
    /// <param name="httpContext">HTTP context of the request that starts the sign-in.</param>
    /// <param name="request">The OIDC request, already validated by OpenIddict.</param>
    /// <param name="origin">Who started the sign-in.</param>
    /// <param name="logger">Logger of the calling entry.</param>
    /// <returns>
    /// The transaction with what its creation resolved; a failure with
    /// <see cref="OidcErrorCodes.UiConfigInvalid"/>, <see cref="OidcErrorCodes.NoChannelForRequiredPhone"/>,
    /// <see cref="OidcErrorCodes.OidcRequestInvalid"/> or
    /// <see cref="OidcErrorCodes.TransactionCreationFailed"/>. The message of a failure is fit for the client.
    /// </returns>
    public async Task<Result<SignInTransaction>> CreateAsync(
        HttpContext httpContext,
        OpenIddictRequest request,
        SignInOrigin origin,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logger);

        // The method resolves the settings of the request over its levels, refuses what cannot be served
        // before anything is stored, and creates the login transaction

        // The clients snapshot comes from the guarded accessor, not from IOptions<OidcClientsOptions>:
        // IOptions binds once, at its first read (the client seeder makes it at host start), and never
        // re-binds, so reading it here would resolve the client's DefaultUiConfig from start-time
        // configuration while the ui_config level checked a few lines below reads the live one — the same
        // request would answer from two different generations of the same section. The accessor serves that
        // live value and falls back to the last valid snapshot when the section is broken, instead of
        // surfacing the failed read.
        var clientsSnapshot = _clientsAccessor.Current;

        // Resolve the tenant of the calling client ONCE, first: every resolution of this request runs
        // in its context, and the same value is stored on the transaction. No ambient tenant scope is
        // open on this HTTP path (only the channel paths — webhook, polling, prompt expiry — open one),
        // so without this answer the page would resolve past the tenant level (SPEC-012 CFG-042), and a
        // reader that meets the transaction later would have no other source. The shipped resolver
        // answers from the client's configuration entry; a client stating no tenant answers null — the
        // single default tenant of a self-hosted installation. A resolver that failed refuses the sign-in
        // here, before anything is read or stored: a transaction always carries its tenant, so one the
        // server could not name is not created.
        var tenantResolution = await ClientTenantLookup.ResolveWithOutcomeAsync(
            httpContext, request.ClientId, logger);
        if (tenantResolution.Failed)
        {
            return Result<SignInTransaction>.Failure(
                OidcErrorCodes.TransactionCreationFailed, CreationFailedMessage);
        }

        var tenantId = tenantResolution.TenantId;

        // Validate the ui_config selector of the request against the ui_config LEVEL of the resolver:
        // the record store has a single reader behind that level, and no other path to it (CFG-231).
        var uiConfigResult = await UiConfigSelectorResolver.ResolveAsync(
            tenantId,
            request.ClientId,
            request.GetParameter(OidcConstants.UiConfigParameterName)?.ToString(),
            clientsSnapshot,
            _pageSettingsResolver,
            logger,
            httpContext.RequestAborted);
        if (uiConfigResult.Invalid)
        {
            return Result<SignInTransaction>.Failure(
                OidcErrorCodes.UiConfigInvalid, UiConfigSelectorResolver.InvalidSelectorMessage);
        }

        var uiConfigCode = uiConfigResult.Selector;

        // Build the resolution context of the sign-in page ONCE, as soon as all three of its
        // dimensions are known: the tenant of the client resolved above (a resolution layer, not an
        // access boundary — SPEC-003 CA-164), the application (client_id) and the ui_config selector.
        // Everything that follows, the caller's channel data preparation (QR pixel scale, channel hints)
        // and page rendering (QR visibility) included, receives it as an explicit argument, so no value
        // travels invisibly and none can leak into the next request on this thread.
        var resolution = TransactionResolutionContext.ForClient(tenantId, request.ClientId, uiConfigCode);

        // Every level-owned setting of the page is resolved here, once, over that context: the design,
        // the page texts, the display override and the transaction lifetime. Below this line there is
        // no record and no global section — only effective values (CFG-235).
        var pageSettings = await _pageSettingsResolver.ResolveAsync(resolution, httpContext.RequestAborted);

        // Parse acr_values to filter channels (TASK-005, SPEC-012 CFG-013)
        var acrChannelTypes = ExtractChannelTypesFromAcrValues(request.AcrValues);

        // The requirement set of the transaction is written here, once, before the transaction exists
        // (SPEC-041 C35), and a required phone number narrows the channels of acr_values to those able to
        // provide it (SPEC-041 L48). Both refusals come before creation: nothing is stored for a request
        // that cannot be served.
        var claimRequirements = await _claimRequirementsBuilder.BuildAsync(
            request, resolution, acrChannelTypes, httpContext.RequestAborted);
        if (claimRequirements.IsFailure)
        {
            return Result<SignInTransaction>.Failure(claimRequirements.Error);
        }

        var allowedChannelTypes = claimRequirements.Value.AllowedChannelTypes;

        // Detect the language of the sign-in PAGE. The standard OIDC ui_locales parameter (an explicit
        // language choice made by the user on the RP side) takes priority over Accept-Language.
        // ui_locales is a space-separated list of BCP-47 tags (OIDC Core §3.1.2.1); the shared detector
        // parses comma-separated preference lists, so the separators are normalized before delegating.
        // The value that lands ON THE TRANSACTION is derived from this one — see below.
        var uiLocales = request.UiLocales;
        var languageSource = string.IsNullOrWhiteSpace(uiLocales)
            ? httpContext.Request.Headers.AcceptLanguage.ToString()
            : uiLocales.Replace(' ', ',');
        var language = AuthPageStrings.DetectLanguage(
            languageSource,
            _veriqaOptions.Value.Localization.DefaultLanguage,
            _languageRegistry.SupportedLanguages);

        // What travels ON THE TRANSACTION is the tag of THAT language as the relying party stated it, with
        // whatever subtags it stated for that language and the region among them when one was asked for:
        // the same language the window is rendered in, and not the first tag of the list. The value
        // answers two questions at once — every later page of this transaction re-clamps it to the
        // supported languages and must land back on the window's language, while a message rendered later
        // reads it as a LOCALE ("en-DE" is English wording under German conventions, and cutting a stated
        // region throws those away — SPEC-036 TPL-016).
        // A device that states no language leaves the transaction without one: nothing was rendered on it,
        // and the pages of the phone then follow the phone instead of the default of the deployment.
        var requestLocaleTag = origin is SignInOrigin.Device && string.IsNullOrWhiteSpace(languageSource)
            ? null
            : LocaleTagOfPageLanguage(languageSource, language);

        // The zone the moments of this sign-in are shown in: what the relying party states for the
        // user, else the default of the deployment. A value the platform cannot resolve is IGNORED
        // rather than refused — this is a redirect flow, and an error page instead of a sign-in would
        // be a heavier answer than showing the moments in UTC, exactly as Accept-Language degrades.
        var statedTimeZone = request.GetParameter(OidcConstants.TimeZoneParameterName)?.ToString();
        var uiTimeZone = RequestTimeZone.IsResolvable(statedTimeZone)
            ? statedTimeZone
            : pageSettings.DefaultTimeZone;

        // What ties a browser sign-in to its browser and to the authorization request it answers. A device
        // sign-in has none of it, and the parameters of that name a device might send are not copied:
        // OpenIddict validates them on the authorization request only.
        var browserRequest = origin is SignInOrigin.Browser ? request : null;

        // The login_hint of a browser sign-in (OIDC Core §3.1.2.1), kept when it passes the checks of the
        // parameter and dropped without an error otherwise: the hint is optional. Only a hint the relying party
        // pushed with its credentials (PAR of a confidential client) may act on its own — send the mail of
        // Email without a press; one carried by the browser only fills the field. A request restored from PAR
        // holds the pushed parameters alone, so the hint read here is the pushed one.
        var loginHint = LoginHintParameter.Accept(browserRequest?.LoginHint);
        var loginHintFromConfidentialPar = loginHint is not null
            && await LoginHintParameter.IsPushedByConfidentialClientAsync(httpContext, request.ClientId);

        // Build the OidcContext from the request parameters
        var oidcContext = new OidcContext
        {
            ClientId = request.ClientId,
            // The name and the brand the texts of this sign-in show, taken now, as a confirmation takes
            // them: the application slot does not depend on whether an initiator context was collected.
            ApplicationName = clientsSnapshot.ApplicationNameOf(request.ClientId),
            BrandName = pageSettings.Design.BrandName,
            TenantId = tenantId,
            RedirectUri = browserRequest?.RedirectUri,
            Scope = request.Scope,
            State = browserRequest?.State,
            Nonce = browserRequest?.Nonce,
            CodeChallenge = browserRequest?.CodeChallenge,
            CodeChallengeMethod = browserRequest?.CodeChallengeMethod,
            ResponseType = browserRequest?.ResponseType,
            ResponseMode = browserRequest?.ResponseMode,
            BrowserNonce = browserRequest is null
                ? null
                : Convert.ToBase64String(RandomNumberGenerator.GetBytes(BrowserNonceByteLength)),
            DeviceAuthorization = origin is SignInOrigin.Device,
            UiConfigCode = uiConfigCode,
            UiLocale = requestLocaleTag,
            UiTimeZone = uiTimeZone,
            LoginHint = loginHint,
            LoginHintFromConfidentialPar = loginHintFromConfidentialPar
            // Login confirmation (LoginConfirmationMode) does NOT go through ui_config (security, CFG-049):
            // it is resolved by ownership levels via the shared resolver.
        };

        // Collect the initiator context (SPEC-017 §5.1): once, at the moment the transaction is created.
        // Best-effort: null does not block creation (ICC-011, ICC-033)
        var initiatorContext = _initiatorContextCollector.Collect(httpContext, request.ClientId);

        // Create the transaction.
        // TtlSeconds from ui_config: overrides the transaction TTL;
        // null ⇒ value from configuration (self-hosted 1:1).
        var createRequest = new CreateTransactionRequest
        {
            Type = TransactionTypes.Login,
            OidcContext = oidcContext,
            AllowedChannelTypes = allowedChannelTypes,
            ClaimRequirements = claimRequirements.Value.Requirements,
            InitiatorContext = initiatorContext,
            TtlSeconds = pageSettings.TtlSeconds,
            // Trace identifier of the request that started the sign-in, which is what the audit trail
            // means by "end-to-end correlation": ASP.NET Core opens an Activity per request and reads
            // an incoming traceparent itself, so with tracing propagated from the relying party this
            // is the RP's own trace id. Not Activity.Id: that one carries the span id too, and the
            // span changes at every hop while the transaction outlives the request.
            // A host with telemetry switched off has no current Activity and the field stays empty —
            // an identifier of our own invention would correlate with nothing and only imitate a trace.
            CorrelationId = Activity.Current?.TraceId.ToHexString()
        };

        var result = await _transactionService.CreateTransactionAsync(createRequest, httpContext.RequestAborted);
        if (result.IsFailure)
        {
            logger.LogError(
                "Transaction creation error: {ErrorCode} — {ErrorMessage}",
                result.Error.Code,
                result.Error.Message);

            return Result<SignInTransaction>.Failure(
                OidcErrorCodes.TransactionCreationFailed, CreationFailedMessage);
        }

        return Result<SignInTransaction>.Success(
            new SignInTransaction(result.Value, resolution, pageSettings, language));
    }

    /// <summary>
    /// The locale tag of the language the page was rendered in, as the relying party stated it: a
    /// segment of the preference list whose primary subtag is that language, without its q-weight
    /// (<c>("de-DE,en-GB;q=0.9", "en")</c> → <c>"en-GB"</c>). Among those segments the first one
    /// BEARING A REGION wins; failing that, the first one bearing any other subtag (a script or a
    /// variant); failing that, a bare segment. When the list states that language in no well-formed
    /// segment, the language itself is the answer.
    /// </summary>
    /// <remarks>
    /// The segment of the ALREADY CHOSEN language is what keeps one field able to answer two
    /// questions. Re-clamping the result to the supported languages returns that same language by
    /// construction — every candidate here carries that language as its primary subtag — so every
    /// later page of the transaction speaks the language of the sign-in window instead of drifting to
    /// a fallback; and the region survives, because a message rendered later reads the value as a
    /// locale rather than as a language. The region-bearing segment is preferred over any other
    /// because the region is the only subtag that decides how a moment is written down: a script or a
    /// variant says nothing about the conventions of a date, so <c>"zh-Hant zh-TW"</c> has to travel
    /// as <c>zh-TW</c>. A segment richer than the bare language still wins over the bare one, since
    /// it can only add to what the bare segment already says. The case is left as stated: the
    /// localizer normalizes a tag before looking it up and the culture lookup is case-insensitive, so
    /// normalizing here would only lose what the relying party said. The language itself as the last
    /// answer is deliberate: readers that cannot re-detect a language (the channel messages among
    /// them) would otherwise be left with nothing at all and fall back to the base language while the
    /// window speaks another.
    /// </remarks>
    /// <param name="preferenceList">Comma-separated preference list (ui_locales or Accept-Language).</param>
    /// <param name="language">Language the sign-in page is rendered in.</param>
    /// <returns>The stated tag of that language, or the language itself.</returns>
    private static string LocaleTagOfPageLanguage(string? preferenceList, string language)
    {
        if (string.IsNullOrWhiteSpace(preferenceList))
        {
            return language;
        }

        var source = preferenceList.Length > MaxLanguagePreferenceLength
            ? preferenceList[..MaxLanguagePreferenceLength]
            : preferenceList;

        string? subtaggedMatch = null;
        string? bareMatch = null;

        foreach (var segment in source.Split(','))
        {
            var tag = segment.Split(';')[0].Trim();
            if (!LanguageTagSyntax.IsWellFormed(tag))
            {
                continue;
            }

            var subtagStart = tag.IndexOf('-', StringComparison.Ordinal);
            var primarySubtag = subtagStart < 0 ? tag : tag[..subtagStart];

            if (!primarySubtag.Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (subtagStart < 0)
            {
                bareMatch ??= tag;
                continue;
            }

            if (BearsRegion(tag))
            {
                return tag;
            }

            subtaggedMatch ??= tag;
        }

        return subtaggedMatch ?? bareMatch ?? language;
    }

    /// <summary>
    /// Reports whether a well-formed language tag carries a region subtag.
    /// </summary>
    /// <remarks>
    /// A region is exactly two ASCII letters or exactly three digits (RFC 5646 §2.2.4), and it stands
    /// either right after the primary subtag (<c>"zh-TW"</c>) or after the script (<c>"zh-Hant-TW"</c>)
    /// — so the position alone tells nothing and the subtags are read by shape. In a tag of the shape
    /// <see cref="LanguageTagSyntax"/> accepts no other subtag has that shape: a script is four
    /// letters and a variant is five to eight alphanumerics or four starting with a digit.
    /// </remarks>
    /// <param name="tag">Well-formed language tag.</param>
    /// <returns><see langword="true"/> when one of its subtags is a region.</returns>
    private static bool BearsRegion(string tag)
    {
        var subtags = tag.Split('-');

        for (var index = 1; index < subtags.Length; index++)
        {
            var subtag = subtags[index];

            if (subtag.Length == RegionLetterCount
                && char.IsAsciiLetter(subtag[0])
                && char.IsAsciiLetter(subtag[1]))
            {
                return true;
            }

            if (subtag.Length == RegionDigitCount
                && char.IsAsciiDigit(subtag[0])
                && char.IsAsciiDigit(subtag[1])
                && char.IsAsciiDigit(subtag[2]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Extracts channel types from the acr_values parameter of the OIDC request (TASK-005, SPEC-012 CFG-013).
    /// Supports values in the "channel:{channel_type}" format (for example, "channel:telegram").
    /// Multiple values are separated by a space per the OIDC specification.
    /// </summary>
    /// <param name="acrValues">Space-separated acr_values or null.</param>
    /// <returns>
    /// A list of channel types (for example, ["telegram", "max"]), or null if acr_values contains no channel values.
    /// Null means "all available channels".
    /// </returns>
    private static IReadOnlyList<string>? ExtractChannelTypesFromAcrValues(string? acrValues)
    {
        // The method extracts channel types from acr_values of the form "channel:telegram channel:max"
        if (string.IsNullOrWhiteSpace(acrValues))
        {
            return null;
        }

        // Split by space per the OIDC specification (RFC 6749 §3.3)
        var channelTypes = acrValues
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(value => value.StartsWith(OidcConstants.AcrValuesChannelPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(value => value[OidcConstants.AcrValuesChannelPrefix.Length..].ToLowerInvariant())
            .Where(channelType => !string.IsNullOrWhiteSpace(channelType))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // If no channel values are found — return null (all channels allowed)
        return channelTypes.Count > 0 ? channelTypes.AsReadOnly() : null;
    }
}
