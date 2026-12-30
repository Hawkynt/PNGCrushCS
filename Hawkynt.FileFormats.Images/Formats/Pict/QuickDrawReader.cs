using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Pict;

/// <summary>Reads the big-endian fields of QuickDraw's records and refuses to read past their end.</summary>
internal ref struct QuickDrawReader(ReadOnlySpan<byte> data) {

  private readonly ReadOnlySpan<byte> _data = data;

  /// <summary>Where the next field starts.</summary>
  public int Position { get; private set; }

  public readonly int Remaining => this._data.Length - this.Position;

  public ReadOnlySpan<byte> Take(int count) {
    if (count < 0 || count > this.Remaining)
      throw new InvalidDataException($"A QuickDraw record wants {count} bytes at {this.Position}; there are {this._data.Length}.");

    var result = this._data.Slice(this.Position, count);
    this.Position += count;
    return result;
  }

  public void Skip(long count) => this.Take(count is < 0 or > int.MaxValue ? -1 : (int)count);

  public void MoveTo(long position) {
    if (position < 0 || position > this._data.Length)
      throw new InvalidDataException($"A QuickDraw record points at {position}; there are {this._data.Length} bytes.");

    this.Position = (int)position;
  }

  public int U8() => this.Take(1)[0];
  public int U16() => BinaryPrimitives.ReadUInt16BigEndian(this.Take(2));
  public int I16() => BinaryPrimitives.ReadInt16BigEndian(this.Take(2));
  public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(this.Take(4));

  public QuickDrawRect Rect() {
    var (top, left, bottom, right) = (this.I16(), this.I16(), this.I16(), this.I16());
    return new(top, left, bottom, right);
  }
}
