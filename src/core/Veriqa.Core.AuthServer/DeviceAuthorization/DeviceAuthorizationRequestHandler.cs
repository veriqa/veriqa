// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.Endpoints;
using Veriqa.Core.AuthServer.HopMode;
using Veriqa.Core.AuthServer.Infrastructure;

namespace Veriqa.Core.AuthServer.DeviceAuthorization;

/// <summary>
/// Creates the sign-in transaction of a device authorization request (RFC 8628 §3.1) and ties the codes
/// OpenIddict issues to it. OpenIddict offers no passthrough for this endpoint, so the work is done in its
/// pipeline, after the client, its permissions and the scopes were validated.
/// </summary>
/// <remarks>
/// The transaction is created here rather than when the phone opens the verification address: the initiator
/// of the sign-in is the device, and a link preview that opens the address must create nothing.
/// </remarks>
internal sealed class DeviceAuthorizationRequestHandler
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleDeviceAuthorizationRequestContext>
{
    /// <summary>
    /// Description of the refusal of a sign-in no channel can serve.
    /// </summary>
    private const string NoChannelDescription = "No sign-in channel is available for this request.";

    /// <summary>
    /// Limit on device authorization requests.
    /// </summary>
    private readonly DeviceAuthorizationRateLimiter _rateLimiter;

    /// <summary>
    /// Creator of sign-in transactions, shared with the authorization endpoint.
    /// </summary>
    private readonly SignInTransactionCreator _transactionCreator;

    /// <summary>
    /// Source of the channel set of a transaction.
    /// </summary>
    private readonly HopUnifiedMode _channels;

    /// <summary>
    /// Clock.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<DeviceAuthorizationRequestHandler> _logger;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="rateLimiter">Limit on device authorization requests.</param>
    /// <param name="transactionCreator">Creator of sign-in transactions.</param>
    /// <param name="channels">Source of the channel set of a transaction.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    public DeviceAuthorizationRequestHandler(
        DeviceAuthorizationRateLimiter rateLimiter,
        SignInTransactionCreator transactionCreator,
        HopUnifiedMode channels,
        TimeProvider timeProvider,
        ILogger<DeviceAuthorizationRequestHandler> logger)
    {
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _transactionCreator = transactionCreator ?? throw new ArgumentNullException(nameof(transactionCreator));
        _channels = channels ?? throw new ArgumentNullException(nameof(channels));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleDeviceAuthorizationRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The method checks the limit, creates the transaction, makes sure a channel can serve it and hands
        // OpenIddict the principal both codes are issued over

        var httpContext = context.Transaction.GetHttpRequest()?.HttpContext
            ?? throw new InvalidOperationException(OpenIddictResources.GetResourceString(OpenIddictResources.ID0114));

        // The limit comes first: a refused request creates nothing.
        if (!_rateLimiter.TryAcquire(out var retryAfter))
        {
            _logger.LogWarning(
                "Rate limit {Policy} exceeded: a device authorization request of client {ClientId} is refused",
                RateLimitOptions.DeviceAuthorizationPolicyName,
                context.ClientId);

            await OAuthRateLimitResponse.WriteAsync(httpContext, (int)Math.Ceiling(retryAfter.TotalSeconds));
            context.HandleRequest();
            return;
        }

        var created = await _transactionCreator.CreateAsync(
            httpContext, context.Request, SignInOrigin.Device, _logger);
        if (created.IsFailure)
        {
            // A tenant of the client that could not be resolved and a transaction that could not be stored
            // are the server's failures; everything else is a refusal of this very request, and the OAuth
            // error list has no finer code for it.
            context.Reject(
                error: created.Error.Code is OidcErrorCodes.TransactionCreationFailed
                    ? OpenIddictConstants.Errors.ServerError
                    : OpenIddictConstants.Errors.InvalidRequest,
                description: created.Error.Message);
            return;
        }

        var transaction = created.Value.Transaction;

        // Without a channel the phone would have nowhere to go, so the device learns it now instead of
        // showing a code that leads nowhere. The transaction lives to its TTL, as the one of a sign-in window
        // that could not be shown does.
        var channelSet = await _channels.ResolveChannelSetAsync(transaction, context.CancellationToken);
        if (channelSet.Count is 0)
        {
            _logger.LogError(
                "No channel is available for the device sign-in of client {ClientId}. TransactionId: {TransactionId}",
                context.ClientId,
                transaction.Id.ToString());

            context.Reject(
                error: OpenIddictConstants.Errors.ServerError,
                description: NoChannelDescription);
            return;
        }

        context.SignIn(DeviceCodePrincipal.Create(
            transaction, context.Request.GetScopes(), _timeProvider.GetUtcNow()));
    }
}
