using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Hdf5;

/// <summary>Takes bits from bytes, highest first.</summary>
internal ref struct Hdf5BitReader(ReadOnlySpan<byte> data) {

  private readonly ReadOnlySpan<byte> _data = data;
  private int _at;
  private ulong _bits;
  private int _count;

  /// <summary>Reads up to 32 bits as a number.</summary>
  public uint Read(int count) {
    while (this._count < count) {
      if (this._at >= this._data.Length)
        throw new InvalidDataException("A packed HDF5 chunk breaks off.");

      this._bits = this._bits << 8 | this._data[this._at++];
      this._count += 8;
    }

    this._count -= count;
    return (uint)(this._bits >> this._count & (1UL << count) - 1);
  }

  /// <summary>Goes on at the next whole byte.</summary>
  public void Align() => this._count -= this._count & 7;

  /// <summary>Counts the zeros before the next one, and takes that one too.</summary>
  public int CountZeros() {
    var result = 0;
    for (;;) {
      var rest = this._bits & (1UL << this._count) - 1;
      if (rest != 0) {
        var top = BitOperations.Log2(rest);
        result += this._count - top - 1;
        this._count = top;
        return result;
      }

      result += this._count;
      if (this._at >= this._data.Length)
        throw new InvalidDataException("A packed HDF5 chunk breaks off.");

      this._bits = this._data[this._at++];
      this._count = 8;
    }
  }
}
