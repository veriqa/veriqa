// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Veriqa.Core.Contracts;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Security;
using Veriqa.Core.TransactionEngine.Store;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// The layer of the core in front of whichever collected claims store is chosen (SPEC-046 R14, N46): while
/// the protection is in effect the store gets the protected key of a core subject instead of
/// <c>channel_type:channel_user_id</c>, and protected values instead of the collected ones. Every
/// implementation of the port gets the protection, and none of them has to know about it.
/// </summary>
/// <remarks>
/// <para>
/// One rule for the key of every member that takes one: a key of the protected form — one the store returned
/// — goes as it is; any other key goes as its protected key while the protection is in effect, and as it is
/// otherwise. The values follow the form of the key the operation goes under, not the current state of the
/// protection: under a protected key they are protected on the way in and restored on the way out, under an
/// open key they are left alone.
/// </para>
/// <para>
/// A value that cannot be restored counts as never collected (SPEC-046 E38): its record is left out of the
/// answer, so the claim is asked again and the new answer replaces the record. Sign-in and confirmation go
/// through the layer alike (SPEC-046 R19).
/// </para>
/// </remarks>
internal sealed class ProtectingCollectedClaimsStore : ICollectedClaimsStore
{
    /// <summary>
    /// Key the chosen implementation is registered under; only the layer is given it.
    /// </summary>
    public const string ImplementationKey = "Veriqa.Core.CollectedClaims.ChosenStore";

    /// <summary>
    /// The chosen implementation.
    /// </summary>
    private readonly ICollectedClaimsStore _store;

    /// <summary>
    /// Whether the protection is in effect, and the protected key of a core subject.
    /// </summary>
    private readonly CollectedClaimsProtection _protection;

    /// <summary>
    /// Provider of the scope of the operation, the protection of stored values is taken from: the engine
    /// does not register it.
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<ProtectingCollectedClaimsStore> _logger;

