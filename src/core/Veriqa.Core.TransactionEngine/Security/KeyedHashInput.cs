// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// Input of a keyed hash made of several parts. A text part is written as the length of its UTF-8 bytes
/// (4 bytes, big-endian) followed by those bytes, so one sequence of parts never reads as another:
/// <c>("ab", "c")</c> and <c>("a", "bc")</c> give different bytes. A permanent format: stored and issued
/// values depend on it, so it does not change between releases.
/// </summary>
internal sealed class KeyedHashInput
{
    /// <summary>
    /// UTF-8 that refuses a text it cannot write — one with an unpaired surrogate — instead of writing
    /// the replacement character, which would give two different texts the same bytes.
    /// </summary>
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Parts written so far.
    /// </summary>
    private readonly ArrayBufferWriter<byte> _buffer = new();

    /// <summary>
    /// Bytes of the parts written so far.
    /// </summary>
    public ReadOnlySpan<byte> Bytes => _buffer.WrittenSpan;

    /// <summary>
    /// Writes a text part: its length, then its bytes.
    /// </summary>
    /// <param name="text">Text of the part; may be empty.</param>
    /// <returns>The same input.</returns>
    /// <exception cref="EncoderFallbackException">The text has an unpaired surrogate.</exception>
    public KeyedHashInput Append(string text)
    {
        var length = StrictUtf8.GetByteCount(text);
        var destination = _buffer.GetSpan(sizeof(int) + length);

        BinaryPrimitives.WriteInt32BigEndian(destination, length);
        StrictUtf8.GetBytes(text, destination[sizeof(int)..]);
        _buffer.Advance(sizeof(int) + length);

        return this;
    }

    /// <summary>
    /// Writes a part that is always one byte, without a length.
    /// </summary>
    /// <param name="value">The byte.</param>
    /// <returns>The same input.</returns>
    public KeyedHashInput Append(byte value)
    {
        _buffer.GetSpan(sizeof(byte))[0] = value;
        _buffer.Advance(sizeof(byte));

        return this;
    }
}
