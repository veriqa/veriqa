// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Primitives;

using Veriqa.Core.Configuration;

namespace Veriqa.Core.AuthServer.Configuration.Snapshot;

/// <summary>
/// Catalog of the entries of the OIDC clients array that are ABSENT from the effective configuration or
/// cannot be applied — every entry that makes its client BROKEN, and therefore unavailable until the entry is
/// fixed (SPEC-002 §8.3, SPEC-012 CFG-210). Unlike a catalog of one setting, its unit is the RECORD: a client
/// whose entry is broken is refused every request, so the fact is about the entry as a whole. Three reasons
/// are named, all as one fact (<see cref="ConfigSnapshotFact.RecordNotBound"/>), one line per entry:
/// <list type="bullet">
/// <item><description>the binder could not build the entry;</description></item>
/// <item><description>
/// the entry states a value the binder loses without failing
/// (<see cref="OidcClientValidationRules.LostValueFailures"/>);
/// </description></item>
/// <item><description>
/// the entry breaks a per-entry rule and is dropped from the set
/// (<see cref="OidcClientValidationRules.RejectedEntries"/>).
/// </description></item>
/// </list>
/// The fourth way an entry breaks — a value of a setting that refuses to be served the level below in its
/// place (SPEC-012 CFG-246) — is found by the walk of the application level itself, over the settings it
/// covers, and named by the same report.
/// <para>
/// The binder treats a failure while building an ELEMENT of a collection as a failure of that element
/// alone: the element is skipped and nothing is reported. A single value that does not convert to the
/// type its property declares (<c>"yes"</c> for a <c>bool?</c> or for an enum) is enough, and the whole
/// entry then never exists. Nobody downstream can notice — the validator of the set validates what it
/// was given, <c>ValidateOnStart</c> sees a section that bound cleanly, and the per-entry rejection of
/// <see cref="OidcClientsOptionsPostConfigure"/> walks the same already-bound list — so this catalog is
/// the only place the fact can come from, and that is why it reads the RAW configuration section rather
/// than the bound options: the bound options are precisely what the entry is missing from.
/// </para>
/// <para>
/// Each raw entry is bound on its own to find out whether it is one of the dropped ones. Binding a
/// single entry raises the failure the collection binder swallows, and the failure names the offending
/// configuration path and value itself — which is the line an operator acts on. Verified by measurement
/// on Microsoft.Extensions.* 10.0.11 rather than derived from documentation: the behaviour belongs to
/// another library's contract and may change with its version.
/// </para>
/// <para>
/// The entries that DID bind are normalized and judged by the per-entry rules exactly as the options
/// pipeline judges them, as a set of their own. The report names an entry the pipeline drops rather than
/// the pipeline itself: the options are built more than once per snapshot, and a line written there would
/// be repeated, while this report writes each fact once. The set judged here is the raw entries that bound,
/// without the clients a host adds in code: in the one case the two sets disagree — every raw entry broken,
/// a client from code intact — this catalog names no rule, and the client is still refused on its requests.
/// </para>
/// <para>
/// The snapshot boundary is taken from the reload token of the configuration itself rather than from
/// the monitor of the clients section. The monitor notifies its listeners only after re-binding AND
/// re-validating, so an edit that breaks a rule of the set never reaches a listener of it — and an edit
/// can do both at once, dropping one entry inside the binder while breaking a rule on what is left. The
/// reload token has no such gap: it is raised by the configuration source, before anything reads it.
/// </para>
/// </summary>
internal sealed class OidcClientEntryBindingCatalog : IConfigSnapshotCatalog
{
    /// <summary>
    /// Configuration key of the clients array — the section whose entries are walked, and the prefix an
    /// operator sees in the report.
    /// </summary>
    private const string ClientsSectionKey =
        OidcClientsOptions.SectionName + ":" + nameof(OidcClientsOptions.Clients);

    /// <summary>
    /// Raw configuration: the entries are read from it directly, because an entry dropped by the binder
    /// exists nowhere else. This is the instance the clients section is BOUND from — the one the
    /// integrator hands to <c>AddVeriqaAuthServer</c> — rather than whatever the container resolves for
    /// <see cref="IConfiguration"/>. A host that supplies a subsection would otherwise get from this
    /// catalog exactly the silence it exists to remove: a different root, no entries under the key, no
    /// findings.
    /// </summary>
    private readonly IConfiguration _configuration;

    /// <summary>
    /// The claims catalog section — the source of the core catalog of scopes and claims an entry is judged
    /// against, the same one the options pipeline judges it against.
    /// </summary>
    private readonly IOptions<ScopesClaimsOptions> _scopesClaims;

