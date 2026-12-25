// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.AuthServer.Configuration.Resolution;
using Veriqa.Core.TransactionEngine.Identity;
using Veriqa.Core.TransactionEngine.Security;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Names the OIDC clients that receive pseudonyms: a pseudonym is calculated under the master key, so an
/// installation issuing them cannot run without it (SPEC-046 R12). A client whose settings cannot be used
/// is not a reason: the host starts, and the issuance to that client is refused instead (SPEC-046 C21).
/// </summary>
/// <remarks>
/// The settings are read under the tenant a request would be resolved with: this read is the last
/// successful one a later failed read of the same client is answered with, and the two meet only under
/// one tenant.
/// </remarks>
internal sealed class SubjectPseudonymMasterKeyRequirement : IMasterKeyRequirement
{
    /// <summary>
    /// The walk of the client entries.
    /// </summary>
    private readonly EffectiveClientEntries _entries;

    /// <summary>
    /// Reader of the pseudonym settings.
    /// </summary>
    private readonly SubjectPseudonymSettingsReader _settings;

    /// <summary>
    /// Factory of the scope the tenant resolver is taken from: a host may register a scoped one.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<SubjectPseudonymMasterKeyRequirement> _logger;

    /// <summary>
    /// Creates the requirement.
    /// </summary>
    /// <param name="entries">The walk of the client entries.</param>
    /// <param name="settings">Reader of the pseudonym settings.</param>
    /// <param name="scopeFactory">Factory of the scope the tenant resolver is taken from.</param>
    /// <param name="logger">Logger.</param>
    public SubjectPseudonymMasterKeyRequirement(
        EffectiveClientEntries entries,
        SubjectPseudonymSettingsReader settings,
        IServiceScopeFactory scopeFactory,
        ILogger<SubjectPseudonymMasterKeyRequirement> logger)
    {
        _entries = entries;
        _settings = settings;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask<string?> DescribeAsync(CancellationToken cancellationToken)
    {
        var clientIds = new List<string>();

        await using var scope = _scopeFactory.CreateAsyncScope();

        // Every client is read, not only until the first one that needs the key: the message names them
        // all, and each read is remembered for its own client.
        foreach (var entry in _entries.Walk())
        {
            var clientId = entry.RecordLabel!;
            var tenantId = await ResolveTenantAsync(scope.ServiceProvider, clientId, cancellationToken);
            var settings = await _settings.ReadAsync(tenantId, clientId, cancellationToken);

            if (settings.State is SubjectPseudonymState.Enabled)
            {
                clientIds.Add(clientId);
            }
        }

        return clientIds.Count > 0
            ? $"pseudonyms are enabled for these clients: {string.Join(", ", clientIds)}"
            : null;
    }

    /// <summary>
    /// Resolves the tenant of a client. A failing resolver does not refuse the start: the start issues
    /// nothing, and a sign-in of that client is refused at its own entry point while the resolver fails. The
    /// client is then read without a tenant. Only the cancellation of the start itself leaves; a cancellation
    /// the resolver raised on its own, such as a timeout, is its failure.
    /// </summary>
    /// <param name="services">Services of the scope.</param>
    /// <param name="clientId">Client identifier.</param>
    /// <param name="cancellationToken">Cancellation token of the start.</param>
    /// <returns>Tenant identifier; null — none is stated, or the resolver failed.</returns>
    private async Task<string?> ResolveTenantAsync(
        IServiceProvider services,
        string clientId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await services.GetRequiredService<IClientTenantResolver>()
                .ResolveTenantAsync(clientId, cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                exception,
                "Tenant resolution failed for client {ClientId} at startup; its pseudonym settings are read "
                + "without a tenant level",
                clientId);

            return null;
        }
    }
}
