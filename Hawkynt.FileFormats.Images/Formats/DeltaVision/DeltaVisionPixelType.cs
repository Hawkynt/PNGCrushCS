using FileFormat.Codecs.Samples;

namespace FileFormat.DeltaVision;

/// <summary>How a DeltaVision sample is stored, as the PixelType field at byte 12 says.</summary>
public enum DeltaVisionPixelType {

  /// <summary>One byte. The IVE manual calls it signed; mrc, Bio-Formats and the microscopes treat it as unsigned.</summary>
  Byte = 0,

  /// <summary>Signed 16-bit integer.</summary>
  Short = 1,

  /// <summary>32-bit floating point.</summary>
  Float = 2,

  /// <summary>Two signed 16-bit integers, real part first.</summary>
  ComplexShort = 3,

  /// <summary>Two 32-bit floats, real part first.</summary>
  Complex = 4,

  /// <summary>Signed 16-bit integer, as written for EM tomography.</summary>
  EmTomography = 5,

  /// <summary>Unsigned 16-bit integer.</summary>
  UShort = 6,

  /// <summary>Signed 32-bit integer.</summary>
  Long = 7,
}

/// <summary>How the sections of a DeltaVision file follow one another.</summary>
public enum DeltaVisionSequence {

  /// <summary>z fastest, then time, then wavelength: processed images.</summary>
  Ztw = 0,

  /// <summary>Wavelength fastest, then z, then time: images as the microscope takes them.</summary>
  Wzt = 1,

  /// <summary>z fastest, then wavelength, then time.</summary>
  Zwt = 2,
}

internal static class DeltaVisionPixelTypes {

  public static bool IsKnown(int type) => type is >= 0 and <= 7;

  public static MeasuredSampleType SampleType(DeltaVisionPixelType type) => type switch {
    DeltaVisionPixelType.Byte => MeasuredSampleType.Byte,
    DeltaVisionPixelType.Short or DeltaVisionPixelType.EmTomography => MeasuredSampleType.Int16,
    DeltaVisionPixelType.Float => MeasuredSampleType.Float32,
    DeltaVisionPixelType.ComplexShort => MeasuredSampleType.ComplexInt16,
    DeltaVisionPixelType.Complex => MeasuredSampleType.ComplexFloat32,
    DeltaVisionPixelType.UShort => MeasuredSampleType.UInt16,
    _ => MeasuredSampleType.Int32,
  };

  public static DeltaVisionPixelType? Of(MeasuredSampleType type) => type switch {
    MeasuredSampleType.Byte => DeltaVisionPixelType.Byte,
    MeasuredSampleType.Int16 => DeltaVisionPixelType.Short,
    MeasuredSampleType.Float32 => DeltaVisionPixelType.Float,
    MeasuredSampleType.ComplexInt16 => DeltaVisionPixelType.ComplexShort,
    MeasuredSampleType.ComplexFloat32 => DeltaVisionPixelType.Complex,
    MeasuredSampleType.UInt16 => DeltaVisionPixelType.UShort,
    MeasuredSampleType.Int32 => DeltaVisionPixelType.Long,
    _ => null,
  };
}