    /// <summary>
    /// Creates the layer.
    /// </summary>
    /// <param name="store">The chosen implementation.</param>
    /// <param name="protection">Whether the protection is in effect, and the protected key of a core subject.</param>
    /// <param name="services">Provider of the scope of the operation.</param>
    /// <param name="logger">Logger.</param>
    public ProtectingCollectedClaimsStore(
        [FromKeyedServices(ImplementationKey)] ICollectedClaimsStore store,
        CollectedClaimsProtection protection,
        IServiceProvider services,
        ILogger<ProtectingCollectedClaimsStore> logger)
    {
        _store = store;
        _protection = protection;
        _services = services;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ClaimCompletionResult>> ReadForSignInAsync(
        string? tenantId,
        string subject,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var storedKey = StoredKey(tenantId, subject);

        var records = await _store.ReadForSignInAsync(tenantId, storedKey, now, cancellationToken);

        return IsProtected(storedKey) ? Restore(storedKey, records) : records;
    }

    /// <inheritdoc />
    public Task SaveAsync(
        string? tenantId,
        string subject,
        IReadOnlyList<ClaimCompletionResult> records,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);

        var storedKey = StoredKey(tenantId, subject);

        return _store.SaveAsync(
            tenantId,
            storedKey,
            IsProtected(storedKey) ? Protect(records) : records,
            now,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task SaveIssuedSubjectAsync(
        string? tenantId,
        string subject,
        string applicationId,
        string issuedSubject,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        _store.SaveIssuedSubjectAsync(
            tenantId,
            StoredKey(tenantId, subject),
            applicationId,
            issuedSubject,
            now,
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> FindSubjectsAsync(
        string? tenantId,
        string applicationId,
        string issuedSubject,
        CancellationToken cancellationToken = default) =>
        _store.FindSubjectsAsync(tenantId, applicationId, issuedSubject, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(
        string? tenantId,
        string subject,
        DateTimeOffset? unusedBefore = null,
        CancellationToken cancellationToken = default)
    {
        var storedKey = StoredKey(tenantId, subject);

        if (string.Equals(storedKey, subject, StringComparison.Ordinal))
        {
            return await _store.DeleteAsync(tenantId, subject, unusedBefore, cancellationToken);
        }

        // A core subject while the protection is in effect: its record may still be kept under the open key,
        // not yet moved under the protected one. The open key goes first: a transfer running at the same time
        // has either already moved the record under the protected key, deleted next, or will find the open key
        // gone.
        var openDeleted = await _store.DeleteAsync(tenantId, subject, unusedBefore, cancellationToken);
        var protectedDeleted = await _store.DeleteAsync(tenantId, storedKey, unusedBefore, cancellationToken);

        return openDeleted || protectedDeleted;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string?>> ListTenantsAsync(CancellationToken cancellationToken = default) =>
        _store.ListTenantsAsync(cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListUnusedSubjectsAsync(
        string? tenantId,
        DateTimeOffset before,
        int limit,
        CancellationToken cancellationToken = default) =>
        _store.ListUnusedSubjectsAsync(tenantId, before, limit, cancellationToken);

    /// <inheritdoc />
    public bool SupportsSubjectListing => _store.SupportsSubjectListing;

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListSubjectsAsync(
        string? tenantId,
        string? after,
        int limit,
        CancellationToken cancellationToken = default) =>
        _store.ListSubjectsAsync(tenantId, after, limit, cancellationToken);

    /// <summary>
    /// Whether the open records of the store can be moved into the protected form (SPEC-046 E40): the protection
    /// is in effect, and the chosen implementation lists its keys and moves records — the shipped store does,
    /// a store of an integrator's own moves its records itself (N46).
    /// </summary>
    public bool CanTransferOpenRecords =>
        _protection.IsActive && _store.SupportsSubjectListing && _store is ICollectedClaimsRecordTransfer;

    /// <summary>
    /// Moves the records of a key of the open form under its protected key, protecting the values taken from it.
    /// Called only when <see cref="CanTransferOpenRecords"/> is true.
    /// </summary>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="subject">Key of the open form, as the store listed it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True — moved; false — the key is gone, and nothing changed.</returns>
    /// <exception cref="InvalidOperationException">
    /// The key is of the protected form, or the records cannot be moved: the protection is not in effect, or the
    /// implementation does not move records.
    /// </exception>
    public Task<bool> TransferOpenRecordAsync(string? tenantId, string subject, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subject);

        if (IsProtected(subject)
            || _store is not ICollectedClaimsRecordTransfer transfer
            || _protection.StoredKeyOf(tenantId, subject) is not { } storedKey)
        {
            throw new InvalidOperationException(
                "The record cannot be moved into the protected form: the key is already protected, the "
                + "protection is not in effect, or the collected claims store does not move records.");
        }

        var protector = _services.GetRequiredService<IStoredValueProtector>();

        return transfer.TransferAsync(
            tenantId,
            subject,
            storedKey,
            value => protector.Protect(StoredValuePurposes.CollectedClaimValue, value),
            cancellationToken);
    }

    /// <summary>
    /// The key the store gets for a key a consumer passed — the one rule of the layer for keys.
    /// </summary>
    /// <param name="tenantId">Tenant of the key; null — the implicit tenant.</param>
    /// <param name="subject">The key the consumer passed: a core subject or a key the store returned.</param>
    /// <returns>
    /// A key of the protected form as it is; any other key as its protected key while the protection is in
    /// effect, and as it is otherwise.
    /// </returns>
    private string StoredKey(string? tenantId, string subject)
    {
        ArgumentException.ThrowIfNullOrEmpty(subject);

        if (IsProtected(subject))
        {
            return subject;
        }

        return _protection.StoredKeyOf(tenantId, subject) ?? subject;
    }

    /// <summary>
    /// Whether a key is of the protected form.
    /// </summary>
    /// <param name="key">Key of a record.</param>
    /// <returns><see langword="true"/> — the protected form.</returns>
    private static bool IsProtected(string key) => CollectedClaimsRecordKey.TryParse(key, out _, out _);

    /// <summary>
    /// Protects the values of the records saved under a protected key. A skip and an empty value go as they
    /// are, and so do the other fields of a record.
    /// </summary>
    /// <param name="records">Records to save.</param>
    /// <returns>The records with their values protected.</returns>
    /// <exception cref="InvalidOperationException">
    /// A value is to be protected, and no <see cref="IStoredValueProtector"/> is registered — reached only when a
    /// key of the protected form is saved to while the protection is not in effect.
    /// </exception>
    private IReadOnlyList<ClaimCompletionResult> Protect(IReadOnlyList<ClaimCompletionResult> records)
    {
        var protector = _services.GetService<IStoredValueProtector>();
        var protectedRecords = new List<ClaimCompletionResult>(records.Count);

        foreach (var record in records)
        {
            // A null or malformed record is refused here exactly as the store refuses it, before anything of the
            // list is protected.
            ClaimCompletionWrites.ThrowIfInvalid(record);

            if (string.IsNullOrEmpty(record.Value))
            {
                protectedRecords.Add(record);

                continue;
            }

            if (protector is null)
            {
                throw new InvalidOperationException(
                    "The collected claims are saved under a protected record key, but no implementation of "
                    + $"{nameof(IStoredValueProtector)} is registered to protect their values.");
            }

            protectedRecords.Add(
                record with { Value = protector.Protect(StoredValuePurposes.CollectedClaimValue, record.Value) });
        }

        return protectedRecords;
    }

    /// <summary>
    /// Restores the values of the records read under a protected key. A record whose value cannot be restored
    /// is left out, and one Warning names the claims, never the values.
    /// </summary>
    /// <param name="storedKey">The protected key the records were read under.</param>
    /// <param name="records">Records as the store returned them.</param>
    /// <returns>The records with their values restored.</returns>
    private IReadOnlyList<ClaimCompletionResult> Restore(string storedKey, IReadOnlyList<ClaimCompletionResult> records)
    {
        var protector = _services.GetService<IStoredValueProtector>();
        var restoredRecords = new List<ClaimCompletionResult>(records.Count);
        var lostClaims = new List<string>();

        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.Value))
            {
                restoredRecords.Add(record);
            }
            else if (protector is not null
                && protector.TryUnprotect(StoredValuePurposes.CollectedClaimValue, record.Value, out var value))
            {
                restoredRecords.Add(record with { Value = value });
            }
            else
            {
                lostClaims.Add(record.Claim);
            }
        }

        if (lostClaims.Count > 0)
        {
            _logger.LogWarning(
                "The values of the collected claims {Claims} of record key {RecordKeyFingerprint} could not be "
                + "restored: the encryption keys they were protected with are not available. The claims are "
                + "treated as not collected and are asked again.",
                string.Join(", ", lostClaims),
                LogMasking.Fingerprint(storedKey));
        }

        return restoredRecords;
    }
}
