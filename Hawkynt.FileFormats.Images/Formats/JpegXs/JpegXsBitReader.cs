using System;
using System.IO;
using System.Numerics;

namespace FileFormat.JpegXs;

/// <summary>Reads bits, most significant first, from a part of a packet that states its own length.</summary>
internal ref struct JpegXsBitReader(ReadOnlySpan<byte> data) {

  private readonly ReadOnlySpan<byte> _data = data;
  private ulong _bits;
  private int _count;
  private int _at;

  /// <summary>How many bytes have been touched.</summary>
  public readonly int BytesUsed => this._at - this._count / 8;

  private void _Fill() {
    while (this._count <= 56 && this._at < this._data.Length) {
      this._bits |= (ulong)this._data[this._at++] << (56 - this._count);
      this._count += 8;
    }
  }

  /// <summary>Reads up to 32 bits.</summary>
  public uint Read(int bits) {
    if (bits == 0)
      return 0;
    if (this._count < bits) {
      this._Fill();
      if (this._count < bits)
        throw _CutOff();
    }

    var value = (uint)(this._bits >> (64 - bits));
    this._bits <<= bits;
    this._count -= bits;
    return value;
  }

  /// <summary>Reads a run of one bits and the zero that ends it, at most 31 ones.</summary>
  public int ReadUnary() {
    if (this._count < 32)
      this._Fill();
    var ones = BitOperations.LeadingZeroCount(~this._bits);
    if (ones >= this._count)
      throw _CutOff();
    if (ones > 31)
      throw new InvalidDataException("A JPEG XS bit-plane count is longer than 31 bits.");

    this._bits <<= ones + 1;
    this._count -= ones + 1;
    return ones;
  }

  private static InvalidDataException _CutOff() => new("A JPEG XS packet is shorter than its contents.");
}
