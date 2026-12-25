// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Veriqa.Core.Contracts;
using Veriqa.Core.Contracts.Audit;
using Veriqa.Core.TransactionEngine.Identity;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// The one deletion of collected claims behind its three entries (SPEC-041 R29): the server endpoint (C82),
/// the call of the host (C83, <see cref="ICollectedClaimsDeletion"/>) and the automatic removal (C84). Every
/// deleted key is written to the audit journal (L85).
/// </summary>
/// <remarks>
/// <para>
/// A subject is taken in the form the application received it and looked up by three ways in turn, until one
/// finds (SPEC-046 R9, L31): the subjects issued to the application (L32); the subject taken as
/// <c>channel_type:channel_user_id</c>; the built-in pseudonyms of the keys of the tenant in the scope of the
/// application. A call without an application has the second way alone; the automatic removal deletes the key
/// its selection gave and nothing else.
/// </para>
/// <para>
/// The record of a person is deleted in the open and in the protected form alike, whether it was moved under the
/// protected key or not and whether the protection is in effect or not. A key issued before a change of the group
/// or of the algorithm of <c>sub</c> is not found by its pseudonym (N45); a store that does not list its keys
/// gives neither the third way nor the search for the open record of a person (N46).
/// </para>
/// </remarks>
internal sealed class CollectedClaimsDeletion : ICollectedClaimsDeletion
{
    /// <summary>
    /// Factory of the scope the store is taken from for each deletion.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Clock of the audit records.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Whether the store is protected, and the protected key of a core subject: the target of an audit record.
    /// </summary>
    private readonly CollectedClaimsProtection _protection;

    /// <summary>
    /// The master key of the installation: its label and whether it is set.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// The calculation of the record key of a user.
    /// </summary>
    private readonly UserRecordKeys _recordKeys;

    /// <summary>
    /// The shipped calculation of a pseudonym — the <c>sub</c> the third way compares with.
    /// </summary>
    private readonly BuiltInSubjectPseudonymCalculator _pseudonyms;

    /// <summary>
    /// Pseudonym settings of the applications: the scope of a pseudonym.
    /// </summary>
    private readonly SubjectPseudonymSettingsReader _settingsReader;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<CollectedClaimsDeletion> _logger;

    /// <summary>
    /// Creates the deletion.
    /// </summary>
    /// <param name="scopeFactory">Factory of the scope the store is taken from.</param>
    /// <param name="timeProvider">Clock of the audit records.</param>
    /// <param name="protection">Whether the store is protected, and the protected key of a core subject.</param>
    /// <param name="masterKey">The master key of the installation.</param>
    /// <param name="recordKeys">The calculation of the record key of a user.</param>
    /// <param name="pseudonyms">The shipped calculation of a pseudonym.</param>
    /// <param name="settingsReader">Pseudonym settings of the applications.</param>
    /// <param name="logger">Logger.</param>
    public CollectedClaimsDeletion(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CollectedClaimsProtection protection,
        MasterKeyProvider masterKey,
        UserRecordKeys recordKeys,
        BuiltInSubjectPseudonymCalculator pseudonyms,
        SubjectPseudonymSettingsReader settingsReader,
        ILogger<CollectedClaimsDeletion> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _protection = protection;
        _masterKey = masterKey;
        _recordKeys = recordKeys;
        _pseudonyms = pseudonyms;
        _settingsReader = settingsReader;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task DeleteBySubjectAsync(
        string? tenantId,
        string? applicationId,
        string subject,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);

        await DeleteAsync(
            new CollectedClaimsDeletionRequest
            {
                TenantId = tenantId,
                ApplicationId = applicationId,
                Subject = subject,
                Actor = AuditActors.System,
                ClientId = applicationId,
                DeletionBasis = AuditDeletionBases.HostCall
            },
            cancellationToken);
    }

