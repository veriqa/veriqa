// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.AuthServer.Hubs;

/// <summary>
/// Transaction status change message model (SPEC-007 §5.3).
/// Sent to clients via SignalR when the transaction state changes.
/// Every holder of the session_id may receive it, so it carries the transaction's process state only —
/// never the channel user's identity, claims or snapshot contents (SPEC-007 UI-095).
/// </summary>
public sealed class TransactionStatusMessage
{
    /// <summary>
    /// External session identifier (session_id) used to subscribe to updates.
    /// </summary>
    public required string SessionId { get; init; }

    /// <summary>
    /// Current status: Pending, Confirmed, Completed, Expired, Failed.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>
    /// Redirect URL (on completion).
    /// </summary>
    public string? RedirectUrl { get; init; }

    /// <summary>
    /// Error code (on failure).
    /// </summary>
    public string? ErrorCode { get; init; }

    /// <summary>
    /// Current step of the claims completion — the name of a <c>ClaimCompletionStep</c> member
    /// (<c>Phone</c>, <c>WebStep</c>); set only when <see cref="Status"/> is <c>ClaimCompletion</c>
    /// (SPEC-041 L91).
    /// </summary>
    public string? CompletionStep { get; init; }

    /// <summary>
    /// Surface of the web step — the name of a <c>WebStepSurface</c> member (<c>InitiatingPage</c>,
    /// <c>CrossDevicePage</c>); null while the web step has not begun, and whenever
    /// <see cref="Status"/> is not <c>ClaimCompletion</c>.
    /// </summary>
    public string? CompletionSurface { get; init; }

    /// <summary>
    /// Whether the answer on the core question page is taken only from the browser the channel identity
    /// was attached from; set only when <see cref="Status"/> is <c>AwaitingWebConfirmation</c> or
    /// <c>ClaimCompletion</c>. The question, and the form of the missing claims after it, is then open in
    /// that browser, so a page following the transaction stays where it is instead of leaving for a page
    /// that would refuse it.
    /// </summary>
    public bool AnswerBrowserBound { get; init; }

    /// <summary>
    /// true — the sign-in went on in the tab of the e-mail link (same browser); a page following the transaction stays where it is.
    /// </summary>
    /// <remarks>
    /// Set on every status of a sign-in that carries the mark (SPEC-016 EM-218); it matters with
    /// <c>AwaitingWebConfirmation</c>, <c>ClaimCompletion</c>, <c>Completed</c> and <c>Failed</c> — the statuses
    /// a page would otherwise leave for the callback on, which the tab of the link is heading for (SPEC-007 UI-136).
    /// </remarks>
    public bool ContinuedInLinkTab { get; init; }
}
