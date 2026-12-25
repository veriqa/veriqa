// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Veriqa.Core.TransactionEngine.Configuration;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// Reports at start-up a collected claims store that stays open although the master key is set (SPEC-046 R14):
/// the location of the encryption keys is not stated explicitly, so the store keeps
/// <c>channel_type:channel_user_id</c> and the values of the claims as they are. Registered with the store; the
/// start is not refused.
/// </summary>
internal sealed class CollectedClaimsProtectionStartupCheck : IHostedService
{
    /// <summary>
    /// The master key of the installation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// Whether the protection of the store is in effect.
    /// </summary>
    private readonly CollectedClaimsProtection _protection;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<CollectedClaimsProtectionStartupCheck> _logger;

    /// <summary>
    /// Creates the check.
    /// </summary>
    /// <param name="masterKey">The master key of the installation.</param>
    /// <param name="protection">Whether the protection of the store is in effect.</param>
    /// <param name="logger">Logger.</param>
    public CollectedClaimsProtectionStartupCheck(
        MasterKeyProvider masterKey,
        CollectedClaimsProtection protection,
        ILogger<CollectedClaimsProtectionStartupCheck> logger)
    {
        _masterKey = masterKey;
        _protection = protection;
        _logger = logger;
    }

    /// <summary>
    /// Warns once when the master key is set and the protection of the store is still not in effect.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A completed task.</returns>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_masterKey.IsConfigured && !_protection.IsActive)
        {
            _logger.LogWarning(
                "The master key is set at '{Address}', but the location of the encryption keys is not set "
                + "explicitly: the collected claims store keeps the record keys and the values of the claims in "
                + "the open. Persist the key ring of ASP.NET Core Data Protection to a location every instance "
                + "shares to protect them.",
                SecurityConfigKeys.MasterKeyAddress);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
