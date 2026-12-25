// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Configuration;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// Validation rules of a SINGLE OIDC client entry — the unit of validation for
/// <see cref="OidcClientsOptions.Clients"/> (SPEC-012 CFG-210).
/// <para>
/// A broken entry of the clients section makes its client unavailable and never stops the host, at startup
/// and on a reload alike: <see cref="RejectedEntries"/> is the one decision which entries leave the effective
/// set, taken by the options pipeline (<see cref="OidcClientsOptionsPostConfigure"/>) and repeated by the
/// snapshot report (<see cref="Snapshot.OidcClientEntryBindingCatalog"/>) that names them. What is left for
/// <see cref="OidcClientsOptionsValidator"/> to refuse is a failure of the SET — a duplicated
/// <see cref="OidcClientOptions.ClientId"/>, and a set every entry of which is broken — and a client added in
/// code that breaks a rule, which the pipeline keeps in the set.
/// </para>
/// <para>
/// <see cref="LostValueFailures"/> covers what the binder loses without failing: a value the entry STATES
/// that never reaches the bound object, so no rule over the bound entry can see it.
/// </para>
/// </summary>
internal static class OidcClientValidationRules
{
    /// <summary>
    /// The entries of a set that break a per-entry rule and are therefore left out of it.
    /// </summary>
    /// <param name="clients">
    /// Entries of the set, normalized by <see cref="OidcClientsOptionsPostConfigure.Normalize"/>.
    /// </param>
    /// <param name="scopeCatalog">Core catalog of scopes and claims the entries are judged against.</param>
    /// <returns>
    /// Every broken entry with its failures. Empty when no entry breaks a rule, and empty as well when every
    /// entry of a non-empty set breaks one: dropping them all would leave a set without a client while
    /// reporting success, so the set reaches the validator whole and fails there — the host does not start,
    /// or a reload leaves the last valid snapshot in effect. An entry whose ClientId repeats in the set is
    /// never returned: the duplicate is a failure of the set (SPEC-012 CFG-155) the validator refuses as a
    /// whole, and dropping one twin would pick the winner the rule exists not to pick.
    /// </returns>
    public static IReadOnlyList<(OidcClientOptions Client, IReadOnlyList<string> Failures)> RejectedEntries(
        IReadOnlyList<OidcClientOptions> clients,
        IReadOnlyList<ScopeDefinition> scopeCatalog)
    {
        // Duplicates are counted over the identifiers the entries state: entries stating none name no
        // client to shadow, and each of them is rejected by the rule requiring an identifier.
        var occurrences = clients
            .Where(client => !string.IsNullOrWhiteSpace(client.ClientId))
            .CountBy(client => client.ClientId, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);

        var rejected = new List<(OidcClientOptions Client, IReadOnlyList<string> Failures)>();

        for (var i = 0; i < clients.Count; i++)
        {
            var client = clients[i];

            if (!string.IsNullOrWhiteSpace(client.ClientId)
                && occurrences.TryGetValue(client.ClientId, out var count)
                && count > 1)
            {
                continue;
            }

            var failures = Collect(client, i, scopeCatalog);

            if (failures.Count > 0)
            {
                rejected.Add((client, failures));
            }
        }

        return rejected.Count == clients.Count ? [] : rejected;
    }

    /// <summary>
    /// Values a RAW client entry states that the binder drops without failing, so the bound entry no longer
    /// carries them and the client would be served without what the entry asked for: a level of
    /// <see cref="OidcClientOptions.ClaimLevels"/> that names no member of the closed set, and a list of the
    /// email completion methods written as an empty array (SPEC-012 §8.2, SPEC-041 L92).
    /// </summary>
    /// <param name="entry">Raw configuration section of one entry of the clients array.</param>
    /// <returns>One message per lost value; empty when the entry loses nothing.</returns>
    public static IReadOnlyList<string> LostValueFailures(IConfigurationSection entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var failures = new List<string>();

        foreach (var level in entry.GetSection(nameof(OidcClientOptions.ClaimLevels)).GetChildren())
        {
            if (StatedConfigurationText.UnknownStatedMember<ClaimRequirementLevel>(level, level.Path) is { } failure)
            {
                failures.Add(failure);
            }
        }

        // The configuration keeps an empty JSON array as a key without a value, which a read of the address
        // takes for "states nothing": the list above it would answer in its place, and the domain of the key,
        // which refuses an empty list, would never be asked.
        if (StatedConfigurationText.StatesEmptyList(entry, ClaimCompletionConfigKeys.EmailMethodsRecordMember))
        {
            failures.Add(
                $"{entry.Path}{ConfigNode.PathSeparator}{ClaimCompletionConfigKeys.EmailMethodsRecordMember} "
                + "is written as an empty list: a list names at least one of "
                + $"{string.Join(", ", Enum.GetNames<EmailCompletionMethod>())}. To stop requiring the email, "
                + "lower its requirement level instead of emptying the list.");
        }

        return failures;
    }

