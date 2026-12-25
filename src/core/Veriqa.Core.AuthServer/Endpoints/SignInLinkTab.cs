// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.Infrastructure;
using Veriqa.Core.ChannelAdapter.Abstractions;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.Endpoints;

/// <summary>
/// Answers the page of a link of a sign-in letter whether its tab goes on with the sign-in itself, and where
/// to (SPEC-016 EM-218): the tab is the browser the sign-in was started in when it carries the cookie of the
/// tab of a letter naming the sign-in and its browser nonce — the cookie <see cref="AuthorizeEndpoint"/> sets
/// beside the one of the callback, with the same attributes (<see cref="CookieValue"/>). It then goes to the
/// callback, which checks that browser again, as it does for the sign-in window.
/// </summary>
/// <remarks>
/// Scoped: the record of the client is read through the OpenIddict application manager of the request.
/// </remarks>
internal sealed class SignInLinkTab : ISignInLinkTab
{
    /// <summary>
    /// Separates the session identifier of the sign-in from its browser nonce in the cookie of the tab of a
    /// letter: neither the Base62 identifier nor the Base64 nonce contains it.
    /// </summary>
    private const char CookieValueSeparator = '.';

    /// <summary>
    /// Manager of the OpenIddict client records — the application type of the client of the sign-in.
    /// </summary>
    private readonly IOpenIddictApplicationManager _applicationManager;

    /// <summary>
    /// Creates the answer of the tab of a link.
    /// </summary>
    /// <param name="applicationManager">Manager of the OpenIddict client records.</param>
    public SignInLinkTab(IOpenIddictApplicationManager applicationManager)
    {
        _applicationManager = applicationManager ?? throw new ArgumentNullException(nameof(applicationManager));
    }

    /// <inheritdoc />
    public async ValueTask<string?> ContinuationAsync(
        HttpContext httpContext,
        Transaction transaction,
        bool webClientsOnly,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(transaction);

        // A sign-in started in a browser only: the callback that issues the code to that browser is a part of
        // OpenID Connect a confirmation does not have, and a sign-in started by a device has no browser.
        if (transaction.Type is not TransactionTypes.Login
            || transaction.OidcContext is not { BrowserNonce: { Length: > 0 } browserNonce } oidcContext
            || transaction.IsStartedByDevice())
        {
            return null;
        }

        var linkTabCookie = httpContext.Request.Cookies[OidcConstants.EmailLinkTabCookieName];
        if (!string.Equals(linkTabCookie, CookieValue(transaction.Id, browserNonce), StringComparison.Ordinal))
        {
            return null;
        }

        if (webClientsOnly && !await IsWebClientAsync(oidcContext.ClientId, cancellationToken))
        {
            return null;
        }

        return AuthorizeCallbackEndpoint.CallbackLocation(httpContext, transaction.Id);
    }

    /// <inheritdoc />
    public TransactionId? TransactionOfTab(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (httpContext.Request.Cookies[OidcConstants.EmailLinkTabCookieName] is not { } linkTabCookie)
        {
            return null;
        }

        var separator = linkTabCookie.IndexOf(CookieValueSeparator, StringComparison.Ordinal);

        return separator > 0 ? SessionIdMapper.ToTransactionId(linkTabCookie[..separator]) : null;
    }

    /// <summary>
    /// The value of the cookie of the tab of a letter: the session identifier of the sign-in and its browser
    /// nonce. The identifier lets the page of a link find the sign-in when the letter no longer names it — a
    /// spent letter is gone from the store; the nonce proves the browser, as the cookie of the callback does.
    /// </summary>
    /// <param name="transactionId">The sign-in.</param>
    /// <param name="browserNonce">The browser nonce of the sign-in.</param>
    /// <returns>The value of the cookie.</returns>
    internal static string CookieValue(TransactionId transactionId, string browserNonce) =>
        $"{SessionIdMapper.ToSessionId(transactionId)}{CookieValueSeparator}{browserNonce}";

    /// <summary>
    /// Whether the client of the sign-in is known to the server and its application type is not native. A
    /// client stating no type is a web one — the default of OpenID Connect Dynamic Client Registration §2.
    /// </summary>
    /// <param name="clientId">The client of the sign-in.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>true — a known client that is not native.</returns>
    private async ValueTask<bool> IsWebClientAsync(string? clientId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(clientId)
            || await _applicationManager.FindByClientIdAsync(clientId, cancellationToken) is not { } application)
        {
            return false;
        }

        var applicationType = await _applicationManager.GetApplicationTypeAsync(application, cancellationToken);

        return !string.Equals(applicationType, OpenIddictConstants.ApplicationTypes.Native, StringComparison.Ordinal);
    }
}
