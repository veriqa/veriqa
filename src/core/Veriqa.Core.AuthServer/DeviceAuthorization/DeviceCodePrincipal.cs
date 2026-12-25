// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Claims;
using OpenIddict.Abstractions;
using Veriqa.Core.AuthServer.Infrastructure;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.AuthServer.DeviceAuthorization;

/// <summary>
/// The principal behind a pair of codes of the device authorization (RFC 8628): it ties both codes to the
/// sign-in transaction created for the device. OpenIddict copies its claims into the device code and into
/// the user code, so either code leads back to the transaction — the device code on the token endpoint, the
/// user code on the verification address.
/// </summary>
internal static class DeviceCodePrincipal
{
    /// <summary>
    /// Claim carrying the identifier of the transaction. It lives in the two codes only: the tokens are
    /// issued over a principal of their own.
    /// </summary>
    private const string TransactionIdClaim = "veriqa_transaction_id";

    /// <summary>
    /// Builds the principal of a new pair of codes.
    /// </summary>
    /// <remarks>
    /// Both codes live exactly as long as the transaction. OpenIddict keeps a lifetime in whole seconds and
    /// drops the fraction, so the remaining time is rounded up: a code outlives the transaction by less than
    /// a second, and the transaction is still what decides the answer.
    /// </remarks>
    /// <param name="transaction">The sign-in transaction the device started.</param>
    /// <param name="scopes">Scopes of the request, already validated by OpenIddict.</param>
    /// <param name="now">Current moment.</param>
    /// <returns>The principal to hand over to OpenIddict.</returns>
    public static ClaimsPrincipal Create(Transaction transaction, IEnumerable<string> scopes, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(scopes);

        var lifetime = TimeSpan.FromSeconds(Math.Ceiling((transaction.ExpiresAt - now).TotalSeconds));

        // The identity is neither authenticated nor given a subject: nobody has signed in yet, and OpenIddict
        // refuses to issue the codes otherwise.
        return new ClaimsPrincipal(new ClaimsIdentity())
            .SetScopes(scopes)
            .SetClaim(TransactionIdClaim, SessionIdMapper.ToSessionId(transaction.Id))
            .SetDeviceCodeLifetime(lifetime)
            .SetUserCodeLifetime(lifetime);
    }

    /// <summary>
    /// Reads the transaction a code belongs to.
    /// </summary>
    /// <param name="principal">Principal of a device code or of a user code, validated by OpenIddict.</param>
    /// <returns>The transaction identifier; null when the principal names none.</returns>
    public static TransactionId? GetTransactionId(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);

        return SessionIdMapper.ToTransactionId(principal.GetClaim(TransactionIdClaim));
    }
}
