// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;
using OpenIddict.Validation;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Refuses the access token a client obtained for ITSELF by the Client Credentials Grant while the client is
/// unavailable by its entry in the <c>Veriqa:OpenIddict:Clients</c> section (SPEC-002 §8.3): removed from the
/// section after the token was issued, or stating a BROKEN entry (<see cref="ConfiguredClientEntries.IsBroken"/>).
/// Such a token is what the server APIs of the core are called with, the creation of a confirmation among
/// them: without this rule an unavailable client could no longer start a sign-in but would go on creating
/// confirmations until the token expired. The record of a broken client stays in the store, and its tokens
/// are accepted again as soon as a reload fixes its entry. A token issued for a signed-in user is left alone:
/// it is not a request of the client.
/// </summary>
internal sealed class RemovedClientAccessTokenHandler
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>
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
    private readonly ILogger<RemovedClientAccessTokenHandler> _logger;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="applicationManager">OpenIddict application manager.</param>
    /// <param name="clientEntries">Entries of the clients section.</param>
    /// <param name="logger">Logger.</param>
    public RemovedClientAccessTokenHandler(
        IOpenIddictApplicationManager applicationManager,
        ConfiguredClientEntries clientEntries,
        ILogger<RemovedClientAccessTokenHandler> logger)
    {
        _applicationManager = applicationManager;
        _clientEntries = clientEntries;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!ClientCredentialsToken.TryGetClientId(context.AccessTokenPrincipal, out var clientId))
        {
            return;
        }

        // A broken entry is decided without the store. Its line is Information: the snapshot report has
        // already named the entry and the reason once, and a Warning per request would repeat it.
        if (_clientEntries.IsBroken(clientId))
        {
            _logger.LogInformation(
                "Access token of client {ClientId} rejected: the entry of the client in the Clients section is "
                + "broken, and the client is unavailable until the entry is fixed",
                clientId);
        }
        else if (await _clientEntries.IsRemovedAsync(_applicationManager, clientId, context.CancellationToken))
        {
            _logger.LogWarning(
                "Access token of client {ClientId} rejected: the client was registered from the Clients section, "
                + "which has no entry for it any more",
                clientId);
        }
        else
        {
            return;
        }

        // The answer OpenIddict gives to a revoked token: the client can no longer use this one.
        context.Reject(
            error: OpenIddictConstants.Errors.InvalidToken,
            description: OpenIddictResources.GetResourceString(OpenIddictResources.ID2019),
            uri: OpenIddictResources.FormatID8000(OpenIddictResources.ID2019));
    }
}
