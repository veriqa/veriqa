// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Domain;

namespace Veriqa.Core.TransactionEngine.Services;

/// <summary>
/// The single way to read the request context of a transaction — the tenant and application
/// attribution, the language of the request and the <c>ui_config</c> code (SPEC-039 C19). A
/// transaction started by the
/// OIDC flow carries them on <see cref="OidcContext"/>, a transaction created server-to-server carries
/// them on <see cref="TransactionRequestContext"/>, and a reader must not care which of the two it got.
/// <para>
/// <b>Precedence of the sources</b> is the same for every accessor here: the request-context container
/// first, then the OIDC context, then <c>null</c>. The two are never populated together — their writers
/// are different — so the order matters only as an explicit, single statement of the rule.
/// </para>
/// </summary>
public static class TransactionContextExtensions
{
    /// <summary>
    /// Tenant attribution of the transaction. It is a convenience for resolving tenant-level
    /// configuration keys, not an access boundary: isolation is provided by the application
    /// (<c>client_id</c>), which sits above the tenant.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The tenant identifier, or null when no context states one (the default implicit
    /// tenant of a self-hosted installation).</returns>
    public static string? GetTenantId(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.TenantId ?? transaction.OidcContext?.TenantId;
    }

    /// <summary>
    /// Whether the sign-in was started by a device through the Device Authorization Grant (RFC 8628,
    /// <see cref="OidcContext.DeviceAuthorization"/>). The one place this is asked: everything that relies
    /// on the browser that started the sign-in branches on it instead of testing the missing fields.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>true — a device started the sign-in, and no browser is bound to it.</returns>
    internal static bool IsStartedByDevice(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.OidcContext is { DeviceAuthorization: true };
    }

    /// <summary>
    /// Application attribution of the transaction (the calling client's identifier).
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The application identifier, or null when no context states one.</returns>
    public static string? GetApplicationId(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.ApplicationId ?? transaction.OidcContext?.ClientId;
    }

    /// <summary>
    /// Display name of the application of the transaction, taken at creation from the entry of the
    /// client — the same for a sign-in and a confirmation.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The name, or null when the transaction was created without one.</returns>
    public static string? GetApplicationName(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.ApplicationName ?? transaction.OidcContext?.ApplicationName;
    }

    /// <summary>
    /// Brand name the levels of the transaction stated at its creation, as configured.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The brand name, or null when no level stated one.</returns>
    public static string? GetBrandName(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.BrandName ?? transaction.OidcContext?.BrandName;
    }

    /// <summary>
    /// Language of the request that created the transaction (IETF tag). It is the fallback step of the
    /// recipient-locale chain, not an override of a locale the channel itself states.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The locale tag, or null when no context states one.</returns>
    public static string? GetUiLocale(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.UiLocale ?? transaction.OidcContext?.UiLocale;
    }

    /// <summary>
    /// Time zone the moments shown for this transaction are converted to (IANA identifier). It is
    /// what the relying party stated for the request, or the default of the deployment; a
    /// transaction that states none has its moments shown in UTC with the marker that says so.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The time zone identifier, or null when no context states one.</returns>
    public static string? GetUiTimeZone(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.UiTimeZone ?? transaction.OidcContext?.UiTimeZone;
    }

    /// <summary>
    /// The <c>login_hint</c> the relying party stated for the transaction (OIDC Core §3.1.2.1): the field of
    /// the server-to-server request of a confirmation, or the parameter of the authorization request of a
    /// sign-in. Personal data: never written to a log, the audit trail or an error message.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The hint, or null when the transaction was created without one.</returns>
    public static string? GetLoginHint(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.LoginHint ?? transaction.OidcContext?.LoginHint;
    }

    /// <summary>
    /// Whether the <c>login_hint</c> of the transaction (<see cref="GetLoginHint"/>) was stated by an
    /// authenticated client, so that it may act on its own and not only fill a field: the server-to-server
    /// request of a confirmation is authenticated by the credentials of the client, and a sign-in counts only
    /// a hint of a pushed authorization request of a confidential client
    /// (<see cref="OidcContext.LoginHintFromConfidentialPar"/>). A hint the browser carried is never trusted.
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>true — the transaction has a hint, and a trusted one.</returns>
    public static bool IsLoginHintTrusted(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext is { LoginHint: not null }
            || transaction.OidcContext is { LoginHint: not null, LoginHintFromConfidentialPar: true };
    }

    /// <summary>
    /// <c>ui_config</c> record code selected for the transaction (SPEC-002 section 4.6).
    /// </summary>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <returns>The record code, or null when no context states one.</returns>
    public static string? GetUiConfigCode(this Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return transaction.RequestContext?.UiConfigCode ?? transaction.OidcContext?.UiConfigCode;
    }

    /// <summary>
    /// Builds the configuration resolution context of the transaction.
    /// </summary>
    /// <remarks>
    /// <paramref name="tenantId"/> is an override for a caller that knows the tenant better than the
    /// transaction does — the channel paths, which run inside an ambient tenant scope — and it wins
    /// over what the transaction states. It carries no default on purpose: a caller with no ambient
    /// scope writes <c>null</c> by hand, which is a statement, whereas an omitted argument is a
    /// dimension nobody noticed was missing.
    /// <para>
    /// The <c>ui_config</c> selector is not a parameter: it is read through
    /// <see cref="GetUiConfigCode"/>, so both containers answer for it exactly as they do for the
    /// tenant and the application. Taking it from one container alone left an OIDC transaction
    /// without the record level it does state.
    /// </para>
    /// <para>
    /// Blank values are normalized to null, so a blank <c>client_id</c> never creates a phantom
    /// application level; a context with no dimension set at all is the shared
    /// <see cref="ResolutionContext.Core"/> instance, which keeps the self-hosted invariant "the
    /// resolver reads the core level alone" (CFG-202).
    /// </para>
    /// </remarks>
    /// <param name="transaction">Transaction whose context is read.</param>
    /// <param name="tenantId">Tenant known from the environment; null — take the one on the transaction.</param>
    /// <returns>The resolution context of the transaction.</returns>
    public static ResolutionContext ToResolutionContext(
        this Transaction transaction,
        string? tenantId)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        return ResolutionContext.Of(
            tenantId ?? transaction.GetTenantId(),
            transaction.GetApplicationId(),
            transaction.GetUiConfigCode());
    }
}
