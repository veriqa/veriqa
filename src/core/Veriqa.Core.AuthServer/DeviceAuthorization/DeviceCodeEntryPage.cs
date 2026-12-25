// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using OpenIddict.Abstractions;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.UI;
using Veriqa.Core.ChannelAdapter.Pipeline;
using Veriqa.Core.ChannelAdapter.UI;

namespace Veriqa.Core.AuthServer.DeviceAuthorization;

/// <summary>
/// The page of the verification address a person types the code of the device on (RFC 8628 §3.3) — the spare
/// way in when the QR code of the device cannot be scanned.
/// <para>
/// Built with no transaction at hand: the language comes from the request and the branding from the core
/// level. A code that was not accepted is answered by this same page with one line of error, the same
/// whatever the reason — telling an unknown code from an expired one would help to guess a live one. The
/// page never shows the code back.
/// </para>
/// </summary>
internal static class DeviceCodeEntryPage
{
    /// <summary>
    /// Title Natural Key of the page.
    /// </summary>
    private const string PageTitle = "Sign in on your device";

    /// <summary>
    /// Natural Key of the instruction, which is the name of the field as well.
    /// </summary>
    private const string Instruction = "Enter the code shown on your device";

    /// <summary>
    /// Natural Key of the error of a code that was not accepted.
    /// </summary>
    private const string CodeRefused = "The code is wrong or no longer valid";

    /// <summary>
    /// Natural Key of the button.
    /// </summary>
    private const string ContinueButton = "Continue";

    /// <summary>
    /// Shape of the code the device shows: twelve digits in groups of four.
    /// </summary>
    private const string CodePlaceholder = "0000-0000-0000";

    /// <summary>
    /// Identifier of the instruction the field is named by.
    /// </summary>
    private const string InstructionId = "veriqa-device-code-label";

    /// <summary>
    /// Identifier of the error the field refers to.
    /// </summary>
    private const string ErrorId = "veriqa-device-code-error";

    /// <summary>
    /// Builds the page.
    /// </summary>
    /// <param name="codeRefused">Whether a code was presented and not accepted.</param>
    /// <param name="antiforgeryFormFieldName">AntiForgery token field name.</param>
    /// <param name="antiforgeryToken">AntiForgery request token value.</param>
    /// <param name="pathBase">Path base the application is hosted under (empty — the site root).</param>
    /// <param name="localizer">Locale-file localizer (Natural Key → localized text).</param>
    /// <param name="language">Language detected from the request.</param>
    /// <param name="branding">Effective branding of the core level.</param>
    /// <returns>HTML page.</returns>
    public static string Build(
        bool codeRefused,
        string? antiforgeryFormFieldName,
        string? antiforgeryToken,
        string pathBase,
        IConfirmationPromptLocalizer localizer,
        string language,
        CorePageBranding? branding)
    {
        ArgumentNullException.ThrowIfNull(pathBase);
        ArgumentNullException.ThrowIfNull(localizer);

        // WCAG 3.1.1: the page is either fully in the requested language or fully on the English base text,
        // so the lang attribute stays truthful.
        var contentLanguage = AuthPageLocalization.ResolveContentLanguage(localizer, PageTitle, language);
        var title = AuthPageLocalization.Localize(localizer, PageTitle, contentLanguage);
        var instruction = AuthPageLocalization.Localize(localizer, Instruction, contentLanguage);
        var continueText = AuthPageLocalization.Localize(localizer, ContinueButton, contentLanguage);

        // The error is rendered with the page, so the field states it as well: a screen reader reads the
        // line when the focus lands in the field.
        var fieldState = codeRefused ? $""" aria-invalid="true" aria-describedby="{ErrorId}" """ : " ";
        var error = codeRefused
            ? $"""<p class="veriqa-msg err" id="{ErrorId}" role="status">{WebUtility.HtmlEncode(AuthPageLocalization.Localize(localizer, CodeRefused, contentLanguage))}</p>"""
            : string.Empty;

        return $$"""
            <!DOCTYPE html>
            <html lang="{{contentLanguage}}" {{CorePageHead.BuildThemeAttribute(branding)}}>
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1.0" />
              <meta name="robots" content="noindex" />
              <title>{{WebUtility.HtmlEncode(title)}}</title>
              {{CorePageHead.BuildServicePageHead(branding)}}
            </head>
            <body>
              <main class="veriqa-card">
                <h1 class="veriqa-title">{{WebUtility.HtmlEncode(title)}}</h1>
                <p class="veriqa-instruction" id="{{InstructionId}}">{{WebUtility.HtmlEncode(instruction)}}</p>
                <form method="post" action="{{WebUtility.HtmlEncode(pathBase + OidcEndpoints.DeviceVerification)}}">
                  <input type="hidden" name="{{WebUtility.HtmlEncode(antiforgeryFormFieldName)}}" value="{{WebUtility.HtmlEncode(antiforgeryToken)}}" />
                  <div class="veriqa-field">
                    <input class="veriqa-input veriqa-code-input" type="text" name="{{OpenIddictConstants.Parameters.UserCode}}"
                      inputmode="numeric" autocomplete="off" placeholder="{{CodePlaceholder}}"
                      aria-labelledby="{{InstructionId}}"{{fieldState}}required autofocus />
                    {{error}}
                  </div>
                  <button type="submit" class="veriqa-btn">{{WebUtility.HtmlEncode(continueText)}}</button>
                </form>
              </main>
              {{CorePageAttribution.BuildLine(contentLanguage)}}
            </body>
            </html>
            """;
    }
}
