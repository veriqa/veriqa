// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Transport security requirement of the server APIs of the core — the endpoints carrying
/// <see cref="ServerApiTransportMetadata"/> (SPEC-002 §12.1). It runs in the authentication of the
/// OpenIddict validation scheme, before the access token is read, so a request over plain HTTP is refused
/// on its transport whether it carries a token or not — and, in a pipeline that authenticates before the
/// rate limiter, as <c>UseVeriqaAuthServer</c> does, before the rate limiter is reached. The refusal
/// becomes the challenge of the scheme: <c>400</c> with the very error the OIDC endpoints return.
/// The marker is read from the endpoint routing has already selected, so the rule assumes the endpoint is
/// selected before the scheme authenticates. Every shipped pipeline meets this: the validation scheme is not
/// the default one and is authenticated by the authorization of the route. A host that authenticates the
/// scheme before routing leaves the request with no endpoint, and the rule does not apply.
/// <list type="bullet">
/// <item>an endpoint without the marker, or no endpoint, is left alone — the other routes of the scheme
/// keep their answer to HTTP;</item>
/// <item>with the transport requirement of the server switched off, the rule is off too, as for the OIDC
/// endpoints;</item>
/// <item>a request over HTTPS passes, and so does one over HTTP from a trusted back-channel network.</item>
/// </list>
/// The connection address is the one the forwarded-headers middleware leaves (SPEC-002 §12.5); no header is
/// read here.
/// </summary>
internal sealed class ServerApiTransportSecurityHandler
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>
{
    /// <summary>
    /// Networks whose connections may call the server APIs over HTTP.
    /// </summary>
    private readonly TrustedNetworkSet _trustedNetworks;

    /// <summary>
    /// Options of the server ASP.NET Core integration, which state whether its transport requirement is on.
    /// </summary>
    private readonly IOptionsMonitor<OpenIddictServerAspNetCoreOptions> _serverOptions;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="trustedNetworks">Networks whose connections may call the server APIs over HTTP.</param>
    /// <param name="serverOptions">Options of the server ASP.NET Core integration.</param>
    public ServerApiTransportSecurityHandler(
        TrustedNetworkSet trustedNetworks,
        IOptionsMonitor<OpenIddictServerAspNetCoreOptions> serverOptions)
    {
        ArgumentNullException.ThrowIfNull(trustedNetworks);
        ArgumentNullException.ThrowIfNull(serverOptions);

        _trustedNetworks = trustedNetworks;
        _serverOptions = serverOptions;
    }

    /// <inheritdoc />
    public ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The filter of the descriptor guarantees an ASP.NET Core request.
        var httpRequest = context.Transaction.GetHttpRequest()
            ?? throw new InvalidOperationException(OpenIddictResources.GetResourceString(OpenIddictResources.ID0114));

        if (httpRequest.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ServerApiTransportMetadata>() is null
            || _serverOptions.CurrentValue.DisableTransportSecurityRequirement
            || httpRequest.IsHttps
            || _trustedNetworks.Contains(httpRequest.HttpContext.Connection.RemoteIpAddress))
        {
            return ValueTask.CompletedTask;
        }

        context.Reject(
            error: OpenIddictConstants.Errors.InvalidRequest,
            description: OpenIddictResources.GetResourceString(OpenIddictResources.ID2083),
            uri: OpenIddictResources.FormatID8000(OpenIddictResources.ID2083));

        return ValueTask.CompletedTask;
    }
}
