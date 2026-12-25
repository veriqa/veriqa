// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using OpenIddict.Server.AspNetCore;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.Endpoints;
using Veriqa.Core.AuthServer.HopMode;
using Veriqa.Core.AuthServer.UI;
using Veriqa.Core.ChannelAdapter.Abstractions;
using Veriqa.Core.ChannelAdapter.MultiTenancy;
using Veriqa.Core.ChannelAdapter.Pipeline;
using Veriqa.Core.ChannelAdapter.UI;
using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.DeviceAuthorization;

/// <summary>
/// What a code presented at the verification address is answered by (RFC 8628 §3.3). A live code gives the
/// transaction, and the phone is taken to the hop route of that transaction — one more way into the same
/// mechanism (SPEC-025 §7.2): the check of the token, the recognition of previews, the snapshot of the
/// scanner, the pages and the refusals are the ones of that route. The only page added here is the one the
/// code is typed on.
/// </summary>
/// <remarks>
/// Neither the code nor the hop token is written to the log. Nothing here changes the transaction: opening the
/// address decides nothing, however many times and by whomever it is opened.
/// </remarks>
internal sealed class DeviceCodeVerification
{
    /// <summary>
    /// Transaction service — read here, never written.
    /// </summary>
    private readonly ITransactionService _transactionService;

    /// <summary>
    /// The rule that computes the channel set of a transaction.
    /// </summary>
    private readonly HopUnifiedMode _unifiedMode;

    /// <summary>
    /// Hop mode of a channel for an act.
    /// </summary>
    private readonly HopChannelModes _channelModes;

    /// <summary>
    /// Hop settings — the path of the hop route.
    /// </summary>
    private readonly HopModeSettings _hopSettings;

    /// <summary>
    /// Codec of hop tokens.
    /// </summary>
    private readonly HopTokenCodec _tokenCodec;

    /// <summary>
    /// Pages of the hop route — the refusal of a sign-in no channel is left for.
    /// </summary>
    private readonly HopResolvePages _resolvePages;

    /// <summary>
    /// Adapters of the channels registered in this deployment.
    /// </summary>
    private readonly IEnumerable<IChannelAdapter> _channelAdapters;

    /// <summary>
    /// AntiForgery service of the form of the page.
    /// </summary>
    private readonly IAntiforgery _antiforgery;

    /// <summary>
    /// Locale-file localizer of the texts of the page.
    /// </summary>
    private readonly IConfirmationPromptLocalizer _localizer;

    /// <summary>
    /// Resolver of the branding of the page.
    /// </summary>
    private readonly CorePageBrandingResolver _brandingResolver;

    /// <summary>
    /// Languages the pages can be shown in.
    /// </summary>
    private readonly IAuthPageLanguageRegistry _languageRegistry;

    /// <summary>
    /// Deployment options — the default language.
    /// </summary>
    private readonly IOptions<VeriqaOptions> _veriqaOptions;

    /// <summary>
    /// Clock the expiry of a transaction is judged by.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<DeviceCodeVerification> _logger;

