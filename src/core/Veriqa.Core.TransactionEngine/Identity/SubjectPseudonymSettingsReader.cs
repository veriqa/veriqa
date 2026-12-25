// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Configuration;

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// Reads the pseudonym settings of an application. It is the one place their keys are resolved in, so the
/// start of the host and the issuance cannot judge the same record differently.
/// </summary>
internal sealed class SubjectPseudonymSettingsReader
{
    /// <summary>
    /// Configuration resolver.
    /// </summary>
    private readonly IConfigurationResolver _configurationResolver;

    /// <summary>
    /// Creates the reader.
    /// </summary>
    /// <param name="configurationResolver">Configuration resolver.</param>
    public SubjectPseudonymSettingsReader(IConfigurationResolver configurationResolver)
    {
        _configurationResolver = configurationResolver;
    }

    /// <summary>
    /// Reads the settings. A setting without a usable value makes them <see cref="SubjectPseudonymState.Invalid"/>
    /// — the name of the group only where pseudonyms are on, because nothing else depends on it
    /// (SPEC-046 C21).
    /// </summary>
    /// <param name="tenantId">Tenant of the application; null — the default one.</param>
    /// <param name="applicationId">Identifier of the application (OIDC <c>client_id</c>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Settings of the application.</returns>
    /// <exception cref="ArgumentException">No application is named.</exception>
    public async ValueTask<SubjectPseudonymSettings> ReadAsync(
        string? tenantId,
        string applicationId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(applicationId);

        // One scope for both keys: they are members of one record, and it is read once.
        using var scope = new ConfigResolutionScope(
            ResolutionContext.Of(tenantId, applicationId, uiConfigSelector: null));

        bool enabled;

        try
        {
            enabled = (await _configurationResolver.ResolveAsync(
                SubjectPseudonymConfigKeys.Enabled,
                scope,
                ConfigDimensionValues.None,
                cancellationToken)).Value;
        }
        catch (ConfigValueRejectedException)
        {
            return new SubjectPseudonymSettings(SubjectPseudonymState.Invalid, Group: null);
        }

        // Resolved for a disabled application as well: its last successful read is what a later failed
        // read is answered with, and pseudonyms may be turned on by then.
        try
        {
            var group = (await _configurationResolver.ResolveAsync(
                SubjectPseudonymConfigKeys.Group,
                scope,
                ConfigDimensionValues.None,
                cancellationToken)).Value;

            return new SubjectPseudonymSettings(
                enabled ? SubjectPseudonymState.Enabled : SubjectPseudonymState.Disabled,
                group);
        }
        catch (ConfigValueRejectedException)
        {
            return new SubjectPseudonymSettings(
                enabled ? SubjectPseudonymState.Invalid : SubjectPseudonymState.Disabled,
                Group: null);
        }
    }
}
