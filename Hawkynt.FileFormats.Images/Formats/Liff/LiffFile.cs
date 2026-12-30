using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Liff;

/// <summary>An Openlab LIFF file (.liff): named planes, each a QuickDraw picture (version 2) or LZO1X-packed samples (version 5).</summary>
/// <remarks>
/// Written by Improvision's (later PerkinElmer's) Openlab for microscopy. No description of the format is public; this
/// follows what Bio-Formats reads, see SPEC.md. Every plane is an image of its own here.
/// </remarks>
[FormatMagicBytes([0x00, 0x00, 0xFF, 0xFF, 0x69, 0x6D, 0x70, 0x72])]
public sealed class LiffFile :
  IImageFormatReader<LiffFile>, IImageToRawImage<LiffFile>, IImageFromRawImage<LiffFile>, IImageFormatWriter<LiffFile>,
  IMultiImageFileFormat<LiffFile> {

  static string IImageFormatMetadata<LiffFile>.PrimaryExtension => ".liff";
  static string[] IImageFormatMetadata<LiffFile>.FileExtensions => [".liff"];
  static FormatCapability IImageFormatMetadata<LiffFile>.Capabilities => FormatCapability.MultiImage;
  static LiffFile IImageFormatReader<LiffFile>.FromSpan(ReadOnlySpan<byte> data) => LiffReader.FromSpan(data);
  static byte[] IImageFormatWriter<LiffFile>.ToBytes(LiffFile file) => LiffWriter.ToBytes(file);
  static bool? IImageFormatMetadata<LiffFile>.MatchesSignature(ReadOnlySpan<byte> header) => LiffReader.Claims(header);

  /// <summary>2 (QuickDraw planes) or 5 (LZO1X planes).</summary>
  public int Version { get; init; } = 5;

  /// <summary>The ID seed of the header.</summary>
  public ushort IdSeed { get; init; }

  /// <summary>The planes, in the order of the file.</summary>
  public IReadOnlyList<LiffPlane> Planes { get; init; } = [];

  /// <summary>Size of a pixel across, from the calibration tag, if there is one.</summary>
  public double? XCalibration { get; init; }

  /// <summary>Size of a pixel down, from the calibration tag, if there is one.</summary>
  public double? YCalibration { get; init; }

  public static int ImageCount(LiffFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Planes.Count;
  }

  public static RawImage ToRawImage(LiffFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(LiffFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Planes.Count);
    return file.Planes[index].Image;
  }

  /// <summary>A version 5 file of one plane; see <see cref="PlaneOf"/>.</summary>
  public static LiffFile FromRawImage(RawImage image) => new() { Planes = [PlaneOf(image, "Plane 1")] };

  /// <summary>A version 5 file of one plane a picture, named Plane 1, Plane 2 and so on.</summary>
  public static LiffFile FromRawImages(IEnumerable<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    return new() { Planes = images.Select(static (image, i) => PlaneOf(image, $"Plane {i + 1}")).ToArray() };
  }

  /// <summary>A plane for a version 5 file: 8-bit grey as 256 greys, deeper grey as deep grey 16, anything else as 24-bit colour.</summary>
  public static LiffPlane PlaneOf(RawImage image, string name) {
    ArgumentNullException.ThrowIfNull(image);
    var (type, format) = image.Format switch {
      PixelFormat.Gray8 => (LiffVolumeType.Mac256Greys, PixelFormat.Gray8),
      PixelFormat.Gray16 or PixelFormat.GrayAlpha32 or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.Gray10 => (LiffVolumeType.DeepGrey16, PixelFormat.Gray16),
      _ => (LiffVolumeType.Mac24BitColor, PixelFormat.Rgb24),
    };

    return new() { Name = name, Type = type, Image = image.EnsureFormat(format) };
  }
}