    /// <summary>
    /// Collects the rule violations of a single client entry.
    /// </summary>
    /// <param name="client">Client entry (already normalized by <see cref="OidcClientsOptionsPostConfigure"/>).</param>
    /// <param name="index">Position of the entry in the Clients array (for the failure text).</param>
    /// <param name="scopeCatalog">
    /// Core catalog of scopes and claims (<see cref="ScopesClaimsOptions.Scopes"/>) the entry is judged
    /// against — the catalog the OpenIddict registration of scopes follows.
    /// </param>
    /// <returns>Failure descriptions; empty when the entry is valid.</returns>
    public static IReadOnlyList<string> Collect(
        OidcClientOptions client,
        int index,
        IReadOnlyList<ScopeDefinition> scopeCatalog)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(client.ClientId))
        {
            failures.Add($"Clients[{index}].ClientId cannot be empty.");
        }

        // The application type is a value of OpenIddict's closed list. The comparison is Ordinal and
        // case-sensitive: OpenIddict itself ignores the case, but the configuration has one spelling per
        // value, as with the compatibility quirks below. Null or empty is valid — the entry states no type.
        if (client.ApplicationType is not (null or ""
            or OpenIddictConstants.ApplicationTypes.Native
            or OpenIddictConstants.ApplicationTypes.Web))
        {
            failures.Add(
                $"Clients[{index}] ({client.ClientId}): unknown application type '{client.ApplicationType}'. " +
                $"Allowed values: {OpenIddictConstants.ApplicationTypes.Native}, " +
                $"{OpenIddictConstants.ApplicationTypes.Web}.");
        }

        // A secret distributed inside an installed application is readable by anyone who has the
        // application, so it proves nothing about the caller (RFC 8252 §8.5). The entry is refused and its
        // client is unavailable: seeded as is, it would be a confidential client with a published secret.
        if (client is
            {
                ApplicationType: OpenIddictConstants.ApplicationTypes.Native,
                ClientSecret: not (null or "")
            })
        {
            failures.Add(
                $"Clients[{index}] ({client.ClientId}): ClientSecret is not allowed when ApplicationType is " +
                $"'{OpenIddictConstants.ApplicationTypes.Native}' — a native application is a public client " +
                "(RFC 8252 §8.4).");
        }

        // A client credentials client proves itself by its secret and by nothing else, so a public
        // entry stating the grant would hand the application to whoever knows its identifier
        // (SPEC-039 R2). The entry is refused instead of being quietly downgraded.
        if (client is { AllowClientCredentials: true, ClientSecret: null or "" })
        {
            failures.Add(
                $"Clients[{index}] ({client.ClientId}): ClientSecret is required when " +
                "AllowClientCredentials is enabled — a public client cannot use the Client Credentials Grant.");
        }

        // Introspection answers with the subject and the client of any presented token, so only a client
        // that proves itself by a secret may hold it; a public entry stating the flag is refused rather
        // than seeded with a permission it could not use safely.
        if (client is { AllowIntrospection: true, ClientSecret: null or "" })
        {
            failures.Add(
                $"Clients[{index}] ({client.ClientId}): ClientSecret is required when " +
                "AllowIntrospection is enabled — a public client cannot use the introspection endpoint.");
        }

        // The two rules below are NARROWED, not lifted: a client credentials client never drives a
        // browser, so it has no redirect URI to state and no OIDC scope to be granted. A device
        // authorization client is never redirected to either (RFC 8628), so it may leave the redirect URIs
        // out, but it signs a person in and still needs its scopes. Every other client keeps both
        // requirements and their wording.
        if (client is { AllowClientCredentials: false, AllowDeviceAuthorization: false, AllowedRedirectUris.Count: 0 })
        {
            failures.Add($"Clients[{index}] ({client.ClientId}): AllowedRedirectUris cannot be empty.");
        }

        foreach (var uri in client.AllowedRedirectUris)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out _))
            {
                failures.Add($"Clients[{index}] ({client.ClientId}): invalid redirect URI '{uri}'.");
            }
        }

        if (!client.AllowClientCredentials && client.AllowedScopes.Count is 0)
        {
            failures.Add($"Clients[{index}] ({client.ClientId}): AllowedScopes cannot be empty.");
        }

        // The confirmation token grant redeems a transaction the same client created, and only a
        // client credentials client creates one; what it issues is an identity token, which needs
        // openid (SPEC-039 C51). Either gap leaves the flag dead, so the entry is refused instead.
        if (client.AllowConfirmationTokenGrant)
        {
            if (!client.AllowClientCredentials)
            {
                failures.Add(
                    $"Clients[{index}] ({client.ClientId}): AllowConfirmationTokenGrant requires " +
                    "AllowClientCredentials — only a client credentials client creates the confirmation " +
                    "transaction the grant redeems.");
            }

            if (!client.AllowedScopes.Contains(OpenIddictConstants.Scopes.OpenId, StringComparer.Ordinal))
            {
                failures.Add(
                    $"Clients[{index}] ({client.ClientId}): AllowConfirmationTokenGrant requires " +
                    $"'{OpenIddictConstants.Scopes.OpenId}' in AllowedScopes — the grant issues an identity token.");
            }
        }

        // The deletion of collected claims answers a client credentials token only (SPEC-041 N87): the flag
        // on any other client could never be used, so the entry is refused instead of leaving it dead.
        if (client is { AllowCollectedClaimsDeletion: true, AllowClientCredentials: false })
        {
            failures.Add(
                $"Clients[{index}] ({client.ClientId}): AllowCollectedClaimsDeletion requires " +
                "AllowClientCredentials — the collected claims deletion endpoint accepts a client credentials " +
                "token only.");
        }

        // Compatibility quirks: the configuration selects keys from a closed registry, so an unknown
        // key is a deployment error and must refuse the entry rather than be skipped silently. The
        // comparison is Ordinal and case-sensitive — a differently-cased spelling is rejected here
        // together with the list of allowed keys instead of being normalized away. Null is valid
        // (the level is simply not set); when the entry names a known profile, the post-configure step,
        // which runs before this rule, has already replaced it with the profile's keys.
        if (client.CompatibilityQuirks is { } quirks)
        {
            foreach (var quirk in quirks)
            {
                if (!ClientCompatibilityQuirks.KnownKeys.Contains(quirk))
                {
                    failures.Add(
                        $"Clients[{index}] ({client.ClientId}): unknown compatibility quirk '{quirk}'. " +
                        $"Allowed keys: {string.Join(", ", ClientCompatibilityQuirks.KnownKeys)}.");
                }
            }
        }

        // The profile name is checked separately from the keys it expands into: expansion happens in
        // the post-configure step, and an unknown name expands to nothing, so without this rule a typo
        // would silently disable the relaxation instead of refusing the entry.
        if (!string.IsNullOrWhiteSpace(client.CompatibilityProfile)
            && !ClientCompatibilityProfiles.KnownNames.Contains(client.CompatibilityProfile))
        {
            failures.Add(
                $"Clients[{index}] ({client.ClientId}): unknown compatibility profile " +
                $"'{client.CompatibilityProfile}'. " +
                $"Allowed profiles: {string.Join(", ", ClientCompatibilityProfiles.KnownNames)}.");
        }

        failures.AddRange(ScopeCatalogFailures(client, index, scopeCatalog));

        return failures;
    }

    /// <summary>
    /// Rules of the entry against the catalog of scopes and claims (SPEC-041 C30, L92): the application
    /// NARROWS the catalog through its allowed scopes and never widens it, and it raises the level of a
    /// claim only where Veriqa can complete that claim.
    /// </summary>
    /// <param name="client">Client entry.</param>
    /// <param name="index">Position of the entry in the Clients array.</param>
    /// <param name="scopeCatalog">Core catalog of scopes and claims.</param>
    /// <returns>Failure descriptions.</returns>
    private static IEnumerable<string> ScopeCatalogFailures(
        OidcClientOptions client,
        int index,
        IReadOnlyList<ScopeDefinition> scopeCatalog)
    {
        // An empty catalog registers the product's own set of scopes, and the allowed scopes are then
        // bounded by OpenIddict's registration alone, as they were before the catalog existed.
        if (scopeCatalog.Count > 0)
        {
            var declared = scopeCatalog.Select(scope => scope.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var scope in client.AllowedScopes)
            {
                if (!declared.Contains(scope)
                    && !string.Equals(scope, OpenIddictConstants.Scopes.OpenId, StringComparison.Ordinal))
                {
                    yield return
                        $"Clients[{index}] ({client.ClientId}): AllowedScopes contains '{scope}', which the scope "
                        + $"catalog {ScopesClaimsOptions.SectionName}:{nameof(ScopesClaimsOptions.Scopes)} does "
                        + "not declare — an application narrows the catalog, it does not widen it.";
                }
            }
        }

        foreach (var (claim, level) in client.ClaimLevels ?? new Dictionary<string, ClaimRequirementLevel>())
        {
            if (level > ClaimRequirementLevel.IfAvailable
                && !ScopesClaimsCatalogRules.HasCompletionPath(scopeCatalog, claim))
            {
                yield return
                    $"Clients[{index}] ({client.ClientId}): ClaimLevels raises '{claim}' to {level}, which cannot "
                    + "be enforced: the claim has no completion path — only phone_number, email and a claim "
                    + "whose catalog row describes its Completion have one.";
            }
        }
    }
}
