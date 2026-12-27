using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Samples;
using FileFormat.Core;

namespace FileFormat.TiaSeries;

/// <summary>What one element of a series holds.</summary>
public enum TiaElementKind {
  /// <summary>DataTypeID 0x4120: a 1-D array, a spectrum.</summary>
  Spectrum = 0x4120,
  /// <summary>DataTypeID 0x4122: a 2-D array, an image.</summary>
  Image = 0x4122,
}

/// <summary>What the tag of every element holds.</summary>
public enum TiaTagKind {
  /// <summary>TagTypeID 0x4152: the time only.</summary>
  Time = 0x4152,
  /// <summary>TagTypeID 0x4142: the time and a 2-D position.</summary>
  TimeAndPosition = 0x4142,
}

/// <summary>The type of the numbers of an element, its DataType word.</summary>
public enum TiaDataType : short {
  UInt8 = 1,
  UInt16 = 2,
  UInt32 = 3,
  Int8 = 4,
  Int16 = 5,
  Int32 = 6,
  Float32 = 7,
  Float64 = 8,
  /// <summary>Two 4-byte floats.</summary>
  Complex8 = 9,
  /// <summary>Two 8-byte floats.</summary>
  Complex16 = 10,
}

/// <summary>A calibration: the value at one element and the step between elements.</summary>
public readonly record struct TiaCalibration(double Offset, double Delta, int Element);

/// <summary>One dimension of the scan the elements were recorded on.</summary>
public sealed record TiaDimension(int Size, TiaCalibration Calibration, string Description, string Units);

/// <summary>The tag of an element: when, and for a scan where, it was recorded.</summary>
public readonly record struct TiaTag(int Time, double? PositionX, double? PositionY);

/// <summary>One element: a spectrum (<see cref="Height"/> 1) or an image, its numbers little-endian as the file has them.</summary>
/// <param name="Samples">Row after row, the first row the bottom one, as ncempy and RosettaSciIO read them.</param>
public sealed record TiaElement(int Width, int Height, TiaDataType DataType, TiaCalibration CalibrationX, TiaCalibration? CalibrationY, byte[] Samples, TiaTag? Tag);

/// <summary>A FEI/Thermo Fisher TIA (ES Vision, Emispec) series file, .ser: images or spectra recorded along a scan.</summary>
/// <remarks>
/// Laid out after the Emispec "Series File Format" with FEI's changes, as Chris Boothroyd reproduces it; see <c>SPEC.md</c>.
/// Every element is a page, a spectrum one row high. The numbers are counts, not brightnesses: whole numbers from 0 to 255
/// or 65535 are shown as they are, anything else spread over sixteen bits between the lowest and highest number of the
/// whole series. Rows are stored bottom first and drawn top first. Read only: there is no oracle for written series, and
/// the .emi beside them is undocumented.
/// </remarks>
public sealed class TiaSeriesFile
  : IImageFormatReader<TiaSeriesFile>, IImageToRawImage<TiaSeriesFile>, IImageInfoReader<TiaSeriesFile>, IMultiImageFileFormat<TiaSeriesFile> {

  /// <summary>What the text entries a picture of a series carries start with.</summary>
  internal const string KeywordPrefix = "TIA.";

  private MeasuredSamples.Scale? _scale;

  static string IImageFormatMetadata<TiaSeriesFile>.PrimaryExtension => ".ser";
  static string[] IImageFormatMetadata<TiaSeriesFile>.FileExtensions => [".ser"];
  static TiaSeriesFile IImageFormatReader<TiaSeriesFile>.FromSpan(ReadOnlySpan<byte> data) => TiaSeriesReader.FromSpan(data);
  static TiaSeriesFile IImageFormatReader<TiaSeriesFile>.FromFile(FileInfo file) => TiaSeriesReader.FromFile(file);

  /// <summary>'II', the series ID 0x0197 and version 0x0210 or 0x0220.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 6 && header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x97 && header[3] == 0x01
       && header[5] == 0x02 && header[4] is 0x10 or 0x20 ? true : null;

  /// <summary>SeriesVersion: 0x0210 with 4-byte offsets, 0x0220 with 8-byte ones.</summary>
  public int Version { get; init; }

  /// <summary>What every element holds.</summary>
  public TiaElementKind Kind { get; init; }

  /// <summary>What every tag holds.</summary>
  public TiaTagKind TagKind { get; init; }

  /// <summary>How many elements the scan has room for (TotalNumberElements).</summary>
  public int TotalElements { get; init; }

  /// <summary>The dimensions of the scan.</summary>
  public IReadOnlyList<TiaDimension> Dimensions { get; init; } = [];

  /// <summary>The elements written, ValidNumberElements of them.</summary>
  public IReadOnlyList<TiaElement> Elements { get; init; } = [];

  /// <summary>The <c>ObjectInfo</c> XML of the .emi file beside the series, where there is one.</summary>
  public string? EmiObjectInfo { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = TiaSeriesReader.FromSpan(header);
      var first = file.Elements[0];
      return new ImageInfo(first.Width, first.Height, first.DataType is TiaDataType.UInt8 ? 8 : 16, "Grayscale", "None", file.Elements.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many elements there are.</summary>
  public static int ImageCount(TiaSeriesFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Elements.Count;
  }

  /// <summary>Draws the first element.</summary>
  public static RawImage ToRawImage(TiaSeriesFile file) => ToRawImage(file, 0);

  /// <summary>Draws an element, its last stored row at the top.</summary>
  public static RawImage ToRawImage(TiaSeriesFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Elements.Count);

    var element = file.Elements[index];
    var type = TiaSeriesReader.SampleType(element.DataType);
    file._scale ??= MeasuredSamples.Measure(file.Elements.Select(static e => e.Samples).ToArray(), type, false);
    var row = element.Width * MeasuredSamples.SizeOf(type);
    var flipped = new byte[element.Samples.Length];
    for (var y = 0; y < element.Height; ++y)
      element.Samples.AsSpan((element.Height - 1 - y) * row, row).CopyTo(flipped.AsSpan(y * row));

    return MeasuredSamples.Picture(flipped, element.Width, element.Height, type, false, file._scale, KeywordPrefix);
  }
}
