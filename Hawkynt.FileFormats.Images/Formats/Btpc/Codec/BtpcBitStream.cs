using System.Collections.Generic;
using System.IO;

namespace FileFormat.Btpc.Codec;

/// <summary>Reads bits most significant first; past the end of the data it reads zeros, as BTPC's <c>cfileio</c> does.</summary>
internal sealed class BtpcBitReader(byte[] data, int start) {
  private long _bit = (long)start * 8;

  public int GetBit() {
    var at = this._bit++;
    var index = at >> 3;
    return index < data.Length ? (data[index] >> (7 - (int)(at & 7))) & 1 : 0;
  }

  /// <summary>Peeks <paramref name="count"/> bits (0 to 16) without consuming them.</summary>
  public int Look(int count) {
    var value = 0;
    for (var i = 0; i < count; ++i) {
      var at = this._bit + i;
      var index = at >> 3;
      value = (value << 1) | (index < data.Length ? (data[index] >> (7 - (int)(at & 7))) & 1 : 0);
    }

    return value;
  }

  public void Skip(int count) => this._bit += count;

  public int GetBits(int count) {
    var value = this.Look(count);
    this._bit += count;
    return value;
  }

  /// <summary>Bits consumed beyond the end of the data; a long overrun means the stream is corrupt.</summary>
  public long Overrun => this._bit - (long)data.Length * 8;
}

/// <summary>Writes bits most significant first, padding the last byte with zeros.</summary>
internal sealed class BtpcBitWriter {
  private readonly List<byte> _bytes = [];
  private int _current;
  private int _count;

  public void PutBit(int bit) {
    this._current = (this._current << 1) | (bit & 1);
    if (++this._count == 8) {
      this._bytes.Add((byte)this._current);
      this._current = 0;
      this._count = 0;
    }
  }

  public void PutBits(int value, int count) {
    for (var i = count - 1; i >= 0; --i)
      this.PutBit((value >> i) & 1);
  }

  public void Flush(Stream output) {
    if (this._count > 0)
      this._bytes.Add((byte)(this._current << (8 - this._count)));

    this._count = 0;
    this._current = 0;
    output.Write([.. this._bytes]);
    this._bytes.Clear();
  }
}
