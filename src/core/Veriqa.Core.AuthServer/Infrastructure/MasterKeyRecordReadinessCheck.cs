// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Diagnostics.HealthChecks;

using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Readiness of the host with respect to the record of the master key (SPEC-046 L52): not ready until the
/// settings are compared with the record. The check ends at the start, unless the transaction store did not
/// answer then; the host comes up anyway (SPEC-012 CFG-260), and this check keeps it out of traffic until the
/// repeated comparison is over, even after the store itself is reachable again.
/// </summary>
internal sealed class MasterKeyRecordReadinessCheck : IHealthCheck
{
    /// <summary>
    /// Name of the check in the readiness report.
    /// </summary>
    public const string Name = "master-key-record";

    /// <summary>
    /// End of the check of the record of the master key.
    /// </summary>
    private readonly MasterKeyRecordCheckCompletion _recordCheck;

    /// <summary>
    /// Creates the check.
    /// </summary>
    /// <param name="recordCheck">End of the check of the record of the master key.</param>
    public MasterKeyRecordReadinessCheck(MasterKeyRecordCheckCompletion recordCheck)
    {
        _recordCheck = recordCheck;
    }

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(_recordCheck.IsCompleted
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(
                context.Registration.FailureStatus,
                "The settings are not compared with the record of the master key yet: the transaction store has "
                + "not answered since the start."));
}
