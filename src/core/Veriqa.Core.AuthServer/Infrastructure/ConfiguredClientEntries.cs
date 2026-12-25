// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;

using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.Configuration;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Answers the two questions about the entry of a client in the <c>Veriqa:OpenIddict:Clients</c> section
/// that decide whether the client is available (SPEC-002 §8.3): is it REMOVED — the section no longer
/// states it — and is it BROKEN — the section states it, but the entry cannot be applied. Both are refused
/// every request, with the answer OpenIddict gives a client it does not know; only a removed client has its
/// record deleted from the store. A broken entry is a configuration error, and deleting the record would
/// turn it into a loss of data.
/// <para>
/// Whether the section states an entry asks two sources, and either is enough. The EFFECTIVE set is what the
/// product works with: it also holds the last valid snapshot while a broken reload cannot be read, so such a
/// reload removes nobody. The RAW section still holds an entry that was dropped from that set for an error in
/// it — by the configuration binder or by a validation rule — and a client whose entry is merely broken has
/// not been removed.
/// </para>
/// <para>
/// Whether a stated entry is broken asks three facts, none of which needs the store: the entry is missing
/// from the effective set (it did not bind, or it broke a rule of the entry); the raw entry states a value
/// the binder loses (<see cref="OidcClientValidationRules.LostValueFailures"/>); or the last walk of the
/// configuration snapshot threw the entry out for a value of a setting that refuses to be served the level
/// below in its place (SPEC-012 CFG-246). The walk republishes what it threw out on every snapshot, so a
/// reload that fixes the entry makes the client available again.
/// </para>
/// </summary>
internal sealed class ConfiguredClientEntries
{
    /// <summary>
    /// The configuration instance the clients section is bound from.
    /// </summary>
    private readonly IConfiguration _configuration;

    /// <summary>
    /// Guarded access to the effective set of client entries.
    /// </summary>
    private readonly OidcClientsOptionsAccessor _clients;

    /// <summary>
    /// What the last walk of the configuration snapshot threw out of the effective configuration.
    /// </summary>
    private readonly ConfigSnapshotEffect _snapshot;

    /// <summary>
    /// Creates the view of the client entries.
    /// </summary>
    /// <param name="configuration">The configuration instance the clients section is bound from.</param>
    /// <param name="clients">Guarded access to the effective set of client entries.</param>
    /// <param name="snapshot">What the last walk of the configuration snapshot threw out.</param>
    public ConfiguredClientEntries(
        IConfiguration configuration,
        OidcClientsOptionsAccessor clients,
        ConfigSnapshotEffect snapshot)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(snapshot);

        _configuration = configuration;
        _clients = clients;
        _snapshot = snapshot;
    }

    /// <summary>
    /// Whether the section states an entry for the client that cannot be applied, which leaves the client
    /// unavailable until the entry is fixed. A client the section does not state — one added in code, one
    /// registered in the store by the integrator, a removed one — is never broken.
    /// </summary>
    /// <param name="clientId">OIDC client identifier.</param>
    /// <returns><see langword="true"/> when the entry of the client is broken.</returns>
    public bool IsBroken(string clientId)
    {
        // The cheap facts first: a stated entry missing from the effective set, then a value its raw text
        // loses, then the record the snapshot walk threw out.
        var stated = RawEntries()
            .Where(entry => string.Equals(
                entry[nameof(OidcClientOptions.ClientId)],
                clientId,
                StringComparison.Ordinal))
            .ToList();

        if (stated.Count is 0)
        {
            return false;
        }

        return !_clients.Current.Clients.Any(
                entry => string.Equals(entry.ClientId, clientId, StringComparison.Ordinal))
            || stated.Any(entry => OidcClientValidationRules.LostValueFailures(entry).Count > 0)
            || _snapshot.IsRecordDiscarded(
                ConfigLevel.Application,
                ResolutionContext.Of(tenantId: null, clientId, uiConfigSelector: null));
    }

    /// <summary>
    /// Client identifiers the raw section states, each once; an entry that states none is left out.
    /// </summary>
    /// <returns>Identifiers in the order of the section.</returns>
    public IReadOnlyList<string> StatedClientIds() =>
        [.. RawClientIds()
            .Where(clientId => !string.IsNullOrWhiteSpace(clientId))
            .Select(clientId => clientId!)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// Whether the section states an entry for the client, a broken one included.
    /// </summary>
    /// <param name="clientId">OIDC client identifier.</param>
    /// <returns><see langword="true"/> when there is an entry.</returns>
    /// <remarks>
    /// The raw section is asked first: a read of the effective set re-binds and re-validates a reload that
    /// fails, and <see cref="IsBroken"/> has already made that read for a client the section states.
    /// </remarks>
    public bool Contains(string clientId) =>
        RawClientIds().Contains(clientId, StringComparer.Ordinal)
        || _clients.Current.Clients.Any(entry => string.Equals(entry.ClientId, clientId, StringComparison.Ordinal));

    /// <summary>
    /// Whether the section can be trusted to list every client. An empty section looks the same as one that
    /// failed to load, and an entry without a <c>ClientId</c> belongs to a client nobody can name; deleting
    /// records by either would turn a configuration mistake into a loss of data.
    /// </summary>
    /// <returns><see langword="true"/> when a client without an entry has really been removed.</returns>
    public bool ListEveryClient()
    {
        var rawClientIds = RawClientIds().ToList();

        return (rawClientIds.Count > 0 || _clients.Current.Clients.Count > 0)
            && !rawClientIds.Any(string.IsNullOrWhiteSpace);
    }

    /// <summary>
    /// Whether the client was registered from the section and has no entry there any more. A client the
    /// integrator registered through <see cref="IOpenIddictApplicationManager"/> carries no mark and is never
    /// a removed one; neither is a client the store does not know.
    /// </summary>
    /// <param name="applicationManager">OpenIddict application manager of the current scope.</param>
    /// <param name="clientId">OIDC client identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the client has been removed from the section.</returns>
    public async ValueTask<bool> IsRemovedAsync(
        IOpenIddictApplicationManager applicationManager,
        string clientId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(applicationManager);

        if (Contains(clientId))
        {
            return false;
        }

        var application = await applicationManager.FindByClientIdAsync(clientId, cancellationToken);

        return application is not null
            && ConfiguredClientMark.IsSetIn(
                await applicationManager.GetPropertiesAsync(application, cancellationToken));
    }

    /// <summary>
    /// Client identifiers of the raw entries of the section; null for an entry that states none.
    /// </summary>
    /// <returns>Identifiers in the order of the section.</returns>
    private IEnumerable<string?> RawClientIds() =>
        RawEntries().Select(entry => entry[nameof(OidcClientOptions.ClientId)]);

    /// <summary>
    /// Raw entries of the section.
    /// </summary>
    /// <returns>Entries in the order of the section.</returns>
    private IEnumerable<IConfigurationSection> RawEntries() =>
        _configuration
            .GetSection(OidcClientsOptions.SectionName)
            .GetSection(nameof(OidcClientsOptions.Clients))
            .GetChildren();
}
