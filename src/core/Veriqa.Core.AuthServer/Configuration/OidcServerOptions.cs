// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Cryptography.X509Certificates;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// OIDC server parameters (Veriqa:OpenIddict:Server configuration section).
/// </summary>
public sealed class OidcServerOptions
{
    /// <summary>
    /// Name of the configuration section.
    /// </summary>
    public const string SectionName = "Veriqa:OpenIddict:Server";

    /// <summary>
    /// Explicit Issuer URI. If null, it is determined automatically from the server URL.
    /// </summary>
    public string? Issuer { get; set; }

    /// <summary>
    /// Networks, in CIDR notation (<c>172.30.0.0/24</c>, <c>fd00::/8</c>), whose connections may call over
    /// plain HTTP the server-to-server OIDC endpoints — token, userinfo, introspection, revocation, pushed
    /// authorization, the key set and discovery — and the server APIs of the core — confirmation creation,
    /// the transaction result, link handle redemption and the deletion of collected claims
    /// (SPEC-002 §12.1). The browser endpoints keep requiring HTTPS from every address. The address
    /// compared is the connection address as the forwarded-headers middleware leaves it (SPEC-002 §12.5).
    /// A non-empty list requires an absolute <c>https</c> <see cref="Issuer"/>: discovery then states
    /// <c>issuer</c> and <c>authorization_endpoint</c> from it, and the server-to-server addresses from the
    /// address of the request. Default: empty — the OIDC endpoints and the server APIs only over HTTPS.
    /// </summary>
    public IReadOnlyList<string> TrustedBackchannelNetworks { get; set; } = [];

    /// <summary>
    /// Access token lifetime in seconds. Default: 3600 (1 hour).
    /// </summary>
    public int AccessTokenLifetimeSeconds { get; set; } = 3600;

    /// <summary>
    /// Refresh token lifetime in seconds. Default: 1209600 (14 days).
    /// </summary>
    public int RefreshTokenLifetimeSeconds { get; set; } = 1_209_600;

    /// <summary>
    /// Authorization code lifetime in seconds. Default: 300 (5 minutes).
    /// </summary>
    public int AuthorizationCodeLifetimeSeconds { get; set; } = 300;

    /// <summary>
    /// Whether refresh token rotation (rolling refresh tokens) is enabled.
    /// Default: true (required by SPEC-002 §7.2).
    /// When false, rolling refresh tokens are disabled (DisableRollingRefreshTokens).
    /// </summary>
    public bool EnableRefreshTokenRotation { get; set; } = true;

    /// <summary>
    /// Whether the Revocation Endpoint (RFC 7009, /connect/revoke) is enabled.
    /// Default: true.
    /// </summary>
    public bool EnableRevocation { get; set; } = true;

    /// <summary>
    /// Whether the pushed authorization request endpoint (RFC 9126, /connect/par) is enabled and announced by
    /// discovery. Default: false. Enabling it also grants every client of the
    /// <c>Veriqa:OpenIddict:Clients</c> section the permission to call it: the OpenID Connect handler of
    /// ASP.NET Core switches to pushed authorization by itself as soon as discovery announces the endpoint,
    /// and a client without the permission would be refused. Pushed authorization stays optional — a plain
    /// authorization request keeps being accepted.
    /// </summary>
    public bool EnablePushedAuthorization { get; set; }

    /// <summary>
    /// Period, in seconds, of the background pass that prunes the OpenIddict token and authorization
    /// records. Default: 3600 (1 hour). Must be greater than 0 and not exceed 4294967 (about 49.7 days,
    /// the longest wait a timer accepts).
    /// </summary>
    public int TokenPruneIntervalSeconds { get; set; } = 3600;

    /// <summary>
    /// Minimum age, in seconds and counted from the creation of a record, before a token or
    /// authorization record that is no longer valid (expired or revoked) may be pruned.
    /// Default: 86400 (24 hours). Must be greater than 0. Valid records are never pruned.
    /// </summary>
    public int TokenPruneThresholdSeconds { get; set; } = 86_400;

    // ── Signing certificate ─────────────────────────────────────────────────

