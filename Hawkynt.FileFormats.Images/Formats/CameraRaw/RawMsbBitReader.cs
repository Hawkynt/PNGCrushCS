using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Bounds-checked, MSB-first bit reader for predictive camera raw codecs.</summary>
internal ref struct RawMsbBitReader(ReadOnlySpan<byte> data) {

  private readonly ReadOnlySpan<byte> _data = data;
  private long _position;

  // Huffman lookahead is zero padded, but Consume must validate the actual code length.
  public readonly int Peek(int count) {
    var result = 0;
    for (var i = 0; i < count; ++i) {
      var at = this._position + i;
      result <<= 1;
      if (at / 8 < this._data.Length)
        result |= (this._data[(int)(at / 8)] >> (7 - (int)(at & 7))) & 1;
    }
    return result;
  }

  public void Consume(int count) {
    if (this._position + count > (long)this._data.Length * 8)
      throw new InvalidDataException("Truncated camera raw bitstream.");
    this._position += count;
  }

  public int Read(int count) {
    var result = this.Peek(count);
    this.Consume(count);
    return result;
  }
}
