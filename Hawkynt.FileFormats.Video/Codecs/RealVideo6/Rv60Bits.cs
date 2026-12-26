using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>Reads a RealVideo 6 bitstream most significant bit first.</summary>
/// <remarks>
/// Bits past the end read as zero, as FFmpeg's padded reader does; a stream that genuinely runs out is
/// caught by the caller, which bounds every loop by the picture's own geometry rather than by the data.
/// </remarks>
internal ref struct Rv60BitReader {

  private readonly ReadOnlySpan<byte> _data;
  private int _position;

  internal Rv60BitReader(ReadOnlySpan<byte> data) => this._data = data;

  /// <summary>The number of bits read so far.</summary>
  internal readonly int Position => this._position;

  /// <summary>Whether more bits have been read than the data holds.</summary>
  internal readonly bool IsOverrun => this._position > this._data.Length * 8;

  internal int ReadBit() {
    var at = this._position >> 3;
    var bit = at < this._data.Length ? (this._data[at] >> (7 - (this._position & 7))) & 1 : 0;
    ++this._position;
    return bit;
  }

  internal int ReadBits(int count) {
    var value = 0;
    for (var i = 0; i < count; ++i)
      value = (value << 1) | this.ReadBit();

    return value;
  }

  internal void Skip(int count) => this._position += count;

  internal void AlignToByte() => this._position = (this._position + 7) & ~7;

  /// <summary>FFmpeg's <c>read_code012</c>: <c>0</c>, <c>10</c> or <c>11</c> for 0, 1 and 2.</summary>
  internal int ReadCode012() => this.ReadBit() == 0 ? 0 : this.ReadBit() + 1;

  /// <summary>Counts ones up to a limit, stopping at the first zero.</summary>
  internal int ReadUnary(int limit) {
    var count = 0;
    while (count < limit && this.ReadBit() != 0)
      ++count;

    return count;
  }

  /// <summary>
  /// Reads a signed interleaved Exp-Golomb value: after the leading code the value's bits alternate
  /// with continuation flags, a one ending it; even codes are positive and odd ones negative.
  /// </summary>
  internal int ReadInterleavedSignedGolomb() {
    long value = 1;
    while (this.ReadBit() == 0) {
      value = (value << 1) | (uint)this.ReadBit();
      if (value > int.MaxValue)
        throw new InvalidDataException("A RealVideo 6 motion-vector difference is longer than thirty-one bits.");
    }

    return (value & 1) == 0 ? (int)(value >> 1) : -(int)(value >> 1);
  }
}

/// <summary>Writes a RealVideo 6 bitstream most significant bit first.</summary>
internal sealed class Rv60BitWriter {

  private readonly List<byte> _bytes = [];
  private int _current;
  private int _filled;

  /// <summary>The number of bits written so far.</summary>
  internal long Position => ((long)this._bytes.Count << 3) + this._filled;

  internal void WriteBit(int bit) {
    this._current = (this._current << 1) | (bit & 1);
    if (++this._filled < 8)
      return;

    this._bytes.Add((byte)this._current);
    this._current = 0;
    this._filled = 0;
  }

  internal void WriteBits(int value, int count) {
    for (var i = count - 1; i >= 0; --i)
      this.WriteBit(value >> i);
  }

  /// <summary>The inverse of <see cref="Rv60BitReader.ReadCode012"/>.</summary>
  internal void WriteCode012(int value) {
    if (value == 0) {
      this.WriteBit(0);
      return;
    }

    this.WriteBit(1);
    this.WriteBit(value - 1);
  }

  /// <summary>The inverse of <see cref="Rv60BitReader.ReadInterleavedSignedGolomb"/>.</summary>
  internal void WriteInterleavedSignedGolomb(int value) {
    var code = value > 0 ? 2L * value : -2L * value + 1;

    // code is the value with its leading one; every bit after it is preceded by a zero flag.
    var length = 63 - (int)long.LeadingZeroCount(code);
    for (var i = length - 1; i >= 0; --i) {
      this.WriteBit(0);
      this.WriteBit((int)(code >> i) & 1);
    }

    this.WriteBit(1);
  }

  /// <summary>Pads to a byte boundary with zeroes.</summary>
  internal void AlignToByte() {
    while (this._filled != 0)
      this.WriteBit(0);
  }

  internal byte[] ToArray() {
    this.AlignToByte();
    return [.. this._bytes];
  }
}
