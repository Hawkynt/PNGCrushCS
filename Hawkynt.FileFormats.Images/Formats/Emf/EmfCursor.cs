using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>Reads the fields of one record in order and refuses to run past its end.</summary>
internal ref struct EmfCursor(ReadOnlySpan<byte> data) {

  private readonly ReadOnlySpan<byte> _data = data;

  /// <summary>How far into the record the next field lies.</summary>
  public int Position { get; private set; }

  /// <summary>How many bytes of the record are left.</summary>
  public readonly int Remaining => this._data.Length - this.Position;

  /// <summary>Takes the given number of bytes.</summary>
  public ReadOnlySpan<byte> Bytes(int count) {
    if (count < 0 || count > this.Remaining)
      throw new InvalidDataException($"A metafile record ends {count - (long)this.Remaining} bytes before what it announces.");

    var part = this._data.Slice(this.Position, count);
    this.Position += count;
    return part;
  }

  /// <summary>Takes everything that is left.</summary>
  public ReadOnlySpan<byte> Rest() => this.Bytes(this.Remaining);

  public void Skip(int count) => this.Bytes(count);

  public byte U8() => this.Bytes(1)[0];
  public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(this.Bytes(2));
  public short I16() => BinaryPrimitives.ReadInt16LittleEndian(this.Bytes(2));
  public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(this.Bytes(4));
  public int I32() => BinaryPrimitives.ReadInt32LittleEndian(this.Bytes(4));

  public double F32() {
    var value = BinaryPrimitives.ReadSingleLittleEndian(this.Bytes(4));
    return float.IsFinite(value) ? value : throw new InvalidDataException("A metafile record holds a coordinate that is not a number.");
  }

  /// <summary>Reads how many items follow and checks that the record is long enough for them.</summary>
  public int Count(int bytesPerItem) {
    var count = this.U32();
    return count <= (uint)(this.Remaining / bytesPerItem)
      ? (int)count
      : throw new InvalidDataException($"A metafile record announces {count} items and has room for {this.Remaining / bytesPerItem}.");
  }

  /// <summary>A point of two 32-bit whole numbers, or of two 16-bit ones.</summary>
  public (double X, double Y) Point(bool small = false) => small ? (this.I16(), this.I16()) : (this.I32(), this.I32());

  public (double X, double Y) PointF() => (this.F32(), this.F32());

  /// <summary>An EMF+ colour, which is written blue first.</summary>
  public Rgba32 Argb() {
    var value = this.U32();
    return new((byte)(value >> 16), (byte)(value >> 8), (byte)value, (byte)(value >> 24));
  }

  /// <summary>A GDI colour, which is written red first and has no alpha.</summary>
  public Rgba32 ColorRef() {
    var value = this.U32();
    return new((byte)value, (byte)(value >> 8), (byte)(value >> 16), 255);
  }

  /// <summary>A transform, in the order both metafile kinds and <see cref="Matrix2D"/> share.</summary>
  public Matrix2D Matrix() => new(this.F32(), this.F32(), this.F32(), this.F32(), this.F32(), this.F32());

  /// <summary>UTF-16 text of the given number of characters.</summary>
  public string Text(int characters) {
    if (characters < 0 || characters > this.Remaining / 2)
      throw new InvalidDataException($"A metafile record announces {characters} characters of text and has room for {this.Remaining / 2}.");

    return System.Text.Encoding.Unicode.GetString(this.Bytes(characters * 2));
  }
}
