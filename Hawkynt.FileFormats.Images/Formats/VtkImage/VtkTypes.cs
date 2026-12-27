using System;
using FileFormat.ScientificVolume;

namespace FileFormat.VtkImage;

/// <summary>The names VTK gives its number types in legacy and XML files.</summary>
internal static class VtkTypes {

  /// <summary>A legacy type name, in any case, as <c>vtkDataReader::ReadArray</c> knows them.</summary>
  /// <remarks><c>long</c> and <c>unsigned_long</c> are as wide as a C <c>long</c> of the writer; taken as 64 bits, as on the 64-bit Unix builds of VTK that still write them.</remarks>
  public static VolumeSampleType? FromLegacy(string name) => name.ToLowerInvariant() switch {
    "bit" => VolumeSampleType.Bit,
    "char" or "signed_char" => VolumeSampleType.Int8,
    "unsigned_char" => VolumeSampleType.UInt8,
    "short" => VolumeSampleType.Int16,
    "unsigned_short" => VolumeSampleType.UInt16,
    "int" or "vtkidtype" => VolumeSampleType.Int32,
    "unsigned_int" => VolumeSampleType.UInt32,
    "long" or "vtktypeint64" => VolumeSampleType.Int64,
    "unsigned_long" or "vtktypeuint64" => VolumeSampleType.UInt64,
    "float" => VolumeSampleType.Float32,
    "double" => VolumeSampleType.Float64,
    _ => null,
  };

  /// <summary>The legacy name written for a type; 64-bit whole numbers by VTK's unambiguous names.</summary>
  public static string ToLegacy(VolumeSampleType type) => type switch {
    VolumeSampleType.Bit => "bit",
    VolumeSampleType.Int8 => "char",
    VolumeSampleType.UInt8 => "unsigned_char",
    VolumeSampleType.Int16 => "short",
    VolumeSampleType.UInt16 => "unsigned_short",
    VolumeSampleType.Int32 => "int",
    VolumeSampleType.UInt32 => "unsigned_int",
    VolumeSampleType.Int64 => "vtktypeint64",
    VolumeSampleType.UInt64 => "vtktypeuint64",
    VolumeSampleType.Float32 => "float",
    VolumeSampleType.Float64 => "double",
    _ => throw new ArgumentException($"VTK has no {type} numbers."),
  };

  /// <summary>An XML type name.</summary>
  public static VolumeSampleType? FromXml(string name) => name switch {
    "Int8" or "Char" => VolumeSampleType.Int8,
    "UInt8" => VolumeSampleType.UInt8,
    "Int16" => VolumeSampleType.Int16,
    "UInt16" => VolumeSampleType.UInt16,
    "Int32" => VolumeSampleType.Int32,
    "UInt32" => VolumeSampleType.UInt32,
    "Int64" => VolumeSampleType.Int64,
    "UInt64" => VolumeSampleType.UInt64,
    "Float32" => VolumeSampleType.Float32,
    "Float64" => VolumeSampleType.Float64,
    _ => null,
  };

  /// <summary>The XML name written for a type.</summary>
  public static string ToXml(VolumeSampleType type) => type switch {
    VolumeSampleType.Int8 => "Int8",
    VolumeSampleType.UInt8 => "UInt8",
    VolumeSampleType.Int16 => "Int16",
    VolumeSampleType.UInt16 => "UInt16",
    VolumeSampleType.Int32 => "Int32",
    VolumeSampleType.UInt32 => "UInt32",
    VolumeSampleType.Int64 => "Int64",
    VolumeSampleType.UInt64 => "UInt64",
    VolumeSampleType.Float32 => "Float32",
    VolumeSampleType.Float64 => "Float64",
    _ => throw new ArgumentException($"VTK's XML files have no {type} numbers."),
  };
}
