using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.CupsRaster;

/// <summary>A CUPS raster (.ras, .cups): the pages that CUPS hands from a filter to a printer driver.</summary>
/// <remarks>
/// A word that names the version and the byte order is followed by the pages, each a <see cref="CupsRasterHeader"/>
/// and its lines. <see cref="CupsRasterPainter"/> says how the colours are shown; <see cref="CupsRasterPage.ReadPixels"/>
/// always gives what is stored. A header that says <c>PwgRaster</c> makes the file one of PWG raster, which has a
/// format of its own here.
/// </remarks>
[FormatMimeType("application/vnd.cups-raster")]
[VerifiedBy(ConformanceOracle.LibCups)]
public sealed class CupsRasterFile
  : IImageFormatReader<CupsRasterFile>, IImageToRawImage<CupsRasterFile>, IImageFromRawImage<CupsRasterFile>,
    IImageFormatWriter<CupsRasterFile>, IImageInfoReader<CupsRasterFile>, IMultiImageFileFormat<CupsRasterFile> {

  static string IImageFormatMetadata<CupsRasterFile>.PrimaryExtension => ".cups";

  /// <summary>Also <c>.ras</c>, which Sun rasters have too; the first word tells them apart.</summary>
  static string[] IImageFormatMetadata<CupsRasterFile>.FileExtensions => [".cups", ".ras"];
  static CupsRasterFile IImageFormatReader<CupsRasterFile>.FromSpan(ReadOnlySpan<byte> data) => CupsRasterReader.FromSpan(data);
  static byte[] IImageFormatWriter<CupsRasterFile>.ToBytes(CupsRasterFile file) => CupsRasterWriter.ToBytes(file);

  /// <summary>Whether these bytes open a raster that is not one of PWG, looking under gzip where there is one.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => CupsRasterReader.IsPwg(header) == false ? true : null;

  /// <summary>Which form of the stream the file has.</summary>
  public CupsRasterVersion Version { get; init; } = CupsRasterVersion.V2;

  /// <summary>Whether the numbers are little-endian, as machines of today write them.</summary>
  public bool IsLittleEndian { get; init; } = true;

  /// <summary>Whether the file is kept under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The pages, first to last.</summary>
  public IReadOnlyList<CupsRasterPage> Pages { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => CupsRasterReader.ReadInfo(header);

  /// <summary>How many pages there are.</summary>
  public static int ImageCount(CupsRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Pages.Count;
  }

  /// <summary>Draws the first page.</summary>
  public static RawImage ToRawImage(CupsRasterFile file) => ToRawImage(file, 0);

  /// <summary>Draws a page.</summary>
  public static RawImage ToRawImage(CupsRasterFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    return CupsRasterPainter.Draw(file.Pages[index]);
  }

  /// <summary>Makes a file of one page: packed, and with 1, 8 or 16 bits to a colour.</summary>
  public static CupsRasterFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a file with a page for each picture.</summary>
  public static CupsRasterFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    return new() { Pages = [.. images.Select(image => CupsRasterPainter.Make(image, false, images.Count))] };
  }
}