    /// <summary>
    /// Deletes the keys a request addresses and writes an audit record for each of them.
    /// </summary>
    /// <param name="request">The deletion as its entry states it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of keys the store actually deleted.</returns>
    /// <exception cref="InvalidOperationException">
    /// The subject was found neither among those issued to the application nor as
    /// <c>channel_type:channel_user_id</c>, has the form of a built-in pseudonym, and the pseudonym settings of the
    /// application cannot be used: nothing was deleted or recorded.
    /// </exception>
    internal async Task<int> DeleteAsync(
        CollectedClaimsDeletionRequest request,
        CancellationToken cancellationToken)
    {
        // The ways go in turn, and the next one starts only when the previous found nothing. Each key is deleted
        // and recorded before the next one, so a failure of the store halfway leaves every deletion already made
        // in the journal. The failure itself propagates: no record claims a deletion that did not happen.
        ArgumentNullException.ThrowIfNull(request);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<ICollectedClaimsStore>();

        if (request.UnusedBefore is { } unusedBefore)
        {
            // The automatic removal deletes the key the selection of the store gave; the selection names the
            // protected key of a person by itself, so no paired key is added here.
            if (!await store.DeleteAsync(request.TenantId, request.Subject, unusedBefore, cancellationToken))
            {
                // The key was signed in with between the selection and the deletion: it stays, and nothing was
                // deleted to be recorded.
                return 0;
            }

            await AppendAuditRecordAsync(services, request, request.Subject);

            return 1;
        }

        var applicationId = string.IsNullOrEmpty(request.ApplicationId) ? null : request.ApplicationId;

        if (applicationId is not null)
        {
            var issuedFor = await store.FindSubjectsAsync(
                request.TenantId,
                applicationId,
                request.Subject,
                cancellationToken);

            if (issuedFor.Count > 0)
            {
                var found = await WithOpenKeysOfSamePersonAsync(store, request.TenantId, issuedFor, cancellationToken);

                return await DeleteFoundKeysAsync(services, store, request, found, cancellationToken);
            }
        }

        if (await DeleteOpenKeyAsync(store, request.TenantId, request.Subject, cancellationToken))
        {
            await AppendAuditRecordAsync(services, request, request.Subject);

            return 1;
        }

        if (applicationId is not null)
        {
            var found = await FindByBuiltInPseudonymAsync(store, request, applicationId, cancellationToken);

            if (found.Count > 0)
            {
                return await DeleteFoundKeysAsync(services, store, request, found, cancellationToken);
            }
        }

        // Nothing is stored under the subject: a deletion by request is recorded as a success all the same — the
        // request was carried out.
        await AppendAuditRecordAsync(services, request, request.Subject);

        return 0;
    }

    /// <summary>
    /// Adds to the keys the subjects issued to the application named the open keys of the same persons
    /// (SPEC-046 L31). Under a protected key of the master key in force the issued subject names only the record
    /// written while the protection was in effect; the open record of the same person — not yet moved, or written
    /// while the protection was not in effect — carries no such issued subject and would outlive the deletion.
    /// </summary>
    /// <param name="store">Collected claims store.</param>
    /// <param name="tenantId">Tenant of the keys; null — the implicit tenant.</param>
    /// <param name="issuedFor">The keys the issued subject was found for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys to delete, each once.</returns>
    private async Task<IReadOnlyList<string>> WithOpenKeysOfSamePersonAsync(
        ICollectedClaimsStore store,
        string? tenantId,
        IReadOnlyList<string> issuedFor,
        CancellationToken cancellationToken)
    {
        var found = issuedFor.Distinct(StringComparer.Ordinal).ToList();

        var recordKeys = found
            .Where(IsProtectedForm)
            .Select(key => RecordKeyOf(tenantId, key))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        if (recordKeys.Count == 0)
        {
            return found;
        }

        if (!store.SupportsSubjectListing)
        {
            LogListingUnsupported();

            return found;
        }

        var seen = new HashSet<string>(found, StringComparer.Ordinal);

        // An open key cannot be computed back from a protected one, so the keys of the tenant are gone through.
        await foreach (var key in CollectedClaimsSubjectListing.ListAllSubjectsAsync(
            store,
            tenantId,
            cancellationToken))
        {
            if (!IsProtectedForm(key)
                && RecordKeyOf(tenantId, key) is { } recordKey
                && recordKeys.Contains(recordKey)
                && seen.Add(key))
            {
                found.Add(key);
            }
        }

        return found;
    }

