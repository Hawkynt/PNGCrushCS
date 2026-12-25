using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.DigitalMicrograph;

/// <summary>One entry of a DigitalMicrograph tag tree: a tag directory (group) or a tag holding typed values.</summary>
/// <remarks>
/// A value tag keeps its information array (<see cref="Info"/>) exactly as stored, and its values in
/// <see cref="Data"/> converted to little-endian whatever byte order the file used, so the tree can
/// be written back unchanged.
/// </remarks>
public sealed class DigitalMicrographTag {

  // Tag data types (Boothroyd, "Tag data types").
  internal const int Int16 = 2;
  internal const int Int32 = 3;
  internal const int UInt16 = 4;
  internal const int UInt32 = 5;
  internal const int Float32 = 6;
  internal const int Float64 = 7;
  internal const int Boolean = 8;
  internal const int Char = 9;
  internal const int Octet = 10;
  internal const int Int64 = 11;
  internal const int UInt64 = 12;
  internal const int Struct = 15;
  internal const int Array = 20;

  /// <summary>The tag's name; empty for the unnamed entries of lists such as <c>ImageList</c>.</summary>
  public string Name { get; init; } = string.Empty;

  /// <summary>Whether this is a tag directory rather than a value tag.</summary>
  public bool IsGroup { get; init; }

  /// <summary>The directory's sorted flag.</summary>
  public bool Sorted { get; init; } = true;

  /// <summary>The directory's open flag.</summary>
  public bool Open { get; init; }

  /// <summary>The directory's entries, in file order.</summary>
  public List<DigitalMicrographTag> Children { get; init; } = [];

  /// <summary>The value tag's information array: its data type and, for structs and arrays, their layout.</summary>
  public long[] Info { get; init; } = [];

  /// <summary>The value tag's values, little-endian.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The first child with this name, or <see langword="null"/>.</summary>
  public DigitalMicrographTag? this[string name] {
    get {
      foreach (var child in this.Children)
        if (child.Name == name)
          return child;
      return null;
    }
  }

  /// <summary>The entry at a <c>:</c>-separated path below this one, or <see langword="null"/>.</summary>
  public DigitalMicrographTag? Find(string path) {
    var current = this;
    foreach (var part in path.Split(':'))
      if ((current = current?[part]) == null)
        return null;
    return current;
  }

  /// <summary>Bytes in one value of a primitive tag data type.</summary>
  internal static int SizeOf(long type) => type switch {
    Int16 or UInt16 => 2,
    Int32 or UInt32 or Float32 => 4,
    Float64 or Int64 or UInt64 => 8,
    Boolean or Char or Octet => 1,
    _ => throw new NotSupportedException($"DigitalMicrograph tag data type {type} is not a primitive type."),
  };

  /// <summary>The primitive types of one element and the element count an information array describes.</summary>
  internal static (long[] Fields, long Count) Layout(long[] info) {
    if (info.Length == 0)
      throw new System.IO.InvalidDataException("DigitalMicrograph tag has an empty information array.");

    switch (info[0]) {
      case Struct:
        return (_StructFields(info, 0), 1);
      case Array when info.Length == 3 && info[1] != Struct:
        SizeOf(info[1]);
        if (info[2] < 0)
          throw new System.IO.InvalidDataException("DigitalMicrograph array has a negative length.");
        return ([info[1]], info[2]);
      case Array when info.Length >= 5 && info[1] == Struct:
        if (info[^1] < 0)
          throw new System.IO.InvalidDataException("DigitalMicrograph array has a negative length.");
        return (_StructFields(info[..^1], 1), info[^1]);
      case Array:
        throw new System.IO.InvalidDataException($"DigitalMicrograph array tag has a malformed {info.Length}-entry information array.");
      default:
        if (info.Length != 1)
          throw new System.IO.InvalidDataException($"DigitalMicrograph single-value tag has {info.Length} information entries.");
        SizeOf(info[0]);
        return ([info[0]], 1);
    }
  }

