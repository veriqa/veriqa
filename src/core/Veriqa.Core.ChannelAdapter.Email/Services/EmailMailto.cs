// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.ChannelAdapter.Email.Services;

/// <summary>
/// The <c>mailto:</c> link of a prefilled mail — the one place every such link of the adapter is built.
/// </summary>
internal static class EmailMailto
{
    /// <summary>
    /// Line break of the body of a mail in a <c>mailto:</c> link: RFC 6068 §5 requires <c>%0D%0A</c>.
    /// Gmail joins the lines of a body whose breaks are a bare <c>%0A</c>.
    /// </summary>
    private const string BodyLineBreak = "\r\n";

    /// <summary>
    /// Assembles the link. The recipient stays a literal addr-spec — do NOT percent-encode it:
    /// <see cref="Uri.EscapeDataString(string)"/> would encode the "@" to "%40", and many phone QR scanners
    /// and mail clients then fail to recognize <c>mailto:{token}%40{domain}</c> as an email and show the raw
    /// string instead of opening the mail client. Only the subject and the body, free text, are
    /// percent-encoded.
    /// </summary>
    /// <param name="recipient">The recipient address, already mailto-safe: "@" and "+" stand in it as they
    /// are (RFC 6068 §2).</param>
    /// <param name="subject">The subject of the mail.</param>
    /// <param name="body">The body of the mail, with line breaks of any form.</param>
    /// <returns>The mailto link.</returns>
    public static string Build(string recipient, string subject, string body) =>
        $"{Uri.UriSchemeMailto}:{recipient}"
        + $"?subject={Uri.EscapeDataString(subject)}"
        + $"&body={Uri.EscapeDataString(body.ReplaceLineEndings(BodyLineBreak))}";
}