    /// <summary>
    /// The keys of a tenant whose built-in pseudonym in the scope of the application is the subject (SPEC-046
    /// L31, N45) — the third way. It runs when the master key is set, the subject has the form of a built-in
    /// pseudonym and the store lists its keys; whether pseudonyms are on, whose calculation is registered and
    /// whether the claims mapping is substituted does not matter: a record kept under a pseudonym issued before
    /// any of these changed is still the record of that person.
    /// </summary>
    /// <param name="store">Collected claims store.</param>
    /// <param name="request">The deletion as its entry states it.</param>
    /// <param name="applicationId">Application the subject was issued to.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys found; empty when the way does not run or finds nothing.</returns>
    /// <exception cref="InvalidOperationException">
    /// The pseudonym settings of the application cannot be used.
    /// </exception>
    private async Task<IReadOnlyList<string>> FindByBuiltInPseudonymAsync(
        ICollectedClaimsStore store,
        CollectedClaimsDeletionRequest request,
        string applicationId,
        CancellationToken cancellationToken)
    {
        if (!_masterKey.IsConfigured || !_pseudonyms.HasPseudonymForm(request.Subject))
        {
            return [];
        }

        if (!store.SupportsSubjectListing)
        {
            LogListingUnsupported();

            return [];
        }

        var settings = await _settingsReader.ReadAsync(request.TenantId, applicationId, cancellationToken);

        if (settings.State is SubjectPseudonymState.Invalid)
        {
            // The scope of the pseudonym is unknown, and a success would say "deleted" of a record that stays.
            throw new InvalidOperationException(
                $"The pseudonym settings of client '{applicationId}' cannot be used, so the subject cannot be looked "
                + "up among its pseudonyms. Nothing was deleted.");
        }

        var pseudonymScope = settings.ScopeOf(applicationId);
        var found = new List<string>();

        // Open and protected keys alike, whether the protection is in effect or not: a key of another label has no
        // record key and is passed over.
        await foreach (var key in CollectedClaimsSubjectListing.ListAllSubjectsAsync(
            store,
            request.TenantId,
            cancellationToken))
        {
            if (RecordKeyOf(request.TenantId, key) is { } recordKey
                && string.Equals(
                    _pseudonyms.Compute(request.TenantId, pseudonymScope, recordKey),
                    request.Subject,
                    StringComparison.Ordinal))
            {
                found.Add(key);
            }
        }

        return found;
    }

    /// <summary>
    /// Deletes the keys one of the ways found and writes an audit record for each: the open keys first, then the
    /// protected ones. A protected key paired with an open key of the set goes with that open key and gets no call
    /// and no record of its own.
    /// </summary>
    /// <param name="services">Provider of the scope of the deletion.</param>
    /// <param name="store">Collected claims store.</param>
    /// <param name="request">The deletion as its entry states it.</param>
    /// <param name="keys">The keys found, each once.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of keys the store actually deleted.</returns>
    private async Task<int> DeleteFoundKeysAsync(
        IServiceProvider services,
        ICollectedClaimsStore store,
        CollectedClaimsDeletionRequest request,
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken)
    {
        var openKeys = keys.Where(key => !IsProtectedForm(key)).ToList();

        var pairedKeys = openKeys
            .Select(key => PairedKeyOf(request.TenantId, key))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var protectedKeys = keys.Where(key => IsProtectedForm(key) && !pairedKeys.Contains(key)).ToList();

        var deletedCount = 0;

        foreach (var key in openKeys)
        {
            if (await DeleteOpenKeyAsync(store, request.TenantId, key, cancellationToken))
            {
                deletedCount++;
            }

            await AppendAuditRecordAsync(services, request, key);
        }

        foreach (var key in protectedKeys)
        {
            if (await store.DeleteAsync(request.TenantId, key, unusedBefore: null, cancellationToken))
            {
                deletedCount++;
            }

            await AppendAuditRecordAsync(services, request, key);
        }

        return deletedCount;
    }

    /// <summary>
    /// Deletes an open key together with its paired key — the record of the same person in the protected form.
    /// The one place the paired key is deleted.
    /// </summary>
    /// <param name="store">Collected claims store.</param>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="key">The key; one of the protected form is deleted as it is.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> — the store deleted the key or its paired key.</returns>
    private async Task<bool> DeleteOpenKeyAsync(
        ICollectedClaimsStore store,
        string? tenantId,
        string key,
        CancellationToken cancellationToken)
    {
        var deleted = await store.DeleteAsync(tenantId, key, unusedBefore: null, cancellationToken);

        // While the protection is in effect the store layer deletes the paired key itself. With the master key set
        // and the protection not in effect the layer passes the open key as it is, while the record may have been
        // protected when the location of the encryption keys was stated.
        if (_masterKey.IsConfigured
            && !_protection.IsActive
            && PairedKeyOf(tenantId, key) is { } pairedKey
            && await store.DeleteAsync(tenantId, pairedKey, unusedBefore: null, cancellationToken))
        {
            deleted = true;
        }

        return deleted;
    }

