using System;
using System.IO;

namespace FileFormat.Grib;

/// <summary>Takes numbers of up to 32 bits from bytes, highest bit first.</summary>
internal ref struct GribBitReader(ReadOnlySpan<byte> data) {

  private readonly ReadOnlySpan<byte> _data = data;
  private int _at;
  private ulong _bits;
  private int _count;

  public readonly long BitsLeft => (long)(this._data.Length - this._at) * 8 + this._count;

  public uint Read(int count) {
    while (this._count < count) {
      if (this._at >= this._data.Length)
        throw new InvalidDataException("The packed numbers of a GRIB field break off.");

      this._bits = this._bits << 8 | this._data[this._at++];
      this._count += 8;
    }

    this._count -= count;
    return (uint)(this._bits >> this._count & (1UL << count) - 1);
  }

  /// <summary>Reads numbers of one width, each added to a base.</summary>
  public void Read(int count, Span<long> target, long add = 0) {
    this.Require(target.Length, count);
    for (var i = 0; i < target.Length; ++i)
      target[i] = add + this.Read(count);
  }

  /// <summary>Reads numbers of one width and goes on at the next whole byte.</summary>
  public uint[] ReadPadded(int count, int width) {
    this.Require(count, width);
    var result = new uint[count];
    for (var i = 0; i < count; ++i)
      result[i] = this.Read(width);

    this.Align();
    return result;
  }

  /// <summary>Refuses more numbers than there are bits for, before room is made for them.</summary>
  public readonly void Require(long count, int width) {
    if (width is < 0 or > 32)
      throw new InvalidDataException($"A GRIB field is packed with {width} bits a number.");
    if (count < 0 || count * width > this.BitsLeft)
      throw new InvalidDataException($"A GRIB field needs {count} numbers of {width} bits and has {this.BitsLeft} bits.");
  }

  public void Align() => this._count -= this._count & 7;
}
