using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.NetCdf;

namespace FileFormat.Grib;

/// <summary>A GRIB file of edition 1 or 2 (.grib, .grb, .grib2, .grb2): fields of numbers on grids, as weather services exchange them.</summary>
/// <remarks>
/// Converted from ecCodes (Apache-2.0) for the sections and the packings, with GDAL's GRIB driver (MIT) for what makes
/// a raster of a field and where it lies. WMO publishes the format as FM 92 GRIB in its <em>Manual on Codes</em>.
/// <para/>
/// A file is a chain of messages. Each has one field, or in GRIB 2 several that share what they have in common: numbers
/// of one parameter, time and level on one grid, packed into whole numbers.
/// <para/>
/// Every field on a grid with rows and columns is a picture, the northernmost row at the top. Numbers that are packed
/// as whole ones from 0 to 65535 are shown as they are. Any other field is spread over sixteen bits between its lowest
/// and its highest number. Points without a number are transparent. The rows of a reduced grid, which has fewer points
/// towards the poles, are stretched to the longest. <see cref="GribField.ReadValues"/> gives the numbers themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class GribFile
  : IImageFormatReader<GribFile>, IImageToRawImage<GribFile>, IImageFromRawImage<GribFile>,
    IImageFormatWriter<GribFile>, IImageInfoReader<GribFile>, IMultiImageFileFormat<GribFile> {

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "GRIB.";

  private const string _LOWEST = "Lowest";
  private const string _HIGHEST = "Highest";
  private const string _PACKING = "Packing";
  private const string _DISCIPLINE = "Discipline";
  private const string _GRID = "GridSection";
  private const string _IDENTIFICATION = "IdentificationSection";
  private const string _PRODUCT = "ProductSection";

  private static readonly string[] _colors = ["red", "green", "blue", "alpha"];

  static string IImageFormatMetadata<GribFile>.PrimaryExtension => ".grib";
  static string[] IImageFormatMetadata<GribFile>.FileExtensions => [".grib", ".grb", ".grib2", ".grb2", ".grib1", ".grb1", ".gb", ".gb2"];
  static FormatCapability IImageFormatMetadata<GribFile>.Capabilities => FormatCapability.MultiImage;
  static GribFile IImageFormatReader<GribFile>.FromSpan(ReadOnlySpan<byte> data) => GribReader.FromSpan(data);
  static byte[] IImageFormatWriter<GribFile>.ToBytes(GribFile file) => GribWriter.ToBytes(file);

  /// <summary>Whether the file starts with a message of edition 1 or 2, or with the heading of a bulletin and then one.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => GribReader.IsGrib(header) ? true : null;

  /// <summary>The messages.</summary>
  public required IReadOnlyList<GribMessage> Messages { get; init; }

  /// <summary>What lies behind the last message.</summary>
  public byte[] Trailer { get; init; } = [];

  /// <summary>The fields of all messages.</summary>
  public IReadOnlyList<GribField> Fields => field ??= [.. this.Messages.SelectMany(static m => m.Fields)];

  /// <summary>Makes a file of GRIB 2 with one field.</summary>
  /// <param name="grid">The grid, such as one of <see cref="GribGrid.LatitudeLongitude"/>.</param>
  /// <param name="values">The numbers, row by row from the upper left, <see cref="double.NaN"/> where there is none.</param>
  /// <param name="packing">
  /// <see cref="GribPacking.Simple"/>, <see cref="GribPacking.Png"/> or <see cref="GribPacking.Jpeg2000"/> for whole numbers
  /// between which values are rounded, or <see cref="GribPacking.IeeeFloat"/> for the values as they are.
  /// </param>
  /// <param name="bits">How many bits a number gets: up to 31, which is as many as GDAL reads, for JPEG 2000 up to 24, and 32 or 64 for floating-point ones. 0 stands for 24 and 32.</param>
  public static GribFile Create(GribGrid grid, double[] values, GribPacking packing = GribPacking.Simple, int bits = 0) {
    ArgumentNullException.ThrowIfNull(grid);
    ArgumentNullException.ThrowIfNull(values);
    ArgumentOutOfRangeException.ThrowIfNegative(bits);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(bits, packing == GribPacking.IeeeFloat ? 64 : 31);
    if (values.Length != (long)grid.Width * grid.Height)
      throw new ArgumentException($"There are {values.Length} numbers for a grid of {grid.Width}x{grid.Height}.", nameof(values));

    return new() { Messages = [GribWriter.Create(new(grid), _ToStoredOrder(grid, values), packing, bits, false)] };
  }

  /// <summary>Puts numbers that are laid out as a picture into the order of a grid.</summary>
  private static double[] _ToStoredOrder(GribGrid grid, double[] values) {
    var result = new double[grid.PointCount];
    var points = grid.PointsOfPixels();
    for (var i = 0; i < points.Length; ++i)
      if (points[i] >= 0)
        result[points[i]] = values[i];

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>The fields that are shown, those of one colour picture together.</summary>
  private IReadOnlyList<GribField[]> _Pictures => field ??= _FindPictures(this.Fields);

  private static List<GribField[]> _FindPictures(IReadOnlyList<GribField> fields) {
    var result = new List<GribField[]>();
    for (var i = 0; i < fields.Count; ++i) {
      if (fields[i].Refusal != null)
        continue;

      var count = 1;
      if (fields[i].Channel == _colors[0]) {
        while (count < _colors.Length && i + count < fields.Count && fields[i + count] is { Refusal: null } next && next.Channel == _colors[count]
               && (next.Grid.Width, next.Grid.Height) == (fields[i].Grid.Width, fields[i].Grid.Height))
          ++count;
        if (count < 3)
          count = 1;
      }

      result.Add([.. fields.Skip(i).Take(count)]);
      i += count - 1;
    }

    return result;
  }

  private static bool _IsEight(GribField[] picture) => Array.TrueForAll(picture, static f => f.IsWholeUpTo(byte.MaxValue));

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (GribReader.TryReadHeader(header)?._Pictures is not [var first, ..] pictures)
      return null;

    var isColor = first.Length >= 3;
    return new ImageInfo(first[0].Grid.Width, first[0].Grid.Height, (_IsEight(first) ? 8 : 16) * (isColor ? 3 : 1), isColor ? "RGB" : "Grayscale", first[0].Packing.ToString(), pictures.Count);
  }

  /// <summary>How many pictures there are.</summary>
  public static int ImageCount(GribFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._Pictures.Count;
  }

  /// <summary>Draws the first picture.</summary>
  public static RawImage ToRawImage(GribFile file) => ToRawImage(file, 0);

  /// <summary>Draws a picture.</summary>
  public static RawImage ToRawImage(GribFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (file._Pictures.Count == 0)
      throw new NotSupportedException(file.Fields.Select(static f => f.Refusal).FirstOrDefault() ?? "This GRIB file has no field.");

    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file._Pictures.Count);
    return _Draw(file._Pictures[index]);
  }

  private static RawImage _Draw(GribField[] picture) {
    var isEight = _IsEight(picture);
    var isDirect = isEight || Array.TrueForAll(picture, static f => f.IsWholeUpTo(ushort.MaxValue));
    var channels = Array.ConvertAll(picture, static f => f.ReadRaster());
    var colors = Math.Min(channels.Length, 3);
    var count = channels[0].Length;
    var (lowest, highest) = (double.PositiveInfinity, double.NegativeInfinity);
    var hasAlpha = channels.Length > 3;
    foreach (var value in channels[0])
      if (double.IsFinite(value)) {
        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      } else
        hasAlpha = true;

    if (lowest > highest)
      lowest = highest = 0;

    // Halved first, so that the span of the largest numbers stays finite.
    var span = highest / 2 - lowest / 2;
    ushort Sample(double value) => isDirect ? (ushort)Math.Clamp(value, 0, ushort.MaxValue)
      : span > 0 ? (ushort)Math.Round(Math.Clamp((value / 2 - lowest / 2) / span, 0, 1) * ushort.MaxValue) : (ushort)0;

    var size = isEight ? 1 : 2;
    var stride = (colors + (hasAlpha ? 1 : 0)) * size;
    var pixels = new byte[checked(count * stride)];
    void Put(int at, ushort sample) {
      if (isEight)
        pixels[at] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at), sample);
    }

    for (int i = 0, at = 0; i < count; ++i, at += stride) {
      if (!double.IsFinite(channels[0][i]))
        continue;

      for (var c = 0; c < colors; ++c)
        Put(at + c * size, double.IsFinite(channels[c][i]) ? Sample(channels[c][i]) : (ushort)0);
      if (hasAlpha)
        Put(at + colors * size, channels.Length > 3 && double.IsFinite(channels[3][i]) ? Sample(channels[3][i]) : ushort.MaxValue);
    }

    return new() {
      Width = picture[0].Grid.Width,
      Height = picture[0].Grid.Height,
      Format = (colors, isEight, hasAlpha) switch {
        (1, true, false) => PixelFormat.Gray8,
        (1, true, true) => PixelFormat.GrayAlpha16,
        (1, false, false) => PixelFormat.Gray16,
        (1, false, true) => PixelFormat.GrayAlpha32,
        (_, true, false) => PixelFormat.Rgb24,
        (_, true, true) => PixelFormat.Rgba32,
        (_, false, false) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      },
      PixelData = pixels,
      Metadata = new() { TextEntries = _TextEntries(picture[0], isDirect ? null : (lowest, highest)) },
    };
  }

  /// <summary>What a picture cannot show, as text with keywords that a writer of any format can keep.</summary>
  private static List<TextMetadataEntry> _TextEntries(GribField field, (double Lowest, double Highest)? range) {
    var entries = new List<TextMetadataEntry>();
    void Add(string keyword, object? value) {
      if (value != null)
        entries.Add(new(_KEYWORD_PREFIX + keyword, Convert.ToString(value, CultureInfo.InvariantCulture)!));
    }

    var product = field.Product;
    Add("Edition", field.Message.Edition);
    Add("Parameter", product.Parameter);
    Add("Name", product.Name);
    Add("Units", product.Units);
    Add("Center", product.Center);
    Add("ReferenceTime", product.ReferenceTime?.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    Add("ForecastTime", product.ForecastTime);
    Add("ForecastUnit", product.ForecastTime == null ? null : product.ForecastUnit);
    Add("LevelType", product.LevelType);
    Add("Level", product.Level);
    Add("SecondLevelType", product.SecondLevelType);
    Add("SecondLevel", product.SecondLevel);
    Add(_PACKING, field.Packing);

    // What the samples were spread between, without which the numbers could not be told from them.
    Add(_LOWEST, range?.Lowest);
    Add(_HIGHEST, range?.Highest);
    Add("GeoTransform", field.Grid.GeoTransform is { } terms ? string.Join(' ', terms.Select(static t => t.ToString("R", CultureInfo.InvariantCulture))) : null);
    Add("spatial_ref", field.Grid.CoordinateSystem);

    // The sections say more than all of these, and a message made of the picture gets them back.
    Add(_DISCIPLINE, field.Discipline);
    Add(_GRID, Convert.ToBase64String(field.Grid.Section));
    Add(_IDENTIFICATION, Convert.ToBase64String(field.Identification.Span));
    if (field.Message.Edition == 2)
      Add(_PRODUCT, Convert.ToBase64String(field.ProductSection.Span));

    return entries;
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a file of a picture.</summary>
  /// <remarks>
  /// A grey picture becomes one field, a coloured one a message for each colour that says which it is. Samples of eight
  /// and sixteen bits are packed as the whole numbers they are, floating-point ones stay as they are. Fully transparent
  /// pixels of a grey picture become points without a number; any other opacity is kept with colours only.
  /// A picture that came from a GRIB file gets its edition, grid, parameter, time and level back, and where it was
  /// spread to be shown, its numbers. Any other lies around the point where the equator meets the meridian of Greenwich.
  /// </remarks>
  public static GribFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A GRIB grid needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[_KEYWORD_PREFIX.Length..]] = entry.Text;

    var (channels, alpha, depth) = NetCdfFile.SamplesOf(image);
    if (channels.Length > 1) {
      var header = _HeaderOf(image, entries, true);
      double[][] all = alpha == null ? channels : [.. channels, alpha];
      return new() { Messages = [.. all.Select((c, i) => _MessageOf(header with { Channel = _colors[i] }, c, depth, entries))] };
    }

    if (alpha != null)
      for (var i = 0; i < alpha.Length; ++i)
        if (alpha[i] == 0)
          channels[0][i] = double.NaN;

    var isSpread = false;
    if (depth == 16 && _Number(entries, _LOWEST) is { } lowest && _Number(entries, _HIGHEST) is { } highest && lowest <= highest) {
      isSpread = true;
      for (var i = 0; i < channels[0].Length; ++i) {
        var part = channels[0][i] / ushort.MaxValue;
        channels[0][i] = lowest * (1 - part) + highest * part;
      }
    }

    return new() { Messages = [_MessageOf(_HeaderOf(image, entries, depth == 32), channels[0], depth, entries, isSpread)] };
  }

  private static double? _Number(Dictionary<string, string> entries, string key)
    => entries.TryGetValue(key, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

  private static GribMessage _MessageOf(GribWriter.Header header, double[] raster, int depth, Dictionary<string, string> entries, bool isSpread = false) {
    var values = _ToStoredOrder(header.Grid, raster);
    if (depth == 32)
      return GribWriter.Create(header, values, GribPacking.IeeeFloat, 32, false);

    var packing = header.Grid.Edition == 2 && Enum.TryParse<GribPacking>(entries.GetValueOrDefault(_PACKING), out var known) && known is GribPacking.Png or GribPacking.Jpeg2000 ? known : GribPacking.Simple;
    var message = GribWriter.Create(header, values, packing, isSpread ? 0 : depth, !isSpread);
    if (!isSpread || header.Grid.Edition == 1)
      return message;

    // Whole numbers of 24 bits keep what sixteen can show, unless all of it is small beside the offset.
    var (lowest, highest) = (_Number(entries, _LOWEST)!.Value, _Number(entries, _HIGHEST)!.Value);
    var stored = message.Fields[0].ReadValues();
    var tolerance = (highest - lowest) / ushort.MaxValue / 8;
    for (var i = 0; i < stored.Length; ++i)
      if (Math.Abs(stored[i] - values[i]) > tolerance)
        return GribWriter.Create(header, values, GribPacking.IeeeFloat, 64, false);

    return message;
  }

  /// <summary>Finds the sections a picture brought from a GRIB file, as far as they still fit it.</summary>
  private static GribWriter.Header _HeaderOf(RawImage image, Dictionary<string, string> entries, bool needsSecond) {
    byte[]? Section(string key) {
      var bytes = new byte[entries.GetValueOrDefault(key)?.Length ?? 0];
      return bytes.Length > 0 && Convert.TryFromBase64String(entries[key], bytes, out var length) && length > 0 ? bytes[..length] : null;
    }

    bool IsWhole(byte[]? section, int number, int shortest) => section != null && section.Length >= shortest && GribNumbers.Unsigned(section, 0, 4) == section.Length && section[4] == number;

    var (grid, identification, product) = (Section(_GRID), Section(_IDENTIFICATION), Section(_PRODUCT));
    if (IsWhole(identification, 1, 21) && IsWhole(product, 4, 34)) {
      var second = IsWhole(grid, 3, 15) ? _GridOf(2, grid!, image) : null;
      return new(second ?? _DefaultGrid(image), (int?)_Number(entries, _DISCIPLINE) is >= 0 and <= 255 and var discipline ? discipline : 255, identification, product);
    }

    bool IsWholeFirst(byte[]? section, int shortest) => section != null && section.Length >= shortest && GribNumbers.Unsigned(section, 0, 3) == section.Length;

    if (!needsSecond && IsWholeFirst(identification, 28) && IsWholeFirst(grid, 32) && _GridOf(1, grid!, image) is { } first)
      return new(first, Identification: identification);

    return new(_DefaultGrid(image));
  }

  private static GribGrid? _GridOf(int edition, byte[] section, RawImage image) {
    try {
      var result = new GribGrid(edition, section);
      return result.Refusal == null && (result.Width, result.Height) == (image.Width, image.Height) ? result : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Lays a picture without a place over the origin, with pixels of up to a degree.</summary>
  private static GribGrid _DefaultGrid(RawImage image) {
    var step = Math.Clamp(Math.Floor(Math.Min(180d / image.Height, 360d / image.Width) * 1000000) / 1000000, 1e-6, 1);
    return GribGrid.LatitudeLongitude(image.Width, image.Height, -Math.Floor((image.Width - 1) * step * 500000) / 1000000, Math.Floor((image.Height - 1) * step * 500000) / 1000000, step, step);
  }
}
