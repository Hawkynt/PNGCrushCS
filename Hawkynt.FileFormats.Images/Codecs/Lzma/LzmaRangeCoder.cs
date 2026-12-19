using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Lzma;

/// <summary>The adaptive binary range coder LZMA is built on, decoding side.</summary>
/// <remarks>
/// From Igor Pavlov's LZMA SDK (public domain): eleven-bit probabilities that move a thirty-second of
/// the way towards each coded bit, a 32-bit range renormalised a byte at a time below 2^24. A chunk
/// of LZMA2 starts a fresh coder, whose first byte is always zero.
/// </remarks>
internal sealed class LzmaRangeDecoder {

  internal const int ProbabilityBits = 11, MoveBits = 5;
  internal const ushort InitialProbability = 1 << (ProbabilityBits - 1);

  private readonly byte[] _data;
  private int _at;
  private readonly int _end;
  private uint _range = uint.MaxValue;
  private uint _code;

  internal LzmaRangeDecoder(byte[] data, int start, int length) {
    this._data = data;
    this._at = start;
    this._end = start + length;
    if (this._Next() != 0)
      throw new InvalidDataException("An LZMA range-coded chunk does not start with a zero byte.");
    for (var i = 0; i < 4; ++i)
      this._code = this._code << 8 | this._Next();
  }

  private uint _Next() {
    if (this._at >= this._end)
      throw new InvalidDataException("An LZMA chunk ends before its range coder does.");
    return this._data[this._at++];
  }

  internal int Bit(ushort[] probabilities, int index) {
    var probability = probabilities[index];
    var bound = (this._range >> ProbabilityBits) * probability;
    int bit;
    if (this._code < bound) {
      this._range = bound;
      probabilities[index] = (ushort)(probability + (((1 << ProbabilityBits) - probability) >> MoveBits));
      bit = 0;
    } else {
      this._range -= bound;
      this._code -= bound;
      probabilities[index] = (ushort)(probability - (probability >> MoveBits));
      bit = 1;
    }

    if (this._range < 1u << 24) {
      this._range <<= 8;
      this._code = this._code << 8 | this._Next();
    }

    return bit;
  }

  /// <summary>A bit tree read most significant bit first, its models at <paramref name="offset"/> + 1 onwards.</summary>
  internal int Tree(ushort[] probabilities, int offset, int bits) {
    var symbol = 1;
    for (var i = 0; i < bits; ++i)
      symbol = symbol << 1 | this.Bit(probabilities, offset + symbol);
    return symbol - (1 << bits);
  }

  /// <summary>A bit tree read least significant bit first.</summary>
  internal int ReverseTree(ushort[] probabilities, int offset, int bits) {
    var symbol = 1;
    var value = 0;
    for (var i = 0; i < bits; ++i) {
      var bit = this.Bit(probabilities, offset + symbol);
      symbol = symbol << 1 | bit;
      value |= bit << i;
    }

    return value;
  }

  /// <summary>Bits coded at a fixed probability of one half.</summary>
  internal uint Direct(int bits) {
    uint value = 0;
    for (var i = 0; i < bits; ++i) {
      this._range >>= 1;
      uint bit = 0;
      if (this._code >= this._range) {
        this._code -= this._range;
        bit = 1;
      }

      value = value << 1 | bit;
      if (this._range < 1u << 24) {
        this._range <<= 8;
        this._code = this._code << 8 | this._Next();
      }
    }

    return value;
  }
}

/// <summary>The encoding side of <see cref="LzmaRangeDecoder"/>.</summary>
internal sealed class LzmaRangeEncoder {

  private readonly List<byte> _output;
  private ulong _low;
  private uint _range = uint.MaxValue;
  private byte _cache;
  private long _cacheSize = 1;

  internal LzmaRangeEncoder(List<byte> output) => this._output = output;

  internal void Bit(ushort[] probabilities, int index, int bit) {
    var probability = probabilities[index];
    var bound = (this._range >> LzmaRangeDecoder.ProbabilityBits) * probability;
    if (bit == 0) {
      this._range = bound;
      probabilities[index] = (ushort)(probability + (((1 << LzmaRangeDecoder.ProbabilityBits) - probability) >> LzmaRangeDecoder.MoveBits));
    } else {
      this._low += bound;
      this._range -= bound;
      probabilities[index] = (ushort)(probability - (probability >> LzmaRangeDecoder.MoveBits));
    }

    while (this._range < 1u << 24) {
      this._range <<= 8;
      this._ShiftLow();
    }
  }

  internal void Tree(ushort[] probabilities, int offset, int bits, int value) {
    var symbol = 1;
    for (var i = bits - 1; i >= 0; --i) {
      var bit = (value >> i) & 1;
      this.Bit(probabilities, offset + symbol, bit);
      symbol = symbol << 1 | bit;
    }
  }

  internal void ReverseTree(ushort[] probabilities, int offset, int bits, int value) {
    var symbol = 1;
    for (var i = 0; i < bits; ++i) {
      var bit = (value >> i) & 1;
      this.Bit(probabilities, offset + symbol, bit);
      symbol = symbol << 1 | bit;
    }
  }

  internal void Direct(uint value, int bits) {
    for (var i = bits - 1; i >= 0; --i) {
      this._range >>= 1;
      if (((value >> i) & 1) != 0)
        this._low += this._range;
      while (this._range < 1u << 24) {
        this._range <<= 8;
        this._ShiftLow();
      }
    }
  }

  internal void Flush() {
    for (var i = 0; i < 5; ++i)
      this._ShiftLow();
  }

  /// <summary>Emits the top byte of <c>low</c>, holding back runs of 0xFF until a carry can no longer reach them.</summary>
  private void _ShiftLow() {
    if ((uint)this._low < 0xFF000000u || (this._low >> 32) != 0) {
      var carry = (byte)(this._low >> 32);
      var temp = this._cache;
      do {
        this._output.Add((byte)(temp + carry));
        temp = 0xFF;
      } while (--this._cacheSize != 0);

      this._cache = (byte)((uint)this._low >> 24);
    }

    ++this._cacheSize;
    this._low = (uint)this._low << 8;
  }
}
