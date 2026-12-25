// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Constants;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Background service for registering OIDC clients in OpenIddict at application startup.
/// Reads the client configuration from OidcClientsOptions. Every record it writes carries the
/// <see cref="ConfiguredClientMark"/>, by which a client later removed from the configuration is told from
/// one the integrator registered (SPEC-002 §8.3).
/// <para>
/// A client whose entry is broken (<see cref="ConfiguredClientEntries.IsBroken"/>) leaves the store as it is:
/// it is neither created nor updated, since synchronizing the record with a broken entry would be applying
/// that entry, and its record — if a previous start wrote one — is not deleted either. A start whose clients
/// section states entries that are ALL broken, with no client added in code, is refused: the host would come
/// up without a single available client.
/// </para>
/// <para>
/// The broken entries are known here because the first walk of the configuration snapshot, which publishes
/// the records it throws out, is a hosted service registered — and therefore started — before this one.
/// </para>
/// </summary>
public sealed class ClientSeeder : IHostedService
{
    /// <summary>
    /// Service provider for creating a scope.
    /// </summary>
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// OIDC client settings.
    /// </summary>
    private readonly OidcClientsOptions _clientsOptions;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<ClientSeeder> _logger;

    /// <summary>
    /// Initializes the client registration service.
    /// </summary>
    /// <param name="serviceProvider">Service provider.</param>
    /// <param name="clientsOptions">OIDC client settings.</param>
    /// <param name="logger">Logger.</param>
    public ClientSeeder(
        IServiceProvider serviceProvider,
        IOptions<OidcClientsOptions> clientsOptions,
        ILogger<ClientSeeder> logger)
    {
        _serviceProvider = serviceProvider;
        _clientsOptions = clientsOptions.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // The method refuses a start without a single available client, then registers every OIDC client
        // whose entry is not broken in OpenIddict

        // Taken from the provider rather than the constructor: the constructor is public API.
        var clientEntries = _serviceProvider.GetRequiredService<ConfiguredClientEntries>();

        EnsureNotEveryClientIsBroken(clientEntries);

        if (_clientsOptions.Clients.Count is 0)
        {
            _logger.LogWarning("The OIDC client list is empty — no clients will be registered");
            return;
        }

        // The permission of the pushed authorization endpoint follows the endpoint the server actually
        // registered, so a client is granted it exactly when discovery announces the endpoint. Read from the
        // monitor OpenIddict itself reads its options from, so the options are not built a second time.
        var pushedAuthorizationEnabled = _serviceProvider
            .GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>()
            .CurrentValue.PushedAuthorizationEndpointUris.Count is not 0;

        await using var scope = _serviceProvider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

        foreach (var clientOptions in _clientsOptions.Clients)
        {
            if (!string.IsNullOrEmpty(clientOptions.ClientId) && clientEntries.IsBroken(clientOptions.ClientId))
            {
                _logger.LogInformation(
                    "Client {ClientId} is not registered or updated: its entry in the Clients section is broken",
                    clientOptions.ClientId);

                continue;
            }

            await SeedClientAsync(manager, clientOptions, pushedAuthorizationEnabled, cancellationToken);
        }
    }

