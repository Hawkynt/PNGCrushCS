using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CupsRaster;
using FileFormat.ScientificVolume;

namespace FileFormat.PwgRaster;

/// <summary>A PWG raster (.pwg): the pages that IPP Everywhere sends to a printer without a driver.</summary>
/// <remarks>
/// PWG 5102.4-2012 makes it of version 2 of CUPS raster: always big-endian and packed, always with chunked colours,
/// in a handful of colour spaces, and with <c>PwgRaster</c> at the start of every header. Pages are read as CUPS
/// raster is, so that a file that strays from those rules opens too; writing keeps to them.
/// </remarks>
[FormatMimeType("image/pwg-raster")]
[VerifiedBy(ConformanceOracle.LibCups)]
public sealed class PwgRasterFile
  : IImageFormatReader<PwgRasterFile>, IImageToRawImage<PwgRasterFile>, IImageFromRawImage<PwgRasterFile>,
    IImageFormatWriter<PwgRasterFile>, IImageInfoReader<PwgRasterFile>, IMultiImageFileFormat<PwgRasterFile> {

  static string IImageFormatMetadata<PwgRasterFile>.PrimaryExtension => ".pwg";
  static string[] IImageFormatMetadata<PwgRasterFile>.FileExtensions => [".pwg"];

  /// <summary>Whether these bytes open a PWG raster, looking under gzip where there is one.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => CupsRasterReader.IsPwg(header) == true ? true : null;

  /// <summary>Whether the file is kept under gzip, as some samples are.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The pages, first to last.</summary>
  public IReadOnlyList<CupsRasterPage> Pages { get; init; } = [];

  /// <summary>Reads a file.</summary>
  /// <exception cref="InvalidDataException">The bytes are no PWG raster, or one that is damaged.</exception>
  public static PwgRasterFile FromSpan(ReadOnlySpan<byte> data) {
    if (CupsRasterReader.IsPwg(data) != true)
      throw new InvalidDataException("A PWG raster opens with RaS2 and PwgRaster.");

    var file = CupsRasterReader.FromSpan(data);
    for (var i = 0; i < file.Pages.Count; ++i)
      if (!file.Pages[i].Header.IsPwg)
        throw new InvalidDataException($"The header of page {i + 1} does not say PwgRaster.");

    return new() { IsCompressed = file.IsCompressed, Pages = file.Pages };
  }

  /// <summary>Writes a file.</summary>
  /// <exception cref="ArgumentException">A page has a header or colours that PWG raster does not know.</exception>
  public static byte[] ToBytes(PwgRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    for (var i = 0; i < file.Pages.Count; ++i)
      if (_Problem(file.Pages[i].Header) is { } problem)
        throw new ArgumentException($"Page {i + 1}: {problem}", nameof(file));

    var data = CupsRasterWriter.Write(file.Pages, CupsRasterVersion.V2, false);
    return file.IsCompressed ? VolumeGzip.Pack(data) : data;
  }

  private static string? _Problem(CupsRasterHeader header)
    => !header.IsPwg ? "The header does not say PwgRaster."
      : header.ColorOrder != CupsRasterColorOrder.Chunked ? $"PWG raster has no {header.ColorOrder} colours."
      : header.BitsPerColor is not (1 or 8 or 16) ? $"PWG raster has no colours of {header.BitsPerColor} bits."
      : header.ColorSpace is CupsRasterColorSpace.Rgb or CupsRasterColorSpace.K or CupsRasterColorSpace.Cmyk or CupsRasterColorSpace.Sw
        or CupsRasterColorSpace.Srgb or CupsRasterColorSpace.AdobeRgb
        or (>= CupsRasterColorSpace.Device1 and <= CupsRasterColorSpace.DeviceF) ? null
      : $"PWG raster has no colour space {header.ColorSpace}.";

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => CupsRasterReader.IsPwg(header) == true ? CupsRasterReader.ReadInfo(header) : null;

  /// <summary>How many pages there are.</summary>
  public static int ImageCount(PwgRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Pages.Count;
  }

  /// <summary>Draws the first page.</summary>
  public static RawImage ToRawImage(PwgRasterFile file) => ToRawImage(file, 0);

  /// <summary>Draws a page.</summary>
  public static RawImage ToRawImage(PwgRasterFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    return CupsRasterPainter.Draw(file.Pages[index]);
  }

  /// <summary>Makes a file of one page with 1, 8 or 16 bits to a colour. What is transparent becomes white paper.</summary>
  public static PwgRasterFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a file with a page for each picture.</summary>
  public static PwgRasterFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    return new() { Pages = [.. images.Select(image => CupsRasterPainter.Make(image, true, images.Count))] };
  }
}
