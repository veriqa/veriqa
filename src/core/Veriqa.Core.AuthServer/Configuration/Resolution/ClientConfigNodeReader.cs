// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Text.Json;

using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Configuration;

namespace Veriqa.Core.AuthServer.Configuration.Resolution;

/// <summary>
/// Reader of the OIDC client entry AS A NODE — the record of the <see cref="ConfigLevel.Application"/>
/// level addressed by path instead of by a property of <see cref="OidcClientOptions"/> (SPEC-012
/// CFG-225, §10.6). It is the ONLY reader of this level: every setting an application states is read
/// at the address its key declares, whether or not the entry happens to carry a property of that
/// name — a typed reader beside it would be a second way to read one record.
/// <para>
/// The entry comes from <see cref="EffectiveClientEntries"/> — the one walk of this level: the raw
/// section, because the address of such a setting exists only there and nothing binds it into a
/// property, restricted to the effective set, because an entry the binder dropped or a reload rejected
/// states nothing (CFG-210) and its settings must come from the levels below.
/// </para>
/// <para>
/// Two cases are not answered with silence, because silence would hand an application with pseudonyms the
/// real identifier of the user (SPEC-046 C21). A client in effect whose entry the section has lost or
/// states more than once makes the level unreadable: the resolver then answers from the last successful
/// read. An entry that is not in effect but turns pseudonyms on states a switch that cannot be read, and
/// nothing else.
/// </para>
/// <para>
/// The reader is a singleton (it ends up inside the singleton binding registry) and holds only that
/// walk, itself a singleton over the configuration: no dependency with a narrower lifetime is captured.
/// </para>
/// <para>
/// It states no liveness of its own (<see cref="IConfigRecordReader.IsLive"/> stays null): the entries
/// live in the application configuration, and whether that configuration refreshes itself is a
/// property of the SOURCE serving the level rather than of a reader standing over it.
/// </para>
/// </summary>
internal sealed class ClientConfigNodeReader : IConfigRecordReader<ConfigNode>
{
    /// <summary>
    /// Text an entry out of effect states its pseudonym switch with. It converts to no boolean, so the
    /// read of the switch fails.
    /// </summary>
    private const string EntryNotInEffect = "the client entry is not in effect";

    /// <summary>
    /// The one walk of the client entries of this level, narrowed here to the entry a resolution
    /// context names.
    /// </summary>
    private readonly EffectiveClientEntries _entries;

    /// <summary>
    /// Creates the node reader of the OIDC client entry.
    /// </summary>
    /// <param name="entries">The walk of the client entries of the effective set.</param>
    public ClientConfigNodeReader(EffectiveClientEntries entries)
    {
        _entries = entries ?? throw new ArgumentNullException(nameof(entries));
    }

    /// <inheritdoc />
    public string Name => "ClientNode";

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    /// The client is in effect, but the section has lost its entry or states more than one.
    /// </exception>
    public ValueTask<ConfigNode?> ReadAsync(
        ResolutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The application level applies only when the context names an application.
        if (string.IsNullOrEmpty(context.ApplicationId))
        {
            return ValueTask.FromResult<ConfigNode?>(null);
        }

        // Whether the entry was REJECTED as a record (CFG-246) is not asked here: the resolver decides that
        // by the snapshot and by the policy of the key, and a second place deciding the fate of a record is
        // exactly what would let the two answers differ.
        return ValueTask.FromResult(ReadEntry(context.ApplicationId));
    }

    /// <summary>
    /// Answers for one client by the two facts the level has about it: whether the client is in effect and
    /// what the raw section states for it.
    /// </summary>
    /// <param name="clientId">Client identifier the resolution context names.</param>
    /// <returns>Node of the level, or null when the level states nothing for the client.</returns>
    private ConfigNode? ReadEntry(string clientId)
    {
        var lookup = _entries.Find(clientId);

        if (!lookup.IsEffective)
        {
            // The level is unset and the resolution drops through to the levels below, which is what "this
            // client's entry is invalid" means for a setting (CFG-210).
            return lookup.Stated.Any(MayEnablePseudonyms) ? NodeOfEntryNotInEffect(clientId) : null;
        }

        return lookup.Stated switch
        {
            [var entry] => entry,

            // A client the host added in code never had an entry: there is nothing to have lost.
            [] when !lookup.WasEverStated => null,

            _ => throw new InvalidOperationException(
                $"The configuration of client '{clientId}' cannot be read: the client is in effect, but the "
                + $"section of the clients states {lookup.Stated.Count} entries with its identifier instead "
                + "of one.")
        };
    }

    /// <summary>
    /// Whether an entry turns pseudonyms on, or states the switch in a form that cannot be read and so may
    /// have meant to.
    /// </summary>
    /// <param name="entry">Node over the raw entry.</param>
    /// <returns><c>true</c> unless the switch is not stated or reads as <c>false</c>.</returns>
    private static bool MayEnablePseudonyms(ConfigNode entry)
    {
        try
        {
            return entry.TryRead<bool>(SubjectPseudonymConfigKeys.EnabledAddress, out var enabled) && enabled;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// Builds the record of an entry that is not in effect: the pseudonym switch stated with a text that is
    /// no boolean, and nothing at any other address. Values of the entry itself are not handed out — its
    /// tenant is not in effect either, and a pseudonym calculated without it would be another one.
    /// </summary>
    /// <param name="clientId">Client identifier the entry states.</param>
    /// <returns>Node over the record.</returns>
    private static ConfigNode NodeOfEntryNotInEffect(string clientId)
    {
        var segments = SubjectPseudonymConfigKeys.EnabledAddress.Split(ConfigNode.PathSeparator);
        var record = JsonSerializer.SerializeToElement(EntryNotInEffect);

        for (var i = segments.Length - 1; i >= 0; i--)
        {
            record = JsonSerializer.SerializeToElement(
                new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [segments[i]] = record });
        }

        return ConfigNode.Over(record, ConfigLevel.Application, clientId);
    }
}
