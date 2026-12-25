// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// The start-up checks of the transaction encryption that do not concern the master key (SPEC-046 R16), the
/// same for the shipped host and for a host embedding the engine. With the encryption on, a container without
/// the protection refuses the start, and a key ring kept where the platform puts it by default is reported:
/// the encrypted records are read only while those keys exist, and only on this instance.
/// </summary>
/// <remarks>
/// The master key is not checked here: its absence is a reason of
/// <see cref="TransactionEncryptionMasterKeyRequirement"/>, which <see cref="MasterKeyStartupCheck"/> asks. The
/// protection is asked for from a scope of its own rather than injected: the engine does not register it, and a
/// host taking the engine alone with the encryption off legitimately has none.
/// </remarks>
internal sealed class TransactionEncryptionStartupCheck : IHostedService
{
    /// <summary>
    /// The switch of the transaction encryption.
    /// </summary>
    private readonly TransactionEncryptionSetting _setting;

    /// <summary>
    /// Factory of the scope the protection is taken from: a host may register a scoped one.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<TransactionEncryptionStartupCheck> _logger;

    /// <summary>
    /// Creates the check.
    /// </summary>
    /// <param name="setting">The switch of the transaction encryption.</param>
    /// <param name="scopeFactory">Factory of the scope the protection is taken from.</param>
    /// <param name="logger">Logger.</param>
    public TransactionEncryptionStartupCheck(
        TransactionEncryptionSetting setting,
        IServiceScopeFactory scopeFactory,
        ILogger<TransactionEncryptionStartupCheck> logger)
    {
        _setting = setting;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <summary>
    /// Refuses the start when the encryption is on and the container holds no protection, and warns when the
    /// location of the key ring is not set explicitly.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="InvalidOperationException">
    /// The value of the setting is neither true nor false; or the encryption is on, and no
    /// <see cref="IStoredValueProtector"/> is registered.
    /// </exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_setting.IsEnabled)
        {
            return Task.CompletedTask;
        }

        using var scope = _scopeFactory.CreateScope();

        var protector = scope.ServiceProvider.GetService<IStoredValueProtector>()
            ?? throw new InvalidOperationException(
                $"The transaction encryption is enabled at '{TransactionEncryptionSetting.Address}', but no "
                + $"implementation of {nameof(IStoredValueProtector)} is registered. The auth server registers the "
                + "shipped one over ASP.NET Core Data Protection; a host taking the engine without it registers "
                + "its own, or turns the setting off.");

        if (!protector.HasExplicitKeyLocation)
        {
            _logger.LogWarning(
                "The transaction encryption is enabled at '{Address}', but the location of the encryption keys "
                + "is not set: they are kept where ASP.NET Core Data Protection puts them by default. Once those "
                + "keys are lost, and on another instance, the encrypted transactions cannot be read. Persist the "
                + "key ring to a location every instance shares.",
                TransactionEncryptionSetting.Address);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
