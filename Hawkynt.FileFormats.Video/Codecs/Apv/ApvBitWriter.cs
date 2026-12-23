using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>Writes most-significant-bit-first fields, the mirror of <see cref="ApvBitReader"/>.</summary>
internal sealed class ApvBitWriter {

  private readonly MemoryStream _bytes = new();
  private ulong _accumulator;
  private int _pending;

  /// <summary>The number of bits written so far.</summary>
  internal long BitCount => this._bytes.Length * 8 + this._pending;

  /// <summary>Writes the low <paramref name="count"/> bits of <paramref name="value"/>, up to 32.</summary>
  internal void Bits(uint value, int count) {
    if (count == 0)
      return;

    if (count is < 0 or > 32)
      throw new ArgumentOutOfRangeException(nameof(count), count, "An APV field is at most 32 bits.");

    this._accumulator = (this._accumulator << count) | (value & (uint)((1UL << count) - 1));
    this._pending += count;
    while (this._pending >= 8) {
      this._pending -= 8;
      this._bytes.WriteByte((byte)(this._accumulator >> this._pending));
    }
  }

  internal void Bit(int value) => this.Bits((uint)(value & 1), 1);

  /// <summary><c>byte_alignment()</c>: zero bits up to the next byte boundary.</summary>
  internal void AlignToByte() {
    if (this._pending != 0)
      this.Bits(0, 8 - this._pending);
  }

  /// <summary>Appends whole bytes; the writer must be byte aligned.</summary>
  internal void Bytes(ReadOnlySpan<byte> data) {
    if (this._pending != 0)
      throw new InvalidOperationException("Raw bytes can only be appended at a byte boundary.");

    this._bytes.Write(data);
  }

  internal void UInt32(uint value) {
    Span<byte> buffer = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
    this.Bytes(buffer);
  }

  /// <summary>The bytes written, after aligning to a byte boundary.</summary>
  internal byte[] ToArray() {
    this.AlignToByte();
    return this._bytes.ToArray();
  }
}
