using System;
using System.Collections.Generic;

namespace FileFormat.DigitalMicrograph;

/// <summary>One entry of a DigitalMicrograph <c>ImageList</c>.</summary>
public sealed class DigitalMicrographImage {

  /// <summary>The image <c>DataType</c> code (Boothroyd's table; 27 and 28 are the newer packed complex FFT types).</summary>
  public int DataType { get; init; }

  /// <summary>The axis lengths, x first. A spectrum has one, an image two, a stack or spectrum image three.</summary>
  public int[] Dimensions { get; init; } = [1, 1];

  /// <summary>The <c>Data</c> array, little-endian, exactly as many bytes as the dimensions and data type need.</summary>
  /// <remarks>For the packed complex types 27/28 this is the stored half-plane, (width / 2 + 1) complex values a row.</remarks>
  public byte[] Samples { get; init; } = [];

  /// <summary>The per-axis calibrations, one per dimension when the file had them.</summary>
  public IReadOnlyList<DigitalMicrographCalibration> Calibrations { get; init; } = [];

  /// <summary>The intensity calibration (<c>Calibrations:Brightness</c>), if present.</summary>
  public DigitalMicrographCalibration? Brightness { get; init; }

  /// <summary>The image's <c>Name</c>, if present.</summary>
  public string? Name { get; init; }

  /// <summary>Whether <c>Thumbnails</c> names this image as the file's thumbnail.</summary>
  public bool IsThumbnail { get; init; }

  public int Width => this.Dimensions[0];
  public int Height => this.Dimensions.Length > 1 ? this.Dimensions[1] : 1;

  /// <summary>The number of 2-D planes: the product of the axes after y.</summary>
  public int Planes {
    get {
      var planes = 1;
      for (var i = 2; i < this.Dimensions.Length; ++i)
        planes = checked(planes * this.Dimensions[i]);
      return planes;
    }
  }

  /// <summary>Bytes per pixel of an image data type, or 0 when the type is not supported.</summary>
  public static int BytesPerPixel(int dataType) => dataType switch {
    6 or 9 or 14 => 1,
    1 or 10 => 2,
    2 or 7 or 11 or 8 or 23 => 4,
    3 or 12 or 27 => 8,
    13 or 28 => 16,
    _ => 0,
  };

  /// <summary>The <c>Data</c> tag element type that stores an image data type.</summary>
  internal static long ElementType(int dataType) => dataType switch {
    1 => DigitalMicrographTag.Int16,
    2 or 3 or 27 => DigitalMicrographTag.Float32,
    6 or 14 => DigitalMicrographTag.Octet,
    7 => DigitalMicrographTag.Int32,
    8 or 23 => DigitalMicrographTag.UInt32,
    9 => DigitalMicrographTag.Octet,
    10 => DigitalMicrographTag.UInt16,
    11 => DigitalMicrographTag.UInt32,
    12 or 13 or 28 => DigitalMicrographTag.Float64,
    _ => throw new NotSupportedException($"DigitalMicrograph image data type {dataType} is not supported."),
  };

  /// <summary>A readable name for an image data type.</summary>
  public static string NameOf(int dataType) => dataType switch {
    1 => "int16",
    2 => "float32",
    3 => "complex64",
    5 => "packed complex (DM2)",
    6 => "uint8",
    7 => "int32",
    8 => "RGB",
    9 => "int8",
    10 => "uint16",
    11 => "uint32",
    12 => "float64",
    13 => "complex128",
    14 => "binary",
    23 => "RGBA",
    27 => "packed complex64",
    28 => "packed complex128",
    _ => $"type {dataType}",
  };
}
