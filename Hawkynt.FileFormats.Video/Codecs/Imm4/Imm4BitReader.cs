using System;
using System.IO;

namespace FileFormat.Codecs.Imm4;

/// <summary>MSB-first bits in little-endian 32-bit words, with zero padding of the final partial word.</summary>
internal ref struct Imm4BitReader(ReadOnlySpan<byte> data) {
  private readonly ReadOnlySpan<byte> _data = data;
  private long _position;

  internal readonly long Remaining => (((long)this._data.Length + 3) & ~3L) * 8 - this._position;

  internal readonly int Peek(int count) {
    var value = 0;
    for (var i = 0; i < count; ++i) {
      var bit = this._position + i;
      var index = (bit >> 3) ^ 3;
      value <<= 1;
      if (index < this._data.Length)
        value |= (this._data[(int)index] >> (7 - (int)(bit & 7))) & 1;
    }
    return value;
  }

  internal int Read(int count) {
    if (count > this.Remaining)
      throw new InvalidDataException("IMM4 packet ends inside a coded field.");
    var value = this.Peek(count);
    this._position += count;
    return value;
  }
}
