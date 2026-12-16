using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Swf;

/// <summary>Raw LZMA1 decoding for the known-length SWF ZWS envelope.</summary>
/// <remarks>Adapted from Igor Pavlov's public-domain LZMA SDK. The output itself is the history;
/// neither the dictionary size nor any match length can cause an independent allocation.</remarks>
internal static class SwfLzma {

  internal static byte[] Decode(ReadOnlyMemory<byte> compressed, ReadOnlySpan<byte> properties, int size) {
    if (properties.Length != 5 || properties[0] >= 225 || size < 0)
      throw new InvalidDataException("Invalid SWF LZMA properties.");
    var lc = properties[0] % 9;
    var lp = properties[0] / 9 % 5;
    var pb = properties[0] / 45;
    var dictionary = Math.Max(1u, BinaryPrimitives.ReadUInt32LittleEndian(properties[1..]));
    var posMask = (1 << pb) - 1;
    var literalMask = (1 << lp) - 1;
    var range = new RangeDecoder(compressed);
    var literal = _Models(0x300 << (lc + lp));
    var matches = _Models(12 * 16);
    var repetitions = _Models(12);
    var repZero = _Models(12);
    var repOne = _Models(12);
    var repTwo = _Models(12);
    var shortReps = _Models(12 * 16);
    var lengths = new LengthDecoder();
    var repLengths = new LengthDecoder();
    var slots = _Models(4 * 64);
    var distances = _Models(114);
    var alignment = _Models(16);
    // The caller has already capped the declared size. Grow only as data is recovered.
    var output = new byte[Math.Min(size, 8192)];
    var pos = 0;
    var state = 0;
    uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;

    void Reserve(int count) {
      if (count > size - pos)
        throw new InvalidDataException("SWF LZMA match exceeds the declared body length.");
      if (pos + count > output.Length)
        Array.Resize(ref output, Math.Min(size, Math.Max(pos + count, output.Length * 2)));
    }

    byte History(uint distance) {
      if (distance >= (uint)pos || distance >= dictionary)
        throw new InvalidDataException("SWF LZMA match precedes available history.");
      return output[pos - (int)distance - 1];
    }

    while (pos < size) {
      var posState = pos & posMask;
      var context = state * 16 + posState;
      if (range.Bit(matches, context) == 0) {
        var previous = pos == 0 ? 0 : output[pos - 1];
        var literalBase = (((pos & literalMask) << lc) + (previous >> (8 - lc))) * 0x300;
        var symbol = 1;
        if (state >= 7) {
          var match = (int)History(rep0);
          while (symbol < 256) {
            var matchBit = match >> 7 & 1;
            match <<= 1;
            var bit = range.Bit(literal, literalBase + ((1 + matchBit) << 8) + symbol);
            symbol = symbol * 2 + bit;
            if (bit != matchBit)
              break;
          }
        }
        while (symbol < 256)
          symbol = symbol * 2 + range.Bit(literal, literalBase + symbol);
        Reserve(1);
        output[pos++] = (byte)symbol;
        state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
        continue;
      }

      int length;
      if (range.Bit(repetitions, state) != 0) {
        if (range.Bit(repZero, state) == 0) {
          if (range.Bit(shortReps, context) == 0) {
            var value = History(rep0);
            Reserve(1);
            output[pos++] = value;
            state = state < 7 ? 9 : 11;
            continue;
          }
        } else {
          uint distance;
          if (range.Bit(repOne, state) == 0)
            distance = rep1;
          else {
            if (range.Bit(repTwo, state) == 0)
              distance = rep2;
            else {
              distance = rep3;
              rep3 = rep2;
            }
            rep2 = rep1;
          }
          rep1 = rep0;
          rep0 = distance;
        }
        length = repLengths.Decode(range, posState) + 2;
        state = state < 7 ? 8 : 11;
      } else {
        rep3 = rep2;
        rep2 = rep1;
        rep1 = rep0;
        length = lengths.Decode(range, posState) + 2;
        state = state < 7 ? 7 : 10;
        var slot = range.Tree(slots, Math.Min(length - 2, 3) * 64, 6);
        if (slot < 4)
          rep0 = (uint)slot;
        else {
          var bits = (slot >> 1) - 1;
          rep0 = (uint)((2 | slot & 1) << bits);
          if (slot < 14)
            rep0 += (uint)range.ReverseTree(distances, (int)rep0 - slot - 1, bits);
          else {
            rep0 += range.Direct(bits - 4) << 4;
            rep0 += (uint)range.ReverseTree(alignment, 0, 4);
          }
        }
      }
      // A raw stream may have an end marker, but not before the known output length.
      if (rep0 == uint.MaxValue)
        throw new InvalidDataException("SWF LZMA end marker precedes the declared body length.");
      _ = History(rep0);
      Reserve(length);
      for (var i = 0; i < length; ++i) {
        var value = History(rep0);
        output[pos++] = value;
      }
    }

    return output;
  }

