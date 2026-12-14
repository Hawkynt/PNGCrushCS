using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;

namespace FileFormat.Jpeg;

/// <summary>MSB-first bit writer with JPEG 0xFF/0x00 byte-stuffing insertion.</summary>
/// <remarks>
/// Bits gather in a 64-bit accumulator and leave it 32 at a time into a byte buffer, which goes to
/// the stream whenever the entropy data is byte-aligned for a marker. Four bytes without a 0xFF
/// among them, which is nearly all of them, are stored in one go; only a word that holds a 0xFF is
/// written a byte at a time so the stuffed zero can follow it. Writing each byte through
/// <see cref="MemoryStream.WriteByte"/>, as this used to, cost more than the Huffman coding did.
/// </remarks>
internal sealed class JpegBitWriter {
  private readonly MemoryStream _stream;
  private byte[] _buffer = new byte[1 << 16];
  private int _position;
  private ulong _accumulator;
  private int _bitsInAccumulator;

  public JpegBitWriter(MemoryStream stream) => this._stream = stream;

  /// <summary>Appends the low <paramref name="count"/> bits of <paramref name="value"/>; count is at most 32.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public void WriteBits(int value, int count) {
    var bits = (uint)value & (uint)((1UL << count) - 1);
    this._accumulator = (this._accumulator << count) | bits;
    this._bitsInAccumulator += count;
    if (this._bitsInAccumulator >= 32)
      this._EmitWord();
  }

  /// <summary>Appends bits already known to fit in <paramref name="count"/>, saving the mask.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public void WriteMaskedBits(uint bits, int count) {
    this._accumulator = (this._accumulator << count) | bits;
    this._bitsInAccumulator += count;
    if (this._bitsInAccumulator >= 32)
      this._EmitWord();
  }

  /// <summary>Writes an encoded Huffman symbol (code + length from EhufCo/EhufSi).</summary>
  public void WriteHuffmanCode(int code, int length) => this.WriteBits(code, length);

  private void _EmitWord() {
    this._bitsInAccumulator -= 32;
    var word = (uint)(this._accumulator >> this._bitsInAccumulator);
    if (this._position + 8 > this._buffer.Length)
      Array.Resize(ref this._buffer, this._buffer.Length * 2);

    // A byte of 0xFF is a zero byte of the complement.
    var inverted = ~word;
    if (((inverted - 0x01010101u) & ~inverted & 0x80808080u) == 0) {
      BinaryPrimitives.WriteUInt32BigEndian(this._buffer.AsSpan(this._position), word);
      this._position += 4;
      return;
    }

    for (var shift = 24; shift >= 0; shift -= 8)
      this._EmitByte((byte)(word >> shift));
  }

  private void _EmitByte(byte value) {
    this._buffer[this._position++] = value;
    if (value == 0xFF)
      this._buffer[this._position++] = 0x00; // Byte-stuffing
  }

  /// <summary>Flushes remaining bits, padding with 1-bits to byte boundary, and hands every byte to the stream.</summary>
  public void FlushBits() {
    if (this._position + 16 > this._buffer.Length)
      Array.Resize(ref this._buffer, this._buffer.Length * 2);

    var pad = (8 - (this._bitsInAccumulator & 7)) & 7;
    if (pad > 0) {
      this._accumulator = (this._accumulator << pad) | ((1UL << pad) - 1);
      this._bitsInAccumulator += pad;
    }

    while (this._bitsInAccumulator >= 8) {
      this._bitsInAccumulator -= 8;
      this._EmitByte((byte)(this._accumulator >> this._bitsInAccumulator));
    }

    this._accumulator = 0;
    this._bitsInAccumulator = 0;
    this._stream.Write(this._buffer, 0, this._position);
    this._position = 0;
  }

  /// <summary>Counts bits that would be written for a Huffman symbol (for frequency counting pass).</summary>
  public static int CountBits(int codeLength) => codeLength;
}
