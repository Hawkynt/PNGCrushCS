using System;
using FileFormat.Codecs.Samples;

namespace FileFormat.ImagicStack;

/// <summary>How the densities of an IMAGIC pair are stored: the four characters of TYPE, IDAT1(15).</summary>
public enum ImagicStackDataType {
  /// <summary>PACK: one unsigned byte.</summary>
  Pack,
  /// <summary>INTG: a 16-bit signed integer.</summary>
  Intg,
  /// <summary>LONG: a 32-bit signed integer.</summary>
  Long,
  /// <summary>LRGE: a 64-bit signed integer.</summary>
  Lrge,
  /// <summary>REAL: a 32-bit float.</summary>
  Real,
  /// <summary>DBLE: a 64-bit float.</summary>
  Dble,
  /// <summary>COMP: two REAL values, the real part first.</summary>
  Comp,
  /// <summary>RECO: the old IMAGIC-5 complex type with 0 in the imaginary part, read as COMP.</summary>
  Reco,
}

internal static class ImagicStackDataTypes {

  public static string Code(ImagicStackDataType type) => type switch {
    ImagicStackDataType.Pack => "PACK",
    ImagicStackDataType.Intg => "INTG",
    ImagicStackDataType.Long => "LONG",
    ImagicStackDataType.Lrge => "LRGE",
    ImagicStackDataType.Real => "REAL",
    ImagicStackDataType.Dble => "DBLE",
    ImagicStackDataType.Comp => "COMP",
    ImagicStackDataType.Reco => "RECO",
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
  };

  public static ImagicStackDataType? Of(ReadOnlySpan<byte> code) => code switch {
    [(byte)'P', (byte)'A', (byte)'C', (byte)'K'] => ImagicStackDataType.Pack,
    [(byte)'I', (byte)'N', (byte)'T', (byte)'G'] => ImagicStackDataType.Intg,
    [(byte)'L', (byte)'O', (byte)'N', (byte)'G'] => ImagicStackDataType.Long,
    [(byte)'L', (byte)'R', (byte)'G', (byte)'E'] => ImagicStackDataType.Lrge,
    [(byte)'R', (byte)'E', (byte)'A', (byte)'L'] => ImagicStackDataType.Real,
    [(byte)'D', (byte)'B', (byte)'L', (byte)'E'] => ImagicStackDataType.Dble,
    [(byte)'C', (byte)'O', (byte)'M', (byte)'P'] => ImagicStackDataType.Comp,
    [(byte)'R', (byte)'E', (byte)'C', (byte)'O'] => ImagicStackDataType.Reco,
    _ => null,
  };

  public static MeasuredSampleType SampleType(ImagicStackDataType type) => type switch {
    ImagicStackDataType.Pack => MeasuredSampleType.Byte,
    ImagicStackDataType.Intg => MeasuredSampleType.Int16,
    ImagicStackDataType.Long => MeasuredSampleType.Int32,
    ImagicStackDataType.Lrge => MeasuredSampleType.Int64,
    ImagicStackDataType.Real => MeasuredSampleType.Float32,
    ImagicStackDataType.Dble => MeasuredSampleType.Float64,
    ImagicStackDataType.Comp or ImagicStackDataType.Reco => MeasuredSampleType.ComplexFloat32,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
  };

  public static ImagicStackDataType? Of(MeasuredSampleType type) => type switch {
    MeasuredSampleType.Byte => ImagicStackDataType.Pack,
    MeasuredSampleType.Int16 => ImagicStackDataType.Intg,
    MeasuredSampleType.Int32 => ImagicStackDataType.Long,
    MeasuredSampleType.Int64 => ImagicStackDataType.Lrge,
    MeasuredSampleType.Float32 => ImagicStackDataType.Real,
    MeasuredSampleType.Float64 => ImagicStackDataType.Dble,
    _ => null,
  };

  public static int SizeOf(ImagicStackDataType type) => MeasuredSamples.SizeOf(SampleType(type));

  public static bool IsFloatingPoint(ImagicStackDataType type) => type is ImagicStackDataType.Real or ImagicStackDataType.Dble or ImagicStackDataType.Comp or ImagicStackDataType.Reco;
}