    /// <summary>
    /// The paired key of an open key: the protected key of the same person under the label of the master key in
    /// force (SPEC-046 C24).
    /// </summary>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="key">The key as it is stored.</param>
    /// <returns>The paired key; null — the key is of the protected form, or no master key is set.</returns>
    private string? PairedKeyOf(string? tenantId, string key)
    {
        if (IsProtectedForm(key)
            || _masterKey.KeyLabel is not { } keyLabel
            || _recordKeys.Compute(tenantId, key) is not { } recordKey)
        {
            return null;
        }

        return CollectedClaimsRecordKey.Format(keyLabel, recordKey);
    }

    /// <summary>
    /// The record key of the user a stored key stands for (SPEC-046 C24): computed for an open key, read off a key
    /// of the protected form under the label of the master key in force.
    /// </summary>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="key">The key as it is stored.</param>
    /// <returns>The record key; null — a key of another label, or no master key is set.</returns>
    private string? RecordKeyOf(string? tenantId, string key)
    {
        if (CollectedClaimsRecordKey.TryParse(key, out var keyLabel, out var recordKey))
        {
            return string.Equals(keyLabel, _masterKey.KeyLabel, StringComparison.Ordinal) ? recordKey : null;
        }

        return _recordKeys.Compute(tenantId, key);
    }

    /// <summary>
    /// Whether a stored key is of the protected form.
    /// </summary>
    /// <param name="key">The key as it is stored.</param>
    /// <returns><see langword="true"/> — <c>pk1.&lt;key label&gt;.&lt;record key&gt;</c>.</returns>
    private static bool IsProtectedForm(string key) => CollectedClaimsRecordKey.TryParse(key, out _, out _);

    /// <summary>
    /// Logs that the store does not list its keys, so the records of a person kept under keys no issued subject
    /// names cannot be looked for (SPEC-046 N46). Carries no identifier.
    /// </summary>
    private void LogListingUnsupported() =>
        _logger.LogWarning(
            "The collected claims store does not list its keys: a deletion could not look for every record of the "
            + "person, and records kept under other keys may remain");

    /// <summary>
    /// Writes the audit record of one deleted key, when the audit journal is wired.
    /// </summary>
    /// <param name="services">Provider of the scope of the deletion.</param>
    /// <param name="request">The deletion as its entry states it.</param>
    /// <param name="coreSubject">The deleted key: a core subject, a key of the protected form, or the requested
    /// subject when nothing was found.</param>
    /// <returns>Task representing the completion of the write.</returns>
    private async Task AppendAuditRecordAsync(
        IServiceProvider services,
        CollectedClaimsDeletionRequest request,
        string coreSubject)
    {
        var auditSink = services.GetService<IAuditSink>();

        if (auditSink is null)
        {
            return;
        }

        var auditTarget = AuditTargetOf(request.TenantId, coreSubject);

        var record = new AuditRecord
        {
            Timestamp = _timeProvider.GetUtcNow(),
            Actor = request.Actor,
            Action = AuditActionCodes.CollectedClaimsDeleted,
            Target = auditTarget,
            Result = new AuditResult { Outcome = AuditOutcome.Success },
            Metadata = new AuditMetadata
            {
                TenantId = request.TenantId,
                ClientId = request.ClientId,
                DeletionBasis = request.DeletionBasis
            }
        };

        try
        {
            // The deletion has already happened, so its record is written even when the caller has gone away
            // in the meantime: the token of the caller is deliberately not passed.
            await auditSink.AppendAsync(record, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "The collected claims of subject {AuditTarget} were deleted (basis: {DeletionBasis}), "
                + "but the audit record of the deletion could not be written",
                auditTarget,
                request.DeletionBasis);
        }
    }

    /// <summary>
    /// The target of the audit record of a deleted key (SPEC-046 C27): the fingerprint of the key the store keeps
    /// the record under when it is protected, and the masked core subject when the store is open.
    /// </summary>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="coreSubject">The deleted key: a core subject or a key of the protected form.</param>
    /// <returns>The target to record and to log.</returns>
    private string AuditTargetOf(string? tenantId, string coreSubject)
    {
        if (CollectedClaimsRecordKey.TryParse(coreSubject, out _, out _))
        {
            return LogMasking.Fingerprint(coreSubject);
        }

        return _protection.StoredKeyOf(tenantId, coreSubject) is { } storedKey
            ? LogMasking.Fingerprint(storedKey)
            : IdentifierMask.Mask(coreSubject);
    }
}
