// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using System.Text;
using System.Text.Json;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.Infrastructure;
using Veriqa.Core.AuthServer.UI.Services;
using Veriqa.Core.ChannelAdapter.Pipeline;
using Veriqa.Core.ChannelAdapter.UI;
using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.AuthServer.UI;

/// <summary>
/// The direct way into the channel (<see cref="OidcConstants.DirectChannelParameterName"/>): the page the
/// sign-in window and the entry page of a confirmation are answered with instead of themselves when the
/// relying party asks for it and the transaction has exactly one channel, whose chat is a page of the core
/// (an account provider, <see cref="ChannelDisplayInfo.ChatIsCorePage"/>). There is no choice to make on
/// such a page, so the tab goes straight to the channel.
/// <para>
/// The page leaves in the tab the same record the window leaves on a tap of the channel button
/// (<see cref="AuthPageConstants.ChannelDepartureStorageKey"/>): the page of the channel then carries the
/// transaction on where the window would have gone, or back to this request when the transaction is gone,
/// has run out of time or was replaced. A refusal of the provider is the user's refusal of the request:
/// no window is under the tab to choose again, so the record adds the cancel of the transaction — the one
/// the entry page of a confirmation and the scanner page post (SPEC-007 UI-122) — and the page of the
/// channel posts it. Then the page replaces itself with the link of the channel, so going back does not
/// land on it. A storage that refuses the write leaves no record, and the tab goes all the same: the page
/// of the channel then behaves as under a tab without the mark. Until the provider answers the tab shows
/// the empty background of the page: the script hides the content before it is painted. Where the script
/// does not run — scripts are switched off or a policy blocked it — the page is the heading of the channel
/// and the one button into it, the words and the colors of the window's button. A
/// sign-in and a confirmation go the same way; only the words that name the act differ, and what follows
/// the cancel, by the mechanics of OIDC: a sign-in goes on to its callback, which takes the refusal to the
/// client, and a confirmation shows the receipt of the refusal.
/// </para>
/// </summary>
internal static class DirectChannelPage
{
    /// <summary>
    /// The one value that turns the direct way on, compared case-sensitively.
    /// </summary>
    private const string EnabledValue = "true";

    /// <summary>
    /// Class the script puts on the body while the tab is leaving for the channel.
    /// </summary>
    private const string LeavingClass = "veriqa-leaving";

    /// <summary>
    /// Class of the wrapper around everything the page shows.
    /// </summary>
    private const string ContentClass = "veriqa-direct-channel";

    /// <summary>
    /// Hides the content of the page while the tab is leaving, the background aside. The wrapper takes no
    /// part in the layout otherwise. It is the wrapper that is hidden, not its children: the attribution
    /// line keeps its own <c>display</c> against any rule aimed at it.
    /// </summary>
    private const string LeavingCss =
        "." + ContentClass + " { display: contents; } "
        + "body." + LeavingClass + " ." + ContentClass + " { display: none; }";

    /// <summary>
    /// Tells whether a stated value of <see cref="OidcConstants.DirectChannelParameterName"/> turns the
    /// direct way on.
    /// </summary>
    /// <param name="value">The stated value; null — the parameter is absent.</param>
    /// <returns>true — on.</returns>
    public static bool IsRequested(string? value) =>
        string.Equals(value, EnabledValue, StringComparison.Ordinal);

    /// <summary>
    /// The channel the tab goes straight to: the only channel of the page, when its chat is a page of the
    /// core. Any other set — two channels or more, a messenger, Email — is shown as the page of the channels.
    /// </summary>
    /// <param name="channels">The display list of the channels of the transaction.</param>
    /// <returns>The channel; null — the direct way does not apply.</returns>
    public static ChannelDisplayInfo? SoleOwnPageChannel(IReadOnlyList<ChannelDisplayInfo> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);

