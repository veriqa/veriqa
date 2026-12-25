// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Server;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// States the <c>authorization_endpoint</c> of the discovery document from the configured Issuer rather
/// than from the address of the request, with the trusted back-channel networks set (SPEC-002 §12.1): a
/// server reading discovery at an internal address over HTTP still hands the browser the public HTTPS
/// address. It runs after OpenIddict has attached the issuer and before it attaches the endpoints, which
/// write only the addresses still unset — so the server-to-server addresses keep coming from the address
/// of the request, built by OpenIddict itself. The authorization endpoint is the one browser endpoint the
/// document states.
/// </summary>
internal sealed class IssuerAuthorizationEndpointHandler
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>
{
    /// <summary>
    /// Separator a path base has to end with for a relative address to be resolved under it.
    /// </summary>
    private const char PathSeparator = '/';

    /// <inheritdoc />
    public ValueTask HandleAsync(OpenIddictServerEvents.HandleConfigurationRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The startup validation refuses the mode without an Issuer; without one the document is left to
        // OpenIddict, which states every address from the request.
        var issuer = context.Options.Issuer;
        var authorizationEndpoint = context.Options.AuthorizationEndpointUris.FirstOrDefault();
        if (issuer is null || authorizationEndpoint is null)
        {
            return ValueTask.CompletedTask;
        }

        context.AuthorizationEndpoint = new Uri(WithTrailingSeparator(issuer), authorizationEndpoint);

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Makes the path of the Issuer end with the separator, so that the relative address of the endpoint
    /// is resolved under it: <c>https://ex.com/auth</c> and <c>https://ex.com/auth/</c> both give
    /// <c>https://ex.com/auth/connect/authorize</c>. Without it the last segment of the path would be
    /// replaced. OpenIddict resolves its own addresses against the base address of the request the same way.
    /// </summary>
    /// <param name="issuer">Configured Issuer.</param>
    /// <returns>The Issuer with a path ending in the separator.</returns>
    private static Uri WithTrailingSeparator(Uri issuer) =>
        issuer.AbsolutePath.EndsWith(PathSeparator)
            ? issuer
            : new UriBuilder(issuer) { Path = issuer.AbsolutePath + PathSeparator }.Uri;
}
