// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Transport security requirement of the OIDC endpoints with the trusted back-channel networks set,
/// taking the place of OpenIddict's own requirement (its descriptor is removed from the pipeline in the
/// same registration that adds this handler, at the same order and with the same filters). OpenIddict
/// can only switch its requirement off for every endpoint at once; this handler keeps it for the browser
/// endpoints and relaxes it for the server-to-server ones (SPEC-002 §12.1):
/// <list type="bullet">
/// <item>a request over HTTPS passes, exactly as before;</item>
/// <item>a request over HTTP to token, userinfo, introspection, revocation, pushed authorization, the key
/// set or discovery passes when the connection address belongs to one of the trusted networks;</item>
/// <item>any other request over HTTP is refused with the very error OpenIddict's own requirement
/// returns.</item>
/// </list>
/// The connection address is the one the forwarded-headers middleware leaves (SPEC-002 §12.5): a
/// forwarded-for header from a source it does not trust never reaches it, and no header is read here.
/// </summary>
internal sealed class TrustedNetworkTransportSecurityHandler
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessRequestContext>
{
    /// <summary>
    /// Networks whose connections may call the server-to-server endpoints over HTTP.
    /// </summary>
    private readonly TrustedNetworkSet _trustedNetworks;

    /// <summary>
    /// Creates the handler over the networks parsed at registration.
    /// </summary>
    /// <param name="trustedNetworks">Networks whose connections may call the server-to-server endpoints over HTTP.</param>
    public TrustedNetworkTransportSecurityHandler(TrustedNetworkSet trustedNetworks)
    {
        ArgumentNullException.ThrowIfNull(trustedNetworks);

        _trustedNetworks = trustedNetworks;
    }

    /// <inheritdoc />
    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The filter of the descriptor guarantees an ASP.NET Core request, as for the handler replaced.
        var httpRequest = context.Transaction.GetHttpRequest()
            ?? throw new InvalidOperationException(OpenIddictResources.GetResourceString(OpenIddictResources.ID0114));

        // A request no endpoint claims is not an OIDC request, and the replaced handler let it through too.
        if (context.EndpointType is OpenIddictServerEndpointType.Unknown || httpRequest.IsHttps)
        {
            return ValueTask.CompletedTask;
        }

        if (IsServerToServer(context.EndpointType)
            && _trustedNetworks.Contains(httpRequest.HttpContext.Connection.RemoteIpAddress))
        {
            return ValueTask.CompletedTask;
        }

        context.Reject(
            error: OpenIddictConstants.Errors.InvalidRequest,
            description: OpenIddictResources.GetResourceString(OpenIddictResources.ID2083),
            uri: OpenIddictResources.FormatID8000(OpenIddictResources.ID2083));

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Whether the endpoint is called by a server rather than by a browser — the endpoints that may be
    /// called over HTTP from a trusted network. Every other endpoint, the authorization and end session
    /// endpoints among them, keeps requiring HTTPS.
    /// </summary>
    /// <param name="endpointType">Endpoint of the request.</param>
    /// <returns><c>true</c> — a server-to-server endpoint.</returns>
    private static bool IsServerToServer(OpenIddictServerEndpointType endpointType) =>
        endpointType is OpenIddictServerEndpointType.Token
            or OpenIddictServerEndpointType.UserInfo
            or OpenIddictServerEndpointType.Introspection
            or OpenIddictServerEndpointType.Revocation
            or OpenIddictServerEndpointType.PushedAuthorization
            or OpenIddictServerEndpointType.JsonWebKeySet
            or OpenIddictServerEndpointType.Configuration;
}
