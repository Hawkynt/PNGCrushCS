using System;
using System.Buffers.Binary;

namespace FileFormat.MetaRaster;

/// <summary>What the samples of a raster are. The names are those of the header.</summary>
public enum MetaRasterSampleType {
  Byte,
  Int8,
  UInt16,
  Int16,
  UInt32,
  Int32,
  UInt64,
  Int64,
  Float32,
  Float64,
}

/// <summary>Reads and writes little-endian samples.</summary>
internal static class MetaRasterSamples {

  public static int SizeOf(MetaRasterSampleType type) => type switch {
    MetaRasterSampleType.Byte or MetaRasterSampleType.Int8 => 1,
    MetaRasterSampleType.UInt16 or MetaRasterSampleType.Int16 => 2,
    MetaRasterSampleType.UInt32 or MetaRasterSampleType.Int32 or MetaRasterSampleType.Float32 => 4,
    _ => 8,
  };

  public static bool IsFraction(MetaRasterSampleType type) => type is MetaRasterSampleType.Float32 or MetaRasterSampleType.Float64;

  /// <summary>The smallest and largest number a type holds; of 64-bit types those a double can express.</summary>
  public static (double Lowest, double Highest) RangeOf(MetaRasterSampleType type) => type switch {
    MetaRasterSampleType.Byte => (byte.MinValue, byte.MaxValue),
    MetaRasterSampleType.Int8 => (sbyte.MinValue, sbyte.MaxValue),
    MetaRasterSampleType.UInt16 => (ushort.MinValue, ushort.MaxValue),
    MetaRasterSampleType.Int16 => (short.MinValue, short.MaxValue),
    MetaRasterSampleType.UInt32 => (uint.MinValue, uint.MaxValue),
    MetaRasterSampleType.Int32 => (int.MinValue, int.MaxValue),
    MetaRasterSampleType.UInt64 => (0, 18446744073709549568d),
    MetaRasterSampleType.Int64 => (long.MinValue, 9223372036854774784d),
    MetaRasterSampleType.Float32 => (float.MinValue, float.MaxValue),
    _ => (double.MinValue, double.MaxValue),
  };

  public static double Load(ReadOnlySpan<byte> sample, MetaRasterSampleType type) => type switch {
    MetaRasterSampleType.Byte => sample[0],
    MetaRasterSampleType.Int8 => (sbyte)sample[0],
    MetaRasterSampleType.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(sample),
    MetaRasterSampleType.Int16 => BinaryPrimitives.ReadInt16LittleEndian(sample),
    MetaRasterSampleType.UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(sample),
    MetaRasterSampleType.Int32 => BinaryPrimitives.ReadInt32LittleEndian(sample),
    MetaRasterSampleType.UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(sample),
    MetaRasterSampleType.Int64 => BinaryPrimitives.ReadInt64LittleEndian(sample),
    MetaRasterSampleType.Float32 => BinaryPrimitives.ReadSingleLittleEndian(sample),
    _ => BinaryPrimitives.ReadDoubleLittleEndian(sample),
  };

  /// <summary>Stores a number, rounded and held to what the type can hold.</summary>
  public static void Store(Span<byte> sample, MetaRasterSampleType type, double value) {
    if (!IsFraction(type)) {
      var (lowest, highest) = RangeOf(type);
      value = double.IsNaN(value) ? 0 : Math.Clamp(Math.Round(value), lowest, highest);
    }

    switch (type) {
      case MetaRasterSampleType.Byte: sample[0] = (byte)value; break;
      case MetaRasterSampleType.Int8: sample[0] = (byte)(sbyte)value; break;
      case MetaRasterSampleType.UInt16: BinaryPrimitives.WriteUInt16LittleEndian(sample, (ushort)value); break;
      case MetaRasterSampleType.Int16: BinaryPrimitives.WriteInt16LittleEndian(sample, (short)value); break;
      case MetaRasterSampleType.UInt32: BinaryPrimitives.WriteUInt32LittleEndian(sample, (uint)value); break;
      case MetaRasterSampleType.Int32: BinaryPrimitives.WriteInt32LittleEndian(sample, (int)value); break;
      case MetaRasterSampleType.UInt64: BinaryPrimitives.WriteUInt64LittleEndian(sample, (ulong)value); break;
      case MetaRasterSampleType.Int64: BinaryPrimitives.WriteInt64LittleEndian(sample, (long)value); break;
      case MetaRasterSampleType.Float32: BinaryPrimitives.WriteSingleLittleEndian(sample, (float)value); break;
      default: BinaryPrimitives.WriteDoubleLittleEndian(sample, value); break;
    }
  }

  /// <summary>Turns the bytes of every sample round.</summary>
  public static void Swap(Span<byte> samples, int size) {
    if (size > 1)
      for (var i = 0; i + size <= samples.Length; i += size)
        samples.Slice(i, size).Reverse();
  }
}
