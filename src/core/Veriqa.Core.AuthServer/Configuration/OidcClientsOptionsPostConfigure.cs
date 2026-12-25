// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Options;
using Veriqa.Core.AuthServer.Constants;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// PostConfigure for the OIDC client options: normalization plus per-entry rejection of broken clients
/// (SPEC-012 CFG-210).
/// <para>
/// Normalization fills null collections with empty lists before validation runs — that part is the
/// job of IPostConfigureOptions rather than IValidateOptions.
/// </para>
/// <para>
/// Rejection runs every time the options are built — at startup and after every reload of a watched
/// configuration source — and has one outcome in both: an entry that breaks a per-entry rule is removed
/// from the effective set, its client is unavailable (refused like an unknown client, SPEC-002 §8.3) until
/// the entry is fixed, and the host and the neighbouring clients keep working. Which entries go is decided
/// by <see cref="OidcClientValidationRules.RejectedEntries"/>, the same decision the snapshot report takes to
/// name them, so this step writes no line of its own: the options are built more than once per snapshot
/// (the startup value and the monitor), and the report names each entry once. A set every entry of which
/// is broken is left whole, and the validator refuses it.
/// </para>
/// <para>
/// Only an entry the clients section STATES is dropped — one whose ClientId a raw entry of the section
/// names, an entry stating none included. A client a host adds in code has no entry to fix and no entry
/// the report could name: dropped, it would vanish without a line, and the cleanup of removed clients would
/// take it for one and delete its record with its tokens. Such a client breaking a rule stays in the set,
/// and the validator refuses the set — the host does not start, or a reload keeps the last valid snapshot.
/// </para>
/// <para>
/// Whether this step runs at startup or on a reload, it acts only on the entries the binder BUILT —
/// that is the whole reach it has. An entry carrying a value that does not convert to the type its
/// property declares is dropped earlier, inside the binder, and never arrives here at all. That entry
/// is reported by the snapshot report of the configuration mechanism, over
/// <see cref="Snapshot.OidcClientEntryBindingCatalog"/> — which reads the raw configuration section for
/// exactly that reason.
/// </para>
/// </summary>
public sealed class OidcClientsOptionsPostConfigure : IPostConfigureOptions<OidcClientsOptions>
{
    /// <summary>
    /// The claims catalog section — the source of the core catalog of scopes and claims an entry is
    /// judged against, exactly as the validator judges it.
    /// </summary>
    private readonly IOptions<ScopesClaimsOptions> _scopesClaims;

    /// <summary>
    /// The configuration instance the clients section is bound from: the raw entries tell an entry the
    /// section states from a client added in code.
    /// </summary>
    private readonly IConfiguration _configuration;

    /// <summary>
    /// Creates the post-configure step.
    /// </summary>
    /// <param name="configuration">
    /// The configuration instance the clients section is bound from (supplied at registration).
    /// </param>
    /// <param name="scopesClaims">The claims catalog section holding the core catalog of scopes and claims.</param>
    public OidcClientsOptionsPostConfigure(IConfiguration configuration, IOptions<ScopesClaimsOptions> scopesClaims)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _scopesClaims = scopesClaims ?? throw new ArgumentNullException(nameof(scopesClaims));
    }

    /// <summary>
    /// Normalizes the options (null collections become empty lists) and drops the client entries of the
    /// section that break the per-entry rules.
    /// </summary>
    /// <param name="name">Named options instance name.</param>
    /// <param name="options">Options instance to normalize.</param>
    public void PostConfigure(string? name, OidcClientsOptions options)
    {
        // Normalize the client list — the configuration binder may return null
        options.Clients ??= [];

        foreach (var client in options.Clients)
        {
            Normalize(client);
        }

        var rejected = OidcClientValidationRules.RejectedEntries(options.Clients, _scopesClaims.Value.Scopes);

        if (rejected.Count is 0)
        {
            return;
        }

        // A raw entry stating no ClientId binds to an empty one, so the two are compared as such.
        var stated = _configuration
            .GetSection(OidcClientsOptions.SectionName)
            .GetSection(nameof(OidcClientsOptions.Clients))
            .GetChildren()
            .Select(entry => entry[nameof(OidcClientOptions.ClientId)] ?? string.Empty)
            .ToHashSet(StringComparer.Ordinal);

        var dropped = rejected
            .Select(entry => entry.Client)
            .Where(client => stated.Contains(client.ClientId))
            .ToHashSet();

        options.Clients = [.. options.Clients.Where(client => !dropped.Contains(client))];
    }

    /// <summary>
    /// Normalizes one client entry in place: null lists become empty ones and the compatibility profile is
    /// expanded. Shared with the snapshot report, which judges the raw entries it binds one by one against
    /// the same rules and has to see them exactly as this step leaves them.
    /// </summary>
    /// <param name="client">Client entry to normalize in place.</param>
    internal static void Normalize(OidcClientOptions client)
    {
        // Normalize the nested lists for each client
        client.AllowedRedirectUris ??= [];
        client.AllowedScopes ??= [];

        ExpandCompatibilityProfile(client);
    }

    /// <summary>
    /// Expands the client's compatibility profile into quirk keys and unions them with the keys the
    /// entry lists explicitly.
    /// </summary>
    /// <param name="client">Client entry to normalize in place.</param>
    /// <remarks>
    /// Done here, in the options pipeline, so that the readers of the bound options — the validator and
    /// the startup diagnostics — see one expanded set. The resolver does not read these options: the
    /// application level of <c>AuthServerConfigKeys.ClientCompatibilityQuirks</c> reads the raw client
    /// entry and expands the profile itself through the same <see cref="ClientCompatibilityProfiles.Expand"/>,
    /// and the quirk handlers read that key through the resolver. The step is idempotent: post-configure
    /// runs again on every configuration reload, and a union through a set cannot accumulate duplicates.
    /// An unknown name expands to nothing and breaks a rule of the entry, judged right after this.
    /// </remarks>
    private static void ExpandCompatibilityProfile(OidcClientOptions client)
    {
        if (string.IsNullOrWhiteSpace(client.CompatibilityProfile))
        {
            return;
        }

        var fromProfile = ClientCompatibilityProfiles.Expand(client.CompatibilityProfile);
        if (fromProfile.Count is 0)
        {
            return;
        }

        // Ordinal, like the registries: a differently-cased spelling is not the same key, and a rule of
        // the entry refuses it instead of this step merging it away.
        var effective = new HashSet<string>(client.CompatibilityQuirks ?? [], StringComparer.Ordinal);
        effective.UnionWith(fromProfile);

        client.CompatibilityQuirks = [.. effective];
    }
}