    /// <summary>
    /// Creates the answer.
    /// </summary>
    /// <param name="transactionService">Transaction service — read here, never written.</param>
    /// <param name="unifiedMode">The rule that computes the channel set of a transaction.</param>
    /// <param name="channelModes">Hop mode of a channel for an act.</param>
    /// <param name="hopSettings">Hop settings — the path of the hop route.</param>
    /// <param name="tokenCodec">Codec of hop tokens.</param>
    /// <param name="resolvePages">Pages of the hop route — the refusal of a sign-in no channel is left for.</param>
    /// <param name="channelAdapters">Adapters of the channels registered in this deployment.</param>
    /// <param name="antiforgery">AntiForgery service of the form of the page.</param>
    /// <param name="localizer">Locale-file localizer of the texts of the page.</param>
    /// <param name="brandingResolver">Resolver of the branding of the page.</param>
    /// <param name="languageRegistry">Languages the pages can be shown in.</param>
    /// <param name="veriqaOptions">Deployment options — the default language.</param>
    /// <param name="timeProvider">Clock the expiry of a transaction is judged by.</param>
    /// <param name="logger">Logger.</param>
    public DeviceCodeVerification(
        ITransactionService transactionService,
        HopUnifiedMode unifiedMode,
        HopChannelModes channelModes,
        HopModeSettings hopSettings,
        HopTokenCodec tokenCodec,
        HopResolvePages resolvePages,
        IEnumerable<IChannelAdapter> channelAdapters,
        IAntiforgery antiforgery,
        IConfirmationPromptLocalizer localizer,
        CorePageBrandingResolver brandingResolver,
        IAuthPageLanguageRegistry languageRegistry,
        IOptions<VeriqaOptions> veriqaOptions,
        TimeProvider timeProvider,
        ILogger<DeviceCodeVerification> logger)
    {
        ArgumentNullException.ThrowIfNull(transactionService);
        ArgumentNullException.ThrowIfNull(unifiedMode);
        ArgumentNullException.ThrowIfNull(channelModes);
        ArgumentNullException.ThrowIfNull(hopSettings);
        ArgumentNullException.ThrowIfNull(tokenCodec);
        ArgumentNullException.ThrowIfNull(resolvePages);
        ArgumentNullException.ThrowIfNull(channelAdapters);
        ArgumentNullException.ThrowIfNull(antiforgery);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(brandingResolver);
        ArgumentNullException.ThrowIfNull(languageRegistry);
        ArgumentNullException.ThrowIfNull(veriqaOptions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _transactionService = transactionService;
        _unifiedMode = unifiedMode;
        _channelModes = channelModes;
        _hopSettings = hopSettings;
        _tokenCodec = tokenCodec;
        _resolvePages = resolvePages;
        _channelAdapters = channelAdapters;
        _antiforgery = antiforgery;
        _localizer = localizer;
        _brandingResolver = brandingResolver;
        _languageRegistry = languageRegistry;
        _veriqaOptions = veriqaOptions;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Answers a presented code: finds the transaction it names and takes the phone to the hop route of it.
    /// </summary>
    /// <param name="httpContext">Current request.</param>
    /// <param name="isFormPost">Whether the code came by the form of the page.</param>
    /// <returns>A redirect to the hop route; the page of the code with the error; or the refusal page.</returns>
    public async Task<IResult> AnswerCodeAsync(HttpContext httpContext, bool isFormPost)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var cancellationToken = httpContext.RequestAborted;

        if (await FindTransactionAsync(httpContext, cancellationToken) is not { } transaction)
        {
            // One answer for every reason. The reason is not logged either: the entry only lets a run of
            // guesses be seen, and it names no code.
            _logger.LogInformation(
                "A code presented at the device verification address names no sign-in that waits for an answer");

            return await EntryPageAsync(httpContext, codeRefused: true);
        }

        // The device shows one QR code for all the channels, so the channel is chosen here, by the rule the
        // unified hop QR code is judged by.
        var channelSet = await _unifiedMode.ResolveChannelSetAsync(transaction, cancellationToken);
        if (channelSet.Count is 0)
        {
            return await _resolvePages.RefusalPageAsync(httpContext, cancellationToken);
        }

        // An empty channel type leads to the page of the channel buttons (SPEC-025 HOP-142, HOP-143).
        var channelType = channelSet is [var onlyChannel]
            && await EntersDirectlyAsync(transaction, onlyChannel, isFormPost, cancellationToken)
                ? onlyChannel
                : string.Empty;

        // The token lives as long as the transaction: no page renews it, and the code it was issued for lives
        // as long. The address is relative to this host, under its path base.
        var token = _tokenCodec.Encode(new HopToken(
            transaction.Id, channelType, _timeProvider.GetUtcNow(), transaction.ExpiresAt));

        return Results.Redirect(
            $"{httpContext.Request.PathBase.ToUriComponent()}{_hopSettings.HopPath}{HopUrlForm.PathSeparator}{token}");
    }

    /// <summary>
    /// Finds the transaction of the presented code while it still waits for the answer of a channel.
    /// </summary>
    /// <param name="httpContext">Current request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The transaction; null — the code is unknown, expired or spent, or the sign-in is over.</returns>
    private async Task<Transaction?> FindTransactionAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // OpenIddict does not refuse a request with a code it does not accept: it hands over a principal that
        // carries nothing, or none at all. The spaces and the dashes of a typed code are dropped there (RFC
        // 8628 §6.1).
        var authentication = await httpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (authentication.Principal is not { } principal
            || DeviceCodePrincipal.GetTransactionId(principal) is not { } transactionId)
        {
            return null;
        }

        var loaded = await _transactionService.GetTransactionAsync(transactionId, cancellationToken);

        return loaded.IsSuccess
            && loaded.Value is { State: TransactionState.Pending } transaction
            && transaction.ExpiresAt > _timeProvider.GetUtcNow()
                ? transaction
                : null;
    }

