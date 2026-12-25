// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.EntityFrameworkCore;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Store;

namespace Veriqa.Core.TransactionEngine.CollectedClaims.EfCore;

/// <summary>
/// EF Core implementation of <see cref="ICollectedClaimsStore"/> (SPEC-041 C37). Each operation creates its
/// own context through <see cref="IDbContextFactory{TContext}"/>, so the store holds no state between calls
/// and is safe under any lifetime.
/// </summary>
/// <remarks>
/// Moments are written and compared in UTC: a relational provider may refuse a non-zero offset (Npgsql does
/// for <c>timestamptz</c>), and the contract speaks of UTC moments anyway.
/// </remarks>
internal sealed class EfCoreCollectedClaimsStore : ICollectedClaimsStore, ICollectedClaimsRecordTransfer
{
    /// <summary>
    /// Attempts of a read-then-write operation. The second one covers a concurrent writer that created or
    /// deleted the same key between the read and the save of the first: the retry reads the key again and
    /// applies the same change to what it finds.
    /// </summary>
    private const int MaxWriteAttempts = 2;

    /// <summary>
    /// DbContext factory.
    /// </summary>
    private readonly IDbContextFactory<CollectedClaimsDbContext> _contextFactory;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="contextFactory">DbContext factory.</param>
    public EfCoreCollectedClaimsStore(IDbContextFactory<CollectedClaimsDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ClaimCompletionResult>> ReadForSignInAsync(
        string? tenantId,
        string subject,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        // The last sign-in time is set first and by one conditional statement: a key the statement did not
        // find has no records to read, and a key it did find is kept by automatic removal from this moment
        // on, even if that removal selected it a moment earlier.
        ArgumentException.ThrowIfNullOrEmpty(subject);

        var segment = TenantKey.Segment(tenantId);
        var signInAt = now.ToUniversalTime();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var touched = await context.CollectedClaimSubjects
            .Where(key => key.TenantSegment == segment && key.Subject == subject)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(key => key.LastSignInAt, signInAt),
                cancellationToken);

        if (touched == 0)
        {
            return [];
        }

        return await context.CollectedClaimSubjects
            .Where(key => key.TenantSegment == segment && key.Subject == subject)
            .SelectMany(key => key.Claims)
            .Select(record => new ClaimCompletionResult(
                record.Claim,
                record.Value,
                record.Verified,
                record.Method,
                record.RecordedAt))
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task SaveAsync(
        string? tenantId,
        string subject,
        IReadOnlyList<ClaimCompletionResult> records,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        // Upsert of the key and of one record per claim: an existing record of the claim is overwritten in
        // place, whether it held a value or a skip. Claim names are matched ignoring case, as claim names
        // are compared everywhere else — and as the primary key compares them on a case-insensitive
        // collation.
        ArgumentException.ThrowIfNullOrEmpty(subject);
        ArgumentNullException.ThrowIfNull(records);

        foreach (var record in records)
        {
            ClaimCompletionWrites.ThrowIfInvalid(record);
        }

        var segment = TenantKey.Segment(tenantId);
        var signInAt = now.ToUniversalTime();

        await WriteWithRetryAsync(
            async (context, token) =>
            {
                var key = await context.CollectedClaimSubjects
                    .Include(stored => stored.Claims)
                    .SingleOrDefaultAsync(
                        stored => stored.TenantSegment == segment && stored.Subject == subject,
                        token);

                if (key is null)
                {
                    key = new CollectedClaimsSubjectEntity { TenantSegment = segment, Subject = subject };
                    context.CollectedClaimSubjects.Add(key);
                }

                key.LastSignInAt = signInAt;

                foreach (var record in records)
                {
                    var stored = key.Claims.FirstOrDefault(
                        claim => string.Equals(claim.Claim, record.Claim, StringComparison.OrdinalIgnoreCase));

                    if (stored is null)
                    {
                        stored = new CollectedClaimEntity { Claim = record.Claim };
                        key.Claims.Add(stored);
                    }

                    stored.Value = record.Value;
                    stored.Verified = record.Verified;
                    stored.Method = record.Method;
                    stored.RecordedAt = record.RecordedAt.ToUniversalTime();
                }
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task SaveIssuedSubjectAsync(
        string? tenantId,
        string subject,
        string applicationId,
        string issuedSubject,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        // Upsert of the key and of the (application, issued subject) entry. Every subject an application was
        // ever issued is kept: deletion by any of them has to find the key.
        ArgumentException.ThrowIfNullOrEmpty(subject);
        ArgumentException.ThrowIfNullOrEmpty(applicationId);
        ArgumentException.ThrowIfNullOrEmpty(issuedSubject);

        var segment = TenantKey.Segment(tenantId);
        var createdAt = now.ToUniversalTime();

        await WriteWithRetryAsync(
            async (context, token) =>
            {
                // Only the entry itself is loaded, and it is matched by the database: whether it is already
                // known is then decided by the same comparison as the key lookup and the unique index on
                // (key, application, issued subject), whatever collation the provider gives the columns — a
                // comparison of its own here could miss an entry the index holds as equal.
                var key = await context.CollectedClaimSubjects
                    .Include(stored => stored.IssuedSubjects.Where(entry =>
                        entry.ApplicationId == applicationId && entry.IssuedSubject == issuedSubject))
                    .SingleOrDefaultAsync(
                        stored => stored.TenantSegment == segment && stored.Subject == subject,
                        token);

                // A new key starts its unused period now; an existing key keeps its last sign-in time.
                if (key is null)
                {
                    key = new CollectedClaimsSubjectEntity
                    {
                        TenantSegment = segment,
                        Subject = subject,
                        LastSignInAt = createdAt
                    };
                    context.CollectedClaimSubjects.Add(key);
                }

                if (key.IssuedSubjects.Count == 0)
                {
                    key.IssuedSubjects.Add(new CollectedClaimsIssuedSubjectEntity
                    {
                        ApplicationId = applicationId,
                        IssuedSubject = issuedSubject
                    });
                }
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> FindSubjectsAsync(
        string? tenantId,
        string applicationId,
        string issuedSubject,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(applicationId);
        ArgumentException.ThrowIfNullOrEmpty(issuedSubject);

        var segment = TenantKey.Segment(tenantId);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.CollectedClaimSubjects
            .Where(key => key.TenantSegment == segment
                && key.IssuedSubjects.Any(entry =>
                    entry.ApplicationId == applicationId && entry.IssuedSubject == issuedSubject))
            .Select(key => key.Subject)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(
        string? tenantId,
        string subject,
        DateTimeOffset? unusedBefore = null,
        CancellationToken cancellationToken = default)
    {
        // One DELETE with the whole condition: the check of the last sign-in time and the deletion cannot be
        // split by a sign-in. The records and the issued subjects go with the key by the cascade of the
        // database.
        ArgumentException.ThrowIfNullOrEmpty(subject);

        var segment = TenantKey.Segment(tenantId);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var keys = context.CollectedClaimSubjects
            .Where(key => key.TenantSegment == segment && key.Subject == subject);

        if (unusedBefore is { } before)
        {
            var threshold = before.ToUniversalTime();
            keys = keys.Where(key => key.LastSignInAt < threshold);
        }

        var deleted = await keys.ExecuteDeleteAsync(cancellationToken);

        return deleted > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string?>> ListTenantsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var segments = await context.CollectedClaimSubjects
            .Select(key => key.TenantSegment)
            .Distinct()
            .ToListAsync(cancellationToken);

        return segments
            .Select(segment => string.Equals(segment, TenantKey.Default, StringComparison.Ordinal) ? null : segment)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListUnusedSubjectsAsync(
        string? tenantId,
        DateTimeOffset before,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var segment = TenantKey.Segment(tenantId);
        var threshold = before.ToUniversalTime();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.CollectedClaimSubjects
            .Where(key => key.TenantSegment == segment && key.LastSignInAt < threshold)
            .OrderBy(key => key.LastSignInAt)
            .Take(limit)
            .Select(key => key.Subject)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public bool SupportsSubjectListing => true;

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListSubjectsAsync(
        string? tenantId,
        string? after,
        int limit,
        CancellationToken cancellationToken = default)
    {
        // Paging by the key itself: the order and the comparison are both the database's, under one collation,
        // so a page goes on right after the key the previous one ended with, whatever was deleted in between.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var segment = TenantKey.Segment(tenantId);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var keys = context.CollectedClaimSubjects.Where(key => key.TenantSegment == segment);

        if (after is not null)
        {
            keys = keys.Where(key => string.Compare(key.Subject, after) > 0);
        }

        return await keys
            .OrderBy(key => key.Subject)
            .Take(limit)
            .Select(key => key.Subject)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TransferAsync(
        string? tenantId,
        string fromSubject,
        string toSubject,
        Func<string, string> protectValue,
        CancellationToken cancellationToken)
    {
        // The merge and the deletion of the source key are saved together. A source key deleted by another
        // writer after the read fails the save (no row to delete) and so does a target key created meanwhile
        // (the unique index): the retry reads both again and finds the source gone or merges into the target.
        ArgumentException.ThrowIfNullOrEmpty(fromSubject);
        ArgumentException.ThrowIfNullOrEmpty(toSubject);
        ArgumentNullException.ThrowIfNull(protectValue);

        var segment = TenantKey.Segment(tenantId);
        var transferred = false;

        await WriteWithRetryAsync(
            async (context, token) =>
            {
                transferred = false;

                var source = await FindKeyWithContentAsync(context, segment, fromSubject, token);

                if (source is null)
                {
                    return;
                }

                var target = await FindKeyWithContentAsync(context, segment, toSubject, token);
                var targetIsNew = target is null;

                if (target is null)
                {
                    target = new CollectedClaimsSubjectEntity
                    {
                        TenantSegment = segment,
                        Subject = toSubject,
                        LastSignInAt = source.LastSignInAt
                    };
                    context.CollectedClaimSubjects.Add(target);
                }
                else if (source.LastSignInAt > target.LastSignInAt)
                {
                    target.LastSignInAt = source.LastSignInAt;
                }

                MergeClaims(source, target, protectValue);
                await MergeIssuedSubjectsAsync(context, source, target, targetIsNew, token);

                // The records and the issued subjects of the source go with it: they are tracked, and the
                // relationship deletes them in cascade.
                context.CollectedClaimSubjects.Remove(source);

                transferred = true;
            },
            cancellationToken);

        return transferred;
    }

    /// <summary>
    /// Reads a key with its records and issued subjects in one query, so both come from the same moment; the key
    /// is matched by the database.
    /// </summary>
    /// <param name="context">Context of the operation.</param>
    /// <param name="segment">Tenant segment of the key.</param>
    /// <param name="subject">The key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tracked key; null — there is none.</returns>
    private static Task<CollectedClaimsSubjectEntity?> FindKeyWithContentAsync(
        CollectedClaimsDbContext context,
        string segment,
        string subject,
        CancellationToken cancellationToken) =>
        context.CollectedClaimSubjects
            .Include(stored => stored.Claims)
            .Include(stored => stored.IssuedSubjects)
            .AsSingleQuery()
            .SingleOrDefaultAsync(
                stored => stored.TenantSegment == segment && stored.Subject == subject,
                cancellationToken);

    /// <summary>
    /// Merges the records of the source key into the target key (SPEC-046 E40): per claim the later record
    /// stays, the target's on a tie. A record taken from the source gets its non-empty value protected.
    /// </summary>
    /// <param name="source">Key the records are moved from.</param>
    /// <param name="target">Key the records are moved under.</param>
    /// <param name="protectValue">Protection of a value taken from the source.</param>
    private static void MergeClaims(
        CollectedClaimsSubjectEntity source,
        CollectedClaimsSubjectEntity target,
        Func<string, string> protectValue)
    {
        foreach (var record in source.Claims)
        {
            // Claim names are matched as SaveAsync matches them: ignoring case.
            var stored = target.Claims.FirstOrDefault(
                claim => string.Equals(claim.Claim, record.Claim, StringComparison.OrdinalIgnoreCase));

            if (stored is not null && stored.RecordedAt >= record.RecordedAt)
            {
                continue;
            }

            if (stored is null)
            {
                stored = new CollectedClaimEntity { Claim = record.Claim };
                target.Claims.Add(stored);
            }

            stored.Value = string.IsNullOrEmpty(record.Value) ? record.Value : protectValue(record.Value);
            stored.Verified = record.Verified;
            stored.Method = record.Method;
            stored.RecordedAt = record.RecordedAt;
        }
    }

    /// <summary>
    /// Adds to the target key the issued subjects of the source key it does not have yet.
    /// </summary>
    /// <param name="context">Context of the operation.</param>
    /// <param name="source">Key the issued subjects are moved from.</param>
    /// <param name="target">Key the issued subjects are moved under.</param>
    /// <param name="targetIsNew">The target key is created by this transfer and has no issued subjects yet.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task representing the completion of the operation.</returns>
    private static async Task MergeIssuedSubjectsAsync(
        CollectedClaimsDbContext context,
        CollectedClaimsSubjectEntity source,
        CollectedClaimsSubjectEntity target,
        bool targetIsNew,
        CancellationToken cancellationToken)
    {
        foreach (var entry in source.IssuedSubjects)
        {
            // Whether the target already has the entry is decided by the database, as SaveIssuedSubjectAsync
            // decides it: by the same comparison as the unique index on (key, application, issued subject),
            // whatever collation the provider gives the columns. The entries of the source are distinct under
            // that index already, so the ones added here do not collide with each other.
            var known = !targetIsNew
                && await context.CollectedClaimIssuedSubjects.AnyAsync(
                    stored => stored.SubjectId == target.Id
                        && stored.ApplicationId == entry.ApplicationId
                        && stored.IssuedSubject == entry.IssuedSubject,
                    cancellationToken);

            if (!known)
            {
                target.IssuedSubjects.Add(new CollectedClaimsIssuedSubjectEntity
                {
                    ApplicationId = entry.ApplicationId,
                    IssuedSubject = entry.IssuedSubject
                });
            }
        }
    }

    /// <summary>
    /// Runs a read-then-write change on a fresh context and saves it; when the save fails — a concurrent
    /// writer created the same key (the unique index) or deleted the one read — runs the change once more on
    /// another fresh context, which reads the key as it is now. A failure of the last attempt propagates.
    /// </summary>
    /// <param name="change">Reads the key and applies the change to the tracked entities; saves nothing.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task representing the completion of the operation.</returns>
    private async Task WriteWithRetryAsync(
        Func<CollectedClaimsDbContext, CancellationToken, Task> change,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            await change(context, cancellationToken);

            try
            {
                await context.SaveChangesAsync(cancellationToken);

                return;
            }
            catch (DbUpdateException) when (attempt < MaxWriteAttempts)
            {
                // The key changed under this attempt: the next one reads it again.
            }
        }
    }
}
