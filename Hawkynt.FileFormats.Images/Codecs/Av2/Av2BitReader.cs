using System;
using System.IO;

namespace FileFormat.Codecs.Av2;

/// <summary>Reads the header bits of an open bitstream unit, most significant bit first.</summary>
internal sealed class Av2BitReader(byte[] data, int start, int end) {
  private readonly int _end = end * 8;

  internal byte[] Data => data;
  internal int Position { get; set; } = start * 8;
  internal int EndOfData => this._end;

  internal bool ReadFlag() {
    if (this.Position >= this._end)
      throw new InvalidDataException("The AV2 header ends early.");

    var result = (data[this.Position >> 3] >> (7 - (this.Position & 7))) & 1;
    ++this.Position;
    return result != 0;
  }

  internal int ReadBits(int count) {
    var result = 0;
    for (var i = 0; i < count; ++i)
      result = (result << 1) | (this.ReadFlag() ? 1 : 0);
    return result;
  }

  internal int ReadUvlc() {
    var zeros = 0;
    while (!this.ReadFlag())
      if (++zeros >= 32)
        throw new InvalidDataException("An AV2 header value is too long.");

    return zeros >= 31 ? int.MaxValue : this.ReadBits(zeros) + (1 << zeros) - 1;
  }

  internal int ReadSvlc() {
    var value = this.ReadUvlc();
    return (value & 1) != 0 ? (value >> 1) + 1 : -(value >> 1);
  }

  internal int ReadLittleEndian(int bytes) {
    var result = 0;
    for (var i = 0; i < bytes; ++i)
      result |= this.ReadBits(8) << (8 * i);
    return result;
  }

  internal int ReadSigned(int bits) {
    var value = this.ReadBits(bits);
    var sign = 1 << (bits - 1);
    return (value & sign) != 0 ? value - 2 * sign : value;
  }

  internal int ReadNonSymmetric(int range) {
    if (range <= 1)
      return 0;

    var width = Av2Math.FloorLog2(range) + 1;
    var small = (1 << width) - range;
    var value = this.ReadBits(width - 1);
    return value < small ? value : (value << 1) - small + this.ReadBits(1);
  }

  internal int ReadTruncatedUnary(int maximum) {
    var result = 0;
    while (result < maximum && this.ReadFlag())
      ++result;
    return result;
  }

  internal int ReadRiceGolomb(int bits) {
    var quotient = 0;
    while (this.ReadFlag())
      if (++quotient >= 32)
        throw new InvalidDataException("An AV2 header value is too long.");

    return (quotient << bits) + this.ReadBits(bits);
  }

  internal void AlignToByte() => this.Position = (this.Position + 7) & ~7;
}