  private static ushort[] _Models(int count) {
    var models = new ushort[count];
    Array.Fill(models, (ushort)1024);
    return models;
  }

  private sealed class LengthDecoder {
    private readonly ushort[] _choice = _Models(2);
    private readonly ushort[] _low = _Models(16 * 8);
    private readonly ushort[] _middle = _Models(16 * 8);
    private readonly ushort[] _high = _Models(256);

    internal int Decode(RangeDecoder range, int posState)
      => range.Bit(this._choice, 0) == 0 ? range.Tree(this._low, posState * 8, 3)
        : range.Bit(this._choice, 1) == 0 ? 8 + range.Tree(this._middle, posState * 8, 3)
        : 16 + range.Tree(this._high, 0, 8);
  }

  private sealed class RangeDecoder {
    private readonly ReadOnlyMemory<byte> _data;
    private int _at;
    private uint _range = uint.MaxValue;
    private uint _code;

    internal RangeDecoder(ReadOnlyMemory<byte> data) {
      this._data = data;
      if (this._Read() != 0)
        throw new InvalidDataException("Invalid SWF LZMA range header.");
      for (var i = 0; i < 4; ++i)
        this._code = this._code << 8 | this._Read();
    }

    private uint _Read() {
      if (this._at == this._data.Length)
        throw new InvalidDataException("Truncated SWF LZMA range stream.");
      return this._data.Span[this._at++];
    }

    private void _Normalize() {
      if (this._range >= 1u << 24)
        return;
      this._range <<= 8;
      this._code = this._code << 8 | this._Read();
    }

    internal int Bit(ushort[] models, int index) {
      var probability = models[index];
      var bound = (this._range >> 11) * probability;
      int bit;
      if (this._code < bound) {
        this._range = bound;
        models[index] = (ushort)(probability + ((2048 - probability) >> 5));
        bit = 0;
      } else {
        this._range -= bound;
        this._code -= bound;
        models[index] = (ushort)(probability - (probability >> 5));
        bit = 1;
      }
      this._Normalize();
      return bit;
    }

    internal int Tree(ushort[] models, int offset, int bits) {
      var symbol = 1;
      for (var i = 0; i < bits; ++i)
        symbol = symbol * 2 + this.Bit(models, offset + symbol);
      return symbol - (1 << bits);
    }

    internal int ReverseTree(ushort[] models, int offset, int bits) {
      var symbol = 1;
      var value = 0;
      for (var i = 0; i < bits; ++i) {
        var bit = this.Bit(models, offset + symbol);
        symbol = symbol * 2 + bit;
        value |= bit << i;
      }
      return value;
    }

    internal uint Direct(int bits) {
      uint value = 0;
      for (var i = 0; i < bits; ++i) {
        this._range >>= 1;
        var bit = this._code >= this._range;
        if (bit)
          this._code -= this._range;
        value = value << 1 | (bit ? 1u : 0u);
        this._Normalize();
      }
      return value;
    }
  }
}
