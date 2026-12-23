using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// Canonical Huffman decoder shared by the 8-bit lossless modes of LERC2 and by the byte planes of
/// the lossless floating-point mode.
/// </summary>
/// <remarks>
/// Converted from Esri's LERC library (Lerc2.cpp, BitStuffer2.cpp, Huffman.cpp, BitMask.cpp, RLE.cpp),
/// Apache License 2.0. Codes up to <see cref="MaxNumBitsLut"/> bits resolve with one table lookup;
/// longer ones walk a small tree after skipping the leading zero bits every long canonical code
/// shares. Bits are read from the most significant end of little-endian 32-bit words.
/// </remarks>
internal sealed class Lerc2Huffman {
  /// <summary>Largest code table the format allows.</summary>
  private const int MaxHistoSize = 1 << 15;

  /// <summary>Width of the direct decode table; longer codes fall back to the tree.</summary>
  private const int MaxNumBitsLut = 12;

  private ushort[] _codeLengths = [];
  private uint[] _codes = [];
  private short[] _lutLength = [];
  private short[] _lutValue = [];
  private int _numBitsToSkipInTree;

  // The tree as parallel arrays; index 0 is the root, -1 marks a missing child.
  private readonly List<int> _child0 = [];
  private readonly List<int> _child1 = [];
  private readonly List<short> _nodeValue = [];

  /// <summary>Reads the code-length header and the bit-stuffed codes that follow it.</summary>
  /// <param name="source">The blob bytes.</param>
  /// <param name="pos">Read position, advanced past the table.</param>
  /// <param name="lerc2Version">Blob version, which selects the bit order of the length array.</param>
  public void ReadCodeTable(ReadOnlySpan<byte> source, ref int pos, int lerc2Version) {
    if (source.Length - pos < 16)
      throw _Truncated();

    var version = BinaryPrimitives.ReadInt32LittleEndian(source[pos..]);
    var size = BinaryPrimitives.ReadInt32LittleEndian(source[(pos + 4)..]);
    var i0 = BinaryPrimitives.ReadInt32LittleEndian(source[(pos + 8)..]);
    var i1 = BinaryPrimitives.ReadInt32LittleEndian(source[(pos + 12)..]);
    pos += 16;

    if (version < 2)
      throw new InvalidDataException("Unsupported LERC2 Huffman table version.");

    if (i0 >= i1 || i0 < 0 || size < 0 || size > MaxHistoSize)
      throw new InvalidDataException("Invalid LERC2 Huffman table range.");

    if (_GetIndexWrapAround(i0, size) >= size || _GetIndexWrapAround(i1 - 1, size) >= size)
      throw new InvalidDataException("Invalid LERC2 Huffman table range.");

    // The range check above bounds i1 - i0 by twice the table size.
    var count = i1 - i0;
    var lengths = new List<uint>(count);
    CollectionsMarshal.SetCount(lengths, count);
    CollectionsMarshal.AsSpan(lengths).Clear();
    new Lerc2BitStuffer().Decode(source, ref pos, lengths, count, lerc2Version);
    if (lengths.Count != count)
      throw new InvalidDataException("LERC2 Huffman code length count mismatch.");

    this._codeLengths = new ushort[size];
    this._codes = new uint[size];
    for (var i = i0; i < i1; ++i)
      this._codeLengths[_GetIndexWrapAround(i, size)] = (ushort)lengths[i - i0];

    this._BitUnStuffCodes(source, ref pos, i0, i1);
  }

  /// <summary>
  /// Builds the decode table and, for codes longer than it, the fallback tree.
  /// </summary>
  /// <returns>The number of bits the decode table is indexed with.</returns>
  public int BuildTreeFromCodes() {
    this._GetRange(out var i0, out var i1, out var maxLength);

    var size = this._codeLengths.Length;
    var minNumZeroBits = 32;
    var needTree = maxLength > MaxNumBitsLut;
    var numBitsLut = Math.Min(maxLength, MaxNumBitsLut);
    var sizeLut = 1 << numBitsLut;

    this._lutLength = new short[sizeLut];
    this._lutValue = new short[sizeLut];
    this._lutLength.AsSpan().Fill(-1);
    this._lutValue.AsSpan().Fill(-1);

    for (var i = i0; i < i1; ++i) {
      var k = _GetIndexWrapAround(i, size);
      int length = this._codeLengths[k];
      if (length == 0)
        continue;

      var code = this._codes[k];
      if (length <= numBitsLut) {
        code <<= numBitsLut - length;
        var numEntries = 1u << (numBitsLut - length);
        for (var j = 0u; j < numEntries; ++j) {
          this._lutLength[code | j] = (short)length;
          this._lutValue[code | j] = (short)k;
        }
      } else {
        // Long canonical codes start with zeros; count how many all of them share.
        var shift = 1;
        while ((code >>= 1) != 0)
          ++shift;

        minNumZeroBits = Math.Min(minNumZeroBits, length - shift);
      }
    }

    this._numBitsToSkipInTree = needTree ? minNumZeroBits : 0;
    this._child0.Clear();
    this._child1.Clear();
    this._nodeValue.Clear();
    if (!needTree)
      return numBitsLut;

    this._NewNode();
    for (var i = i0; i < i1; ++i) {
      var k = _GetIndexWrapAround(i, size);
      int length = this._codeLengths[k];
      if (length <= numBitsLut)
        continue;

      var code = this._codes[k];
      var node = 0;
      var j = length - this._numBitsToSkipInTree;
      while (--j >= 0) {
        if ((code & (1u << j)) != 0) {
          if (this._child1[node] < 0)
            this._child1[node] = this._NewNode();

          node = this._child1[node];
        } else {
          if (this._child0[node] < 0)
            this._child0[node] = this._NewNode();

          node = this._child0[node];
        }

        if (j == 0)
          this._nodeValue[node] = (short)k;
      }
    }

    return numBitsLut;
  }

