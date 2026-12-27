using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dted;

/// <summary>A cell of Digital Terrain Elevation Data (.dt0, .dt1, .dt2): heights in metres over one degree by one degree.</summary>
/// <remarks>
/// Built from MIL-PRF-89020B (23 May 2000), with GDAL's <c>frmts/dted</c> (MIT) for what files in circulation do
/// beyond it.
/// <para/>
/// Three header records of text — the User Header Label, the Data Set Identification and the Accuracy
/// Description — come before the columns. A column runs from south to north and the columns from west to east;
/// each has a sentinel, counts, heights as sign and magnitude, and the sum of its bytes. The levels differ in
/// how close the posts are: 30, 3 or 1 arc second from south to north, and towards the poles up to six times as
/// much from west to east.
/// <para/>
/// The heights are measurements, not brightnesses, so the picture is one way of looking at them. A cell without
/// negative heights is shown as it is, up to 255 as eight bits and otherwise as sixteen. One with negative
/// heights is spread between its lowest and highest over sixteen bits. Posts without data are transparent.
/// <see cref="Elevations"/> always holds the heights themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class DtedFile
  : IImageFormatReader<DtedFile>, IImageToRawImage<DtedFile>, IImageFromRawImage<DtedFile>,
    IImageFormatWriter<DtedFile>, IImageInfoReader<DtedFile> {

  /// <summary>The height that stands for no data.</summary>
  public const short Void = -32767;

  /// <summary>The lowest height a cell can hold; readers take anything lower for a negative in two's complement.</summary>
  public const short LowestElevation = -16000;

  /// <summary>What the header's fields are called when a picture carries them as text.</summary>
  internal const string KeywordPrefix = "DTED.";

  private const string _LOWEST = "LowestElevation";
  private const string _HIGHEST = "HighestElevation";

  static string IImageFormatMetadata<DtedFile>.PrimaryExtension => ".dt0";
  static string[] IImageFormatMetadata<DtedFile>.FileExtensions => [".dt0", ".dt1", ".dt2"];
  static DtedFile IImageFormatReader<DtedFile>.FromSpan(ReadOnlySpan<byte> data) => DtedReader.FromSpan(data);
  static DtedFile IImageFormatReader<DtedFile>.FromFile(FileInfo file) => DtedReader.FromFile(file);
  static byte[] IImageFormatWriter<DtedFile>.ToBytes(DtedFile file) => DtedWriter.ToBytes(file);

  internal DtedFile(DtedHeader header, short[] elevations) {
    this.Header = header;
    this.Elevations = elevations;
  }

  /// <summary>Makes a cell of heights.</summary>
  /// <param name="width">How many columns there are, up to 9999.</param>
  /// <param name="height">How many posts a column has, up to 9999.</param>
  /// <param name="elevations">The heights in metres, north-west post first, then eastwards; <see cref="Void"/> for no data.</param>
  /// <param name="west">Longitude of the south-west post in degrees, kept to the arc second.</param>
  /// <param name="south">Latitude of the south-west post in degrees, kept to the arc second.</param>
  /// <remarks>The posts are spread over one degree both ways.</remarks>
  public static DtedFile Create(int width, int height, short[] elevations, double west = 0, double south = 0) {
    ArgumentNullException.ThrowIfNull(elevations);
    if (!(Math.Abs(west) <= 180) || !(Math.Abs(south) <= 90))
      throw new ArgumentOutOfRangeException(nameof(west), $"There is no place at longitude {west} and latitude {south}.");

    return _Create(width, height, elevations, (int)Math.Round(west * 3600), (int)Math.Round(south * 3600), DtedHeader.TenthsFor(width), DtedHeader.TenthsFor(height), new());
  }

  private static DtedFile _Create(int width, int height, short[] elevations, int west, int south, int longitudeTenths, int latitudeTenths, Dictionary<string, string> fields) {
    if ((long)width * height != elevations.Length)
      throw new ArgumentException($"There are {elevations.Length} heights for {width}x{height} posts.", nameof(elevations));

    var gaps = 0;
    foreach (var value in elevations)
      if (value == Void)
        ++gaps;
      else if (value < LowestElevation)
        throw new ArgumentException($"A DTED cell cannot hold a height of {value}: readers take what is below {LowestElevation} for a negative in two's complement.", nameof(elevations));

    // 00 is a complete cell, and 01 to 99 the share that has data.
    var coverage = gaps == 0 ? 0 : (int)Math.Max(1, (elevations.Length - gaps) * 100L / elevations.Length);
    return new(DtedHeader.Create(width, height, west, south, longitudeTenths, latitudeTenths, coverage, fields), elevations);
  }

  /// <summary>Whether the file opens with a User Header Label, or with tape labels and then one.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var isTape = false;
    while (DtedReader.IsTapeLabel(header)) {
      header = header[DtedHeader.UhlSize..];
      isTape = true;
    }

    // Too little of a tape to tell.
    if (isTape && header.Length < 4 || DtedHeader.StartsWith(header, "HDR1"u8) || DtedHeader.StartsWith(header, "VOL1"u8))
      return null;

    return DtedHeader.StartsWith(header, "UHL1"u8);
  }

  internal DtedHeader Header { get; }

  /// <summary>How many columns, or lines of longitude, the cell has.</summary>
  public int Width => this.Header.Width;

  /// <summary>How many posts a column has.</summary>
  public int Height => this.Header.Height;

  /// <summary>Longitude of the south-west post in degrees.</summary>
  public double West => this.Header.West / 3600d;

  /// <summary>Latitude of the south-west post in degrees.</summary>
  public double South => this.Header.South / 3600d;

  /// <summary>Degrees from one column to the next.</summary>
  public double LongitudeInterval => this.Header.Tenths(DtedHeader.LongitudeInterval) / 36000d;

  /// <summary>Degrees from one post of a column to the next.</summary>
  public double LatitudeInterval => this.Header.Tenths(DtedHeader.LatitudeInterval) / 36000d;

  /// <summary>What longitude and latitude refer to, most often <c>WGS84</c>.</summary>
  public string HorizontalDatum => this.Header.Get(DtedHeader.HorizontalDatum);

  /// <summary>What heights refer to: <c>MSL</c> for mean sea level or <c>E96</c> for the geoid of 1996.</summary>
  public string VerticalDatum => this.Header.Get(DtedHeader.VerticalDatum);

  /// <summary>The level as the file names it, such as <c>DTED1</c>.</summary>
  public string SeriesDesignator => this.Header.Get(DtedHeader.SeriesDesignator);

  /// <summary>The heights in metres, north-west post first, then eastwards; <see cref="Void"/> for no data.</summary>
  public short[] Elevations { get; }

  /// <summary>The <c>VOL</c> and <c>HDR</c> labels of a tape before the header, 80 bytes each.</summary>
  public byte[] TapeLabels { get; internal init; } = [];

  /// <summary>What follows the last column: the <c>EOF</c> and <c>UTL</c> labels of a tape.</summary>
  public byte[] TapeTrailer { get; internal init; } = [];

  /// <summary>Whether the columns add up to their checksums. Some producers' never do; a cell where only some do is refused.</summary>
  public bool HasMatchingChecksums { get; internal init; } = true;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (MatchesSignature(header) != true)
      return null;

    DtedHeader records;
    short[] elevations;
    try {
      records = DtedReader.ReadHeader(header, out var position);

      // Only the heights say how deep the picture is. From the start of a longer file the size is certain and
      // the depth is what the columns seen so far need.
      elevations = DtedReader.ReadAvailable(header[position..], records);
      if (elevations.Length < records.Width * records.Height)
        try {
          elevations = DtedReader.FromSpan(header).Elevations;
        } catch (InvalidDataException) {
          // Not a cell with some columns left out, then, but the start of a file.
        }
    } catch (InvalidDataException) {
      return null;
    }

    var scale = _Scale.Of(elevations);
    var bits = scale.IsEight ? 8 : 16;
    return new ImageInfo(records.Width, records.Height, scale.HasGaps ? bits * 2 : bits, scale.HasGaps ? "GrayscaleAlpha" : "Grayscale", "None");
  }

  /// <summary>How heights become grey samples.</summary>
  private readonly record struct _Scale(bool IsEight, bool IsDirect, bool HasGaps, int Lowest, int Highest) {

    public static _Scale Of(short[] elevations) {
      var lowest = int.MaxValue;
      var highest = int.MinValue;
      var gaps = false;
      foreach (var value in elevations)
        if (value == Void)
          gaps = true;
        else {
          lowest = Math.Min(lowest, value);
          highest = Math.Max(highest, value);
        }

      if (lowest > highest)
        lowest = highest = 0;

      return new(lowest >= 0 && highest <= 255, lowest >= 0, gaps, lowest, highest);
    }

    public ushort Sample(short value)
      => (ushort)(this.IsDirect ? value : this.Highest > this.Lowest ? Math.Round((value - this.Lowest) * 65535d / (this.Highest - this.Lowest)) : 0);
  }

  /// <summary>Draws the cell in grey with north at the top and posts without data transparent.</summary>
  public static RawImage ToRawImage(DtedFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var elevations = file.Elevations;
    var scale = _Scale.Of(elevations);
    var sampleSize = scale.IsEight ? 1 : 2;
    var stride = scale.HasGaps ? sampleSize * 2 : sampleSize;
    var pixels = new byte[checked(elevations.Length * stride)];

    for (int i = 0, at = 0; i < elevations.Length; ++i, at += stride) {
      if (elevations[i] == Void)
        continue;

      var sample = scale.Sample(elevations[i]);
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
      Metadata = new() { TextEntries = _TextEntries(file, scale) },
    };
  }

  /// <summary>Makes a cell from a picture's grey samples.</summary>
  /// <remarks>
  /// Colours become grey. Fully transparent pixels become posts without data; partly transparent ones stay as
  /// opaque as any other. A height has fifteen bits, so a sixteen-bit picture with samples above 32767 is
  /// written with eight. A picture that came from a cell gets its place, header and negative heights back.
  /// </remarks>
  public static DtedFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > DtedHeader.LargestDimension || image.Height is < 1 or > DtedHeader.LargestDimension)
      throw new ArgumentException($"A DTED cell has 1 to {DtedHeader.LargestDimension} columns and posts, not {image.Width}x{image.Height}.", nameof(image));

    var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(KeywordPrefix, StringComparison.OrdinalIgnoreCase))
        fields[entry.Keyword[KeywordPrefix.Length..]] = entry.Text;

    int? Number(string key) => fields.TryGetValue(key, out var text) && int.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
    int? Angle(string key, string hemispheres) => fields.TryGetValue(key, out var text) && DtedHeader.TryParseAngle(text, out var seconds, out var hemisphere) && hemispheres.Contains(hemisphere) ? seconds : null;

    // A spacing the picture came with holds as long as the picture still fits a cell.
    var longitudeTenths = Number(DtedHeader.LongitudeInterval.Name) ?? 0;
    var latitudeTenths = Number(DtedHeader.LatitudeInterval.Name) ?? 0;
    if (!DtedHeader.FitsCell(image.Width, longitudeTenths) || !DtedHeader.FitsCell(image.Height, latitudeTenths)) {
      longitudeTenths = DtedHeader.TenthsFor(image.Width);
      latitudeTenths = DtedHeader.TenthsFor(image.Height);
      fields.Remove(DtedHeader.SeriesDesignator.Name);
    }

    return _Create(
      image.Width, image.Height, _Elevations(image, Number(_LOWEST), Number(_HIGHEST)),
      Angle(DtedHeader.OriginLongitude.Name, "EW") ?? 0, Angle(DtedHeader.OriginLatitude.Name, "NS") ?? 0,
      longitudeTenths, latitudeTenths, fields
    );
  }

  /// <summary>Turns a picture's samples into heights.</summary>
  private static short[] _Elevations(RawImage image, int? lowest, int? highest) {
    var alpha = image.HasAlpha;
    var deep = RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
    var isSpread = lowest is >= LowestElevation and < 0 && highest >= lowest && highest <= short.MaxValue;
    var gray = _Gray(image, deep, alpha);
    if (deep && !isSpread && _Largest(gray, alpha) > short.MaxValue) {
      deep = false;
      gray = _Gray(image, deep, alpha);
    }

    var sampleSize = deep ? 2 : 1;
    var stride = alpha ? sampleSize * 2 : sampleSize;
    var full = deep ? 65535d : 255d;
    var elevations = new short[image.Width * image.Height];
    for (int i = 0, at = 0; i < elevations.Length; ++i, at += stride) {
      if (alpha && gray.AsSpan(at + sampleSize, sampleSize).IndexOfAnyExcept((byte)0) < 0) {
        elevations[i] = Void;
        continue;
      }

      var sample = deep ? BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(at)) : gray[at];
      elevations[i] = isSpread ? (short)Math.Round(lowest!.Value + sample / full * (highest!.Value - lowest.Value)) : (short)sample;
    }

    return elevations;
  }

  private static byte[] _Gray(RawImage image, bool deep, bool alpha) => image.EnsureFormat((deep, alpha) switch {
    (false, false) => PixelFormat.Gray8,
    (false, true) => PixelFormat.GrayAlpha16,
    (true, false) => PixelFormat.Gray16,
    _ => PixelFormat.GrayAlpha32,
  }).PixelData;

  /// <summary>The largest sixteen-bit sample that is not fully transparent.</summary>
  private static int _Largest(byte[] gray, bool alpha) {
    var largest = 0;
    for (var at = 0; at < gray.Length; at += alpha ? 4 : 2)
      if (!alpha || gray[at + 2] != 0 || gray[at + 3] != 0)
        largest = Math.Max(largest, BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(at)));

    return largest;
  }

  /// <summary>The header as keyword-tagged text a writer of any format can keep.</summary>
  private static List<TextMetadataEntry> _TextEntries(DtedFile file, _Scale scale) {
    var header = file.Header;
    var entries = new List<TextMetadataEntry> {
      new(KeywordPrefix + DtedHeader.OriginLongitude.Name, DtedHeader.FormatAngle(header.West, isLongitude: true)),
      new(KeywordPrefix + DtedHeader.OriginLatitude.Name, DtedHeader.FormatAngle(header.South, isLongitude: false)),
    };

    foreach (var field in (DtedField[])[DtedHeader.LongitudeInterval, DtedHeader.LatitudeInterval, DtedHeader.SeriesDesignator, DtedHeader.PartialCellIndicator, .. DtedHeader.Descriptive])
      if (header.Get(field) is { Length: > 0 } text)
        entries.Add(new(KeywordPrefix + field.Name, text));

    // What the samples were spread between, without which negative heights could not be told from them.
    if (!scale.IsDirect) {
      entries.Add(new(KeywordPrefix + _LOWEST, scale.Lowest.ToString(CultureInfo.InvariantCulture)));
      entries.Add(new(KeywordPrefix + _HIGHEST, scale.Highest.ToString(CultureInfo.InvariantCulture)));
    }

    return entries;
  }
}
