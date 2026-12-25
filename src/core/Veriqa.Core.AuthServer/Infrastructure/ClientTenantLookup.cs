// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Resolves the tenant of the calling client for the HTTP entry points of the auth server. No ambient
/// tenant scope is open on those paths (only the channel paths — webhook, polling, prompt expiry — open
/// one), so a request that knows its client but has no transaction to read the tenant off asks the
/// published <see cref="IClientTenantResolver"/> here and states the answer in its resolution context;
/// without it the request would resolve past the tenant level entirely (SPEC-012 CFG-042).
/// </summary>
internal static class ClientTenantLookup
{
    /// <summary>
    /// Resolves the tenant of the calling client through the published port, and tells a failed resolution
    /// apart from a client that states no tenant. A null tenant is the single default tenant of the
    /// installation. A failure is not degraded to null: every transaction carries its tenant, so an entry
    /// point that would create a transaction or issue a token refuses the request before doing so.
    /// </summary>
    /// <remarks>
    /// Any exception of the resolver is a failure, a timeout the resolver raised on its own included. Only
    /// the cancellation of the request itself propagates: the request is gone, and nothing is logged. A
    /// failure is logged here, once, as an error with the client identifier; the entry points add no record
    /// of their own.
    /// </remarks>
    /// <param name="httpContext">HTTP context (source of the resolver and of the cancellation token).</param>
    /// <param name="clientId">Client identifier of the request.</param>
    /// <param name="logger">Logger of the calling entry point.</param>
    /// <returns>The tenant (null when none is stated) and whether the resolution failed.</returns>
    public static async Task<ClientTenantResolution> ResolveWithOutcomeAsync(
        HttpContext httpContext,
        string? clientId,
        ILogger logger)
    {
        var resolver = httpContext.RequestServices.GetRequiredService<IClientTenantResolver>();

        try
        {
            return new ClientTenantResolution(
                await resolver.ResolveTenantAsync(clientId, httpContext.RequestAborted),
                Failed: false);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(
                exception,
                "Tenant resolution failed for client {ClientId}",
                clientId);
            return new ClientTenantResolution(null, Failed: true);
        }
    }
}

/// <summary>
/// Answer of <see cref="ClientTenantLookup.ResolveWithOutcomeAsync"/>.
/// </summary>
/// <param name="TenantId">Tenant of the client; null — none stated, or the resolution failed.</param>
/// <param name="Failed">Whether the resolver failed.</param>
internal readonly record struct ClientTenantResolution(string? TenantId, bool Failed);
