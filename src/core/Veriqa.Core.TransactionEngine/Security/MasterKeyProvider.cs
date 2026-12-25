// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Configuration;

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// The master key of the installation, the keys derived from it and the algorithm of the <c>sub</c>
/// calculation (SPEC-046 R10, L30, C22). The only reader of the two settings: each value is taken once,
/// on the first use, so a configuration reload does not change the keys of a running host. The master
/// key itself is never handed out.
/// </summary>
internal sealed class MasterKeyProvider
{
    /// <summary>
    /// Shortest master key accepted, in bytes after decoding (SPEC-046 C22).
    /// </summary>
    public const int MinimumKeyLength = 32;

    /// <summary>
    /// Length of the label of the master key, in bytes before the hex encoding. A permanent format:
    /// labels are stored and compared across releases.
    /// </summary>
    private const int KeyLabelLength = 16;

    /// <summary>
    /// Decoded master key; null — none is set. The reading happens once for a refused value too: every
    /// consumer then gets the same exception.
    /// </summary>
    private readonly Lazy<byte[]?> _masterKey;

    /// <summary>
    /// Label of the master key; null — none is set.
    /// </summary>
    private readonly Lazy<string?> _keyLabel;

    /// <summary>
    /// Algorithm of the <c>sub</c> calculation.
    /// </summary>
    private readonly Lazy<SubjectHashAlgorithm> _subjectAlgorithm;

    /// <summary>
    /// Creates the provider. The settings are not read here but on the first use.
    /// </summary>
    /// <param name="configuration">Application configuration the engine was registered with.</param>
    public MasterKeyProvider(IConfiguration configuration)
    {
        _masterKey = new Lazy<byte[]?>(() => ReadMasterKey(configuration));
        _keyLabel = new Lazy<string?>(DeriveKeyLabel);
        _subjectAlgorithm = new Lazy<SubjectHashAlgorithm>(() => ReadSubjectAlgorithm(configuration));
    }

    /// <summary>
    /// Whether a master key is set.
    /// </summary>
    /// <exception cref="InvalidOperationException">The value of the setting is not a usable key.</exception>
    public bool IsConfigured => _masterKey.Value is not null;

    /// <summary>
    /// Label of the master key (SPEC-046 C51): 32 lower-case hexadecimal characters that tell one key
    /// from another and do not disclose it; null — no master key is set. It does not depend on
    /// <see cref="SubjectAlgorithm"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The value of the setting is not a usable key.</exception>
    public string? KeyLabel => _keyLabel.Value;

    /// <summary>
    /// Algorithm of the built-in <c>sub</c> calculation (SPEC-046 C22).
    /// </summary>
    /// <exception cref="InvalidOperationException">The value of the setting names no algorithm.</exception>
    public SubjectHashAlgorithm SubjectAlgorithm => _subjectAlgorithm.Value;

    /// <summary>
    /// Derives the key of one purpose: HKDF-SHA-256 over the master key with an empty salt and the
    /// UTF-8 name of the purpose as the info. The derivation is a permanent format: stored values
    /// depend on it, so it does not change between releases.
    /// </summary>
    /// <param name="purpose">Name of the purpose, one of <see cref="MasterKeyPurposes"/>.</param>
    /// <param name="destination">Buffer the key fills whole.</param>
    /// <returns>false — no master key is set, and the buffer is left untouched.</returns>
    /// <exception cref="ArgumentException">The name or the buffer is empty.</exception>
    /// <exception cref="InvalidOperationException">The value of the setting is not a usable key.</exception>
    public bool TryDeriveKey(string purpose, Span<byte> destination)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);

        if (destination.IsEmpty)
        {
            throw new ArgumentException("The buffer of a derived key must not be empty.", nameof(destination));
        }

        if (_masterKey.Value is not { } masterKey)
        {
            return false;
        }

        HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm: masterKey,
            output: destination,
            salt: ReadOnlySpan<byte>.Empty,
            info: Encoding.UTF8.GetBytes(purpose));

        return true;
    }

    /// <summary>
    /// Derives the label of the master key under a purpose of its own.
    /// </summary>
    /// <returns>Label of the master key; null — none is set.</returns>
    private string? DeriveKeyLabel()
    {
        Span<byte> label = stackalloc byte[KeyLabelLength];

        return TryDeriveKey(MasterKeyPurposes.KeyLabel, label)
            ? Convert.ToHexStringLower(label)
            : null;
    }

    /// <summary>
    /// Reads the algorithm in the spellings its key admits. The start of a host refuses any other value by
    /// the domain of the key; the exception here keeps the shipped algorithm from replacing such a value
    /// when the provider is asked before that check has run.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>Algorithm stated, or the shipped one when none is.</returns>
    /// <exception cref="InvalidOperationException">The value of the setting names no algorithm.</exception>
    private static SubjectHashAlgorithm ReadSubjectAlgorithm(IConfiguration configuration)
    {
        var stated = configuration[SecurityConfigKeys.SubjectAlgorithmAddress];
        if (stated is null)
        {
            return SecurityConfigKeys.DefaultSubjectAlgorithm;
        }

        return ConfigEnumTokens.TryParse<SubjectHashAlgorithm>(stated, out var algorithm)
            ? algorithm
            : throw new InvalidOperationException(
                "The setting of the 'sub' algorithm names no supported algorithm. "
                + $"State a correct value at {SecurityConfigKeys.SubjectAlgorithmCorrectAt}.");
    }

    /// <summary>
    /// Reads and checks the master key. A blank value is the same as an absent one. The messages name the
    /// address and the reason and never the value.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>Decoded master key; null — none is set.</returns>
    /// <exception cref="InvalidOperationException">The value of the setting is not a usable key.</exception>
    private static byte[]? ReadMasterKey(IConfiguration configuration)
    {
        var encoded = configuration[SecurityConfigKeys.MasterKeyAddress];
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return null;
        }

        // Base64 is never shorter than what it encodes, so a buffer of the length of the text always fits.
        var buffer = new byte[encoded.Length];
        if (!Convert.TryFromBase64String(encoded, buffer, out var length))
        {
            throw new InvalidOperationException(
                $"The master key at '{SecurityConfigKeys.MasterKeyAddress}' is not valid base64. "
                + $"Set it to at least {MinimumKeyLength} random bytes in base64.");
        }

        if (length < MinimumKeyLength)
        {
            throw new InvalidOperationException(
                $"The master key at '{SecurityConfigKeys.MasterKeyAddress}' is too short: {length} bytes after "
                + $"decoding. Set it to at least {MinimumKeyLength} random bytes in base64.");
        }

        return buffer[..length];
    }
}