  /// <summary>A struct's field types: <c>15, 0, n, (0, type) * n</c> starting at <paramref name="start"/>.</summary>
  private static long[] _StructFields(long[] info, int start) {
    if (info.Length < start + 3)
      throw new System.IO.InvalidDataException("DigitalMicrograph struct tag has a truncated information array.");

    var count = info[start + 2];
    if (count < 0 || info.Length != start + 3 + 2 * count)
      throw new System.IO.InvalidDataException("DigitalMicrograph struct information array does not match its field count.");

    var fields = new long[count];
    for (var i = 0; i < count; ++i) {
      fields[i] = info[start + 4 + 2 * i];
      SizeOf(fields[i]);
    }

    return fields;
  }

  // ---- reading values ----

  /// <summary>The first value as a number, for single-value tags such as <c>DataType</c>.</summary>
  public double AsDouble() => this.IsGroup || this.Info.Length == 0 ? double.NaN : _Number(Layout(this.Info).Fields[0], this.Data);

  /// <summary>The first value as an integer.</summary>
  public long AsLong() => (long)this.AsDouble();

  /// <summary>An array of <c>uint16</c> values read as a UTF-16 string, the way DigitalMicrograph stores text.</summary>
  public string? AsString() {
    if (this.IsGroup || this.Info.Length != 3 || this.Info[0] != Array)
      return null;

    return this.Info[1] switch {
      UInt16 or Int16 => Encoding.Unicode.GetString(this.Data),
      Char or Octet => Encoding.Latin1.GetString(this.Data),
      _ => null,
    };
  }

  /// <summary>Every value of a struct tag (e.g. a calibration's origin and scale) as numbers.</summary>
  public double[] AsNumbers() {
    if (this.IsGroup)
      return [];

    var (fields, count) = Layout(this.Info);
    var result = new List<double>();
    var offset = 0;
    for (long i = 0; i < count && result.Count < 4096; ++i)
      foreach (var field in fields) {
        result.Add(_Number(field, this.Data.AsSpan(offset)));
        offset += SizeOf(field);
      }

    return result.ToArray();
  }

  private static double _Number(long type, ReadOnlySpan<byte> data) => type switch {
    Int16 => BinaryPrimitives.ReadInt16LittleEndian(data),
    UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(data),
    Int32 => BinaryPrimitives.ReadInt32LittleEndian(data),
    UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(data),
    Float32 => BinaryPrimitives.ReadSingleLittleEndian(data),
    Float64 => BinaryPrimitives.ReadDoubleLittleEndian(data),
    Int64 => BinaryPrimitives.ReadInt64LittleEndian(data),
    UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(data),
    Octet => (sbyte)data[0],
    _ => data[0],
  };

  // ---- building values ----

  internal static DigitalMicrographTag Group(string name, params DigitalMicrographTag[] children)
    => new() { Name = name, IsGroup = true, Children = [.. children] };

  internal static DigitalMicrographTag Value(string name, long type, ReadOnlySpan<byte> littleEndian)
    => new() { Name = name, Info = [type], Data = littleEndian.ToArray() };

  internal static DigitalMicrographTag Int(string name, int value) {
    var data = new byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(data, value);
    return Value(name, Int32, data);
  }

  internal static DigitalMicrographTag UInt(string name, uint value) {
    var data = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(data, value);
    return Value(name, UInt32, data);
  }

  internal static DigitalMicrographTag Float(string name, float value) {
    var data = new byte[4];
    BinaryPrimitives.WriteSingleLittleEndian(data, value);
    return Value(name, Float32, data);
  }

  internal static DigitalMicrographTag Text(string name, string value)
    => new() { Name = name, Info = [Array, UInt16, value.Length], Data = Encoding.Unicode.GetBytes(value) };

  internal static DigitalMicrographTag ArrayOf(string name, long elementType, byte[] littleEndian)
    => new() { Name = name, Info = [Array, elementType, littleEndian.Length / SizeOf(elementType)], Data = littleEndian };
}
