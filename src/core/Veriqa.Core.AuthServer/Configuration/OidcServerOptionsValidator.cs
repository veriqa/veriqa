// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Net;

using Microsoft.Extensions.Options;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// OIDC server options validator.
/// Checks that time intervals are correct, the Issuer URI format is valid, certificate Base64 is valid, and
/// that the trusted back-channel networks are networks and come with an https Issuer.
/// </summary>
public sealed class OidcServerOptionsValidator : IValidateOptions<OidcServerOptions>
{
    /// <summary>
    /// Longest delay, in milliseconds, a timer accepts (<c>Task.Delay</c>, <c>ITimer.Change</c>).
    /// </summary>
    private const long MaxTimerDelayMilliseconds = uint.MaxValue - 1;

    /// <summary>
    /// Longest prune interval, in whole seconds, the timer of the prune pass can wait (about 49.7 days).
    /// </summary>
    private const int MaxTokenPruneIntervalSeconds = (int)(MaxTimerDelayMilliseconds / TimeSpan.MillisecondsPerSecond);

    /// <summary>
    /// Configuration address of the Issuer, as the messages name it.
    /// </summary>
    private const string IssuerAddress = OidcServerOptions.SectionName + ":" + nameof(OidcServerOptions.Issuer);

    /// <summary>
    /// Configuration address of the trusted back-channel networks, as the messages name it.
    /// </summary>
    private const string TrustedBackchannelNetworksAddress =
        OidcServerOptions.SectionName + ":" + nameof(OidcServerOptions.TrustedBackchannelNetworks);

    /// <summary>
    /// Validates the OIDC server options.
    /// </summary>
    /// <param name="name">Options instance name.</param>
    /// <param name="options">Options instance to validate.</param>
    /// <returns>Validation result.</returns>
    public ValidateOptionsResult Validate(string? name, OidcServerOptions options)
    {
        // Check that all time intervals are positive and the Issuer is valid
        var failures = new List<string>();

        if (options.AccessTokenLifetimeSeconds <= 0)
        {
            failures.Add("AccessTokenLifetimeSeconds must be greater than 0.");
        }

        if (options.RefreshTokenLifetimeSeconds <= 0)
        {
            failures.Add("RefreshTokenLifetimeSeconds must be greater than 0.");
        }

        if (options.AuthorizationCodeLifetimeSeconds <= 0)
        {
            failures.Add("AuthorizationCodeLifetimeSeconds must be greater than 0.");
        }

        if (options.TokenPruneIntervalSeconds <= 0)
        {
            failures.Add("TokenPruneIntervalSeconds must be greater than 0.");
        }
        else if (options.TokenPruneIntervalSeconds > MaxTokenPruneIntervalSeconds)
        {
            // The prune pass waits on a timer, and a longer wait is refused by the timer on every pass
            // rather than once: the start is stopped instead of a service that never prunes.
            failures.Add($"TokenPruneIntervalSeconds must not exceed {MaxTokenPruneIntervalSeconds}.");
        }

        if (options.TokenPruneThresholdSeconds <= 0)
        {
            failures.Add("TokenPruneThresholdSeconds must be greater than 0.");
        }

        // Issuer URI validation (if specified — must be a valid absolute URI)
        if (!string.IsNullOrEmpty(options.Issuer)
            && !Uri.TryCreate(options.Issuer, UriKind.Absolute, out _))
        {
            failures.Add(
                $"Issuer '{options.Issuer}' is not a valid absolute URI. "
                + "Specify a correct URI (for example, https://auth.example.com) or leave it empty for auto-detection.");
        }

        ValidateTrustedBackchannelNetworks(options, failures);

        // Fail-fast validation of the signing certificate Base64: a configuration error is diagnosed
        // at application startup rather than at runtime on the first token request (FormatException).
        if (!string.IsNullOrEmpty(options.SigningCertificateBase64)
            && !IsValidBase64(options.SigningCertificateBase64))
        {
            failures.Add(
                "Veriqa:OpenIddict:Server:SigningCertificateBase64 contains invalid Base64. "
                + "Make sure the value is a correct Base64 string (PFX/PKCS12).");
        }

        // Fail-fast validation of the encryption certificate Base64
        if (!string.IsNullOrEmpty(options.EncryptionCertificateBase64)
            && !IsValidBase64(options.EncryptionCertificateBase64))
        {
            failures.Add(
                "Veriqa:OpenIddict:Server:EncryptionCertificateBase64 contains invalid Base64. "
                + "Make sure the value is a correct Base64 string (PFX/PKCS12).");
        }

        if (failures.Count > 0)
        {
            return ValidateOptionsResult.Fail(failures);
        }

        return ValidateOptionsResult.Success;
    }

    /// <summary>
    /// Validates the trusted back-channel networks (SPEC-002 §12.1). Nothing is checked while the list is
    /// empty: the mode is off and the transport stays HTTPS-only. Otherwise every entry has to be a network
    /// in CIDR notation — the registration skips an entry it cannot parse, so the start is stopped here,
    /// with the value and the address — and the Issuer has to be an absolute https URL: discovery states
    /// the browser endpoint from it, and the browser endpoints accept HTTPS only.
    /// </summary>
    /// <param name="options">Options instance to validate.</param>
    /// <param name="failures">Collected failures.</param>
    private static void ValidateTrustedBackchannelNetworks(OidcServerOptions options, List<string> failures)
    {
        if (options.TrustedBackchannelNetworks.Count is 0)
        {
            return;
        }

        foreach (var network in options.TrustedBackchannelNetworks)
        {
            if (!IPNetwork.TryParse(network, out _))
            {
                failures.Add(
                    $"{TrustedBackchannelNetworksAddress} contains '{network}', which is not a network in CIDR "
                    + "notation. Specify a network address with a prefix length (for example, 172.30.0.0/24 or fd00::/8).");
            }
        }

        if (string.IsNullOrEmpty(options.Issuer))
        {
            failures.Add(
                $"{TrustedBackchannelNetworksAddress} is set, so {IssuerAddress} must be set as well: discovery "
                + "states the issuer and the authorization endpoint from it. Specify the public https URL of the "
                + "server (for example, https://auth.example.com) or clear the list of networks.");
        }
        else if (Uri.TryCreate(options.Issuer, UriKind.Absolute, out var issuer)
                 && !string.Equals(issuer.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                $"{IssuerAddress} '{options.Issuer}' must be an https URL while {TrustedBackchannelNetworksAddress} "
                + "is set: the authorization endpoint discovery states from it accepts HTTPS only.");
        }
    }

    /// <summary>
    /// Checks whether the string is valid Base64 (without allocating a byte array).
    /// </summary>
    /// <param name="value">String to check.</param>
    /// <returns><c>true</c> — the string is valid Base64.</returns>
    private static bool IsValidBase64(string value)
    {
        // Convert.TryFromBase64String requires Span<byte> — use stackalloc for small strings,
        // otherwise a temporary array (Base64 check is not a hot path, runs once at startup).
        var maxBytes = (value.Length / 4) * 3 + 3;
        Span<byte> buffer = maxBytes <= 1024
            ? stackalloc byte[maxBytes]
            : new byte[maxBytes];

        return Convert.TryFromBase64String(value, buffer, out _);
    }
}
