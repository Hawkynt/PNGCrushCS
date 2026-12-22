using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Lzma;

/// <summary>A small greedy LZMA2 encoder: one hash candidate per position, literals and plain matches.</summary>
/// <remarks>
/// It makes no attempt at what xz's optimal parser does, and does not need to: whatever it writes is
/// ordinary LZMA2 that any decoder reads. Chunks of at most 32 KiB are each range-coded afresh with
/// the coder state reset; matches reach back across chunks, the dictionary being the whole input. A
/// chunk that would not shrink is stored instead. The range coder and the literal coding against the
/// last match's byte are those of the public-domain LZMA SDK.
/// </remarks>
internal static class Lzma2Encoder {

  private const int _ChunkSize = 1 << 15, _MinMatch = 3, _MaxMatch = 273, _HashBits = 16;
  private const int _Lc = 3, _Lp = 0, _Pb = 2;

  /// <summary>The lc/lp/pb properties byte the chunks carry.</summary>
  private const byte _Properties = (_Pb * 5 + _Lp) * 9 + _Lc;

  /// <summary>Encodes <paramref name="data"/> as a complete LZMA2 stream, end marker included.</summary>
  public static byte[] Encode(ReadOnlySpan<byte> data) {
    var output = new List<byte>(data.Length / 2 + 16);
    var heads = new int[1 << _HashBits];
    Array.Fill(heads, -1);
    var packed = new List<byte>(_ChunkSize + _ChunkSize / 8);

    for (var start = 0; start < data.Length; start += _ChunkSize) {
      var length = Math.Min(_ChunkSize, data.Length - start);
      packed.Clear();
      _EncodeChunk(data, start, length, heads, packed);

      if (packed.Count < length && packed.Count <= 1 << 16) {
        // An LZMA chunk: the first resets the dictionary, every one resets the state and gives the properties.
        output.Add((byte)((start == 0 ? 0xE0 : 0xC0) | ((length - 1) >> 16)));
        output.Add((byte)((length - 1) >> 8));
        output.Add((byte)(length - 1));
        output.Add((byte)((packed.Count - 1) >> 8));
        output.Add((byte)(packed.Count - 1));
        output.Add(_Properties);
        output.AddRange(packed);
      } else {
        output.Add((byte)(start == 0 ? 1 : 2));
        output.Add((byte)((length - 1) >> 8));
        output.Add((byte)(length - 1));
        for (var i = 0; i < length; ++i)
          output.Add(data[start + i]);
      }
    }

    output.Add(0);
    return [.. output];
  }

  private static int _Hash(ReadOnlySpan<byte> data, int at)
    => (int)((uint)(data[at] << 16 | data[at + 1] << 8 | data[at + 2]) * 0x9E3779B1u >> (32 - _HashBits));

  private static void _EncodeChunk(ReadOnlySpan<byte> data, int start, int length, int[] heads, List<byte> packed) {
    var range = new LzmaRangeEncoder(packed);
    var literals = _Models(0x300 << (_Lc + _Lp));
    var isMatch = _Models(12 * 16);
    var isRep = _Models(12);
    var slots = _Models(4 << 6);
    var special = _Models(115);
    var align = _Models(16);
    var lengths = new LengthModel();
    var end = start + length;
    var state = 0;
    var rep0 = 0;
    var pos = start;

    while (pos < end) {
      var positionState = pos & 3;
      var matchLength = 0;
      var distance = 0;
      if (end - pos >= _MinMatch) {
        var hash = _Hash(data, pos);
        var candidate = heads[hash];
        if (candidate >= 0) {
          var max = Math.Min(_MaxMatch, end - pos);
          while (matchLength < max && data[candidate + matchLength] == data[pos + matchLength])
            ++matchLength;
          distance = pos - candidate - 1;
        }

        heads[hash] = pos;
      }

      if (matchLength >= _MinMatch) {
        range.Bit(isMatch, state * 16 + positionState, 1);
        range.Bit(isRep, state, 0);
        lengths.Encode(range, matchLength - 2, positionState);
        var slot = _Slot((uint)distance);
        range.Tree(slots, Math.Min(matchLength - 2, 3) << 6, 6, slot);
        if (slot >= 4) {
          var bits = (slot >> 1) - 1;
          var reduced = distance - ((2 | (slot & 1)) << bits);
          if (slot < 14)
            range.ReverseTree(special, ((2 | (slot & 1)) << bits) - slot - 1, bits, reduced);
          else {
            range.Direct((uint)reduced >> 4, bits - 4);
            range.ReverseTree(align, -1, 4, reduced & 15);
          }
        }

        rep0 = distance;
        state = state < 7 ? 7 : 10;
        for (var i = 1; i < matchLength; ++i)
          if (end - (pos + i) >= _MinMatch)
            heads[_Hash(data, pos + i)] = pos + i;
        pos += matchLength;
        continue;
      }

      range.Bit(isMatch, state * 16 + positionState, 0);
      var previous = pos > 0 ? data[pos - 1] : 0;
      var literal = (previous >> (8 - _Lc)) * 0x300;
      var symbol = 1;
      var value = data[pos];
      var matched = state >= 7;
      int matchByte = matched ? data[pos - rep0 - 1] : 0;
      for (var i = 7; i >= 0; --i) {
        var bit = (value >> i) & 1;
        if (matched) {
          var matchBit = (matchByte >> i) & 1;
          range.Bit(literals, literal + ((1 + matchBit) << 8) + symbol, bit);
          matched = matchBit == bit;
        } else
          range.Bit(literals, literal + symbol, bit);
        symbol = symbol << 1 | bit;
      }

      state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
      ++pos;
    }

    range.Flush();
  }

  /// <summary>The position slot of a distance: its top two bits and how many follow them.</summary>
  private static int _Slot(uint distance) {
    if (distance < 4)
      return (int)distance;
    var top = 31 - System.Numerics.BitOperations.LeadingZeroCount(distance);
    return top * 2 + (int)((distance >> (top - 1)) & 1);
  }

  private static ushort[] _Models(int count) {
    var models = new ushort[count];
    Array.Fill(models, LzmaRangeDecoder.InitialProbability);
    return models;
  }

  private sealed class LengthModel {
    private readonly ushort[] _choice = _Models(2);
    private readonly ushort[] _low = _Models(16 << 3);
    private readonly ushort[] _middle = _Models(16 << 3);
    private readonly ushort[] _high = _Models(256);

    internal void Encode(LzmaRangeEncoder range, int length, int positionState) {
      if (length < 8) {
        range.Bit(this._choice, 0, 0);
        range.Tree(this._low, (positionState << 3) - 1, 3, length);
      } else if (length < 16) {
        range.Bit(this._choice, 0, 1);
        range.Bit(this._choice, 1, 0);
        range.Tree(this._middle, (positionState << 3) - 1, 3, length - 8);
      } else {
        range.Bit(this._choice, 0, 1);
        range.Bit(this._choice, 1, 1);
        range.Tree(this._high, -1, 8, length - 16);
      }
    }
  }
}
