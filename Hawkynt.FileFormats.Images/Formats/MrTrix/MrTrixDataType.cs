using System;
using FileFormat.ScientificVolume;

namespace FileFormat.MrTrix;

/// <summary>What the voxels of an MRtrix image are stored as: a type and a byte order.</summary>
/// <param name="Type">The type.</param>
/// <param name="IsBigEndian">Whether the most significant byte comes first; meaningless for bytes and bits.</param>
public readonly record struct MrTrixDataType(VolumeSampleType Type, bool IsBigEndian) {

  /// <summary>Reads a <c>datatype:</c> value such as <c>UInt16LE</c>, in any case.</summary>
  /// <remarks>A type of more than a byte without <c>LE</c> or <c>BE</c> is in the writer's byte order, which MRtrix takes to be its own; here little-endian, as on every machine MRtrix is built for today.</remarks>
  public static MrTrixDataType? Parse(string text) {
    var name = text.Trim().ToLowerInvariant();
    var isBigEndian = false;
    if (name.EndsWith("le", StringComparison.Ordinal) || name.EndsWith("be", StringComparison.Ordinal)) {
      isBigEndian = name.EndsWith("be", StringComparison.Ordinal);
      name = name[..^2];
      if (name is "int8" or "uint8" or "bit")
        return null;
    }

    VolumeSampleType? type = name switch {
      "bit" => VolumeSampleType.Bit,
      "int8" => VolumeSampleType.Int8,
      "uint8" => VolumeSampleType.UInt8,
      "int16" => VolumeSampleType.Int16,
      "uint16" => VolumeSampleType.UInt16,
      "int32" => VolumeSampleType.Int32,
      "uint32" => VolumeSampleType.UInt32,
      "int64" => VolumeSampleType.Int64,
      "uint64" => VolumeSampleType.UInt64,
      "float32" => VolumeSampleType.Float32,
      "float64" => VolumeSampleType.Float64,
      "cfloat32" => VolumeSampleType.ComplexFloat32,
      "cfloat64" => VolumeSampleType.ComplexFloat64,
      _ => null,
    };
    return type is { } found ? new(found, isBigEndian && VolumeSamples.BytesPer(found) > 1) : null;
  }

  /// <summary>The name MRtrix writes, such as <c>Float32LE</c> or <c>Bit</c>.</summary>
  public override string ToString() {
    var name = this.Type switch {
      VolumeSampleType.Bit => "Bit",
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
      VolumeSampleType.ComplexFloat32 => "CFloat32",
      _ => "CFloat64",
    };
    return VolumeSamples.BytesPer(this.Type) > 1 ? name + (this.IsBigEndian ? "BE" : "LE") : name;
  }
}
