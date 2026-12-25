// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.TransactionEngine.Store;

/// <summary>
/// Mapper between the Transaction domain model and the TransactionEntity EF Core entity.
/// Also used by the Redis store for serialization/deserialization via TransactionEntity.
/// </summary>
/// <remarks>
/// The mapper writes and reads the stored form of the record (SPEC-046 R13): the members of
/// <see cref="OpenMembers"/> are stored as they are, every other string member goes through
/// <see cref="TransactionFieldProtection"/> — a member added to the entity later is protected unless it is
/// added to the list. The fingerprint of the sign-in subject scope comes from
/// <see cref="SignInScopeIndexFingerprint"/>. One singleton for both shipped stores: the protection reads the
/// switch of the engine, the fingerprint its master key.
/// </remarks>
internal sealed class TransactionEntityMapper
{
    /// <summary>
    /// Members of the entity stored open whatever the setting is (SPEC-046 R13): what the stores look records
    /// up, select, order and conditionally write by, and the moments of the lifecycle. A closed list.
    /// </summary>
    internal static readonly FrozenSet<string> OpenMembers = new[]
    {
        nameof(TransactionEntity.Id),
        nameof(TransactionEntity.Type),
        nameof(TransactionEntity.State),
        nameof(TransactionEntity.StateReasonCode),
        nameof(TransactionEntity.CreatedAt),
        nameof(TransactionEntity.UpdatedAt),
        nameof(TransactionEntity.ExpiresAt),
        nameof(TransactionEntity.AuthorizationCodeIssuedAt),
        nameof(TransactionEntity.IdempotencyKey),
        nameof(TransactionEntity.IdempotencyScope),
        nameof(TransactionEntity.RequestedChannelType),
        nameof(TransactionEntity.AllowedChannelTypesJson),
        nameof(TransactionEntity.HopFirstResolvedAt),
        nameof(TransactionEntity.HopInterstitialOpenedAt),
        nameof(TransactionEntity.HopChannelLaunchedAt),
        nameof(TransactionEntity.HopRepeatResolvedAt),
        nameof(TransactionEntity.ClaimCompletionSurface),
        nameof(TransactionEntity.ConcurrencyToken),
        nameof(TransactionEntity.SignInSubjectFingerprint),
        nameof(TransactionEntity.ScannerFingerprint),
        nameof(TransactionEntity.ClaimCompletionFormTokenHash)
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// The protected members: every string member of the entity outside <see cref="OpenMembers"/>.
    /// </summary>
    private static readonly PropertyInfo[] ProtectedMembers = typeof(TransactionEntity)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(member => member.PropertyType == typeof(string) && !OpenMembers.Contains(member.Name))
        .ToArray();

    /// <summary>
    /// JSON serialization options for snapshots and collections.
    /// PropertyNameCaseInsensitive is enabled for reliable deserialization.
    /// </summary>
    internal static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Cache of JSON representations of immutable snapshots (ConfirmationSnapshot,
    /// InitiatorContextSnapshot, ChannelIdentitySnapshot, ResolvedIdentitySnapshot,
    /// ChannelSubjectBinding)
    /// keyed by instance identity. Snapshot instances are immutable (init-only fields,
    /// frozen collections) and over the transaction lifecycle are replaced wholesale
    /// (a new instance is assigned on Confirm/Complete) rather than mutated in place —
    /// so the JSON of each instance is computed exactly once: the service validates
    /// the size, and the store reuses the same JSON when writing to the entity.
    /// </summary>
    private static readonly ConditionalWeakTable<object, string> ImmutableSnapshotJsonCache = new();

    /// <summary>
    /// The protection of the fields of a record.
    /// </summary>
    private readonly TransactionFieldProtection _protection;

    /// <summary>
    /// The fingerprint of the sign-in subject scope the stores index by.
    /// </summary>
    private readonly SignInScopeIndexFingerprint _scopeFingerprint;

    /// <summary>
    /// Creates the mapper.
    /// </summary>
    /// <param name="protection">The protection of the fields of a record.</param>
    /// <param name="scopeFingerprint">The fingerprint of the sign-in subject scope the stores index by.</param>
    public TransactionEntityMapper(TransactionFieldProtection protection, SignInScopeIndexFingerprint scopeFingerprint)
    {
        _protection = protection;
        _scopeFingerprint = scopeFingerprint;
    }

    /// <summary>
    /// Serializes an immutable snapshot to JSON with per-instance memoization.
    /// Apply only to snapshots with immutable instances replaced wholesale
    /// (ConfirmationSnapshot, InitiatorContextSnapshot, ChannelIdentitySnapshot,
    /// ResolvedIdentitySnapshot, ChannelSubjectBinding) — for snapshots mutated in place, a per-instance
    /// cache would yield stale JSON.
    /// </summary>
    /// <param name="snapshot">Immutable snapshot.</param>
    /// <returns>JSON representation of the snapshot (store's SerializerOptions).</returns>
    internal static string SerializeImmutableSnapshot(object snapshot)
    {
        return ImmutableSnapshotJsonCache.GetValue(
            snapshot,
            static value => JsonSerializer.Serialize(value, SerializerOptions));
    }

    /// <summary>
    /// Converts the Transaction domain model into a TransactionEntity EF Core entity in its stored form:
    /// every protected member is written as <see cref="TransactionFieldProtection"/> says.
    /// </summary>
    /// <param name="transaction">Transaction domain model.</param>
    /// <returns>Flat EF Core entity.</returns>
    internal TransactionEntity ToEntity(Transaction transaction)
    {
        var entity = ToOpenEntity(transaction);

        using var fields = _protection.Open();
        foreach (var member in ProtectedMembers)
        {
            member.SetValue(entity, fields.Write((string?)member.GetValue(entity)));
        }

        return entity;
    }

    /// <summary>
    /// Converts the Transaction domain model into a TransactionEntity with every member open.
    /// </summary>
    /// <param name="transaction">Transaction domain model.</param>
    /// <returns>Flat EF Core entity, every member open.</returns>
    private TransactionEntity ToOpenEntity(Transaction transaction)
    {
        // Take the whole transaction as one object first: the same published path a store written
        // outside the Veriqa assemblies uses, so the shipped mapper and a third-party one see exactly
        // the same field perimeter and a field added to the domain cannot be flattened here alone.
        var snapshot = transaction.ToSnapshot();

        // Serialize collections and snapshots into JSON strings for database storage
        return new TransactionEntity
        {
            Id = snapshot.Id.ToString(),
            Type = snapshot.Type,
            State = snapshot.State.ToString(),
            StateReasonCode = snapshot.StateReasonCode,
            CreatedAt = snapshot.CreatedAt,
            UpdatedAt = snapshot.UpdatedAt,
            ExpiresAt = snapshot.ExpiresAt,
            CorrelationId = snapshot.CorrelationId,
            IdempotencyKey = snapshot.IdempotencyKey,
            IdempotencyScope = snapshot.IdempotencyScope,
            RequestedChannelType = snapshot.RequestedChannelType,
            ClientContext = snapshot.ClientContext,
            AllowedChannelTypesJson = JsonSerializer.Serialize(
                snapshot.AllowedChannelTypes,
                SerializerOptions),
            ConfirmationSnapshotJson = snapshot.ConfirmationSnapshot is not null
                ? SerializeImmutableSnapshot(snapshot.ConfirmationSnapshot)
                : null,
            ChannelIdentitySnapshotJson = snapshot.ChannelIdentitySnapshot is not null
                ? SerializeImmutableSnapshot(snapshot.ChannelIdentitySnapshot)
                : null,
            SubjectBindingJson = SerializeSubjectBinding(snapshot.SubjectBinding),
            SignInSubjectFingerprint = SignInSubjectScope.Of(transaction) is { } scope
                ? _scopeFingerprint.Compute(scope)
                : null,
            ResolvedIdentitySnapshotJson = snapshot.ResolvedIdentitySnapshot is not null
                ? SerializeImmutableSnapshot(snapshot.ResolvedIdentitySnapshot)
                : null,
            CompletionSnapshotJson = snapshot.CompletionSnapshot is not null
                ? JsonSerializer.Serialize(snapshot.CompletionSnapshot, SerializerOptions)
                : null,
            ConcurrencyToken = snapshot.ConcurrencyToken,
            OidcContextJson = snapshot.OidcContext is not null
                ? JsonSerializer.Serialize(snapshot.OidcContext, SerializerOptions)
                : null,
            RequestContextJson = snapshot.RequestContext is not null
                ? JsonSerializer.Serialize(snapshot.RequestContext, SerializerOptions)
                : null,
            IdentityMatchJson = snapshot.IdentityMatch is not null
                ? JsonSerializer.Serialize(snapshot.IdentityMatch, SerializerOptions)
                : null,
            InitiatorContextSnapshotJson = snapshot.InitiatorContextSnapshot is not null
                ? SerializeImmutableSnapshot(snapshot.InitiatorContextSnapshot)
                : null,
            ClaimRequirementsJson = snapshot.ClaimRequirements.Count > 0
                ? JsonSerializer.Serialize(snapshot.ClaimRequirements, SerializerOptions)
                : null,
            ClaimCompletionJson = SerializeClaimCompletionMark(snapshot.ClaimCompletion),
            ClaimCompletionSurface = snapshot.ClaimCompletion?.Surface?.ToString(),
            ClaimCompletionResultsJson = snapshot.ClaimCompletion is not null
                ? SerializeClaimCompletionResults(snapshot.ClaimCompletion.Results)
                : null,
            ClaimCompletionFormTokenHash = snapshot.ClaimCompletion?.FormTokenHash,
            StoredClaimValuesJson = SerializeClaimCompletionResults(snapshot.StoredClaimValues),
            AuthorizationCodeIssuedAt = snapshot.AuthorizationCodeIssuedAt,
            ScannerContextSnapshotJson = snapshot.ScannerContextSnapshot is not null
                ? SerializeScannerContext(snapshot.ScannerContextSnapshot)
                : null,
            ScannerFingerprint = snapshot.ScannerContextSnapshot?.Fingerprint,
            HopFirstResolvedAt = snapshot.HopFirstResolvedAt,
            HopInterstitialOpenedAt = snapshot.HopInterstitialOpenedAt,
            HopChannelLaunchedAt = snapshot.HopChannelLaunchedAt,
            HopRepeatResolvedAt = snapshot.HopRepeatResolvedAt
        };
    }

    /// <summary>
    /// Writes a scanner context snapshot the way the entity stores it: without its fingerprint, which lives
    /// in <see cref="TransactionEntity.ScannerFingerprint"/>, in the stored form of a protected member.
    /// </summary>
    /// <param name="snapshot">Scanner context snapshot.</param>
    /// <returns>Stored text of the snapshot.</returns>
    internal string ToStoredScannerContext(ScannerContextSnapshot snapshot)
    {
        using var fields = _protection.Open();

        return fields.Write(SerializeScannerContext(snapshot))!;
    }

    /// <summary>
    /// Serializes a scanner context snapshot without its fingerprint.
    /// </summary>
    /// <param name="snapshot">Scanner context snapshot.</param>
    /// <returns>JSON of the snapshot without the fingerprint.</returns>
    private static string SerializeScannerContext(ScannerContextSnapshot snapshot)
        => JsonSerializer.Serialize(snapshot.WithFingerprint(null), SerializerOptions);

    /// <summary>
    /// Updates the mutable fields of an existing EF Core entity from the domain model.
    /// Called on UpdateAsync — updates only the fields that can change.
    /// </summary>
    /// <remarks>
    /// The fields are taken from the stored form <see cref="ToEntity"/> writes, so a protected field an update
    /// writes is protected the same way as on creation. The fields the update does not write keep their stored
    /// text. The hop observation fields, the surface, the outcomes and the form token fingerprint of the claims
    /// completion are left alone on purpose: once the transaction is added, they are written only by the
    /// conditional writes of the store, and an update neither sets nor erases them.
    /// </remarks>
    /// <param name="entity">Existing EF Core entity to update.</param>
    /// <param name="transaction">Updated domain model.</param>
    internal void UpdateEntity(TransactionEntity entity, Transaction transaction)
    {
        var written = ToEntity(transaction);

        // Update only the mutable fields (fields with internal set in the domain)
        entity.State = written.State;
        entity.StateReasonCode = written.StateReasonCode;
        entity.UpdatedAt = written.UpdatedAt;
        entity.ChannelIdentitySnapshotJson = written.ChannelIdentitySnapshotJson;

        // The subject binding is an ordinary field, written by the binding and by the attachment of the
        // channel identity.
        entity.SubjectBindingJson = written.SubjectBindingJson;

        // The lookup fingerprint follows the fields it is derived from: the scope appears with the
        // first bound subject, so it is recomputed on every update rather than only on creation.
        entity.SignInSubjectFingerprint = written.SignInSubjectFingerprint;
        entity.ResolvedIdentitySnapshotJson = written.ResolvedIdentitySnapshotJson;
        entity.CompletionSnapshotJson = written.CompletionSnapshotJson;

        // The identity-match container changes over the lifecycle — the verdict and the erased
        // expectations on completion, the issuance mark after it — so it is rewritten on every update
        // exactly as it is written on creation.
        entity.IdentityMatchJson = written.IdentityMatchJson;

        // The completion mark and the list of missing claims are written together with the channel
        // snapshot (SPEC-041 C90); the surface, the outcomes and the form token fingerprint of the
        // completion are not touched.
        entity.ClaimCompletionJson = written.ClaimCompletionJson;

        // The values taken from the collected claims store are an ordinary field: written on every update.
        entity.StoredClaimValuesJson = written.StoredClaimValuesJson;

        // The authorization code issuance mark is an ordinary field as well: the engine sets it once,
        // and every later update carries the value the transaction was read with.
        entity.AuthorizationCodeIssuedAt = written.AuthorizationCodeIssuedAt;
        entity.ConcurrencyToken = written.ConcurrencyToken;
    }

    /// <summary>
    /// Converts a stored TransactionEntity back into the Transaction domain model. The form of every
    /// protected member is read off its stored text, whatever the setting is now (SPEC-046 E39).
    /// </summary>
    /// <remarks>
    /// The stored entity is not changed: the protected members are restored on a copy. Restoring stops at the
    /// first member that cannot be restored. A record whose JSON or state this build cannot read throws as
    /// before — that is not an unreadable record in the sense of SPEC-046 E38.
    /// </remarks>
    /// <param name="stored">Entity as it was read from the store.</param>
    /// <param name="transaction">The transaction.</param>
    /// <returns>
    /// false — a protected member of the record cannot be restored here (SPEC-046 E38): the keys it was
    /// protected with are not in the key ring, or no protection is registered.
    /// </returns>
    internal bool TryToDomain(TransactionEntity stored, [NotNullWhen(true)] out Transaction? transaction)
    {
        var open = stored.Copy();

        using (var fields = _protection.Open())
        {
            foreach (var member in ProtectedMembers)
            {
                if (!fields.TryRead((string?)member.GetValue(open), out var value))
                {
                    transaction = null;

                    return false;
                }

                member.SetValue(open, value);
            }
        }

        transaction = ToDomain(open);

        return true;
    }

    /// <summary>
    /// Restores the two claims completion fields the conditional write of an outcome decides on.
    /// </summary>
    /// <param name="storedMark">Stored text of <see cref="TransactionEntity.ClaimCompletionJson"/>.</param>
    /// <param name="storedResults">Stored text of <see cref="TransactionEntity.ClaimCompletionResultsJson"/>.</param>
    /// <param name="items">The list of missing claims, or null when there is no mark.</param>
    /// <param name="results">The outcomes recorded so far.</param>
    /// <returns>false — one of the two fields cannot be restored here (SPEC-046 E38).</returns>
    internal bool TryReadClaimCompletion(
        string? storedMark,
        string? storedResults,
        out IReadOnlyList<ClaimCompletionItem>? items,
        out IReadOnlyList<ClaimCompletionResult> results)
    {
        using var fields = _protection.Open();

        if (!fields.TryRead(storedMark, out var mark) || !fields.TryRead(storedResults, out var recorded))
        {
            items = null;
            results = [];

            return false;
        }

        items = DeserializeClaimCompletionItems(mark);
        results = DeserializeClaimCompletionResults(recorded);

        return true;
    }

    /// <summary>
    /// Writes the outcomes of the claims completion in the stored form of a protected member.
    /// </summary>
    /// <param name="results">Outcomes to write.</param>
    /// <returns>Stored text of the outcomes, or null for an empty list.</returns>
    internal string? ToStoredClaimCompletionResults(IReadOnlyList<ClaimCompletionResult> results)
    {
        using var fields = _protection.Open();

        return fields.Write(SerializeClaimCompletionResults(results));
    }

    /// <summary>
    /// Converts a TransactionEntity with every member open back into the Transaction domain model.
    /// </summary>
    /// <param name="entity">Flat EF Core entity, every member open.</param>
    /// <returns>Transaction domain model.</returns>
    private static Transaction ToDomain(TransactionEntity entity)
    {
        // Parse TransactionId from the string
        if (!TransactionId.TryParse(entity.Id, out var transactionId))
        {
            throw new InvalidOperationException(
                $"Invalid TransactionId in the store: '{entity.Id}'");
        }

        // Parse AllowedChannelTypes from the JSON array
        var allowedChannelTypes = DeserializeAllowedChannelTypes(entity.AllowedChannelTypesJson);

        // Restore the domain model from the flat data through the published rehydration path:
        // State, UpdatedAt and ConcurrencyToken are stated, not defaulted, and the transaction comes
        // back exactly as it was stored.
        return Transaction.Restore(new TransactionSnapshot
        {
            Id = transactionId,
            Type = entity.Type,
            State = Enum.Parse<TransactionState>(entity.State),
            StateReasonCode = entity.StateReasonCode,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            ExpiresAt = entity.ExpiresAt,
            CorrelationId = entity.CorrelationId,
            IdempotencyKey = entity.IdempotencyKey,
            IdempotencyScope = entity.IdempotencyScope,
            RequestedChannelType = entity.RequestedChannelType,
            AllowedChannelTypes = allowedChannelTypes,
            ClientContext = entity.ClientContext,
            ConfirmationSnapshot = entity.ConfirmationSnapshotJson is not null
                ? JsonSerializer.Deserialize<ConfirmationSnapshot>(
                    entity.ConfirmationSnapshotJson,
                    SerializerOptions)
                : null,
            ChannelIdentitySnapshot = entity.ChannelIdentitySnapshotJson is not null
                ? JsonSerializer.Deserialize<ChannelIdentitySnapshot>(
                    entity.ChannelIdentitySnapshotJson,
                    SerializerOptions)
                : null,
            SubjectBinding = entity.SubjectBindingJson is not null
                ? JsonSerializer.Deserialize<ChannelSubjectBinding>(
                    entity.SubjectBindingJson,
                    SerializerOptions)
                : null,
            ResolvedIdentitySnapshot = entity.ResolvedIdentitySnapshotJson is not null
                ? JsonSerializer.Deserialize<ResolvedIdentitySnapshot>(
                    entity.ResolvedIdentitySnapshotJson,
                    SerializerOptions)
                : null,
            CompletionSnapshot = entity.CompletionSnapshotJson is not null
                ? JsonSerializer.Deserialize<CompletionSnapshot>(
                    entity.CompletionSnapshotJson,
                    SerializerOptions)
                : null,
            ConcurrencyToken = entity.ConcurrencyToken,
            OidcContext = entity.OidcContextJson is not null
                ? JsonSerializer.Deserialize<OidcContext>(
                    entity.OidcContextJson,
                    SerializerOptions)
                : null,
            RequestContext = entity.RequestContextJson is not null
                ? JsonSerializer.Deserialize<TransactionRequestContext>(
                    entity.RequestContextJson,
                    SerializerOptions)
                : null,
            IdentityMatch = entity.IdentityMatchJson is not null
                ? JsonSerializer.Deserialize<IdentityMatchState>(
                    entity.IdentityMatchJson,
                    SerializerOptions)
                : null,
            InitiatorContextSnapshot = entity.InitiatorContextSnapshotJson is not null
                ? JsonSerializer.Deserialize<InitiatorContextSnapshot>(
                    entity.InitiatorContextSnapshotJson,
                    SerializerOptions)
                : null,
            ClaimRequirements = entity.ClaimRequirementsJson is not null
                ? JsonSerializer.Deserialize<ClaimRequirement[]>(
                    entity.ClaimRequirementsJson,
                    SerializerOptions) ?? []
                : [],
            ClaimCompletion = RestoreClaimCompletion(entity),
            StoredClaimValues = DeserializeClaimCompletionResults(entity.StoredClaimValuesJson),
            AuthorizationCodeIssuedAt = entity.AuthorizationCodeIssuedAt,
            ScannerContextSnapshot = entity.ScannerContextSnapshotJson is not null
                ? JsonSerializer.Deserialize<ScannerContextSnapshot>(
                    entity.ScannerContextSnapshotJson,
                    SerializerOptions)?.WithFingerprint(entity.ScannerFingerprint)
                : null,
            HopFirstResolvedAt = entity.HopFirstResolvedAt,
            HopInterstitialOpenedAt = entity.HopInterstitialOpenedAt,
            HopChannelLaunchedAt = entity.HopChannelLaunchedAt,
            HopRepeatResolvedAt = entity.HopRepeatResolvedAt
        });
    }

    /// <summary>
    /// Serializes the completion mark and the list of missing claims — the part of the claims
    /// completion fields an update writes.
    /// </summary>
    /// <param name="completion">Claims completion fields; null — no mark.</param>
    /// <returns>JSON of the mark, or null.</returns>
    private static string? SerializeClaimCompletionMark(ClaimCompletionState? completion)
        => completion is null
            ? null
            : JsonSerializer.Serialize(
                new ClaimCompletionMark(completion.ConfirmedAt, [.. completion.Items]),
                SerializerOptions);

    /// <summary>
    /// Reads the list of missing claims out of the JSON of a completion mark.
    /// </summary>
    /// <param name="json">JSON of the mark; null — no mark.</param>
    /// <returns>The list of missing claims, or null when there is no mark.</returns>
    private static IReadOnlyList<ClaimCompletionItem>? DeserializeClaimCompletionItems(string? json)
        => DeserializeClaimCompletionMark(json) is { } mark
            ? mark.Items ?? []
            : null;

    /// <summary>
    /// Serializes a list of claim records — the outcomes of the claims completion or the values taken from
    /// the collected claims store; an empty list — null.
    /// </summary>
    /// <param name="results">Records to serialize.</param>
    /// <returns>JSON array of the records, or null.</returns>
    private static string? SerializeClaimCompletionResults(IReadOnlyList<ClaimCompletionResult> results)
        => results.Count > 0 ? JsonSerializer.Serialize(results, SerializerOptions) : null;

    /// <summary>
    /// Reads a list of claim records — the outcomes of the claims completion or the values taken from the
    /// collected claims store; a missing column or document field — none.
    /// </summary>
    /// <param name="json">JSON array of the records; null — none.</param>
    /// <returns>The records.</returns>
    private static IReadOnlyList<ClaimCompletionResult> DeserializeClaimCompletionResults(string? json)
        => json is not null
            ? JsonSerializer.Deserialize<ClaimCompletionResult[]>(json, SerializerOptions) ?? []
            : [];

    /// <summary>
    /// Reads the name of a web step surface as the entity stores it.
    /// </summary>
    /// <param name="surface">Stored member name; null — no surface.</param>
    /// <returns>The surface, or null.</returns>
    private static WebStepSurface? ParseWebStepSurface(string? surface)
        => surface is null ? null : Enum.Parse<WebStepSurface>(surface);

    /// <summary>
    /// Puts the claims completion fields back together from the four parts the entity keeps them in.
    /// </summary>
    /// <param name="entity">Stored entity.</param>
    /// <returns>The claims completion fields, or null when the entity carries no mark.</returns>
    private static ClaimCompletionState? RestoreClaimCompletion(TransactionEntity entity)
    {
        var mark = DeserializeClaimCompletionMark(entity.ClaimCompletionJson);
        if (mark is null)
        {
            return null;
        }

        return new ClaimCompletionState
        {
            ConfirmedAt = mark.ConfirmedAt,
            Items = mark.Items ?? [],
            Surface = ParseWebStepSurface(entity.ClaimCompletionSurface),
            Results = DeserializeClaimCompletionResults(entity.ClaimCompletionResultsJson),
            FormTokenHash = entity.ClaimCompletionFormTokenHash
        };
    }

    /// <summary>
    /// Reads the JSON of a completion mark.
    /// </summary>
    /// <param name="json">JSON of the mark; null — no mark.</param>
    /// <returns>The mark, or null.</returns>
    private static ClaimCompletionMark? DeserializeClaimCompletionMark(string? json)
        => json is not null
            ? JsonSerializer.Deserialize<ClaimCompletionMark>(json, SerializerOptions)
            : null;

    /// <summary>
    /// Serializes the bound channel subject.
    /// </summary>
    /// <remarks>
    /// Memoized per instance: the binding is init-only and replaced wholesale, and it may carry the start
    /// profile, so a write that does not touch the binding does not serialize that profile again.
    /// </remarks>
    /// <param name="binding">Bound channel subject; null — none.</param>
    /// <returns>JSON of the binding, or null.</returns>
    private static string? SerializeSubjectBinding(ChannelSubjectBinding? binding)
        => binding is not null ? SerializeImmutableSnapshot(binding) : null;

    /// <summary>
    /// Deserializes a JSON string array into a FrozenSet for AllowedChannelTypes.
    /// </summary>
    /// <param name="json">JSON string containing an array of channel types.</param>
    /// <returns>Immutable set of allowed channel types.</returns>
    private static IReadOnlySet<string> DeserializeAllowedChannelTypes(string json)
    {
        // Deserialize the JSON array into a string array, then create a FrozenSet
        if (string.IsNullOrEmpty(json))
        {
            return Array.Empty<string>().ToFrozenSet(StringComparer.Ordinal);
        }

        var channelTypes = JsonSerializer.Deserialize<string[]>(json, SerializerOptions);

        return (channelTypes ?? Array.Empty<string>())
            .ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Stored form of the part of the claims completion fields an update writes: the moment of the
    /// confirmation and the list of missing claims.
    /// </summary>
    /// <param name="ConfirmedAt">Moment the user confirmed the sign-in.</param>
    /// <param name="Items">Claims missing at that moment.</param>
    private sealed record ClaimCompletionMark(DateTimeOffset ConfirmedAt, ClaimCompletionItem[]? Items);
}