    /// <summary>
    /// Refuses the start when the clients section states entries, every one of them is broken, and no client
    /// was added in code: the host would come up with no client able to sign anybody in.
    /// </summary>
    /// <param name="clientEntries">Entries of the clients section.</param>
    /// <exception cref="InvalidOperationException">Every client the section states is broken.</exception>
    private void EnsureNotEveryClientIsBroken(ConfiguredClientEntries clientEntries)
    {
        var stated = clientEntries.StatedClientIds();

        if (stated.Count is 0 || !stated.All(clientEntries.IsBroken))
        {
            return;
        }

        // A client the options hold and the section does not state was added in code; it keeps the host useful.
        if (_clientsOptions.Clients.Any(client =>
            !string.IsNullOrEmpty(client.ClientId) && !stated.Contains(client.ClientId, StringComparer.Ordinal)))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Every client entry of {OidcClientsOptions.SectionName}:{nameof(OidcClientsOptions.Clients)} is "
            + $"broken, and no client is added in code: {string.Join(", ", stated)}. The host does not start "
            + "without a single available client; the configuration snapshot report names the reason of each "
            + "entry.");
    }

    /// <summary>
    /// Registers a single OIDC client in OpenIddict.
    /// If the client already exists — updates its configuration.
    /// If it does not exist — creates a new one.
    /// </summary>
    /// <param name="manager">OpenIddict application manager.</param>
    /// <param name="clientOptions">Client parameters.</param>
    /// <param name="pushedAuthorizationEnabled">Whether the server has the pushed authorization endpoint.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private async Task SeedClientAsync(
        IOpenIddictApplicationManager manager,
        OidcClientOptions clientOptions,
        bool pushedAuthorizationEnabled,
        CancellationToken cancellationToken)
    {
        // The method creates or updates an OpenIddict client from configuration

        if (string.IsNullOrEmpty(clientOptions.ClientId))
        {
            _logger.LogWarning("ClientId is not set — client skipped");
            return;
        }

        try
        {
            var descriptor = BuildDescriptor(clientOptions, pushedAuthorizationEnabled);
            ConfiguredClientMark.Set(descriptor);

            var existingClient = await manager.FindByClientIdAsync(clientOptions.ClientId, cancellationToken);

            if (existingClient is not null)
            {
                // Update the existing client to sync the configuration
                // without deletion (preserves active tokens and authorizations).
                // The source of truth remains the descriptor built from configuration,
                // so we apply it to the existing client directly.
                // The custom properties are the exception: UpdateAsync replaces them as a whole, and those
                // the integrator put on the record are not stated by the configuration, so they are kept.
                foreach (var (name, value) in await manager.GetPropertiesAsync(existingClient, cancellationToken))
                {
                    descriptor.Properties.TryAdd(name, value);
                }

                await manager.UpdateAsync(existingClient, descriptor, cancellationToken);

                _logger.LogInformation(
                    "Client {ClientId} updated for configuration sync",
                    clientOptions.ClientId);
            }
            else
            {
                await manager.CreateAsync(descriptor, cancellationToken);

                _logger.LogInformation(
                    "Client {ClientId} ({ClientType}) registered successfully with {RedirectUriCount} redirect URIs",
                    clientOptions.ClientId,
                    descriptor.ClientType,
                    descriptor.RedirectUris.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Error registering client {ClientId}: {ErrorCode}",
                clientOptions.ClientId,
                OidcErrorCodes.ClientSeedingFailed);

            throw;
        }
    }

    /// <summary>
    /// Creates an OpenIddict application descriptor from the client parameters.
    /// </summary>
    /// <param name="clientOptions">Client parameters.</param>
    /// <param name="pushedAuthorizationEnabled">Whether the server has the pushed authorization endpoint.</param>
    /// <returns>OpenIddict application descriptor.</returns>
    private static OpenIddictApplicationDescriptor BuildDescriptor(
        OidcClientOptions clientOptions,
        bool pushedAuthorizationEnabled)
    {
        // The method builds an OpenIddict descriptor from the client configuration

        var hasClientSecret = !string.IsNullOrEmpty(clientOptions.ClientSecret);

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientOptions.ClientId,
            ClientSecret = hasClientSecret ? clientOptions.ClientSecret : null,
            DisplayName = clientOptions.DisplayName,
            // Null when the entry states no type, an empty value included. For a native application
            // OpenIddict itself accepts any port on a loopback redirect URI registered without one
            // (RFC 8252 §7.3); nothing here compares the URIs.
            ApplicationType = string.IsNullOrEmpty(clientOptions.ApplicationType) ? null : clientOptions.ApplicationType,
            ConsentType = OpenIddictConstants.ConsentTypes.Implicit,
            ClientType = hasClientSecret
                ? OpenIddictConstants.ClientTypes.Confidential
                : OpenIddictConstants.ClientTypes.Public
        };

        // Redirect URIs
        foreach (var uriStr in clientOptions.AllowedRedirectUris)
        {
            if (Uri.TryCreate(uriStr, UriKind.Absolute, out var parsedUri))
            {
                descriptor.RedirectUris.Add(parsedUri);
            }
            // Invalid URIs are skipped (validation happens at the OidcClientsOptionsValidator level)
        }

        // No PKCE requirement is written into the record. PKCE for a public client (SPEC-002 §10.2) is
        // enforced by the server pipeline from the ClientType set above, so it does not depend on how the
        // record was created. For a confidential client the spec leaves PKCE optional; it is still
        // recommended, since the secret does not protect against a substituted authorization code.

        // Base permissions: Authorization Code Flow
        descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Authorization);
        descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Token);
        descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode);
        descriptor.Permissions.Add(OpenIddictConstants.Permissions.ResponseTypes.Code);

        // Pushed authorization (RFC 9126): granted to every configured client, public and confidential, while
        // the endpoint is enabled — the OpenID Connect handler of ASP.NET Core pushes the request by itself once
        // discovery announces the endpoint, and a client without the permission would be refused. The record
        // is rebuilt on every start, so disabling the endpoint withdraws the permission.
        if (pushedAuthorizationEnabled)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.PushedAuthorization);
        }

        // Scopes
        foreach (var scope in clientOptions.AllowedScopes)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.Scope + scope);
        }

        // Refresh tokens
        if (clientOptions.AllowRefreshTokens)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.RefreshToken);
        }

        // Client Credentials Grant (SPEC-039 R2): the permission is attached ONLY to an entry that
        // states it, so the server-wide grant stays closed for every client that did not ask for it —
        // OpenIddict then answers unauthorized_client without a token ever being issued.
        if (clientOptions.AllowClientCredentials)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.ClientCredentials);
        }

        // Confirmation token grant (SPEC-039 C51): the permission follows the flag and nothing else, so
        // a client that did not state it is answered unauthorized_client by the server itself and the
        // grant branch carries no check of its own.
        if (clientOptions.AllowConfirmationTokenGrant)
        {
            descriptor.Permissions.Add(
                OpenIddictConstants.Permissions.Prefixes.GrantType + ConfirmationTokenGrant.GrantType);
        }

        // Device Authorization Grant (RFC 8628): both permissions follow the flag — the endpoint that issues
        // the codes and the grant that redeems them. A client that did not state it is answered
        // unauthorized_client by OpenIddict itself, before a transaction is created.
        if (clientOptions.AllowDeviceAuthorization)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.DeviceAuthorization);
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.DeviceCode);
        }

        // Token introspection (RFC 7662): the permission follows the flag and nothing else, so a client
        // that did not state it is answered by OpenIddict itself without any token being examined.
        if (clientOptions.AllowIntrospection)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Introspection);
        }

        // Token revocation (RFC 7009): the permission follows the flag and nothing else, so a client that did
        // not state it is answered unauthorized_client by OpenIddict itself and no token is revoked.
        if (clientOptions.AllowRevocation)
        {
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Revocation);
        }

        return descriptor;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
