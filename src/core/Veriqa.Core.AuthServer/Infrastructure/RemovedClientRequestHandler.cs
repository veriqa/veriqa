// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Refuses every request of a client that is unavailable by its entry in the <c>Veriqa:OpenIddict:Clients</c>
/// section (SPEC-002 §8.3): a client REMOVED from the section whose record is still in the OpenIddict store,
/// and a client whose entry is BROKEN (<see cref="ConfiguredClientEntries.IsBroken"/>). The record of a
/// broken client stays in the store — only a removed client's record is deleted — and the client is served
/// again as soon as a reload fixes its entry.
/// <para>
/// The authentication demand is the one step of the server pipeline shared by the authorization, token,
/// device authorization, introspection and revocation endpoints, so one handler covers them and every grant
/// of the token endpoint. The answer is the one OpenIddict gives for a client it does not know: to the caller,
/// a broken client, a removed client whose record is not deleted yet and one whose record is gone are the
/// same.
/// </para>
/// </summary>
internal sealed class RemovedClientRequestHandler
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessAuthenticationContext>
{
    /// <summary>
    /// OpenIddict application manager.
    /// </summary>
    private readonly IOpenIddictApplicationManager _applicationManager;

    /// <summary>
    /// Entries of the clients section.
    /// </summary>
    private readonly ConfiguredClientEntries _clientEntries;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<RemovedClientRequestHandler> _logger;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="applicationManager">OpenIddict application manager.</param>
    /// <param name="clientEntries">Entries of the clients section.</param>
    /// <param name="logger">Logger.</param>
    public RemovedClientRequestHandler(
        IOpenIddictApplicationManager applicationManager,
        ConfiguredClientEntries clientEntries,
        ILogger<RemovedClientRequestHandler> logger)
    {
        _applicationManager = applicationManager;
        _clientEntries = clientEntries;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessAuthenticationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The userinfo and verification endpoints name no client; their requests are not a client's own.
        if (string.IsNullOrEmpty(context.ClientId))
        {
            return;
        }

        // A broken entry is decided without the store. Its line is Information: the snapshot report has
        // already named the entry and the reason once, and a Warning per request would repeat it.
        if (_clientEntries.IsBroken(context.ClientId))
        {
            _logger.LogInformation(
                "Request of client {ClientId} to the {EndpointType} endpoint rejected: the entry of the client "
                + "in the Clients section is broken, and the client is unavailable until the entry is fixed",
                context.ClientId,
                context.EndpointType);
        }
        else if (await _clientEntries.IsRemovedAsync(
            _applicationManager, context.ClientId, context.CancellationToken))
        {
            _logger.LogWarning(
                "Request of client {ClientId} to the {EndpointType} endpoint rejected: the client was registered "
                + "from the Clients section, which has no entry for it any more",
                context.ClientId,
                context.EndpointType);
        }
        else
        {
            return;
        }

        // The error OpenIddict's own ValidateClientId picks for an unknown client on the same endpoint.
        context.Reject(
            error: context.EndpointType is OpenIddictServerEndpointType.Token
                or OpenIddictServerEndpointType.Introspection
                or OpenIddictServerEndpointType.Revocation
                or OpenIddictServerEndpointType.DeviceAuthorization
                or OpenIddictServerEndpointType.PushedAuthorization
                    ? OpenIddictConstants.Errors.InvalidClient
                    : OpenIddictConstants.Errors.InvalidRequest,
            description: OpenIddictResources.FormatID2052(OpenIddictConstants.Parameters.ClientId),
            uri: OpenIddictResources.FormatID8000(OpenIddictResources.ID2052));
    }
}
