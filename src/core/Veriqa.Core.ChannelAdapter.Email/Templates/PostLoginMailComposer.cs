// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using System.Text;

using Veriqa.Core.ChannelAdapter.Domain;

namespace Veriqa.Core.ChannelAdapter.Email.Templates;

/// <summary>
/// Assembles the mail of the post-completion action of a sign-in (SPEC-016 EM-220) around a text the core
/// has already rendered: the subject and the plain text come from the message of the action's kind, the
/// link buttons from the levels of the deployment. Unlike <see cref="EmailMessageComposer"/> it renders no
/// template — the text reaches the channel as plain text — so it only wraps that text in the frame the
/// sign-in mail is drawn in and puts the buttons under it.
/// </summary>
/// <remarks>
/// Every value is escaped for HTML: the text carries the claims of the identity, the labels and the
/// addresses are configured, and none of them may arrive in the HTML part as live markup (core-rules §10).
/// The document declares no language: the channel is not told the locale the text was rendered in, and a
/// wrong tag is worse than none (WCAG 3.1.1).
/// </remarks>
internal static class PostLoginMailComposer
{
    /// <summary>
    /// Separator of the paragraphs of a plain text.
    /// </summary>
    private const string ParagraphSeparator = "\n\n";

    /// <summary>
    /// Separator of the lines of a plain text.
    /// </summary>
    private const string LineSeparator = "\n";

    /// <summary>
    /// Line break of a Windows-style plain text, normalized to <see cref="LineSeparator"/>.
    /// </summary>
    private const string CarriageReturnLineFeed = "\r\n";

    /// <summary>
    /// Line break inside an HTML paragraph.
    /// </summary>
    private const string HtmlLineBreak = "<br />";

    /// <summary>
    /// Separator between the label of a link button and its address in the plain-text part.
    /// </summary>
    private const string PlainLinkSeparator = ": ";

    /// <summary>
    /// Builds the mail: an HTML part with the text and a link button per <paramref name="links"/>, and a
    /// plain-text part with the text and the address of each button.
    /// </summary>
    /// <param name="subject">Subject of the mail; also the title of the HTML document. Never empty.</param>
    /// <param name="text">Plain text of the message.</param>
    /// <param name="links">Link buttons in display order; each carries an address. Empty — a mail without buttons.</param>
    /// <returns>The ready mail; it references no image.</returns>
    public static EmailBodyContent Compose(string subject, string text, IReadOnlyList<ChannelActionButton> links)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(links);

        var paragraphs = text.Replace(CarriageReturnLineFeed, LineSeparator, StringComparison.Ordinal)
            .Split(ParagraphSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new EmailBodyContent(
            subject,
            BuildHtml(subject, paragraphs, links),
            BuildPlain(paragraphs, links),
            EmbedsQrImage: false);
    }

    /// <summary>
    /// Builds the HTML part in the frame of the sign-in mail: a centred card, the text in paragraphs and a
    /// dark button per link.
    /// </summary>
    /// <param name="subject">Subject — the document title.</param>
    /// <param name="paragraphs">Paragraphs of the text.</param>
    /// <param name="links">Link buttons.</param>
    /// <returns>The HTML document.</returns>
    private static string BuildHtml(string subject, string[] paragraphs, IReadOnlyList<ChannelActionButton> links)
    {
        var textBlock = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            var lines = paragraph.Split(LineSeparator).Select(WebUtility.HtmlEncode);

            textBlock.Append(
                $$"""
                              <p style="margin:0 0 16px;">{{string.Join(HtmlLineBreak, lines)}}</p>

                """);
        }

        var buttonRows = new StringBuilder();
        foreach (var link in links)
        {
            buttonRows.Append(
                $$"""
                          <tr>
                            <td align="center" style="padding-bottom:16px;">
                              <a href="{{WebUtility.HtmlEncode(link.Url)}}"
                                 style="display:inline-block;background:#111827;color:#ffffff;text-decoration:none;padding:14px 32px;border-radius:8px;font-size:16px;font-weight:600;">{{WebUtility.HtmlEncode(link.Label)}}</a>
                            </td>
                          </tr>

                """);
        }

        return $$"""
            <!DOCTYPE html>
            <html>
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1.0" />
              <title>{{WebUtility.HtmlEncode(subject)}}</title>
            </head>
            <body style="margin:0;padding:0;background:#f5f5f5;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;">
              <table width="100%" cellpadding="0" cellspacing="0" style="background:#f5f5f5;padding:40px 0;">
                <tr>
                  <td align="center">
                    <table width="520" cellpadding="0" cellspacing="0" style="background:#ffffff;border-radius:12px;padding:40px;box-shadow:0 4px 20px rgba(0,0,0,0.08);">
                      <tr>
                        <td style="color:#555;font-size:16px;line-height:1.6;padding-bottom:16px;">
            {{textBlock}}            </td>
                      </tr>
            {{buttonRows}}        </table>
                  </td>
                </tr>
              </table>
            </body>
            </html>
            """;
    }

    /// <summary>
    /// Builds the plain-text part: the text, then a line per link with its label and its address — a
    /// client without HTML shows the address the button opens.
    /// </summary>
    /// <param name="paragraphs">Paragraphs of the text.</param>
    /// <param name="links">Link buttons.</param>
    /// <returns>The plain text.</returns>
    private static string BuildPlain(string[] paragraphs, IReadOnlyList<ChannelActionButton> links)
    {
        var plain = new StringBuilder(string.Join(ParagraphSeparator, paragraphs));

        foreach (var link in links)
        {
            plain.Append(ParagraphSeparator)
                .Append(link.Label)
                .Append(PlainLinkSeparator)
                .Append(link.Url);
        }

        return plain.ToString();
    }
}
