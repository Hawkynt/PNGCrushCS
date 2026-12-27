using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;

namespace FileFormat.ArcInfoAsciiGrid;

/// <summary>An Arc/Info (Esri) ASCII grid (.asc, .grd): one band of numbers, most often heights, written as text.</summary>
/// <remarks>
/// Built from Esri's <em>Esri ASCII raster format</em>, with GDAL's <c>aaigriddataset.cpp</c> (MIT) for what
/// files in circulation do beyond it.
/// <para/>
/// A few keywords with a value each say how many columns and rows there are, where the lower left cell lies,
/// how large a cell is and which value stands for no data. The cells follow, top row first, separated by any
/// white space; line ends mean nothing.
/// <para/>
/// The numbers are measurements, not brightnesses, so the picture is one way of looking at them. Whole numbers
/// that fit a grey sample are shown as they are: 0 to 255 as eight bits, up to 65535 as sixteen. Everything
/// else — negative heights, fractions — is spread between the smallest and largest value over sixteen bits.
/// Cells without data are transparent. <see cref="Values"/> always holds the numbers themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class ArcInfoAsciiGridFile
  : IImageFormatReader<ArcInfoAsciiGridFile>, IImageToRawImage<ArcInfoAsciiGridFile>,
    IImageFromRawImage<ArcInfoAsciiGridFile>, IImageFormatWriter<ArcInfoAsciiGridFile>,
    IImageInfoReader<ArcInfoAsciiGridFile> {

  /// <summary>The value that stands for no data in a file that names none.</summary>
  public const double DefaultNoData = -9999;

  /// <summary>What the header's entries are called when a picture carries them as text.</summary>
  internal const string KeywordPrefix = "AAIGrid.";

  static string IImageFormatMetadata<ArcInfoAsciiGridFile>.PrimaryExtension => ".asc";
  static string[] IImageFormatMetadata<ArcInfoAsciiGridFile>.FileExtensions => [".asc", ".grd"];
  static ArcInfoAsciiGridFile IImageFormatReader<ArcInfoAsciiGridFile>.FromSpan(ReadOnlySpan<byte> data) => ArcInfoAsciiGridReader.FromSpan(data);
  static ArcInfoAsciiGridFile IImageFormatReader<ArcInfoAsciiGridFile>.FromFile(FileInfo file) => ArcInfoAsciiGridReader.FromFile(file);
  static byte[] IImageFormatWriter<ArcInfoAsciiGridFile>.ToBytes(ArcInfoAsciiGridFile file) => ArcInfoAsciiGridWriter.ToBytes(file);
  static void IImageFormatWriter<ArcInfoAsciiGridFile>.WriteCompanions(ArcInfoAsciiGridFile file, FileInfo target) => ArcInfoAsciiGridWriter.WriteCompanions(file, target);

  /// <summary>Whether the text opens with one of the nine header keywords and a number.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => ArcInfoAsciiGridHeader.IsStart(header);

  /// <summary>How many columns the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows the grid has.</summary>
  public int Height { get; init; }

  /// <summary>Easting of the lower left cell, or <c>null</c> where the file does not say.</summary>
  public double? LowerLeftX { get; init; }

  /// <summary>Northing of the lower left cell, or <c>null</c> where the file does not say.</summary>
  public double? LowerLeftY { get; init; }

  /// <summary>Whether <see cref="LowerLeftX"/> is the middle of the cell (<c>xllcenter</c>) rather than its corner.</summary>
  public bool IsXCenter { get; init; }

  /// <summary>Whether <see cref="LowerLeftY"/> is the middle of the cell (<c>yllcenter</c>) rather than its corner.</summary>
  public bool IsYCenter { get; init; }

  /// <summary>How wide a cell is on the ground.</summary>
  public double CellWidth { get; init; } = 1;

  /// <summary>How tall a cell is on the ground; other than <see cref="CellWidth"/> only in files with <c>dx</c> and <c>dy</c>.</summary>
  public double CellHeight { get; init; } = 1;

  /// <summary>The value the file names for no data, NaN for <c>nan</c> and <c>null</c>, or <c>null</c> where it names none.</summary>
  public double? NoData { get; init; }

  /// <summary>Whether the file holds fractions rather than whole numbers.</summary>
  public bool IsFloatingPoint { get; init; }

  /// <summary>The cells, top row first.</summary>
  public double[] Values { get; init; } = [];

  /// <summary>The text of the <c>.prj</c> file beside the grid, which names its coordinate system, or <c>null</c>.</summary>
  public string? Projection { get; init; }

  /// <summary>Whether a cell of this value holds no data.</summary>
  /// <remarks>
  /// Esri has -9999 stand for no data where the header is silent; GDAL takes such a cell for a measurement.
  /// The published rule is followed. Fractions are compared as single precision too, as GDAL does, because
  /// programs print the marker and the cells with different numbers of digits.
  /// </remarks>
  public bool IsNoData(double value) {
    if (double.IsNaN(value))
      return true;

    var marker = this.NoData ?? DefaultNoData;
    return value == marker
      || this.IsFloatingPoint && Math.Abs(marker) is >= 1.17549435E-38 and <= float.MaxValue && (float)value == (float)marker;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!ArcInfoAsciiGridHeader.IsStart(header))
      return null;

    // Only the cells say how deep the picture is. From the start of a longer file the size is certain and the
    // depth is what the cells seen so far need.
    var file = ArcInfoAsciiGridReader.Read(header, allowPartial: true);
    var scale = _Scale.Of(file);
    var bits = scale.IsEight ? 8 : 16;
    return new ImageInfo(file.Width, file.Height, scale.HasGaps ? bits * 2 : bits, scale.HasGaps ? "GrayscaleAlpha" : "Grayscale", "None");
  }

  /// <summary>How values become grey samples.</summary>
  private readonly record struct _Scale(bool IsEight, bool IsDirect, bool HasGaps, double Minimum, double Maximum) {

    public static _Scale Of(ArcInfoAsciiGridFile file) {
      var minimum = double.PositiveInfinity;
      var maximum = double.NegativeInfinity;
      var gaps = false;
      var whole = !file.IsFloatingPoint;
      foreach (var value in file.Values)
        if (file.IsNoData(value))
          gaps = true;
        else if (double.IsFinite(value)) {
          minimum = Math.Min(minimum, value);
          maximum = Math.Max(maximum, value);
        } else
          whole = false;

      if (minimum > maximum)
        minimum = maximum = 0;

      // A marker only sixteen bits can hold says the grid is a sixteen-bit one, however dark it happens to be.
      var deep = maximum > 255 || file.NoData is > 255 and <= 65535;
      var direct = whole && minimum >= 0 && maximum <= 65535;
      return new(direct && !deep, direct, gaps, minimum, maximum);
    }

    public ushort Sample(double value) {
      if (this.IsDirect)
        return (ushort)value;

      if (double.IsInfinity(value))
        return value > 0 ? ushort.MaxValue : (ushort)0;

      // Halved first, so that the span of the largest doubles stays finite.
      var span = this.Maximum / 2 - this.Minimum / 2;
      return span > 0 ? (ushort)Math.Round((value / 2 - this.Minimum / 2) / span * 65535) : (ushort)0;
    }
  }

  /// <summary>Draws the grid in grey, with cells that hold no data transparent.</summary>
  public static RawImage ToRawImage(ArcInfoAsciiGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var values = file.Values;
    if ((long)file.Width * file.Height != values.Length)
      throw new ArgumentException($"The grid holds {values.Length} values for {file.Width}x{file.Height} cells.", nameof(file));

    var scale = _Scale.Of(file);
    var sampleSize = scale.IsEight ? 1 : 2;
    var stride = scale.HasGaps ? sampleSize * 2 : sampleSize;
    var pixels = new byte[checked(values.Length * stride)];

    for (int i = 0, at = 0; i < values.Length; ++i, at += stride) {
      if (file.IsNoData(values[i]))
        continue;

      var sample = scale.Sample(values[i]);
      if (scale.IsEight)
        pixels[at] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at), sample);

      if (scale.HasGaps)
        pixels.AsSpan(at + sampleSize, sampleSize).Fill(255);
    }

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = (scale.IsEight, scale.HasGaps) switch {
        (true, false) => PixelFormat.Gray8,
        (true, true) => PixelFormat.GrayAlpha16,
        (false, false) => PixelFormat.Gray16,
        _ => PixelFormat.GrayAlpha32,
      },
      PixelData = pixels,
      Metadata = new() { TextEntries = _TextEntries(file) },
    };
  }

  /// <summary>Makes a grid of whole numbers from a picture's grey samples.</summary>
  /// <remarks>
  /// Colours become grey. Fully transparent pixels become cells without data; the format has nothing for
  /// partly transparent ones, which stay as opaque as any other. Sixteen-bit pictures too dark to show their
  /// depth name 65535 for no data, which <see cref="ToRawImage"/> takes as the sign of it.
  /// </remarks>
  public static ArcInfoAsciiGridFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A grid needs a picture of at least one pixel.", nameof(image));

    var count = checked(image.Width * image.Height);
    var deep = RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
    var alpha = image.HasAlpha;
    var gray = image.EnsureFormat((deep, alpha) switch {
      (false, false) => PixelFormat.Gray8,
      (false, true) => PixelFormat.GrayAlpha16,
      (true, false) => PixelFormat.Gray16,
      _ => PixelFormat.GrayAlpha32,
    }).PixelData;

    var sampleSize = deep ? 2 : 1;
    var stride = alpha ? sampleSize * 2 : sampleSize;
    var values = new double[count];
    var gaps = false;
    var maximum = 0;
    for (int i = 0, at = 0; i < count; ++i, at += stride) {
      if (alpha && gray[at + sampleSize] == 0 && (!deep || gray[at + 3] == 0)) {
        values[i] = double.NaN;
        gaps = true;
        continue;
      }

      var sample = deep ? BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(at)) : gray[at];
      maximum = Math.Max(maximum, sample);
      values[i] = sample;
    }

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(KeywordPrefix, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[KeywordPrefix.Length..]] = entry.Text;

    double? Number(string key)
      => entries.TryGetValue(key, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    // A marker the picture came with is kept as long as no sample can be mistaken for it.
    double? noData = Number("NODATA_value") is { } known && known < 0 && known >= int.MinValue && known == Math.Floor(known) ? known : null;
    if (deep && maximum <= 255)
      noData = 65535;
    else if (gaps)
      noData ??= DefaultNoData;

    if (gaps)
      for (var i = 0; i < count; ++i)
        if (double.IsNaN(values[i]))
          values[i] = noData!.Value;

    var size = Number("cellsize");
    var hasPosition = (Number("xllcorner") ?? Number("xllcenter")) != null && (Number("yllcorner") ?? Number("yllcenter")) != null;
    return new() {
      Width = image.Width,
      Height = image.Height,
      LowerLeftX = hasPosition ? Number("xllcorner") ?? Number("xllcenter") : 0,
      LowerLeftY = hasPosition ? Number("yllcorner") ?? Number("yllcenter") : 0,
      IsXCenter = hasPosition && Number("xllcorner") == null,
      IsYCenter = hasPosition && Number("yllcorner") == null,
      CellWidth = (size ?? Number("dx")) is > 0 and var cellWidth ? cellWidth : 1,
      CellHeight = (size ?? Number("dy")) is > 0 and var cellHeight ? cellHeight : 1,
      NoData = noData,
      Values = values,
      Projection = entries.GetValueOrDefault("prj"),
    };
  }

  /// <summary>The header and the coordinate system, as keyword-tagged text a writer of any format can keep.</summary>
  private static List<TextMetadataEntry> _TextEntries(ArcInfoAsciiGridFile file) {
    var entries = new List<TextMetadataEntry>();
    foreach (var (keyword, value) in ArcInfoAsciiGridHeader.Describe(file))
      entries.Add(new(KeywordPrefix + keyword, value));

    if (file.Projection != null)
      entries.Add(new(KeywordPrefix + "prj", file.Projection));

    return entries;
  }
}
