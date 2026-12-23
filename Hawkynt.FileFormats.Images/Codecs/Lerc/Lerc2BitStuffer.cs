using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// Reads the bit-stuffed unsigned integer arrays LERC2 uses for quantized micro-block values and for
/// Huffman code lengths, either packed directly or as indexes into a small lookup table.
/// </summary>
/// <remarks>
/// Converted from Esri's LERC library (Lerc2.cpp, BitStuffer2.cpp, Huffman.cpp, BitMask.cpp, RLE.cpp),
/// Apache License 2.0. Blobs before version 3 pack the bits from the most significant end of each
/// 32-bit word and shift the partial last word into place; from version 3 on the bits fill each word
/// from the least significant end. Both layouts are still found in files, so both are kept.
/// </remarks>
internal sealed class Lerc2BitStuffer {
  private uint[] _words = new uint[64];
  private readonly List<uint> _lut = [];

  /// <summary>
  /// Decodes one stuffed array into <paramref name="values"/>.
  /// </summary>
  /// <remarks>
  /// A plain array with zero bits per element leaves <paramref name="values"/> exactly as it was,
  /// including its count, because the reference decoder reuses its buffer the same way and the
  /// tile reader's all-valid test depends on that count.
  /// </remarks>
  /// <param name="source">The blob bytes.</param>
  /// <param name="pos">Read position, advanced past the array.</param>
  /// <param name="values">Receives the decoded values.</param>
  /// <param name="maxElementCount">The most elements the caller can place.</param>
  /// <param name="lerc2Version">Version of the blob, selecting the bit order.</param>
  public void Decode(ReadOnlySpan<byte> source, ref int pos, List<uint> values, int maxElementCount, int lerc2Version) {
    if (source.Length - pos < 1)
      throw _Truncated();

    var numBitsByte = source[pos++];
    var bits67 = numBitsByte >> 6;
    var countBytes = bits67 == 0 ? 4 : 3 - bits67;
    var useLut = (numBitsByte & (1 << 5)) != 0;
    var numBits = numBitsByte & 31;

    var numElements = _DecodeUInt(source, ref pos, countBytes);
    if (numElements > (uint)maxElementCount)
      throw new InvalidDataException("LERC2 bit-stuffed array is larger than its block.");

    if (!useLut) {
      if (numBits > 0)
        this._BitUnStuff(source, ref pos, values, numElements, numBits, lerc2Version);

      return;
    }

    if (numBits == 0 || source.Length - pos < 1)
      throw new InvalidDataException("Invalid LERC2 lookup-table array.");

    // The table is stored without its implicit leading zero entry.
    var lutCount = source[pos++] - 1;
    if (lutCount <= 0)
      throw new InvalidDataException("Invalid LERC2 lookup-table size.");

    this._BitUnStuff(source, ref pos, this._lut, (uint)lutCount, numBits, lerc2Version);

    var indexBits = 0;
    while (lutCount >> indexBits != 0)
      ++indexBits;

    this._BitUnStuff(source, ref pos, values, numElements, indexBits, lerc2Version);

    var lut = CollectionsMarshal.AsSpan(this._lut);
    var span = CollectionsMarshal.AsSpan(values);
    for (var i = 0; i < (int)numElements; ++i) {
      var index = span[i];
      if (index > (uint)lutCount)
        throw new InvalidDataException("LERC2 lookup-table index out of range.");

      span[i] = index == 0 ? 0 : lut[(int)index - 1];
    }
  }

  private static uint _DecodeUInt(ReadOnlySpan<byte> source, ref int pos, int byteCount) {
    if (byteCount <= 0 || source.Length - pos < byteCount)
      throw _Truncated();

    uint value = byteCount switch {
      1 => source[pos],
      2 => BinaryPrimitives.ReadUInt16LittleEndian(source[pos..]),
      4 => BinaryPrimitives.ReadUInt32LittleEndian(source[pos..]),
      _ => throw new InvalidDataException("Invalid LERC2 element count size."),
    };
    pos += byteCount;
    return value;
  }

  /// <summary>Bytes of the last 32-bit word that the packed bits do not reach and the encoder omits.</summary>
  private static int _NumTailBytesNotNeeded(uint numElements, int numBits) {
    var numBitsTail = (int)(((ulong)numElements * (ulong)numBits) & 31);
    var numBytesTail = (numBitsTail + 7) >> 3;
    return numBytesTail > 0 ? 4 - numBytesTail : 0;
  }

  private void _BitUnStuff(ReadOnlySpan<byte> source, ref int pos, List<uint> values, uint numElements, int numBits, int lerc2Version) {
    if (numElements == 0 || numBits <= 0 || numBits >= 32)
      throw new InvalidDataException("Invalid LERC2 bit-stuffing parameters.");

    // Callers bound numElements by a block size or a byte count, so this cannot overflow an int.
    var numUInts = (int)(((ulong)numElements * (ulong)numBits + 31) / 32);
    var tailBytesNotNeeded = _NumTailBytesNotNeeded(numElements, numBits);
    var numBytesUsed = numUInts * 4 - tailBytesNotNeeded;
    if (source.Length - pos < numBytesUsed)
      throw _Truncated();

    if (this._words.Length < numUInts)
      this._words = new uint[Math.Max(numUInts, this._words.Length * 2)];

    var words = this._words.AsSpan(0, numUInts);
    words[^1] = 0;
    source.Slice(pos, numBytesUsed).CopyTo(MemoryMarshal.AsBytes(words));
    if (!BitConverter.IsLittleEndian)
      BinaryPrimitives.ReverseEndianness(words, words);

    CollectionsMarshal.SetCount(values, (int)numElements);
    var output = CollectionsMarshal.AsSpan(values);

    if (lerc2Version >= 3)
      _UnStuffLsbFirst(words, output, numBits);
    else {
      // The old layout reads the partial last word from its top bytes.
      for (var k = tailBytesNotNeeded; k > 0; --k)
        words[^1] <<= 8;

      _UnStuffMsbFirst(words, output, numBits);
    }

    pos += numBytesUsed;
  }

  private static void _UnStuffLsbFirst(ReadOnlySpan<uint> words, Span<uint> output, int numBits) {
    var wordIndex = 0;
    var bitPos = 0;
    var nb = 32 - numBits;

    for (var i = 0; i < output.Length; ++i) {
      if (nb - bitPos >= 0) {
        output[i] = (words[wordIndex] << (nb - bitPos)) >> nb;
        bitPos += numBits;
        if (bitPos == 32) {
          ++wordIndex;
          bitPos = 0;
        }
      } else {
        var low = words[wordIndex++] >> bitPos;
        output[i] = low | ((words[wordIndex] << (64 - numBits - bitPos)) >> nb);
        bitPos -= nb;
      }
    }
  }

  private static void _UnStuffMsbFirst(ReadOnlySpan<uint> words, Span<uint> output, int numBits) {
    var wordIndex = 0;
    var bitPos = 0;

    for (var i = 0; i < output.Length; ++i) {
      if (32 - bitPos >= numBits) {
        output[i] = (words[wordIndex] << bitPos) >> (32 - numBits);
        bitPos += numBits;
        if (bitPos == 32) {
          bitPos = 0;
          ++wordIndex;
        }
      } else {
        var high = (words[wordIndex++] << bitPos) >> (32 - numBits);
        bitPos -= 32 - numBits;
        output[i] = high | (words[wordIndex] >> (32 - bitPos));
      }
    }
  }

  private static InvalidDataException _Truncated() => new("Truncated LERC2 bit-stuffed array.");
}
