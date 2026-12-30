using System;

namespace FileFormat.JpegXs;

/// <summary>Collects bits, most significant first.</summary>
internal sealed class JpegXsBitWriter {

  private byte[] _data = new byte[256];
  private ulong _bits;
  private int _count;

  /// <summary>Whole bytes written; meaningful after <see cref="Align"/>.</summary>
  public int Length { get; private set; }

  public ReadOnlySpan<byte> Written => this._data.AsSpan(0, this.Length);

  public void Clear() {
    this.Length = 0;
    this._bits = 0;
    this._count = 0;
  }

  /// <summary>Writes the low <paramref name="bits"/> bits, 32 at most.</summary>
  public void Write(uint value, int bits) {
    this._bits = this._bits << bits | value;
    this._count += bits;
    while (this._count >= 8) {
      this._count -= 8;
      this._Append((byte)(this._bits >> this._count));
    }
  }

  /// <summary>Writes a run of one bits and the zero that ends it.</summary>
  public void WriteUnary(int ones) => this.Write((1u << ones) - 1 << 1, ones + 1);

  /// <summary>Fills up the last byte with zeros.</summary>
  public void Align() {
    if (this._count > 0)
      this.Write(0, 8 - this._count);
  }

  /// <summary>Appends whole bytes; the writer has to be aligned.</summary>
  public void Append(ReadOnlySpan<byte> bytes) {
    this._Reserve(bytes.Length);
    bytes.CopyTo(this._data.AsSpan(this.Length));
    this.Length += bytes.Length;
  }

  /// <summary>Replaces three bytes that were written earlier.</summary>
  public void Patch24(int at, int value) {
    this._data[at] = (byte)(value >> 16);
    this._data[at + 1] = (byte)(value >> 8);
    this._data[at + 2] = (byte)value;
  }

  /// <summary>Forgets everything behind <paramref name="length"/>.</summary>
  public void Truncate(int length) => this.Length = length;

  private void _Append(byte value) {
    if (this.Length == this._data.Length)
      this._Reserve(1);
    this._data[this.Length++] = value;
  }

  private void _Reserve(int bytes) {
    if (this._data.Length - this.Length < bytes)
      Array.Resize(ref this._data, (int)Math.Min(Array.MaxLength, Math.Max(2L * this._data.Length, (long)this.Length + bytes)));
  }
}
