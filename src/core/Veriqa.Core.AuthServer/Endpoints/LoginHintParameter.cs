// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace Veriqa.Core.AuthServer.Endpoints;

/// <summary>
/// The <c>login_hint</c> a relying party states for a sign-in or a confirmation (OIDC Core §3.1.2.1): which
/// value is kept, and when a hint of a sign-in is a trusted one. The hint is optional by the standard, so a
/// value that is not kept is dropped without an error. It is personal data: nothing here writes it anywhere.
/// </summary>
internal static class LoginHintParameter
{
    /// <summary>
    /// The longest hint kept, in characters: an address is at most 254 octets (RFC 5321 §4.5.3.1.3), and the
    /// identifier of an account of a provider is shorter still.
    /// </summary>
    internal const int MaxLength = 256;

    /// <summary>
    /// The hint as it is kept: the value itself, unless it is blank, longer than <see cref="MaxLength"/> or
    /// carries a control character.
    /// </summary>
    /// <param name="value">The hint as stated.</param>
    /// <returns>The hint to keep; null — none is kept.</returns>
    public static string? Accept(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > MaxLength || value.Any(char.IsControl)
            ? null
            : value;

    /// <summary>
    /// Whether the authorization request being served was pushed (RFC 9126) by an authenticated confidential
    /// client, so that its <c>login_hint</c> is one the browser could not have put there.
    /// </summary>
    /// <remarks>
    /// OpenIddict 7 keeps a pushed request in a request token and, when the browser brings its
    /// <c>request_uri</c>, replaces the whole request with the parameters the client pushed: a parameter
    /// the browser added beside the <c>request_uri</c> does not reach the endpoint. The request token says
    /// which kind of request it holds — a pushed one or one the server cached itself — and the endpoint
    /// reads it from the authentication of the server scheme. The client is authenticated at the push only
    /// when it is not a public one: OpenIddict requires the credentials of every other client there. The
    /// type is read from the record of the client, the source OpenIddict itself decides by.
    /// </remarks>
    /// <param name="httpContext">The authorization request, already validated by OpenIddict.</param>
    /// <param name="clientId">The client of the request.</param>
    /// <returns>true — a pushed request of a confidential client.</returns>
    public static async ValueTask<bool> IsPushedByConfidentialClientAsync(HttpContext httpContext, string? clientId)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (string.IsNullOrEmpty(clientId))
        {
            return false;
        }

        var authentication = await httpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var requestToken = authentication.Properties?.GetParameter<ClaimsPrincipal>(
            OpenIddictServerAspNetCoreConstants.Properties.RequestTokenPrincipal);
        if (!string.Equals(
                requestToken?.GetClaim(OpenIddictConstants.Claims.Private.RequestTokenType),
                OpenIddictConstants.RequestTokenTypes.Private.PushedAuthorizationRequest,
                StringComparison.Ordinal))
        {
            return false;
        }

        var applicationManager = httpContext.RequestServices.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applicationManager.FindByClientIdAsync(clientId, httpContext.RequestAborted);

        return application is not null
            && await applicationManager.HasClientTypeAsync(
                application, OpenIddictConstants.ClientTypes.Confidential, httpContext.RequestAborted);
    }
}
