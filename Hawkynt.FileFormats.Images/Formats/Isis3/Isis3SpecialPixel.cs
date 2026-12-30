using System;

namespace FileFormat.Isis3;

/// <summary>What a sample stands for when it is not a measurement.</summary>
public enum Isis3SpecialPixel {
  /// <summary>It is a measurement.</summary>
  None,
  /// <summary>There is no data (NULL).</summary>
  Null,
  /// <summary>A computation gave less than the sample type can hold (LRS).</summary>
  LowRepresentationSaturation,
  /// <summary>The instrument was below what it can measure (LIS).</summary>
  LowInstrumentSaturation,
  /// <summary>The instrument was above what it can measure (HIS).</summary>
  HighInstrumentSaturation,
  /// <summary>A computation gave more than the sample type can hold (HRS).</summary>
  HighRepresentationSaturation,
}

/// <summary>The samples that are no measurements. The numbers are those of ISIS's <c>SpecialPixel.h</c>.</summary>
internal static class Isis3SpecialPixels {

  /// <summary>The fraction that stands for less than fractions of 32 bits can hold.</summary>
  public static double RealTooLow { get; } = BitConverter.UInt32BitsToSingle(0xFF7FFFFC);

  /// <summary>The fraction that stands for more than fractions of 32 bits can hold.</summary>
  public static double RealTooHigh { get; } = BitConverter.UInt32BitsToSingle(0xFF7FFFFF);

  private static readonly double _realNull = BitConverter.UInt32BitsToSingle(0xFF7FFFFB);
  private static readonly double _realMinimum = BitConverter.UInt32BitsToSingle(0xFF7FFFFA);
  private static readonly double _doubleNull = BitConverter.UInt64BitsToDouble(0xFFEFFFFFFFFFFFFB);
  private static readonly double _doubleMinimum = BitConverter.UInt64BitsToDouble(0xFFEFFFFFFFFFFFFA);

  /// <summary>The smallest and the largest measurement a type can hold.</summary>
  public static (double Lowest, double Highest) RangeOf(Isis3PixelType type) => type switch {
    Isis3PixelType.UnsignedByte => (1, 254),
    Isis3PixelType.UnsignedWord => (3, 65522),
    Isis3PixelType.SignedWord => (-32752, 32767),
    Isis3PixelType.UnsignedInteger => (3, 4294967282),
    Isis3PixelType.Real => (_realMinimum, float.MaxValue),
    _ => (_doubleMinimum, double.MaxValue),
  };

  /// <summary>What a sample stands for.</summary>
  /// <remarks>
  /// Whatever lies below the smallest measurement without being one of the five is low saturation to ISIS. Between
  /// the largest measurement and the markers of the unsigned types ISIS and GDAL see measurements, and so does this.
  /// </remarks>
  public static Isis3SpecialPixel KindOf(Isis3PixelType type, double sample) {
    if (double.IsNaN(sample))
      return Isis3SpecialPixel.Null;

    return type switch {
      Isis3PixelType.UnsignedByte => sample switch {
        0 => Isis3SpecialPixel.Null,
        255 => Isis3SpecialPixel.HighRepresentationSaturation,
        _ => Isis3SpecialPixel.None,
      },
      Isis3PixelType.UnsignedWord => _Unsigned(sample, ushort.MaxValue),
      Isis3PixelType.UnsignedInteger => _Unsigned(sample, uint.MaxValue),
      Isis3PixelType.SignedWord => sample >= -32752 ? Isis3SpecialPixel.None : _Below(sample, static at => -32768 + at),
      Isis3PixelType.Real => sample >= _realMinimum ? Isis3SpecialPixel.None : _Below(sample, static at => BitConverter.UInt32BitsToSingle(0xFF7FFFFB + (uint)at)),
      _ => sample >= _doubleMinimum ? Isis3SpecialPixel.None : _Below(sample, static at => BitConverter.UInt64BitsToDouble(0xFFEFFFFFFFFFFFFB + (ulong)at)),
    };
  }

  /// <summary>The sample that says there is no data.</summary>
  public static double NullOf(Isis3PixelType type) => type switch {
    Isis3PixelType.SignedWord => -32768,
    Isis3PixelType.Real => _realNull,
    Isis3PixelType.Double => _doubleNull,
    _ => 0,
  };

  private static Isis3SpecialPixel _Unsigned(double sample, double last) => sample switch {
    0 => Isis3SpecialPixel.Null,
    1 => Isis3SpecialPixel.LowRepresentationSaturation,
    2 => Isis3SpecialPixel.LowInstrumentSaturation,
    _ when sample == last - 1 => Isis3SpecialPixel.HighInstrumentSaturation,
    _ when sample == last => Isis3SpecialPixel.HighRepresentationSaturation,
    _ => Isis3SpecialPixel.None,
  };

  /// <summary>The signed types have all five below their measurements, in the order the enumeration has them.</summary>
  private static Isis3SpecialPixel _Below(double sample, Func<int, double> marker) {
    for (var i = 0; i < 5; ++i)
      if (sample == marker(i))
        return Isis3SpecialPixel.Null + i;

    return Isis3SpecialPixel.LowRepresentationSaturation;
  }
}
