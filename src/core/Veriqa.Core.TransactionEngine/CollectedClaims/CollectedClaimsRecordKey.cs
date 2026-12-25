// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace Veriqa.Core.TransactionEngine.CollectedClaims;

/// <summary>
/// The protected form of the key a collected claims store keeps a record under (SPEC-046 R14): instead of
/// <c>channel_type:channel_user_id</c> the store gets <c>pk1.&lt;key label&gt;.&lt;record key&gt;</c> — the label
/// of the master key the record key was computed under and the record key of the user (SPEC-046 C24).
/// </summary>
/// <remarks>
/// The form is read off the string itself: <c>channel_type:channel_user_id</c> always contains a colon, and the
/// protected form never does. Exactly three parts separated by dots — the version <c>pk1</c>, 32 lower-case
/// hexadecimal characters of the label, 43 base64url characters of the record key — 80 characters in all.
/// A permanent format: the records of every store implementation are kept under it.
/// </remarks>
internal static class CollectedClaimsRecordKey
{
    /// <summary>
    /// The first part of the protected form, the version of the format.
    /// </summary>
    private const string Version = "pk1";

    /// <summary>
    /// Separator of the parts.
    /// </summary>
    private const char Separator = '.';

    /// <summary>
    /// Length of the label of the master key: 16 bytes, hex-encoded.
    /// </summary>
    private const int KeyLabelLength = 32;

    /// <summary>
    /// Length of the record key of a user: an HMAC-SHA-256 in base64url without padding.
    /// </summary>
    private const int RecordKeyLength = 43;

    /// <summary>
    /// Position of the label in the protected form: after the version and its separator.
    /// </summary>
    private const int KeyLabelStart = 4;

    /// <summary>
    /// Position of the record key in the protected form.
    /// </summary>
    private const int RecordKeyStart = KeyLabelStart + KeyLabelLength + 1;

    /// <summary>
    /// Length of the protected form.
    /// </summary>
    private const int Length = RecordKeyStart + RecordKeyLength;

    /// <summary>
    /// Characters of the label.
    /// </summary>
    private static readonly SearchValues<char> KeyLabelCharacters = SearchValues.Create("0123456789abcdef");

    /// <summary>
    /// Characters of the record key — the base64url alphabet.
    /// </summary>
    private static readonly SearchValues<char> RecordKeyCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    /// <summary>
    /// Writes the protected form of a key.
    /// </summary>
    /// <param name="keyLabel">Label of the master key the record key was computed under.</param>
    /// <param name="recordKey">Record key of the user.</param>
    /// <returns>The protected form, 80 characters.</returns>
    /// <exception cref="ArgumentException">The label or the record key is not of its form.</exception>
    public static string Format(string keyLabel, string recordKey)
    {
        ArgumentNullException.ThrowIfNull(keyLabel);
        ArgumentNullException.ThrowIfNull(recordKey);

        if (!IsKeyLabel(keyLabel))
        {
            throw new ArgumentException(
                $"The label of the master key must be {KeyLabelLength} lower-case hexadecimal characters.",
                nameof(keyLabel));
        }

        if (!IsRecordKey(recordKey))
        {
            throw new ArgumentException(
                $"The record key of a user must be {RecordKeyLength} base64url characters.",
                nameof(recordKey));
        }

        return $"{Version}{Separator}{keyLabel}{Separator}{recordKey}";
    }

    /// <summary>
    /// Reads a key a store keeps a record under.
    /// </summary>
    /// <param name="storedKey">The key as the store keeps it.</param>
    /// <param name="keyLabel">Label of the master key; set when the key is of the protected form.</param>
    /// <param name="recordKey">Record key of the user; set when the key is of the protected form.</param>
    /// <returns><see langword="true"/> — the key is of the protected form.</returns>
    public static bool TryParse(
        string storedKey,
        [NotNullWhen(true)] out string? keyLabel,
        [NotNullWhen(true)] out string? recordKey)
    {
        ArgumentNullException.ThrowIfNull(storedKey);

        keyLabel = null;
        recordKey = null;

        if (storedKey.Length != Length
            || !storedKey.StartsWith(Version, StringComparison.Ordinal)
            || storedKey[KeyLabelStart - 1] != Separator
            || storedKey[RecordKeyStart - 1] != Separator)
        {
            return false;
        }

        var label = storedKey.AsSpan(KeyLabelStart, KeyLabelLength);
        var key = storedKey.AsSpan(RecordKeyStart, RecordKeyLength);

        if (!IsKeyLabel(label) || !IsRecordKey(key))
        {
            return false;
        }

        keyLabel = label.ToString();
        recordKey = key.ToString();

        return true;
    }

    /// <summary>
    /// Whether a text is a label of the master key.
    /// </summary>
    /// <param name="text">Text to check.</param>
    /// <returns><see langword="true"/> — 32 lower-case hexadecimal characters.</returns>
    private static bool IsKeyLabel(ReadOnlySpan<char> text) =>
        text.Length == KeyLabelLength && !text.ContainsAnyExcept(KeyLabelCharacters);

    /// <summary>
    /// Whether a text is a record key of a user.
    /// </summary>
    /// <param name="text">Text to check.</param>
    /// <returns><see langword="true"/> — 43 base64url characters.</returns>
    private static bool IsRecordKey(ReadOnlySpan<char> text) =>
        text.Length == RecordKeyLength && !text.ContainsAnyExcept(RecordKeyCharacters);
}
