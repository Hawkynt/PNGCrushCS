using System;
using FileFormat.Codecs.Samples;

namespace FileFormat.PrincetonSpe;

/// <summary>What the numbers of an SPE file are: the <c>datatype</c> word at offset 108.</summary>
/// <remarks>The values of Table 4 of the SPE 3.0 manual; 1, 2, 5 and 6 are SPE 2.x only.</remarks>
public enum PrincetonSpeDataType : short {
  /// <summary>32-bit floating point (MonochromeFloating32).</summary>
  Float = 0,
  /// <summary>32-bit signed integers.</summary>
  Int32 = 1,
  /// <summary>16-bit signed integers.</summary>
  Int16 = 2,
  /// <summary>16-bit unsigned integers (MonochromeUnsigned16).</summary>
  UInt16 = 3,
  /// <summary>64-bit floating point.</summary>
  Double = 5,
  /// <summary>8-bit unsigned integers, as Table 4 has them; spexread takes them for signed.</summary>
  Byte = 6,
  /// <summary>32-bit unsigned integers (MonochromeUnsigned32).</summary>
  UInt32 = 8,
}

internal static class PrincetonSpeDataTypes {

  public static bool IsKnown(PrincetonSpeDataType type) => Enum.IsDefined(type);

  /// <summary>Whether SPE 3.0 has the type, which then has a <c>pixelFormat</c> name.</summary>
  public static bool IsVersion3(PrincetonSpeDataType type) => type is PrincetonSpeDataType.Float or PrincetonSpeDataType.UInt16 or PrincetonSpeDataType.UInt32;

  public static MeasuredSampleType SampleType(PrincetonSpeDataType type) => type switch {
    PrincetonSpeDataType.Float => MeasuredSampleType.Float32,
    PrincetonSpeDataType.Int32 => MeasuredSampleType.Int32,
    PrincetonSpeDataType.Int16 => MeasuredSampleType.Int16,
    PrincetonSpeDataType.UInt16 => MeasuredSampleType.UInt16,
    PrincetonSpeDataType.Double => MeasuredSampleType.Float64,
    PrincetonSpeDataType.Byte => MeasuredSampleType.Byte,
    PrincetonSpeDataType.UInt32 => MeasuredSampleType.UInt32,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
  };

  public static PrincetonSpeDataType? Of(MeasuredSampleType type) => type switch {
    MeasuredSampleType.Float32 => PrincetonSpeDataType.Float,
    MeasuredSampleType.Int32 => PrincetonSpeDataType.Int32,
    MeasuredSampleType.Int16 => PrincetonSpeDataType.Int16,
    MeasuredSampleType.UInt16 => PrincetonSpeDataType.UInt16,
    MeasuredSampleType.Float64 => PrincetonSpeDataType.Double,
    MeasuredSampleType.Byte => PrincetonSpeDataType.Byte,
    MeasuredSampleType.UInt32 => PrincetonSpeDataType.UInt32,
    _ => null,
  };

  public static int SizeOf(PrincetonSpeDataType type) => MeasuredSamples.SizeOf(SampleType(type));

  /// <summary>The <c>pixelFormat</c> of the frame data block (Table 6).</summary>
  public static string? PixelFormat(PrincetonSpeDataType type) => type switch {
    PrincetonSpeDataType.UInt16 => "MonochromeUnsigned16",
    PrincetonSpeDataType.UInt32 => "MonochromeUnsigned32",
    PrincetonSpeDataType.Float => "MonochromeFloating32",
    _ => null,
  };

  public static PrincetonSpeDataType? FromPixelFormat(string? name) => name switch {
    "MonochromeUnsigned16" => PrincetonSpeDataType.UInt16,
    "MonochromeUnsigned32" => PrincetonSpeDataType.UInt32,
    "MonochromeFloating32" => PrincetonSpeDataType.Float,
    _ => null,
  };
}
