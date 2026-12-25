// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.TransactionEngine.Services;

/// <summary>
/// Ambient scope of one request of the page of a link of a letter that goes on with the sign-in in its own
/// tab (SPEC-016 EM-218): within it, the write that attaches the mailbox to that sign-in or confirms it puts
/// <see cref="ChannelSubjectBinding.ContinuedInLinkTab"/> on the transaction, in that same write.
/// </summary>
/// <remarks>
/// The mark has to travel with the write that changes the state the status is published about: a write of
/// its own, before or after, leaves the page following the transaction a moment to leave for the callback
/// the tab of the link is heading for, and the two would race for one authorization code. That write is
/// reached through the shared pipeline of a letter — the processing, the finalizer and the operations of
/// <see cref="ITransactionService"/> — and the contract of the service is public, so the request only states
/// where its action begins and ends and for which transaction, the way an action of a channel states its
/// scope for the admission of the sender (<see cref="ChannelAdmissionScope"/>). Implemented via
/// <see cref="AsyncLocal{T}"/>; a flow forked off the request keeps a reference past its end, so a closed
/// scope covers nothing.
/// </remarks>
internal static class LinkTabContinuationScope
{
    /// <summary>
    /// Ambient storage of the scope of the current flow; null — no tab of a link goes on with a sign-in on it.
    /// </summary>
    private static readonly AsyncLocal<OpenScope?> CurrentScope = new();

    /// <summary>
    /// Opens the scope for the rest of the request. Disposing it closes it — on every way out, an exception
    /// included.
    /// </summary>
    /// <remarks>
    /// The caller is an <c>async</c> method: a value set by a method that is not one would outlive it in the
    /// flow of its caller.
    /// </remarks>
    /// <param name="transactionId">The sign-in the tab of the link goes on with; a write of any other
    /// transaction in the same flow is not marked.</param>
    /// <returns>Scope that closes on Dispose.</returns>
    public static IDisposable Open(TransactionId transactionId)
    {
        var scope = new OpenScope(transactionId, CurrentScope.Value);
        CurrentScope.Value = scope;
        return scope;
    }

    /// <summary>
    /// Whether the write of the transaction is made for the tab of a link that goes on with it.
    /// </summary>
    /// <param name="transactionId">The transaction being written.</param>
    /// <returns>true — the write puts the mark on the transaction.</returns>
    public static bool Covers(TransactionId transactionId) =>
        CurrentScope.Value is { IsClosed: false } scope && scope.TransactionId.Equals(transactionId);

    /// <summary>
    /// One open scope.
    /// </summary>
    /// <param name="transactionId">The sign-in the tab of the link goes on with.</param>
    /// <param name="previous">The scope it replaced on the flow; restored on Dispose.</param>
    private sealed class OpenScope(TransactionId transactionId, OpenScope? previous) : IDisposable
    {
        /// <summary>
        /// Whether the request is over.
        /// </summary>
        private volatile bool _isClosed;

        /// <summary>
        /// The sign-in the tab of the link goes on with.
        /// </summary>
        public TransactionId TransactionId { get; } = transactionId;

        /// <summary>
        /// Whether the request is over.
        /// </summary>
        public bool IsClosed => _isClosed;

        /// <inheritdoc />
        public void Dispose()
        {
            _isClosed = true;
            CurrentScope.Value = previous;
        }
    }
}
