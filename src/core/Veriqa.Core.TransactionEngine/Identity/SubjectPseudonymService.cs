// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Logging;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Security;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// Decides what the application of a transaction receives in <c>sub</c>: the subject of the resolved
/// identity, a pseudonym, or nothing (SPEC-046 L29, L53). The one caller of
/// <see cref="ISubjectPseudonymCalculator"/>. Scoped, because the calculation of an integrator may be.
/// </summary>
internal sealed class SubjectPseudonymService
{
    /// <summary>
    /// Pseudonym settings of the applications.
    /// </summary>
    private readonly SubjectPseudonymSettingsReader _settingsReader;

    /// <summary>
    /// The master key of the installation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// Registered calculation of a pseudonym.
    /// </summary>
    private readonly ISubjectPseudonymCalculator _calculator;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<SubjectPseudonymService> _logger;

    /// <summary>
    /// Creates the service.
    /// </summary>
    /// <param name="settingsReader">Pseudonym settings of the applications.</param>
    /// <param name="masterKey">The master key of the installation.</param>
    /// <param name="calculator">Registered calculation of a pseudonym.</param>
    /// <param name="logger">Logger.</param>
    public SubjectPseudonymService(
        SubjectPseudonymSettingsReader settingsReader,
        MasterKeyProvider masterKey,
        ISubjectPseudonymCalculator calculator,
        ILogger<SubjectPseudonymService> logger)
    {
        _settingsReader = settingsReader;
        _masterKey = masterKey;
        _calculator = calculator;
        _logger = logger;
    }

    /// <summary>
    /// Whether the registered calculation is the shipped one, rather than the one of the integrator.
    /// </summary>
    public bool IsBuiltInCalculator => _calculator is BuiltInSubjectPseudonymCalculator;

    /// <summary>
    /// Decides the <c>sub</c> of a transaction. The calculation runs at most once per call.
    /// </summary>
    /// <param name="transaction">Transaction the claims are issued for.</param>
    /// <param name="resolvedSubject">Subject of the resolved identity.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision.</returns>
    /// <exception cref="OperationCanceledException">The operation was cancelled.</exception>
    public async Task<SubjectPseudonymOutcome> ResolveAsync(
        Transaction transaction,
        string resolvedSubject,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        // A pseudonym replaces the identifier of the user in the channel and nothing else. A subject that a
        // substituted identity resolution returned is issued as it is, whatever state the settings are in
        // (SPEC-046 E43), so this is asked before they are read.
        var applicationId = transaction.GetApplicationId();

        if (string.IsNullOrWhiteSpace(applicationId)
            || transaction.ChannelIdentitySnapshot is not { } snapshot
            || !string.Equals(resolvedSubject, CoreSubject.From(snapshot), StringComparison.Ordinal))
        {
            return new SubjectPseudonymOutcome.AsIs();
        }

        var tenantId = transaction.GetTenantId();
        var settings = await _settingsReader.ReadAsync(tenantId, applicationId, cancellationToken);

        if (settings.State is SubjectPseudonymState.Disabled)
        {
            return new SubjectPseudonymOutcome.AsIs();
        }

        if (settings.State is SubjectPseudonymState.Invalid)
        {
            return new SubjectPseudonymOutcome.Refused(SubjectPseudonymRefusal.InvalidSettings);
        }

        // Asked for a calculation of the integrator as well: pseudonyms without a master key refuse the
        // issuance, as they refuse the start of the host (SPEC-046 L33).
        if (!_masterKey.IsConfigured)
        {
            return new SubjectPseudonymOutcome.Refused(SubjectPseudonymRefusal.MasterKeyMissing);
        }

        var request = new SubjectPseudonymRequest(
            tenantId,
            applicationId,
            settings.Group,
            snapshot.ChannelType,
            snapshot.ChannelUserId);

        return await RunCalculationAsync(transaction, request, cancellationToken) is { } pseudonym
            ? new SubjectPseudonymOutcome.Pseudonym(
                pseudonym,
                IsBuiltInCalculator,
                settings.ScopeOf(applicationId))
            : new SubjectPseudonymOutcome.Refused(SubjectPseudonymRefusal.CalculatorFailed);
    }

    /// <summary>
    /// Runs the calculation and logs its failure. The message of the error and the exception itself come
    /// from the code of the integrator and may carry the identifier of the user, so the log names only the
    /// code or the type.
    /// </summary>
    /// <param name="transaction">Transaction the claims are issued for.</param>
    /// <param name="request">Input of the calculation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pseudonym; null — the calculation gave none.</returns>
    private async Task<string?> RunCalculationAsync(
        Transaction transaction,
        SubjectPseudonymRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _calculator.CalculateAsync(request, cancellationToken);

            if (result.IsFailure)
            {
                _logger.LogWarning(
                    "The calculation of the pseudonym failed for transaction {TransactionId}, client {ClientId}: error {ErrorCode}",
                    transaction.Id.ToString(),
                    request.ApplicationId,
                    result.Error.Code);

                return null;
            }

            if (string.IsNullOrWhiteSpace(result.Value))
            {
                _logger.LogWarning(
                    "The calculation of the pseudonym returned an empty value for transaction {TransactionId}, client {ClientId}",
                    transaction.Id.ToString(),
                    request.ApplicationId);

                return null;
            }

            return result.Value;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "The calculation of the pseudonym threw {ExceptionType} for transaction {TransactionId}, client {ClientId}",
                exception.GetType().Name,
                transaction.Id.ToString(),
                request.ApplicationId);

            return null;
        }
    }
}
