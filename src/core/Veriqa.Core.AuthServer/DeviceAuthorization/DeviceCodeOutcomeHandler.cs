// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using OpenIddict.Abstractions;
using OpenIddict.Server;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Services;

namespace Veriqa.Core.AuthServer.DeviceAuthorization;

/// <summary>
/// Carries the outcome of the sign-in transaction over to the device code when the device polls the token
/// endpoint (RFC 8628 §3.5): a completed sign-in approves the code, a declined, cancelled or failed one
/// rejects it, and an expired one ends the polling.
/// </summary>
/// <remarks>
/// OpenIddict changes the status of a device code only in a request of the browser to the verification
/// address. Here the person leaves for a messenger and may never come back to the browser, so the status is
/// brought up to date by the poll itself, right before OpenIddict reads it. The transaction stays the only
/// source of the outcome: nothing has to be delivered to another process, so the result depends neither on
/// the transaction store nor on the number of instances nor on a restart.
/// <para>
/// The first outcome stays: only a code that has none yet is changed, and the write is guarded by the
/// concurrency check of the OpenIddict store.
/// </para>
/// </remarks>
internal sealed class DeviceCodeOutcomeHandler
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateTokenContext>
{
    /// <summary>
    /// Description of the answer to a poll whose sign-in ran out of time.
    /// </summary>
    private const string ExpiredDescription = "The sign-in has expired. Request a new code.";

    /// <summary>
    /// Description of the answer to a poll that met another one of the same code.
    /// </summary>
    private const string PendingDescription = "The code is being processed. Repeat the request.";

    /// <summary>
    /// OpenIddict token manager — the owner of the device code records.
    /// </summary>
    private readonly IOpenIddictTokenManager _tokenManager;

    /// <summary>
    /// Transaction service — the source of the outcome.
    /// </summary>
    private readonly ITransactionService _transactionService;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<DeviceCodeOutcomeHandler> _logger;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="tokenManager">OpenIddict token manager.</param>
    /// <param name="transactionService">Transaction service.</param>
    /// <param name="logger">Logger.</param>
    public DeviceCodeOutcomeHandler(
        IOpenIddictTokenManager tokenManager,
        ITransactionService transactionService,
        ILogger<DeviceCodeOutcomeHandler> logger)
    {
        _tokenManager = tokenManager ?? throw new ArgumentNullException(nameof(tokenManager));
        _transactionService = transactionService ?? throw new ArgumentNullException(nameof(transactionService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateTokenContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The method finds the transaction of a polled device code and writes its outcome into the record of
        // the code; the answer itself is given by the OpenIddict handler that reads the record next

        if (context.EndpointType is not OpenIddictServerEndpointType.Token
            || string.IsNullOrEmpty(context.TokenId)
            || context.Principal is not { } principal
            || !principal.HasTokenType(OpenIddictConstants.TokenTypeIdentifiers.Private.DeviceCode)
            || DeviceCodePrincipal.GetTransactionId(principal) is not { } transactionId)
        {
            return;
        }

        // A code that already has an outcome — approved, rejected, redeemed — keeps it.
        var token = await _tokenManager.FindByIdAsync(context.TokenId, context.CancellationToken);
        if (token is null
            || !await _tokenManager.HasStatusAsync(
                token, OpenIddictConstants.Statuses.Inactive, context.CancellationToken))
        {
            return;
        }

        var found = await _transactionService.GetTransactionAsync(transactionId, context.CancellationToken);

        // No live transaction behind the code — it ran out of time, or the store no longer has it — means no
        // outcome will ever come, so the device stops polling and starts over.
        if (found.IsFailure || found.Value.State is TransactionState.Expired)
        {
            context.Reject(error: OpenIddictConstants.Errors.ExpiredToken, description: ExpiredDescription);
            return;
        }

        switch (found.Value.State)
        {
            case TransactionState.Completed:
                if (!await TryApproveAsync(token, context.CancellationToken))
                {
                    // Another poll of the same code is ahead of this one. The record read here is stale, so it
                    // is not left to the next handler: the device asks again and gets the settled answer.
                    context.Reject(
                        error: OpenIddictConstants.Errors.AuthorizationPending,
                        description: PendingDescription);
                    return;
                }

                _logger.LogDebug(
                    "Device code approved by a completed sign-in. TransactionId: {TransactionId}",
                    transactionId.ToString());
                break;

            case TransactionState.Failed:
                // A lost race needs no answer of its own: the code is being rejected either way.
                await _tokenManager.TryRejectAsync(token, context.CancellationToken);

                _logger.LogDebug(
                    "Device code rejected by a failed sign-in. TransactionId: {TransactionId}",
                    transactionId.ToString());
                break;

            default:
                // Still in progress: OpenIddict answers authorization_pending.
                break;
        }
    }

    /// <summary>
    /// Makes the record of a device code valid — the write OpenIddict itself makes when the verification
    /// address approves a code.
    /// </summary>
    /// <param name="token">Record of the device code.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>false — the record was changed by another request in between.</returns>
    private async Task<bool> TryApproveAsync(object token, CancellationToken cancellationToken)
    {
        var descriptor = new OpenIddictTokenDescriptor();
        await _tokenManager.PopulateAsync(descriptor, token, cancellationToken);
        descriptor.Status = OpenIddictConstants.Statuses.Valid;

        try
        {
            await _tokenManager.UpdateAsync(token, descriptor, cancellationToken);
            return true;
        }
        catch (OpenIddictExceptions.ConcurrencyException)
        {
            return false;
        }
    }
}