    /// <summary>
    /// Path to the X.509 signing certificate (PFX/PKCS12).
    /// Required in a non-Development environment if <see cref="SigningCertificateBase64"/> is not set.
    /// In Development, a dev certificate is used automatically.
    /// </summary>
    public string? SigningCertificatePath { get; set; }

    /// <summary>
    /// X.509 signing certificate in Base64 format (PFX/PKCS12).
    /// Takes priority over <see cref="SigningCertificatePath"/>.
    /// Convenient for container deployments via env vars (VERIQA__OPENIDDICT__SERVER__SIGNINGCERTIFICATEBASE64).
    /// </summary>
    public string? SigningCertificateBase64 { get; set; }

    /// <summary>
    /// Signing certificate password. Applied to both the file and the Base64 source.
    /// </summary>
    public string? SigningCertificatePassword { get; set; }

    // ── Encryption certificate ──────────────────────────────────────────────

    /// <summary>
    /// Path to the X.509 encryption certificate (PFX/PKCS12).
    /// Required in a non-Development environment if <see cref="EncryptionCertificateBase64"/> is not set.
    /// In Development, a dev certificate is used automatically.
    /// </summary>
    public string? EncryptionCertificatePath { get; set; }

    /// <summary>
    /// X.509 encryption certificate in Base64 format (PFX/PKCS12).
    /// Takes priority over <see cref="EncryptionCertificatePath"/>.
    /// Convenient for container deployments via env vars (VERIQA__OPENIDDICT__SERVER__ENCRYPTIONCERTIFICATEBASE64).
    /// </summary>
    public string? EncryptionCertificateBase64 { get; set; }

    /// <summary>
    /// Encryption certificate password. Applied to both the file and the Base64 source.
    /// </summary>
    public string? EncryptionCertificatePassword { get; set; }

    /// <summary>
    /// Loads the X.509 signing certificate.
    /// Source priority: Base64 → file.
    /// The calling code (OpenIddict) manages the certificate's lifetime and Dispose.
    /// </summary>
    /// <returns>The signing certificate.</returns>
    /// <exception cref="InvalidOperationException">Neither Base64 nor a path is set.</exception>
    public X509Certificate2 LoadSigningCertificate()
    {
        // Base64 takes priority (convenient for an env var in container deployments)
        if (!string.IsNullOrEmpty(SigningCertificateBase64))
        {
            var bytes = Convert.FromBase64String(SigningCertificateBase64);
            return X509CertificateLoader.LoadPkcs12(bytes, SigningCertificatePassword);
        }

        // Fallback — load from file
        if (!string.IsNullOrEmpty(SigningCertificatePath))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(SigningCertificatePath, SigningCertificatePassword);
        }

        throw new InvalidOperationException(
            "Set Veriqa:OpenIddict:Server:SigningCertificateBase64 (Base64 PFX) "
            + "or Veriqa:OpenIddict:Server:SigningCertificatePath (path to a PFX file). "
            + "The parameters are required in a non-Development environment.");
    }

    /// <summary>
    /// Loads the X.509 encryption certificate.
    /// Source priority: Base64 → file.
    /// The calling code (OpenIddict) manages the certificate's lifetime and Dispose.
    /// </summary>
    /// <returns>The encryption certificate.</returns>
    /// <exception cref="InvalidOperationException">Neither Base64 nor a path is set.</exception>
    public X509Certificate2 LoadEncryptionCertificate()
    {
        // Base64 takes priority (convenient for an env var in container deployments)
        if (!string.IsNullOrEmpty(EncryptionCertificateBase64))
        {
            var bytes = Convert.FromBase64String(EncryptionCertificateBase64);
            return X509CertificateLoader.LoadPkcs12(bytes, EncryptionCertificatePassword);
        }

        // Fallback — load from file
        if (!string.IsNullOrEmpty(EncryptionCertificatePath))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(EncryptionCertificatePath, EncryptionCertificatePassword);
        }

        throw new InvalidOperationException(
            "Set Veriqa:OpenIddict:Server:EncryptionCertificateBase64 (Base64 PFX) "
            + "or Veriqa:OpenIddict:Server:EncryptionCertificatePath (path to a PFX file). "
            + "The parameters are required in a non-Development environment.");
    }
}
