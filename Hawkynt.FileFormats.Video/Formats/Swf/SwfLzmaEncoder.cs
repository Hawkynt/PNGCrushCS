using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Swf;

/// <summary>Greedy LZMA1 encoder for SWF's raw ZWS body.</summary>
/// <remarks>Range encoding adapted from the public-domain LZMA SDK by Igor Pavlov.
/// A single hash candidate per three-byte sequence keeps matching work and history bounded.
/// Normal matches and matched literals suffice to emit a conforming LZMA1 stream.</remarks>
internal static class SwfLzmaEncoder {
  private const int _DICTIONARY = 1 << 16;
  internal static ReadOnlySpan<byte> Properties => [0x5D, 0, 0, 1, 0];

  internal static byte[] Encode(ReadOnlySpan<byte> data) {
    using var output = new MemoryStream();
    var range = new RangeEncoder(output);
    var literal = _Models(8 * 0x300);
    var matches = _Models(12 * 16);
    var repetitions = _Models(12);
    var choices = _Models(2);
    var low = _Models(16 * 8);
    var middle = _Models(16 * 8);
    var high = _Models(256);
    var slots = _Models(4 * 64);
    var distances = _Models(114);
    var alignment = _Models(16);
    var heads = new int[_DICTIONARY];
    Array.Fill(heads, -1);
    var pos = 0;
    var state = 0;
    var rep0 = 0;

    while (pos < data.Length) {
      var posState = pos & 3;
      var context = state * 16 + posState;
      var length = 0;
      var distance = 0;
      if (pos <= data.Length - 3) {
        var hash = _Hash(data, pos);
        var candidate = heads[hash];
        if (candidate >= 0 && pos - candidate <= _DICTIONARY) {
          var max = Math.Min(273, data.Length - pos);
          while (length < max && data[candidate + length] == data[pos + length])
            ++length;
          distance = pos - candidate - 1;
        }
      }
      if (length >= 3) {
        _Match(length, (uint)distance, context, posState, state);
        rep0 = distance;
        state = state < 7 ? 7 : 10;
        for (var i = 0; i < length && pos + i <= data.Length - 3; ++i)
          heads[_Hash(data, pos + i)] = pos + i;
        pos += length;
        continue;
      }

      range.Bit(matches, context, 0);
      var previous = pos == 0 ? 0 : data[pos - 1];
      var offset = (previous >> 5) * 0x300;
      var value = data[pos];
      var symbol = 1;
      var match = state >= 7 ? data[pos - rep0 - 1] : 0;
      var matched = state >= 7;
      for (var bit = 7; bit >= 0; --bit) {
        var next = value >> bit & 1;
        var matchBit = match >> bit & 1;
        range.Bit(literal, offset + symbol + (matched ? (1 + matchBit) << 8 : 0), next);
        matched &= next == matchBit;
        symbol = symbol * 2 + next;
      }
      if (pos <= data.Length - 3)
        heads[_Hash(data, pos)] = pos;
      ++pos;
      state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
    }

    // Standard LZMA end-of-stream marker (distance 0xffffffff, length 2).
    _Match(2, uint.MaxValue, state * 16 + (pos & 3), pos & 3, state);
    range.Finish();
    return output.ToArray();

    void _Match(int length, uint distance, int context, int posState, int codingState) {
      range.Bit(matches, context, 1);
      range.Bit(repetitions, codingState, 0);
      var len = length - 2;
      if (len < 8) {
        range.Bit(choices, 0, 0);
        range.Tree(low, posState * 8, 3, (uint)len);
      } else {
        range.Bit(choices, 0, 1);
        range.Bit(choices, 1, len < 16 ? 0 : 1);
        if (len < 16)
          range.Tree(middle, posState * 8, 3, (uint)(len - 8));
        else
          range.Tree(high, 0, 8, (uint)(len - 16));
      }

      var log = BitOperations.Log2(distance);
      var slot = distance < 4 ? (int)distance : (log << 1) | (int)(distance >> (log - 1) & 1);
      range.Tree(slots, Math.Min(len, 3) * 64, 6, (uint)slot);
      if (slot < 4)
        return;
      var bits = (slot >> 1) - 1;
      var start = (2u | (uint)(slot & 1)) << bits;
      var remainder = distance - start;
      if (slot < 14)
        range.ReverseTree(distances, (int)start - slot - 1, bits, remainder);
      else {
        range.Direct(bits - 4, remainder >> 4);
        range.ReverseTree(alignment, 0, 4, remainder & 15);
      }
    }
  }

  private static int _Hash(ReadOnlySpan<byte> data, int pos)
    => ((data[pos] * 251 + data[pos + 1]) * 251 + data[pos + 2]) & (_DICTIONARY - 1);

  private static ushort[] _Models(int count) {
    var result = new ushort[count];
    Array.Fill(result, (ushort)1024);
    return result;
  }

  private sealed class RangeEncoder(Stream output) {
    private ulong _low;
    private uint _range = uint.MaxValue;
    private uint _pending = 1;
    private byte _cache;

    internal void Bit(ushort[] models, int index, int bit) {
      var p = models[index];
      var bound = (this._range >> 11) * p;
      if (bit == 0) {
        this._range = bound;
        models[index] = (ushort)(p + ((2048 - p) >> 5));
      } else {
        this._low += bound;
        this._range -= bound;
        models[index] = (ushort)(p - (p >> 5));
      }
      this._Normalize();
    }

    internal void Tree(ushort[] models, int offset, int bits, uint value) {
      var symbol = 1;
      for (var i = bits - 1; i >= 0; --i) {
        var bit = (int)(value >> i & 1);
        this.Bit(models, offset + symbol, bit);
        symbol = symbol * 2 + bit;
      }
    }

    internal void ReverseTree(ushort[] models, int offset, int bits, uint value) {
      var symbol = 1;
      for (var i = 0; i < bits; ++i) {
        var bit = (int)(value >> i & 1);
        this.Bit(models, offset + symbol, bit);
        symbol = symbol * 2 + bit;
      }
    }

    internal void Direct(int bits, uint value) {
      for (var i = bits - 1; i >= 0; --i) {
        this._range >>= 1;
        if ((value >> i & 1) != 0)
          this._low += this._range;
        this._Normalize();
      }
    }

    private void _Normalize() {
      if (this._range >= 1u << 24)
        return;
      this._range <<= 8;
      this._ShiftLow();
    }

    private void _ShiftLow() {
      var low = (uint)this._low;
      var carry = (uint)(this._low >> 32);
      if (low < 0xFF000000 || carry != 0) {
        var next = this._cache;
        do {
          output.WriteByte(unchecked((byte)(next + carry)));
          next = 0xFF;
        } while (--this._pending != 0);
        this._cache = (byte)(low >> 24);
      }
      ++this._pending;
      this._low = low << 8;
    }

    internal void Finish() {
      for (var i = 0; i < 5; ++i)
        this._ShiftLow();
    }
  }
}
