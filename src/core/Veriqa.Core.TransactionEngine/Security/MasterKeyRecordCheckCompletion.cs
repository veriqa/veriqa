// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// The end of the check of the record of the master key (SPEC-046 L52). The check ends at the start, or later,
/// when the transaction store did not answer at the start and answers on a repeated attempt. What must not run
/// under a key the record has not accepted — the transfer of the open collected claims, the readiness of the
/// host — waits for it.
/// </summary>
/// <remarks>
/// A check that refuses the start, or stops the running host, never signals: whoever waits is released by the
/// shutdown of the host instead.
/// </remarks>
internal sealed class MasterKeyRecordCheckCompletion
{
    /// <summary>
    /// Completed once the check is over.
    /// </summary>
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Whether the check is over.
    /// </summary>
    public bool IsCompleted => _completed.Task.IsCompleted;

    /// <summary>
    /// Waits until the check is over.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task completed once the check is over.</returns>
    /// <exception cref="OperationCanceledException">The token is cancelled first.</exception>
    public Task WaitAsync(CancellationToken cancellationToken) => _completed.Task.WaitAsync(cancellationToken);

    /// <summary>
    /// Says that the check is over. Repeated calls change nothing.
    /// </summary>
    public void MarkCompleted() => _completed.TrySetResult();
}