    /// <summary>
    /// Creates the catalog of the client entries.
    /// </summary>
    /// <param name="configuration">
    /// The configuration instance the clients section is bound from (supplied at registration).
    /// </param>
    /// <param name="scopesClaims">The claims catalog section holding the core catalog of scopes and claims.</param>
    public OidcClientEntryBindingCatalog(IConfiguration configuration, IOptions<ScopesClaimsOptions> scopesClaims)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _scopesClaims = scopesClaims ?? throw new ArgumentNullException(nameof(scopesClaims));
    }

    /// <inheritdoc />
    public ConfigLevel Level => ConfigLevel.Application;

    /// <inheritdoc />
    /// <remarks>
    /// The client entries live in the application configuration this catalog was handed, and no contour
    /// substitutes that source: the catalog is always the one that walks them.
    /// </remarks>
    public bool CanWalk => true;

    /// <inheritdoc />
    public string SectionKey => ClientsSectionKey;

    /// <inheritdoc />
    public string? ReadThroughSectionKey => null;

    /// <summary>
    /// No setting is covered: the unit of this catalog is the record, and a broken record takes its whole
    /// client with it rather than one setting.
    /// </summary>
    public IReadOnlyCollection<string> SettingKeys => [];

    /// <inheritdoc />
    public IDisposable? Subscribe(Action onSnapshot)
    {
        ArgumentNullException.ThrowIfNull(onSnapshot);

        return ChangeToken.OnChange(_configuration.GetReloadToken, onSnapshot);
    }

    /// <inheritdoc />
    public IEnumerable<ConfigSnapshotFinding> Walk()
    {
        // The method binds every raw entry on its own, collects the reasons each one is broken for — a
        // failed bind, a lost value, then the rules judged over the entries that bound — and names every
        // entry with a reason once.
        var entries = _configuration.GetSection(ClientsSectionKey).GetChildren().ToList();
        var reasons = entries.Select(_ => new List<string>()).ToList();
        var bound = new List<OidcClientOptions>();
        var positionOf = new Dictionary<OidcClientOptions, int>();

        for (var i = 0; i < entries.Count; i++)
        {
            var client = Bind(entries[i], out var failure);

            if (failure is not null)
            {
                reasons[i].Add(failure);

                continue;
            }

            // An entry that states nothing builds nothing, and the collection binder adds nothing for it.
            if (client is null)
            {
                continue;
            }

            OidcClientsOptionsPostConfigure.Normalize(client);
            bound.Add(client);
            positionOf[client] = i;

            reasons[i].AddRange(OidcClientValidationRules.LostValueFailures(entries[i]));
        }

        foreach (var (client, failures) in OidcClientValidationRules.RejectedEntries(bound, _scopesClaims.Value.Scopes))
        {
            reasons[positionOf[client]].AddRange(failures);
        }

        for (var i = 0; i < entries.Count; i++)
        {
            if (reasons[i].Count is 0)
            {
                continue;
            }

            // The ClientId is read as a raw value rather than taken from the bound entry: the entry may be
            // the one that did not bind. It is absent when the entry does not state it at all — the
            // position then stays the only way to address the entry.
            var clientId = entries[i][nameof(OidcClientOptions.ClientId)];

            yield return new ConfigSnapshotFinding(
                ConfigSnapshotFact.RecordNotBound,
                Level,
                entries[i].Path,
                string.IsNullOrWhiteSpace(clientId) ? null : clientId,
                SettingKey: null,
                Value: null,
                string.Join(" ", reasons[i]));
        }
    }

    /// <summary>
    /// Binds one raw entry.
    /// </summary>
    /// <param name="entry">Raw configuration section of the entry.</param>
    /// <param name="failure">Reason the entry did not bind, or null when it did.</param>
    /// <returns>The bound entry; null when it did not bind or states nothing.</returns>
    private static OidcClientOptions? Bind(IConfigurationSection entry, out string? failure)
    {
        try
        {
            failure = null;

            return entry.Get<OidcClientOptions>();
        }
        // Exactly the failure the collection binder swallows for this element. It is as wide as the
        // guard of OidcClientsOptionsAccessor.Current and for the same reason: a value that does not
        // convert to the declared type surfaces as an InvalidOperationException out of the binder, but
        // the guard must not depend on which exception a third-party binder chooses to raise for a
        // broken value. Cancellation is not a configuration failure and stays unhandled.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = ex.Message;

            return null;
        }
    }
}
