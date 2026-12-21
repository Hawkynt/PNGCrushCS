using System;

namespace FileFormat.Codecs.Bink;

/// <summary>
/// Reads a Bink video packet least significant bit first, the first bit read becoming the result's
/// lowest bit — FFmpeg's little-endian bit reader. Reads past the end return zero bits, as FFmpeg's do
/// from its zeroed input padding, and <see cref="BitsLeft"/> turns negative so the decoder's own checks
/// see it.
/// </summary>
internal sealed class BinkBitReader {

  private readonly byte[] _data;
  private readonly long _bitLength;
  private long _position;

  internal BinkBitReader(byte[] data, int length) {
    this._data = data;
    this._bitLength = (long)length * 8;
  }

  internal long Position => this._position;

  internal long BitsLeft => this._bitLength - this._position;

  /// <summary>The next <paramref name="count"/> bits (0..32) without consuming them.</summary>
  internal uint Peek(int count) {
    if (count == 0)
      return 0;

    var byteIndex = this._position >> 3;
    var shift = (int)(this._position & 7);
    ulong window = 0;
    for (var i = 0; i < 5; ++i) {
      var index = byteIndex + i;
      if (index < this._data.Length && index * 8 < this._bitLength)
        window |= (ulong)this._data[index] << (8 * i);
    }

    return (uint)((window >> shift) & ((1UL << count) - 1));
  }

  internal uint Read(int count) {
    var value = this.Peek(count);
    this._position += count;
    return value;
  }

  internal int ReadBit() => (int)this.Read(1);

  internal void Skip(long count) => this._position += count;

  /// <summary>Moves to the next multiple of 32 bits, where every Bink plane after the first starts.</summary>
  internal void AlignTo32() {
    var remainder = (int)(this._position & 31);
    if (remainder != 0)
      this._position += 32 - remainder;
  }
}
