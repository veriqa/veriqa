// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.Contracts;

namespace Veriqa.Core.AuthServer.Constants;

/// <summary>
/// Internal error codes for the OIDC integration (SPEC-002, section 11.2).
/// Used for structured logging and diagnostics.
/// </summary>
public static class OidcErrorCodes
{
    /// <summary>
    /// Invalid OIDC request (required parameters are missing).
    /// </summary>
    public const string OidcRequestInvalid = "oidc_request_invalid";

    /// <summary>
    /// PKCE is required but not provided (a public client sent no <c>code_challenge</c>).
    /// </summary>
    public const string PkceRequired = "pkce_required";

    /// <summary>
    /// Failed to create the transaction.
    /// </summary>
    public const string TransactionCreationFailed = "transaction_creation_failed";

    /// <summary>
    /// Transaction is not completed (not in the Completed state).
    /// </summary>
    public const string TransactionNotCompleted = "transaction_not_completed";

    /// <summary>
    /// Browser nonce does not match.
    /// </summary>
    public const string BrowserNonceMismatch = "browser_nonce_mismatch";

    /// <summary>
    /// Claims mapping error.
    /// </summary>
    public const string ClaimsMappingFailed = "claims_mapping_failed";

    /// <summary>
    /// The claims are not issued: the pseudonym settings of the application cannot be used (SPEC-046 C21).
    /// This code and the three below name the reason in the log; the application receives the answer of any
    /// claims mapping error. This code and the next one are also logged when the exchange of a refresh token
    /// is answered with a server error for the same reason (SPEC-046 R49).
    /// </summary>
    public const string SubjectPseudonymSettingsInvalid = "subject_pseudonym_settings_invalid";

    /// <summary>
    /// The claims are not issued: pseudonyms are on for the application, but the master key is not set
    /// (SPEC-046 L33).
    /// </summary>
    public const string SubjectPseudonymKeyMissing = "subject_pseudonym_key_missing";

    /// <summary>
    /// The claims are not issued: the calculation of the pseudonym failed, returned an empty value or threw
    /// (SPEC-046 L53).
    /// </summary>
    public const string SubjectPseudonymCalculationFailed = "subject_pseudonym_calculation_failed";

    /// <summary>
    /// OpenIddict client seeding error.
    /// </summary>
    public const string ClientSeedingFailed = "client_seeding_failed";

    /// <summary>
    /// Invalid UI configuration.
    /// </summary>
    public const string UiConfigInvalid = "ui_config_invalid";

    /// <summary>
    /// Transaction not found or expired. Same value and same meaning as the SPI code, so it
    /// aliases <see cref="VeriqaErrorCodes"/> rather than carrying a third copy of the literal.
    /// </summary>
    public const string TransactionNotFound = VeriqaErrorCodes.TransactionNotFound;

    /// <summary>
    /// Error preparing channel data for the UI.
    /// </summary>
    public const string ChannelDisplayFailed = "channel_display_failed";

    /// <summary>
    /// The phone number is required of the sign-in, but no channel available to the request can provide
    /// it (SPEC-041 L48): the request is refused before a transaction is created.
    /// </summary>
    public const string NoChannelForRequiredPhone = "no_channel_for_required_phone";

    /// <summary>
    /// The collected claims store, or the resolution of the tenant of the calling client, failed to answer
    /// (SPEC-041 C82), and the request may be repeated. A failed tenant resolution deleted nothing. When the
    /// subject stands for several core subjects, those deleted before the store failed stay deleted and
    /// recorded in the audit journal; the repeated request completes the deletion.
    /// </summary>
    /// <remarks>
    /// The same <c>503</c> with this code answers a subject that neither the subjects issued to the
    /// application nor <c>channel_type:channel_user_id</c> found, that has the form of a built-in pseudonym,
    /// while the pseudonym settings of the application are unusable (SPEC-046 R9). Nothing is deleted, and
    /// repeating the request does not help while the settings stay unusable, or cannot be read and have not
    /// been read once since the start.
    /// </remarks>
    public const string CollectedClaimsStoreUnavailable = "collected_claims_store_unavailable";
}