        return channels.Count == 1 && channels[0].ChatIsCorePage ? channels[0] : null;
    }

    /// <summary>
    /// Answers the request with the page: in the language of the transaction, with the texts and the
    /// branding of its levels, not cached — it holds the link into the channel with the transaction in it.
    /// </summary>
    /// <param name="httpContext">Context of the request.</param>
    /// <param name="transaction">The transaction of the page.</param>
    /// <param name="resolution">Ownership context of the transaction.</param>
    /// <param name="channel">The channel the tab goes to.</param>
    /// <param name="language">Language of the page of the transaction.</param>
    /// <param name="continueUrl">Where the window would go on — the callback of a sign-in or the question
    /// of a confirmation — rooted and with the path base.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer.</returns>
    public static async Task<IResult> RespondAsync(
        HttpContext httpContext,
        Transaction transaction,
        ResolutionContext resolution,
        ChannelDisplayInfo channel,
        string language,
        string continueUrl,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(channel);

        var services = httpContext.RequestServices;
        var texts = await services.GetRequiredService<CorePageTextResolver>().ResolveAsync(resolution, cancellationToken);
        var branding = await services.GetRequiredService<CorePageBrandingResolver>()
            .ResolveAsync(resolution, [channel.ChannelType], cancellationToken);

        var request = httpContext.Request;
        var sessionId = SessionIdMapper.ToSessionId(transaction.Id);
        var record = new DepartureRecord(
            sessionId,
            continueUrl,
            $"{request.PathBase}{request.Path}{request.QueryString}",
            CancelOf(httpContext, transaction, sessionId, continueUrl));
        var html = Build(
            channel,
            transaction.Type,
            record,
            httpContext.Items[SecurityHeaderConstants.CspNonceItemKey] as string,
            services.GetRequiredService<IConfirmationPromptLocalizer>(),
            language,
            texts,
            branding);

        CorePageCaching.Forbid(httpContext.Response);

        return Results.Content(html, AuthPageConstants.HtmlContentType, Encoding.UTF8);
    }

    /// <summary>
    /// Builds the page. Every text and attribute value is HTML-encoded; the script carries its values as a
    /// JSON literal written by the encoder of the data blocks of the contour.
    /// </summary>
    /// <param name="channel">The channel the tab goes to.</param>
    /// <param name="transactionType">Type of the transaction — names the act in the heading and the button.</param>
    /// <param name="record">The record the page leaves in the tab.</param>
    /// <param name="cspNonce">CSP nonce of this request; without one the script goes out without the
    /// attribute, as every inline script of the contour does.</param>
    /// <param name="localizer">Locale-file localizer.</param>
    /// <param name="language">Language of the page of the transaction.</param>
    /// <param name="texts">Text overrides stated by the transaction's levels.</param>
    /// <param name="branding">Effective branding of the transaction's levels.</param>
    /// <returns>HTML page.</returns>
    private static string Build(
        ChannelDisplayInfo channel,
        string transactionType,
        DepartureRecord record,
        string? cspNonce,
        IConfirmationPromptLocalizer localizer,
        string language,
        CorePageTexts texts,
        CorePageBranding branding)
    {
        // WCAG 3.1.1: the heading and the button are either both in the language of the transaction or
        // both on the English base text, probed on the key of the heading as on the launch pages of the hop.
        var contentLanguage = HopLaunchPageHeading.ContentLanguage(localizer, transactionType, language);
        var heading = HopLaunchPageHeading.Text(
            channel.ChannelType, channel.DisplayName, transactionType, localizer, texts, contentLanguage);
        var buttonText = ChannelButton.Text(
            localizer,
            texts,
            channel.ChannelType,
            channel.DisplayName,
            HopLaunchPageHeading.IsSignIn(transactionType),
            contentLanguage);

        var nonceAttribute = string.IsNullOrEmpty(cspNonce)
            ? string.Empty
            : $" nonce=\"{WebUtility.HtmlEncode(cspNonce)}\"";

        var data = JsonSerializer.Serialize(
            new ScriptData(AuthPageConstants.ChannelDepartureStorageKey, record, channel.DeepLinkUrl),
            AuthPageScript.ConfigSerializerOptions);

        // The button is a plain link in the document: without the script it is the way on, and it opens the
        // channel in this tab, as the window's button of such a channel does. The script stands before the
        // content and hides it, so the content is never painted on the way; <noscript> would not do, since
        // it stays silent when a policy blocks the script, and the page would be left empty.
        return $$"""
            <!DOCTYPE html>
            <html lang="{{contentLanguage}}" {{CorePageHead.BuildThemeAttribute(branding)}}>
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1.0" />
              <meta name="robots" content="noindex" />
              <title>{{WebUtility.HtmlEncode(heading)}}</title>
              {{CorePageHead.BuildServicePageHead(branding, HopLaunchPageHeading.Css + LeavingCss)}}
            </head>
            <body>
              <script{{nonceAttribute}}>(function (d) { document.body.classList.add("{{LeavingClass}}"); try { window.sessionStorage.setItem(d.storageKey, JSON.stringify(d.record)); } catch (e) { } window.location.replace(d.target); })({{data}});</script>
              <div class="{{ContentClass}}">
              <main class="veriqa-card">
                {{HopLaunchPageHeading.Markup(channel.ChannelType, channel.IconSvgPath, heading)}}
                <a href="{{WebUtility.HtmlEncode(channel.DeepLinkUrl)}}" class="veriqa-btn {{ChannelButton.CssClass(channel.ChannelType)}}" rel="noreferrer">{{WebUtility.HtmlEncode(buttonText)}}</a>
              </main>
              {{CorePageAttribution.BuildLine(contentLanguage)}}
              </div>
            </body>
            </html>
            """;
    }

    /// <summary>
    /// The cancel of the transaction a refusal of the provider takes: the post of the cancel button of the
    /// pages held by the session identifier (<see cref="OidcEndpoints.TransactionCancel"/>, SPEC-007 UI-122),
    /// which ends a transaction of either type as declined by the user and answers with the receipt of the
    /// refusal. The button of the sign-in window is not the one taken: its answer is the redirect to the
    /// client, which a page may post towards only when its own policy allows the client as a form target,
    /// and it ends the browser check of the callback. A sign-in posts the cancel from the page of the
    /// channel and goes on to its callback, which finds the sign-in refused and takes <c>access_denied</c>
    /// to the client; a confirmation has no callback and shows the receipt.
    /// </summary>
    /// <param name="httpContext">Context of the request — the response the AntiForgery token is issued for.</param>
    /// <param name="transaction">The transaction of the page.</param>
    /// <param name="sessionId">Session identifier of the transaction.</param>
    /// <param name="continueUrl">Where the window would go on, rooted and with the path base.</param>
    /// <returns>The cancel; null when no AntiForgery token could be issued — a refusal then goes back by
    /// <c>return</c>, as a tab of the window does.</returns>
    private static DepartureCancel? CancelOf(
        HttpContext httpContext,
        Transaction transaction,
        string sessionId,
        string continueUrl)
    {
        if (AuthPageCancelForm.Issue(httpContext, OidcEndpoints.TransactionCancel) is not { } form)
        {
            return null;
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OidcConstants.SessionIdParameterName] = sessionId,
            [form.AntiforgeryFieldName] = form.AntiforgeryToken
        };
        var isSignIn = string.Equals(transaction.Type, TransactionTypes.Login, StringComparison.Ordinal);

        return new DepartureCancel($"{httpContext.Request.PathBase}{form.ActionUrl}", fields, isSignIn ? continueUrl : null);
    }

    /// <summary>
    /// The record of the tab, in the format the page of a web provider channel reads.
    /// </summary>
    /// <param name="Tx">Session identifier of the transaction.</param>
    /// <param name="Continue">Where the window would go on, rooted and with the path base.</param>
    /// <param name="Return">Where the tab comes back to — this request as it came, the way the window
    /// writes its own address — rooted and with the path base.</param>
    /// <param name="Cancel">The cancel a refusal of the provider takes; null — none could be issued.</param>
    private sealed record DepartureRecord(string Tx, string Continue, string Return, DepartureCancel? Cancel);

    /// <summary>
    /// The cancel of the record of the tab.
    /// </summary>
    /// <param name="Url">The address the cancel is posted to, rooted and with the path base.</param>
    /// <param name="Fields">The fields of the post by name: the session identifier and the AntiForgery token.</param>
    /// <param name="Next">Where the tab goes once the cancel is taken — the callback of a sign-in, rooted and
    /// with the path base; null — the tab shows the answer to the post.</param>
    private sealed record DepartureCancel(string Url, IReadOnlyDictionary<string, string> Fields, string? Next);

    /// <summary>
    /// What the script of the page is handed.
    /// </summary>
    /// <param name="StorageKey">Key of the record in the session storage of the tab.</param>
    /// <param name="Record">The record.</param>
    /// <param name="Target">The link of the channel the tab is replaced with.</param>
    private sealed record ScriptData(string StorageKey, DepartureRecord Record, string Target);
}
