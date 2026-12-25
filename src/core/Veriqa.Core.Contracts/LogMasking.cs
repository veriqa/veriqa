// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;

namespace Veriqa.Core.Contracts;

/// <summary>
/// Masking of identifiers written to logs. A channel adapter must not put a raw
/// channel_user_id, phone number, e-mail address or display name into a log record above
/// the Debug level (SPEC-003 §18.3, CA-121); this helper is what it writes instead.
/// </summary>
/// <remarks>
/// The fingerprint is always keyed (SPEC-046 C28): identifiers are short and enumerable, and a plain
/// hash of one is found by brute force by whoever holds the log. The host of the Veriqa core passes
/// the key at its start (<see cref="UseFingerprintKey"/>), so the fingerprints of one identifier match
/// between restarts and between instances configured with the same master key. Where nobody passes a
/// key — no master key is set, or the adapter runs in a process of its own — a random key of the
/// process is used: the records of one user still match within the process, and only there.
/// </remarks>
public static class LogMasking
{
    /// <summary>
    /// Number of leading HMAC bytes the fingerprint is built from — 8 bytes, hex-encoded into
    /// the 16 characters the log carries.
    /// </summary>
    private const int FingerprintByteLength = 8;

    /// <summary>
    /// Shortest key accepted, in bytes, and the length of the random key of the process.
    /// </summary>
    private const int MinimumKeyLength = HMACSHA256.HashSizeInBytes;

    /// <summary>
    /// Key in effect: random until a key is passed. The array is never written after it is published
    /// here, and the field is volatile, so a concurrent reader sees a whole key — the old or the new one.
    /// </summary>
    private static volatile byte[] _fingerprintKey = RandomNumberGenerator.GetBytes(MinimumKeyLength);

    /// <summary>
    /// Computes the fingerprint of an identifier for logging: the first 8 bytes of its HMAC-SHA256
    /// under the key in effect, hex-encoded (16 characters).
    /// Records of the same identifier share a fingerprint while the key is the same, so an operator
    /// can still stitch together the steps of a single sign-in.
    /// </summary>
    /// <remarks>
    /// The value is hashed exactly as it is given: the helper does not trim it and does not change
    /// its case. Normalization belongs to the caller, which knows what its identifier is — two
    /// callers normalizing differently would otherwise give one value two fingerprints.
    /// </remarks>
    /// <param name="value">Identifier to mask. Never written to the log itself.</param>
    /// <returns>16 hex characters; an empty string for a null or empty input.</returns>
    public static string Fingerprint(string? value)
    {
        // An absent value is not an error here: a log call must not fail because the identifier
        // it was going to mask turned out to be missing.
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var hashBytes = HMACSHA256.HashData(_fingerprintKey, Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hashBytes.AsSpan(0, FingerprintByteLength));
    }

    /// <summary>
    /// Sets the key of the fingerprints for the whole process. The host of the Veriqa core calls it at
    /// its start; an adapter does not need to. A repeated call replaces the key, and the fingerprints
    /// computed after it no longer match the earlier ones.
    /// </summary>
    /// <param name="key">Key of at least 32 bytes. It is copied, so the caller may reuse its buffer.</param>
    /// <exception cref="ArgumentException">The key is shorter than 32 bytes.</exception>
    public static void UseFingerprintKey(ReadOnlySpan<byte> key)
    {
        if (key.Length < MinimumKeyLength)
        {
            throw new ArgumentException(
                $"The key of the log fingerprints must be at least {MinimumKeyLength} bytes long.",
                nameof(key));
        }

        _fingerprintKey = key.ToArray();
    }
}
