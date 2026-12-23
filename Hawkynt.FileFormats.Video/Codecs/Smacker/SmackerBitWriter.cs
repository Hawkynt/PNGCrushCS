using System;
using System.IO;

namespace FileFormat.Codecs.Smacker;

/// <summary>
/// Writes a Smacker bitstream a bit at a time, filling each new byte from its least significant bit
/// up — the mirror of <see cref="SmackerBitReader"/>.
/// </summary>
internal sealed class SmackerBitWriter {

  private readonly MemoryStream _output = new();
  private int _pending;
  private int _pendingBits;

  /// <summary>How many bits have been written so far.</summary>
  internal long BitCount => this._output.Length * 8 + this._pendingBits;

  internal void WriteBit(int bit) {
    this._pending |= (bit & 1) << this._pendingBits;
    if (++this._pendingBits < 8)
      return;

    this._output.WriteByte((byte)this._pending);
    this._pending = 0;
    this._pendingBits = 0;
  }

  /// <summary>Writes <paramref name="count"/> bits, the value's least significant bit first — what
  /// <see cref="SmackerBitReader.ReadBits"/> reads back.</summary>
  internal void WriteBits(uint value, int count) {
    for (var i = 0; i < count; ++i)
      this.WriteBit((int)(value >> i) & 1);
  }

  /// <summary>Writes a Huffman code as the path a decoder walks from the root: its most significant
  /// bit is the first branch taken.</summary>
  internal void WriteCode(uint code, int length) {
    for (var i = length - 1; i >= 0; --i)
      this.WriteBit((int)(code >> i) & 1);
  }

  /// <summary>Pads the last byte with zero bits and answers everything written.</summary>
  internal byte[] ToArray() {
    if (this._pendingBits > 0) {
      this._output.WriteByte((byte)this._pending);
      this._pending = 0;
      this._pendingBits = 0;
    }

    return this._output.ToArray();
  }
}
