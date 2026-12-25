// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.AuthServer.Configuration.Resolution;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.ChannelAdapter.Abstractions;
using Veriqa.Core.ChannelAdapter.Domain;
using Veriqa.Core.ChannelAdapter.MultiTenancy;
using Veriqa.Core.Configuration;
using Veriqa.Core.Contracts;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// Startup report on a phone number required where no available channel can provide it (SPEC-041 R20,
/// L48). A channel that is registered but not available to the tenant (<c>channels_enabled</c>) provides
/// nothing: the authorization requests are refused just the same.
/// <para>
/// The requirement is not refused at the start: a channel may be added later, and until then the
/// authorization requests that ask for the phone scope are refused one by one with
/// <see cref="OidcErrorCodes.NoChannelForRequiredPhone"/>. Staying silent is what the start must not do —
/// the operator would learn about it only from the failed sign-ins. Hence one Warning per source of the
/// requirement: the core level, or else each client entry that requires the phone number on its own.
/// </para>
/// <para>
/// The levels are read through the one reading of the configured claim levels — the same one the
/// requirements of a transaction are written from. A client entry is resolved with the tenant it states
/// (<see cref="OidcClientOptions.TenantId"/>) — the tenant its authorization requests are resolved with
/// by default — so a tenant-level requirement of the phone number is reported as well.
/// </para>
/// </summary>
internal sealed class ClaimRequirementsStartupDiagnosticsService : IHostedService
{
    /// <summary>
    /// The one reading of the configured claim levels.
    /// </summary>
    private readonly ClaimRequirementSettings _settings;

    /// <summary>
    /// Canonical resolver of the effective setting values — the source of the channels available to a tenant.
    /// </summary>
    private readonly IConfigurationResolver _resolver;

    /// <summary>
    /// Client entries of the deployment.
    /// </summary>
    private readonly OidcClientsOptions _clientsOptions;

    /// <summary>
    /// Factory of the scope the channel adapters are read in: a host may narrow their lifetime to a scope.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<ClaimRequirementsStartupDiagnosticsService> _logger;

    /// <summary>
    /// Creates the startup report service.
    /// </summary>
    /// <param name="settings">Reading of the configured claim levels.</param>
    /// <param name="resolver">Canonical resolver of the effective setting values.</param>
    /// <param name="clientsOptions">Client entries of the deployment.</param>
    /// <param name="scopeFactory">Factory of the scope the channel adapters are read in.</param>
    /// <param name="logger">Logger.</param>
    public ClaimRequirementsStartupDiagnosticsService(
        ClaimRequirementSettings settings,
        IConfigurationResolver resolver,
        IOptions<OidcClientsOptions> clientsOptions,
        IServiceScopeFactory scopeFactory,
        ILogger<ClaimRequirementsStartupDiagnosticsService> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clientsOptions);
        ArgumentNullException.ThrowIfNull(scopeFactory);

        _settings = settings;
        _resolver = resolver;
        _clientsOptions = clientsOptions.Value;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // The method collects the channels able to provide the phone number and reports the core level when
        // it requires the number and none of them is available there, or else every client whose effective
        // requirement no channel available to its tenant can meet.

        var phoneChannels = ChannelsProvidingPhone();

        if (await RequiresPhoneAsync(ResolutionContext.Core, cancellationToken)
            && !await AnyAvailableAsync(phoneChannels, tenantId: null, cancellationToken))
        {
            // Every client inherits the requirement of the core level: one report names its one source.
            ReportUnobtainablePhone(ScopesClaimsOptions.SectionName);
            return;
        }

        foreach (var client in _clientsOptions.Clients)
        {
            if (string.IsNullOrEmpty(client.ClientId))
            {
                continue;
            }

            var context = ResolutionContext.Of(client.TenantId, client.ClientId, uiConfigSelector: null);
            if (await RequiresPhoneAsync(context, cancellationToken)
                && !await AnyAvailableAsync(phoneChannels, client.TenantId, cancellationToken))
            {
                ReportUnobtainablePhone(client.ClientId);
            }
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Types of the registered channels that declare a way to obtain the phone number (SPEC-041 C36).
    /// </summary>
    /// <returns>The channel types.</returns>
    private List<string> ChannelsProvidingPhone()
    {
        using var scope = _scopeFactory.CreateScope();

        return
        [
            .. scope.ServiceProvider.GetServices<IChannelAdapter>()
                .Where(adapter => adapter.Capabilities.PhoneNumber.Acquisition is not PhoneNumberAcquisition.None)
                .Select(adapter => adapter.ChannelType)
        ];
    }

    /// <summary>
    /// Whether at least one of the channels is available to a tenant (SPEC-003 §17.7).
    /// </summary>
    /// <param name="channelTypes">Channel types.</param>
    /// <param name="tenantId">Tenant; null — the default implicit one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when one of the channels is available.</returns>
    private async Task<bool> AnyAvailableAsync(
        IReadOnlyList<string> channelTypes,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        foreach (var channelType in channelTypes)
        {
            if (await _resolver.IsChannelEnabledAsync(tenantId, channelType, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the configuration requires the phone number in an ownership context.
    /// </summary>
    /// <param name="context">Ownership context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when the phone number is required.</returns>
    private async Task<bool> RequiresPhoneAsync(ResolutionContext context, CancellationToken cancellationToken)
    {
        using var scope = new ConfigResolutionScope(context);
        var configured = await _settings.ResolveAsync(scope, cancellationToken);

        return configured.LevelOf(VeriqaClaimTypes.PhoneNumber) is ClaimRequirementLevel.Required;
    }

    /// <summary>
    /// Reports one source of a phone number requirement no available channel can meet.
    /// </summary>
    /// <param name="source">The configuration section or the client that requires the phone number.</param>
    private void ReportUnobtainablePhone(string source) =>
        _logger.LogWarning(
            "The phone number is required by {Source}, but no channel available to it can provide it: every "
            + "authorization request asking for the phone scope is refused with {ErrorCode}. Enable a "
            + "channel that obtains the phone number (WhatsApp) or lift the requirement",
            source,
            OidcErrorCodes.NoChannelForRequiredPhone);
}