    /// <summary>
    /// Tells whether the only channel of a sign-in is entered at once, or through the page of the channel
    /// buttons holding that one channel.
    /// </summary>
    /// <remarks>
    /// The page is the way in for three cases. An Email channel without its Push mail starts by an address
    /// the person types, and the field for it is on that page. A channel that starts by a code alone has no
    /// code yet: it is issued when the channel is shown, and no page has shown it. And a typed code under the
    /// redirect style <c>Direct</c>: a browser applies <c>form-action</c> of the page to the whole chain of
    /// redirects after its form, so the chain must not leave the site; the button of the page leaves it.
    /// </remarks>
    /// <param name="transaction">The transaction of the code.</param>
    /// <param name="channelType">Type of the only channel.</param>
    /// <param name="isFormPost">Whether the code came by the form of the page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when the channel is entered at once.</returns>
    private async ValueTask<bool> EntersDirectlyAsync(
        Transaction transaction,
        string channelType,
        bool isFormPost,
        CancellationToken cancellationToken)
    {
        // The set is built from the registered adapters, so the adapter is there.
        var adapter = _channelAdapters.First(
            candidate => string.Equals(candidate.ChannelType, channelType, StringComparison.Ordinal));

        if (HopChannelModes.StartsByCodeOnly(adapter)
            || (adapter is IEmailPushAvailability push
                && !await push.IsPushEffectiveAsync(TransactionResolutionContext.For(transaction), cancellationToken)))
        {
            return false;
        }

        return !isFormPost
            || HopChannelModes.AnswersByPage(
                await _channelModes.ResolveForPresentationAsync(transaction, adapter, cancellationToken));
    }

    /// <summary>
    /// The page the code is typed on.
    /// </summary>
    /// <param name="httpContext">Current request.</param>
    /// <param name="codeRefused">Whether a code was presented and not accepted.</param>
    /// <returns>An HTML answer.</returns>
    public async Task<IResult> EntryPageAsync(HttpContext httpContext, bool codeRefused)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var tokens = _antiforgery.GetAndStoreTokens(httpContext);
        var language = AuthorizeCallbackEndpoint.DetectCallbackLanguage(
            httpContext, _veriqaOptions, _languageRegistry);
        var branding = await _brandingResolver.ResolveAsync(ResolutionContext.Core, httpContext.RequestAborted);

        var html = DeviceCodeEntryPage.Build(
            codeRefused,
            tokens.FormFieldName,
            tokens.RequestToken,
            httpContext.Request.PathBase.Value ?? string.Empty,
            _localizer,
            language,
            branding);

        return Results.Content(html, AuthPageConstants.HtmlContentType, Encoding.UTF8);
    }
}