  /// <summary>Decodes one symbol.</summary>
  /// <param name="source">The bit stream; its end is the end of the readable data.</param>
  /// <param name="pos">Byte position of the current 32-bit word.</param>
  /// <param name="bitPos">Bit position inside the current word, counted from its top.</param>
  /// <param name="numBitsLut">The value returned by <see cref="BuildTreeFromCodes"/>.</param>
  public int DecodeOneValue(ReadOnlySpan<byte> source, ref int pos, ref int bitPos, int numBitsLut) {
    if (bitPos < 0 || bitPos >= 32 || source.Length - pos < 4)
      throw _Truncated();

    var temp = BinaryPrimitives.ReadUInt32LittleEndian(source[pos..]);
    var lutIndex = (int)((temp << bitPos) >> (32 - numBitsLut));
    if (32 - bitPos < numBitsLut) {
      if (source.Length - pos < 8)
        throw _Truncated();

      temp = BinaryPrimitives.ReadUInt32LittleEndian(source[(pos + 4)..]);
      lutIndex |= (int)(temp >> (64 - bitPos - numBitsLut));
    }

    var lutLength = this._lutLength[lutIndex];
    if (lutLength >= 0) {
      bitPos += lutLength;
      if (bitPos >= 32) {
        bitPos -= 32;
        pos += 4;
      }

      return this._lutValue[lutIndex];
    }

    if (this._nodeValue.Count == 0)
      throw new InvalidDataException("Invalid LERC2 Huffman code.");

    bitPos += this._numBitsToSkipInTree;
    if (bitPos >= 32) {
      bitPos -= 32;
      pos += 4;
    }

    var node = 0;
    var value = -1;
    while (value < 0 && source.Length - pos >= 4) {
      temp = BinaryPrimitives.ReadUInt32LittleEndian(source[pos..]);
      var bit = (temp << bitPos) >> 31;
      ++bitPos;
      if (bitPos == 32) {
        bitPos = 0;
        pos += 4;
      }

      node = bit != 0 ? this._child1[node] : this._child0[node];
      if (node < 0)
        throw new InvalidDataException("Invalid LERC2 Huffman code.");

      if (this._nodeValue[node] >= 0)
        value = this._nodeValue[node];
    }

    if (value < 0)
      throw _Truncated();

    return value;
  }

  private int _NewNode() {
    this._child0.Add(-1);
    this._child1.Add(-1);
    this._nodeValue.Add(-1);
    return this._nodeValue.Count - 1;
  }

  private static int _GetIndexWrapAround(int i, int size) => i - (i < size ? 0 : size);

  /// <summary>
  /// Finds the stretch of the table holding all non-zero lengths, wrapping around the end when the
  /// symbols cluster near zero (as signed deltas do).
  /// </summary>
  private void _GetRange(out int i0, out int i1, out int maxCodeLength) {
    var lengths = this._codeLengths;
    var size = lengths.Length;
    if (size == 0 || size >= MaxHistoSize)
      throw new InvalidDataException("Invalid LERC2 Huffman table size.");

    var i = 0;
    while (i < size && lengths[i] == 0)
      ++i;

    i0 = i;
    i = size - 1;
    while (i >= 0 && lengths[i] == 0)
      --i;

    i1 = i + 1;
    if (i1 <= i0)
      throw new InvalidDataException("Empty LERC2 Huffman table.");

    var gapStart = 0;
    var gapLength = 0;
    var j = 0;
    while (j < size) {
      while (j < size && lengths[j] > 0)
        ++j;

      var k0 = j;
      while (j < size && lengths[j] == 0)
        ++j;

      if (j - k0 > gapLength) {
        gapStart = k0;
        gapLength = j - k0;
      }
    }

    if (size - gapLength < i1 - i0) {
      i0 = gapStart + gapLength;
      i1 = gapStart + size;
    }

    if (i1 <= i0)
      throw new InvalidDataException("Empty LERC2 Huffman table.");

    var maxLength = 0;
    for (i = i0; i < i1; ++i)
      maxLength = Math.Max(maxLength, (int)lengths[_GetIndexWrapAround(i, size)]);

    if (maxLength <= 0 || maxLength > 32)
      throw new InvalidDataException("Invalid LERC2 Huffman code length.");

    maxCodeLength = maxLength;
  }

  private void _BitUnStuffCodes(ReadOnlySpan<byte> source, ref int pos, int i0, int i1) {
    var size = this._codeLengths.Length;
    var bitPos = 0;

    for (var i = i0; i < i1; ++i) {
      var k = _GetIndexWrapAround(i, size);
      int length = this._codeLengths[k];
      if (length == 0)
        continue;

      if (source.Length - pos < 4 || length > 32)
        throw _Truncated();

      var temp = BinaryPrimitives.ReadUInt32LittleEndian(source[pos..]);
      this._codes[k] = (temp << bitPos) >> (32 - length);

      if (32 - bitPos >= length) {
        bitPos += length;
        if (bitPos == 32) {
          bitPos = 0;
          pos += 4;
        }
      } else {
        bitPos += length - 32;
        pos += 4;
        if (source.Length - pos < 4)
          throw _Truncated();

        temp = BinaryPrimitives.ReadUInt32LittleEndian(source[pos..]);
        this._codes[k] |= temp >> (32 - bitPos);
      }
    }

    var end = pos + (bitPos > 0 ? 4 : 0);
    if (end > source.Length)
      throw _Truncated();

    pos = end;
  }

  private static InvalidDataException _Truncated() => new("Truncated LERC2 Huffman data.");
}
