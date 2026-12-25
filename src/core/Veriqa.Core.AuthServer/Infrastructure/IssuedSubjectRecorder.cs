// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.TransactionEngine.CollectedClaims;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Identity;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Records the subject an application receives in the collected claims store when the code of the
/// integrator made it — the calculation of a pseudonym, an identity resolution or a claims mapper — and it
/// is not the core subject the records are keyed by (SPEC-041 C37). The key is then found by the subject
/// the application knows (<see cref="ICollectedClaimsStore.FindSubjectsAsync"/>). A pseudonym of the shipped
/// calculation is not recorded: it can be calculated again (SPEC-046 L32, R6).
/// </summary>
/// <remarks>
/// Every surface that hands the subject of a completed sign-in or confirmation to the application calls
/// this one place, so the conditions of the record are the same wherever the application learned the
/// subject.
/// </remarks>
internal static class IssuedSubjectRecorder
{
    /// <summary>
    /// Records the subject issued to the application of the transaction.
    /// </summary>
    /// <remarks>
    /// Recorded whether or not the key has claims records. Nothing is recorded without a registered store or
    /// without an application. A store that fails is logged and the caller answers the application all the
    /// same (E62): the warning is written to the caller's logger and ends with the caller's own outcome,
    /// since what the application still receives differs by surface.
    /// </remarks>
    /// <param name="httpContext">HTTP context (source of the store and of the clock).</param>
    /// <param name="transaction">Completed transaction.</param>
    /// <param name="issuedSubject">Subject the application receives.</param>
    /// <param name="logger">Logger of the calling surface.</param>
    /// <param name="storeFailureOutcome">
    /// Sentence closing the warning about a failed store: what the calling surface does all the same.
    /// </param>
    /// <returns>Task representing the completion of the operation.</returns>
    public static async Task RecordAsync(
        HttpContext httpContext,
        Transaction transaction,
        IssuedSubject issuedSubject,
        ILogger logger,
        string storeFailureOutcome)
    {
        if (issuedSubject.Kind is not (IssuedSubjectKind.IntegratorPseudonym or IssuedSubjectKind.OwnSubject))
        {
            return;
        }

        var applicationId = transaction.GetApplicationId();

        if (string.IsNullOrEmpty(applicationId)
            || transaction.ChannelIdentitySnapshot is not { } snapshot
            || httpContext.RequestServices.GetService<ICollectedClaimsStore>() is not { } store)
        {
            return;
        }

        var coreSubject = CoreSubject.From(snapshot);
        if (string.Equals(issuedSubject.Value, coreSubject, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await store.SaveIssuedSubjectAsync(
                transaction.GetTenantId(),
                coreSubject,
                applicationId,
                issuedSubject.Value,
                httpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
                httpContext.RequestAborted);
        }
        catch (Exception exception)
            when (!(exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested))
        {
            // Only the abort of the request propagates; a cancellation from inside the store (its own timeout)
            // is a store that did not answer.
            logger.LogWarning(
                exception,
                "The subject issued to the application could not be recorded in the collected claims store; {StoreFailureOutcome} TransactionId: {TransactionId}, ClientId: {ClientId}",
                storeFailureOutcome,
                transaction.Id.ToString(),
                applicationId);
        }
    }
}
