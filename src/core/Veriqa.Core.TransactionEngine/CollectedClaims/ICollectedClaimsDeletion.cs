// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// Deletion of the collected claims of a subject by a call of the host application (SPEC-041 C83) — the
/// operator of personal data erasing what Veriqa keeps about a person (R29). Registered together with the
/// collected claims store (<c>TransactionEngineBuilder.UseCollectedClaimsStore</c>); without a store the
/// service is not registered at all.
/// </summary>
/// <remarks>
/// <para>
/// With an application named the subject is found as the application received it: a pseudonym, a subject a
/// substituted claims mapper issued, or <c>channel_type:channel_user_id</c>. It is looked up among the subjects
/// issued to the application, then taken as <c>channel_type:channel_user_id</c>, then, with the master key set,
/// compared with the built-in pseudonyms of the keys of the tenant in the scope of the application. Without an
/// application the subject is taken as <c>channel_type:channel_user_id</c> only.
/// </para>
/// <para>
/// The record of a person is deleted in the open and in the protected form alike. A built-in pseudonym issued
/// before the group of the application or the algorithm of <c>sub</c> changed is not found, nor is one in a store
/// that does not list its keys; the call then succeeds and the record stays (SPEC-046 N45, N46).
/// </para>
/// <para>
/// Each deleted key — a key with its record in the protected form counts once — gets a
/// <c>CollectedClaimsDeleted</c> record in the audit journal when the journal is wired, with the system as the
/// actor and <c>host_call</c> as the basis. A failure to write that record is logged and does not undo the
/// deletion; a failure of the store propagates, and no record is written for it.
/// </para>
/// </remarks>
public interface ICollectedClaimsDeletion
{
    /// <summary>
    /// Deletes the collected claims of a subject. Idempotent: a subject with nothing stored is a success.
    /// </summary>
    /// <param name="tenantId">Tenant the records belong to — the tenant of the client the sign-ins came
    /// through; null — the implicit tenant of a self-hosted installation.</param>
    /// <param name="applicationId">Application (<c>client_id</c>) the <paramref name="subject"/> was issued to;
    /// null — <paramref name="subject"/> is <c>channel_type:channel_user_id</c>.</param>
    /// <param name="subject">Subject in the form the application received it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task representing the completion of the deletion.</returns>
    /// <exception cref="InvalidOperationException">
    /// An application is named, the subject is found neither among those issued to it nor as
    /// <c>channel_type:channel_user_id</c>, it has the form of a built-in pseudonym, the master key is set and the
    /// store lists its keys — and the pseudonym settings of the application cannot be used. Nothing was deleted
    /// or recorded; the deletion by <c>channel_type:channel_user_id</c> still works.
    /// </exception>
    Task DeleteBySubjectAsync(
        string? tenantId,
        string? applicationId,
        string subject,
        CancellationToken cancellationToken = default);
}
