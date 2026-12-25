// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Concurrent;

using Veriqa.Core.Configuration;

namespace Veriqa.Core.AuthServer.Configuration.Resolution;

/// <summary>
/// The one walk of the OIDC client entries of the <see cref="ConfigLevel.Application"/> level: the RAW
/// entries of the clients section, restricted to the EFFECTIVE set of clients (SPEC-012 §10.6,
/// CFG-210). Everything that reads the entries of this level reads them through here — the node reader
/// answering one resolution context (<see cref="ClientConfigNodeReader"/>), the walker handing the
/// snapshot report all of them (<see cref="ClientConfigNodeWalker"/>) and the startup report on the
/// refused sign-in page script (<c>AuthPageCustomJsStartupDiagnosticsService</c>).
/// <para>
/// Both halves are needed to keep every reader over ONE set of entries: reading the raw SECTION is what
/// reaches a value that has no property to be bound into, and asking the guarded SNAPSHOT is what
/// leaves out an entry the binder dropped or a rule of the section rejected — such an entry states
/// nothing to the resolution of this level, so nothing above may see it either.
/// </para>
/// <para>
/// The two halves can disagree for one client: the file may have lost the entry while the snapshot keeps
/// the last valid set, or state it twice. The walk leaves such a client out, and <see cref="Find"/> tells
/// the cases apart (<see cref="ClientEntryLookup"/>).
/// </para>
/// <para>
/// The effective set is taken ONCE per walk rather than per entry: the snapshot behind it is one and
/// the same for the whole walk, and asking it per entry would re-bind the section as many times as
/// there are entries, a cost paid at the start of a deployment.
/// </para>
/// <para>
/// The catalog of the entries the binder DROPPED (<c>OidcClientEntryBindingCatalog</c>) deliberately
/// does not read through here: its unit is the record that is missing from the effective set, and a
/// walk restricted to that set would throw away the very entries the catalog exists to name.
/// </para>
/// </summary>
internal sealed class EffectiveClientEntries
{
    /// <summary>
    /// Configuration key of the clients array — the section the entries are read from.
    /// </summary>
    private const string ClientsSectionKey =
        OidcClientsOptions.SectionName + ":" + nameof(OidcClientsOptions.Clients);

    /// <summary>
    /// Raw configuration — the instance the clients section is BOUND from, the one the integrator hands
    /// to <c>AddVeriqaAuthServer</c>, rather than whatever the container resolves for
    /// <see cref="IConfiguration"/>: a host that supplies a subsection would otherwise be served from a
    /// different root, where the entries are simply not there.
    /// </summary>
    private readonly IConfiguration _configuration;

    /// <summary>
    /// Guarded access to the OIDC clients snapshot — the EFFECTIVE set of entries, which decides WHICH
    /// raw entries are handed out.
    /// </summary>
    private readonly OidcClientsOptionsAccessor _clients;

    /// <summary>
    /// Client identifiers the raw section has stated since the host started. Every reading of the section
    /// adds all of them and nothing ever removes one: it is what tells a client whose entry is gone from
    /// the file from a client the host added in code, which never had an entry.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _everStated = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the walk of the client entries.
    /// </summary>
    /// <param name="configuration">The configuration instance the clients section is bound from.</param>
    /// <param name="clients">Guarded access to the OIDC clients snapshot.</param>
    public EffectiveClientEntries(IConfiguration configuration, OidcClientsOptionsAccessor clients)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
    }

    /// <summary>
    /// Walks the raw entries of the effective set, in the order the section states them.
    /// </summary>
    /// <returns>
    /// A node over every raw entry whose client identifier is part of the effective set, labelled with
    /// that identifier. An entry stating no <see cref="OidcClientOptions.ClientId"/> is left out: there
    /// is nothing to match it against the effective set with. So is an identifier stated by several
    /// entries: none of them can be taken for the entry of the client.
    /// </returns>
    public IReadOnlyList<ConfigNode> Walk()
    {
        var effective = EffectiveClientIds();
        var stated = ReadStatedEntries();

        // Counted by identifier over the whole section before anything is handed out: a repeated entry is
        // known to be one only after the last entry has been read.
        var occurrences = stated.CountBy(static entry => entry.RecordLabel!, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);

        // An entry outside the effective set states nothing to the resolution of this level, so it states
        // nothing to a reader or a report of that level either (CFG-210).
        return [.. stated.Where(entry =>
            effective.Contains(entry.RecordLabel!) && occurrences[entry.RecordLabel!] == 1)];
    }

    /// <summary>
    /// What this level knows about one application: the same two halves the walk is made of, narrowed to
    /// one identifier and handed out with the case it is in rather than reduced to a node.
    /// </summary>
    /// <param name="applicationId">Client identifier the resolution context names.</param>
    /// <returns>Whether the client is in the effective set, and what the raw section states for it.</returns>
    public ClientEntryLookup Find(string applicationId)
    {
        var isEffective = EffectiveClientIds().Contains(applicationId);
        IReadOnlyList<ConfigNode> stated = [.. ReadStatedEntries().Where(
            entry => string.Equals(entry.RecordLabel, applicationId, StringComparison.Ordinal))];

        return new ClientEntryLookup(isEffective, stated, _everStated.ContainsKey(applicationId));
    }

    /// <summary>
    /// Reads every entry of the raw section that names a client, whether or not the client is in the
    /// effective set, and remembers the identifiers. It is the one reading of the section, and it always
    /// runs to the end: a reading that stopped at the entry it looked for would leave the entries after it
    /// unremembered.
    /// </summary>
    /// <returns>Nodes over the entries, in the order the section states them.</returns>
    private List<ConfigNode> ReadStatedEntries()
    {
        var entries = new List<ConfigNode>();

        foreach (var entry in _configuration.GetSection(ClientsSectionKey).GetChildren())
        {
            var clientId = entry[nameof(OidcClientOptions.ClientId)];

            if (string.IsNullOrEmpty(clientId))
            {
                continue;
            }

            _everStated.TryAdd(clientId, true);

            // The label of the record is the client identifier — an entry of an ARRAY is addressed in
            // the configuration by its POSITION, so the sign an operator recognizes it by travels
            // beside the address rather than inside it.
            entries.Add(ConfigNode.Over(entry, ConfigLevel.Application, clientId));
        }

        return entries;
    }

    /// <summary>
    /// Client identifiers of the effective set — the entries the resolution of this level reads.
    /// </summary>
    /// <returns>Client identifiers of the effective entries.</returns>
    private HashSet<string> EffectiveClientIds()
    {
        var identifiers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var client in _clients.Current.Clients)
        {
            if (!string.IsNullOrEmpty(client.ClientId))
            {
                identifiers.Add(client.ClientId);
            }
        }

        return identifiers;
    }
}

/// <summary>
/// What the application level knows about one client (<see cref="EffectiveClientEntries.Find"/>).
/// </summary>
/// <param name="IsEffective">Whether the client is part of the effective set.</param>
/// <param name="Stated">Entries the raw section states for the client, in effect or not.</param>
/// <param name="WasEverStated">Whether the raw section has stated the client since the host started.</param>
internal readonly record struct ClientEntryLookup(
    bool IsEffective,
    IReadOnlyList<ConfigNode> Stated,
    bool WasEverStated);
