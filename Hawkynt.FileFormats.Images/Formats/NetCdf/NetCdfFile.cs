using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.NetCdf;

/// <summary>A classic netCDF file (.nc, .cdf): arrays of numbers with names, dimensions and attributes, as weather, climate and ocean data come.</summary>
/// <remarks>
/// Built from Unidata's <em>NetCDF Classic Format Specification</em>, with the netCDF library's <c>v1hpg.c</c>
/// (BSD-3-Clause) for CDF-5 and GDAL's <c>netcdfdataset.cpp</c> (MIT) for what makes a raster of a variable.
/// <para/>
/// A header names the dimensions, says something about the whole file, and lists the variables. Behind it lie the
/// values of the variables, one after the other. Those along the record dimension come last, record by record.
/// <para/>
/// Every variable of two or more dimensions is a raster, and each band of it a picture; coordinates and cell bounds
/// are left out as long as there is anything else. Bytes and words without a sign are shown as they are, and so are
/// other whole numbers where all of the variable lies between 0 and 65535. Anything else is spread over sixteen bits
/// between the lowest and the highest number of the whole variable, so that its bands can be compared. What holds no
/// data is transparent. Three bands of bytes or words along a dimension called <c>band</c>, <c>rgb</c> or the like
/// are one colour picture.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class NetCdfFile
  : IImageFormatReader<NetCdfFile>, IImageToRawImage<NetCdfFile>, IImageFromRawImage<NetCdfFile>,
    IImageFormatWriter<NetCdfFile>, IImageInfoReader<NetCdfFile>, IMultiImageFileFormat<NetCdfFile> {

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "netCDF.";

  private const string _VARIABLE = "Variable";
  private const string _TYPE = "Type";
  private const string _UNSIGNED = "Unsigned";
  private const string _LOWEST = "Lowest";
  private const string _HIGHEST = "Highest";
  private const string _NO_DATA = "NoData";
  private const string _GEO_TRANSFORM = "GeoTransform";
  private const string _SPATIAL_REF = "spatial_ref";
  private const string _SCALE_FACTOR = "scale_factor";
  private const string _ADD_OFFSET = "add_offset";

  /// <summary>The attribute that says which band is which colour, where the bands are the channels of a picture.</summary>
  private const string _COLORS = "color_interpretation";

  private const string _GRAY_ALPHA = "gray alpha";
  private const string _RGB = "red green blue";
  private const string _RGBA = _RGB + " alpha";

  private static readonly string[] _describing = ["long_name", "standard_name", "units"];
  private static readonly string[] _channelDimensions = ["band", "bands", "channel", "channels", "color", "colour", "rgb", "rgba"];

  private readonly Dictionary<NetCdfRaster, _Scale> _scales = [];

  static string IImageFormatMetadata<NetCdfFile>.PrimaryExtension => ".nc";
  static string[] IImageFormatMetadata<NetCdfFile>.FileExtensions => [".nc", ".cdf"];
  static FormatCapability IImageFormatMetadata<NetCdfFile>.Capabilities => FormatCapability.MultiImage;
  static NetCdfFile IImageFormatReader<NetCdfFile>.FromSpan(ReadOnlySpan<byte> data) => NetCdfReader.FromSpan(data);
  static byte[] IImageFormatWriter<NetCdfFile>.ToBytes(NetCdfFile file) => NetCdfWriter.ToBytes(file);

  /// <summary>Whether the bytes start with <c>CDF</c> and a version of 1, 2 or 5. A netCDF-4 file is HDF5 and does not.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => NetCdfReader.IsClassic(header) ? true : null;

  /// <summary>1 for the classic format, 2 with 64-bit offsets, 5 with 64-bit sizes and five more types.</summary>
  public int Version { get; init; } = 1;

  /// <summary>The dimensions the variables share.</summary>
  public IReadOnlyList<NetCdfDimension> Dimensions { get; init; } = [];

  /// <summary>What is said about the whole file.</summary>
  public IReadOnlyList<NetCdfAttribute> Attributes { get; init; } = [];

  /// <summary>The variables.</summary>
  public IReadOnlyList<NetCdfVariable> Variables { get; init; } = [];

  /// <summary>Variables that are only there for others to refer to, and are not shown.</summary>
  internal IReadOnlySet<NetCdfVariable>? Inherited { get; init; }

  /// <summary>The variables that are shown, as rasters.</summary>
  public IReadOnlyList<NetCdfRaster> Rasters => field ??= NetCdfRaster.FindAll(this);

  /// <summary>Finds a variable by its name, or returns <c>null</c>.</summary>
  public NetCdfVariable? Variable(string name) => this.Variables.FirstOrDefault(v => v.Name == name);

  /// <summary>Finds an attribute of the whole file by its name, or returns <c>null</c>.</summary>
  public NetCdfAttribute? Attribute(string name) => this.Attributes.FirstOrDefault(a => a.Name == name);

  /// <summary>Sees any variable as a raster, also one that is not shown because it holds coordinates.</summary>
  /// <returns><c>null</c> where there is no such variable or it has fewer than two dimensions.</returns>
  public NetCdfRaster? Raster(string name)
    => this.Rasters.FirstOrDefault(r => r.Variable.Name == name) ?? (this.Variable(name) is { } variable && NetCdfRaster.IsRaster(this, variable) ? new(this, variable) : null);

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Which bands are the channels of one picture, or <c>null</c> where each band is a picture of its own.</summary>
  private static string? _ChannelsOf(NetCdfRaster raster) {
    if (raster.BandNames.ToArray() is not [var name] || !_channelDimensions.Contains(name, StringComparer.OrdinalIgnoreCase))
      return null;

    return (raster.Bands, raster.Variable.TextOf(_COLORS)) switch {
      (2, _GRAY_ALPHA) => _GRAY_ALPHA,
      (3, _RGB) => _RGB,
      (4, _RGBA) => _RGBA,
      (3, null) when raster.IsUnsigned && NetCdfNumbers.SizeOf(raster.Variable.Type) <= 2 => _RGB,
      _ => null,
    };
  }

  private static int _PicturesOf(NetCdfRaster raster) => _ChannelsOf(raster) != null ? 1 : raster.Bands;

  private static bool _IsEight(NetCdfRaster raster) => raster.IsUnsigned && NetCdfNumbers.SizeOf(raster.Variable.Type) == 1;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => NetCdfReader.TryReadHeader(header) is { } file ? InfoOf(file) : null;

  /// <summary>What there is to know about the first picture, or <c>null</c> where there is none.</summary>
  internal static ImageInfo? InfoOf(NetCdfFile file) {
    if (file.Rasters is not [var first, ..])
      return null;

    var count = file.Rasters.Sum(static r => (long)_PicturesOf(r));
    var isColor = _ChannelsOf(first) is _RGB or _RGBA;
    return new ImageInfo(first.Width, first.Height, (_IsEight(first) ? 8 : 16) * (isColor ? 3 : 1), isColor ? "RGB" : "Grayscale", "None", (int)Math.Min(count, int.MaxValue));
  }

  /// <summary>How many pictures all the rasters make together.</summary>
  public static int ImageCount(NetCdfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Rasters.Aggregate(0, static (sum, r) => checked(sum + _PicturesOf(r)));
  }

  /// <summary>Draws the first picture of the first raster.</summary>
  public static RawImage ToRawImage(NetCdfFile file) => ToRawImage(file, 0);

  /// <summary>Draws a picture, all of the first raster first.</summary>
  public static RawImage ToRawImage(NetCdfFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Rasters.Count == 0)
      throw new InvalidDataException("This netCDF file has no variable with two dimensions that could be shown.");

    ArgumentOutOfRangeException.ThrowIfNegative(index);
    var rest = index;
    foreach (var raster in file.Rasters) {
      var count = _PicturesOf(raster);
      if (rest < count)
        return file._Draw(raster, rest);

      rest -= count;
    }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"The file makes {ImageCount(file)} picture(s).");
  }

  /// <summary>How the numbers of a raster become samples.</summary>
  private sealed record _Scale(bool IsDirect, double Lowest, double Highest) {

    public static _Scale Of(NetCdfRaster raster, int bands) {
      var isWhole = !NetCdfNumbers.IsFloatingPoint(raster.Variable.Type);
      if (isWhole && raster.IsUnsigned && NetCdfNumbers.SizeOf(raster.Variable.Type) <= 2)
        return new(true, 0, 0);

      var (lowest, highest) = (double.PositiveInfinity, double.NegativeInfinity);
      for (var band = 0; band < bands; ++band)
        foreach (var value in raster.ReadBand(band))
          if (double.IsFinite(value) && !raster.IsNoData(value)) {
            lowest = Math.Min(lowest, value);
            highest = Math.Max(highest, value);
          }

      if (lowest > highest)
        lowest = highest = 0;

      return new(isWhole && lowest >= 0 && highest <= ushort.MaxValue, lowest, highest);
    }

    public ushort Sample(double value) {
      if (this.IsDirect)
        return (ushort)Math.Clamp(value, 0, ushort.MaxValue);

      // Halved first, so that the span of the largest numbers stays finite.
      var span = this.Highest / 2 - this.Lowest / 2;
      return span > 0 && !double.IsNaN(value) ? (ushort)Math.Round(Math.Clamp((value / 2 - this.Lowest / 2) / span, 0, 1) * ushort.MaxValue) : (ushort)0;
    }
  }

  private RawImage _Draw(NetCdfRaster raster, int band) {
    var order = _ChannelsOf(raster);
    var hasAlphaBand = order is _GRAY_ALPHA or _RGBA;
    var colors = order is _RGB or _RGBA ? 3 : 1;
    _Scale scale;
    lock (this._scales)
      if (!this._scales.TryGetValue(raster, out scale!))
        this._scales[raster] = scale = _Scale.Of(raster, order == null ? raster.Bands : colors);

    var channels = order == null ? [raster.ReadBand(band)] : Enumerable.Range(0, colors).Select(raster.ReadBand).ToArray();
    var alpha = hasAlphaBand ? raster.ReadBand(colors) : null;
    var count = channels[0].Length;
    var isGap = new bool[count];
    var hasGaps = false;
    for (var i = 0; i < count; ++i)
      hasGaps |= isGap[i] = Array.TrueForAll(channels, c => raster.IsNoData(c[i]));

    var isEight = _IsEight(raster);
    var hasAlpha = hasGaps || hasAlphaBand;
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
      if (isGap[i])
        continue;

      for (var c = 0; c < colors; ++c)
        Put(at + c * size, scale.Sample(channels[c][i]));

      if (hasAlpha)
        Put(at + colors * size, alpha == null ? ushort.MaxValue : scale.IsDirect ? scale.Sample(alpha[i]) : (ushort)Math.Round(Math.Clamp(double.IsNaN(alpha[i]) ? 0 : alpha[i], 0, 1) * ushort.MaxValue));
    }

    return new() {
      Width = raster.Width,
      Height = raster.Height,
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
      Metadata = new() { TextEntries = _TextEntries(raster, scale) },
    };
  }

  /// <summary>What a picture cannot show, as text with keywords that a writer of any format can keep.</summary>
  private static List<TextMetadataEntry> _TextEntries(NetCdfRaster raster, _Scale scale) {
    var entries = new List<TextMetadataEntry>();
    void Add(string keyword, object? value) {
      if (value != null)
        entries.Add(new(_KEYWORD_PREFIX + keyword, Convert.ToString(value, CultureInfo.InvariantCulture)!));
    }

    var variable = raster.Variable;
    Add(_VARIABLE, variable.Name);
    Add(_TYPE, variable.Type);
    Add(_UNSIGNED, raster.IsUnsigned);
    Add(_NO_DATA, raster.NoData);

    // What the samples were spread between, without which the numbers could not be told from them.
    if (!scale.IsDirect) {
      Add(_LOWEST, scale.Lowest);
      Add(_HIGHEST, scale.Highest);
    }

    Add(_SCALE_FACTOR, variable.Attribute(_SCALE_FACTOR)?.Number);
    Add(_ADD_OFFSET, variable.Attribute(_ADD_OFFSET)?.Number);
    foreach (var name in _describing)
      Add(name, variable.TextOf(name));

    Add(_GEO_TRANSFORM, raster.GeoTransform is { } terms ? string.Join(' ', terms.Select(static t => t.ToString("R", CultureInfo.InvariantCulture))) : null);
    Add(_SPATIAL_REF, raster.CoordinateSystem);
    return entries;
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a file with one variable of a picture.</summary>
  /// <remarks>
  /// A grey picture becomes a variable of rows and columns, a coloured one has three bands. Eight and sixteen bits
  /// are stored as bytes and shorts that say they have no sign, floating-point samples as they are. Transparent
  /// pixels of a grey picture get a value no other pixel has, which is stated as <c>_FillValue</c>; any other opacity
  /// becomes a band of its own. A picture that came from a netCDF file gets its name, type, place and, where they
  /// were spread to be shown, its numbers back.
  /// </remarks>
  public static NetCdfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A netCDF raster needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[_KEYWORD_PREFIX.Length..]] = entry.Text;

    var plan = Plan(image, entries, true);
    var order = (plan.Channels.Length, plan.Alpha != null) switch {
      (1, false) => null,
      (1, true) => _GRAY_ALPHA,
      (_, false) => _RGB,
      _ => _RGBA,
    };
    return _Build(image.Width, image.Height, plan.Alpha == null ? plan.Channels : [.. plan.Channels, plan.Alpha], plan.Type, plan.IsUnsigned, plan.Marker, order, entries, key => NumberOf(entries, key));
  }

  internal static double? NumberOf(Dictionary<string, string> entries, string key)
    => entries.TryGetValue(key, out var text) && NetCdfAttribute.TryParse(text, out var value) && double.IsFinite(value) ? value : null;

  /// <summary>The numbers a picture is stored as.</summary>
  /// <param name="Channels">The samples of each colour.</param>
  /// <param name="Alpha">The opacity, or <c>null</c> where all is opaque or the marker says what is not.</param>
  /// <param name="Depth">How many bits a sample of the picture has: 8, 16 or 32.</param>
  /// <param name="Type">What the samples are stored as.</param>
  /// <param name="IsUnsigned">Whether they are without a sign.</param>
  /// <param name="Marker">What stands for no data, or <c>null</c>.</param>
  internal sealed record NumberPlan(double[][] Channels, double[]? Alpha, int Depth, NetCdfType Type, bool IsUnsigned, double? Marker);

  /// <summary>Chooses how the samples of a picture are stored.</summary>
  /// <param name="image">The picture.</param>
  /// <param name="entries">What the picture says about where it came from.</param>
  /// <param name="isClassic">Whether opacity shares the type of the samples, and values nobody wrote have a value of their own, as in a classic file.</param>
  internal static NumberPlan Plan(RawImage image, Dictionary<string, string> entries, bool isClassic) {
    double? Number(string key) => NumberOf(entries, key);

    var (channels, alpha, depth) = SamplesOf(image);
    var full = depth == 32 ? 1d : (1 << depth) - 1;
    var (type, isUnsigned) = _TypeFor(channels, depth, entries, Number);

    // Every value there is, which only some pictures need to know.
    HashSet<double>? known = null;
    HashSet<double> Taken() => known ??= _Taken(channels, alpha, type);
    double? marker = null;
    if (alpha != null) {
      if (channels.Length == 1 && Array.TrueForAll(alpha, a => a == 0 || a == full) && _FindFree(Taken(), type, isUnsigned, Number(_NO_DATA)) is { } free) {
        marker = free;
        for (var i = 0; i < alpha.Length; ++i)
          if (alpha[i] == 0)
            channels[0][i] = free;

        alpha = null;
      } else if (isClassic) {
        // Where the numbers are spread again to be shown, opacity runs from 0 to 1.
        var isSpread = NetCdfNumbers.IsFloatingPoint(type) || type != NetCdfType.Byte && !isUnsigned && Taken().Min() < 0;
        if (isSpread && depth != 32) {
          (type, isUnsigned) = (NetCdfType.Short, true);
          channels = SamplesOf(image).Channels;
          known = _Taken(channels, null, type);
        }

        foreach (var value in alpha)
          Taken().Add(value);
      }
    }

    // Values nobody wrote have a value of their own in all types but bytes. A sample that has it needs another to stand for them.
    if (!isClassic) {
      if (marker == null && Number(_NO_DATA) is { } stated && _IsFree(stated, Taken(), type, isUnsigned))
        marker = stated;
    } else if (marker == null && NetCdfNumbers.SizeOf(type) > 1) {
      var unwritten = NetCdfNumbers.FillValue(type);
      if (isUnsigned && unwritten < 0)
        unwritten += Math.Pow(2, NetCdfNumbers.SizeOf(type) * 8);
      if (Taken().Contains(type == NetCdfType.Float ? (float)unwritten : unwritten)) {
        marker = _FindFree(Taken(), type, isUnsigned, Number(_NO_DATA));
        if (marker == null)
          (type, isUnsigned) = (NetCdfType.Int, false);
      } else if (Number(_NO_DATA) is { } stated && _IsFree(stated, Taken(), type, isUnsigned))
        marker = stated;
    }

    return new(channels, alpha, depth, type, isUnsigned, marker);
  }

  /// <summary>The values the samples have, leaving out the transparent pixels of a grey picture.</summary>
  private static HashSet<double> _Taken(double[][] channels, double[]? alpha, NetCdfType type) {
    var result = new HashSet<double>();
    foreach (var channel in channels)
      for (var i = 0; i < channel.Length; ++i)
        if (alpha == null || channels.Length > 1 || alpha[i] != 0)
          result.Add(type == NetCdfType.Float ? (float)channel[i] : channel[i]);

    return result;
  }

  private static NetCdfFile _Build(
    int width, int height, double[][] channels, NetCdfType type, bool isUnsigned, double? marker, string? order,
    Dictionary<string, string> entries, Func<string, double?> number) {
    var system = entries.GetValueOrDefault(_SPATIAL_REF);
    var place = entries.GetValueOrDefault(_GEO_TRANSFORM)?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
      .Select(static t => NetCdfAttribute.TryParse(t, out var term) && double.IsFinite(term) ? term : (double?)null).ToArray();
    var terms = place is { Length: 6 } && Array.TrueForAll(place, static t => t != null) ? place.Select(static t => t!.Value).ToArray() : null;

    // Coordinates for the columns and rows say where a raster lies as long as it has several and is upright. Any
    // other is noted down the way GDAL does it, and then the top row comes first.
    var hasCoordinates = terms is [_, > 0, 0, _, 0, < 0] && width > 1 && height > 1;
    var isNoted = terms != null && !hasCoordinates;
    var isGeographic = system != null && system.StartsWith("GEOG", StringComparison.OrdinalIgnoreCase);
    var (columnName, rowName) = isGeographic ? ("lon", "lat") : ("x", "y");
    const string mappingName = "crs";
    var hasMapping = system != null || isNoted;

    var dimensions = new List<NetCdfDimension> { new(rowName, height), new(columnName, width) };
    if (order != null)
      dimensions.Insert(0, new("band", channels.Length));

    var attributes = new List<NetCdfAttribute>();
    foreach (var name in _describing)
      if (entries.TryGetValue(name, out var text))
        attributes.Add(NetCdfAttribute.Of(name, text));

    if (isUnsigned && !NetCdfNumbers.NeedsVersion5(type))
      attributes.Add(NetCdfAttribute.Of("_Unsigned", "true"));
    if (marker is { } gap)
      attributes.Add(NetCdfAttribute.Of("_FillValue", type, gap));
    foreach (var name in new[] { _SCALE_FACTOR, _ADD_OFFSET })
      if (number(name) is { } value)
        attributes.Add(NetCdfAttribute.Of(name, NetCdfType.Double, value));
    if (order != null)
      attributes.Add(NetCdfAttribute.Of(_COLORS, order));
    if (hasMapping)
      attributes.Add(NetCdfAttribute.Of("grid_mapping", mappingName));

    var size = NetCdfNumbers.SizeOf(type);
    var data = new byte[checked(width * height * channels.Length * size)];
    var at = 0;
    foreach (var channel in channels)
      for (var row = 0; row < height; ++row) {
        var from = (isNoted ? row : height - 1 - row) * width;
        for (var column = 0; column < width; ++column, at += size)
          NetCdfNumbers.Write(data.AsSpan(at), type, channel[from + column]);
      }

    var variables = new List<NetCdfVariable>();
    if (hasMapping) {
      var described = new List<NetCdfAttribute> { NetCdfAttribute.Of(_SPATIAL_REF, system ?? "") };
      if (terms != null)
        described.Add(NetCdfAttribute.Of(_GEO_TRANSFORM, string.Join(' ', terms.Select(static t => t.ToString("R", CultureInfo.InvariantCulture)))));

      variables.Add(new() { Name = mappingName, Type = NetCdfType.Char, Attributes = described, Data = new byte[1] });
    }

    if (hasCoordinates) {
      NetCdfVariable Coordinates(string name, double first, double step, int count, string kind, string units) => new() {
        Name = name, Type = NetCdfType.Double, DimensionIds = [dimensions.FindIndex(d => d.Name == name)],
        Attributes = [NetCdfAttribute.Of("standard_name", kind), .. isGeographic ? [NetCdfAttribute.Of("units", units)] : Array.Empty<NetCdfAttribute>()],
        Data = NetCdfNumbers.ToBytes(NetCdfType.Double, Enumerable.Range(0, count).Select(i => first + (i + 0.5) * step).ToArray()),
      };

      variables.Add(Coordinates(columnName, terms![0], terms[1], width, isGeographic ? "longitude" : "projection_x_coordinate", "degrees_east"));
      variables.Add(Coordinates(rowName, terms[3] + height * terms[5], -terms[5], height, isGeographic ? "latitude" : "projection_y_coordinate", "degrees_north"));
    }

    var title = entries.GetValueOrDefault(_VARIABLE);
    if (string.IsNullOrWhiteSpace(title) || title.Any(static c => c == '/' || char.IsControl(c)) || title is mappingName or "band" or "x" or "y" or "lon" or "lat")
      title = "Band1";

    variables.Add(new() { Name = title, Type = type, DimensionIds = [.. Enumerable.Range(0, dimensions.Count)], Attributes = attributes, Data = data });
    return new() {
      Version = NetCdfNumbers.NeedsVersion5(type) ? 5 : 1,
      Dimensions = dimensions,
      Attributes = [NetCdfAttribute.Of("Conventions", "CF-1.8")],
      Variables = variables,
    };
  }

  /// <summary>A picture's samples by channel, its opacity unless all of it is opaque, and how many bits a sample has: 8, 16 or 32.</summary>
  internal static (double[][] Channels, double[]? Alpha, int Depth) SamplesOf(RawImage image) {
    var traits = RawPixelFormats.Get(image.Format);
    var isGray = image.IsIndexed && image.Format != PixelFormat.Indexed16 && _IsGrayPalette(image) || image.Format is
      PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32;
    var depth = traits.IsFloatingPoint ? 32 : traits.ComponentBitDepth > 8 && !image.IsIndexed ? 16 : 8;
    var pixels = image.EnsureFormat((isGray, image.HasAlpha, depth) switch {
      (true, false, 8) => PixelFormat.Gray8,
      (true, false, 16) => PixelFormat.Gray16,
      (true, false, _) => PixelFormat.GrayF32,
      (true, true, 8) => PixelFormat.GrayAlpha16,
      (true, true, 16) => PixelFormat.GrayAlpha32,
      (true, true, _) => PixelFormat.GrayAlphaF32,
      (false, false, 8) => PixelFormat.Rgb24,
      (false, false, 16) => PixelFormat.Rgb48,
      (false, false, _) => PixelFormat.RgbF32,
      (false, true, 8) => PixelFormat.Rgba32,
      (false, true, 16) => PixelFormat.Rgba64,
      _ => PixelFormat.RgbaF32,
    }).PixelData;

    var count = image.Width * image.Height;
    var colors = isGray ? 1 : 3;
    var stride = colors + (image.HasAlpha ? 1 : 0);
    var channels = new double[stride][];
    for (var c = 0; c < stride; ++c) {
      var channel = channels[c] = new double[count];
      for (int i = 0, at = c; i < count; ++i, at += stride)
        channel[i] = depth switch {
          8 => pixels[at],
          16 => BinaryPrimitives.ReadUInt16BigEndian(pixels.AsSpan(at * 2)),
          _ => BinaryPrimitives.ReadSingleLittleEndian(pixels.AsSpan(at * 4)),
        };
    }

    var full = depth == 32 ? 1d : (1 << depth) - 1;
    var alpha = image.HasAlpha && Array.Exists(channels[^1], a => a != full) ? channels[^1] : null;
    return (channels[..colors], alpha, depth);
  }

  private static bool _IsGrayPalette(RawImage image) {
    var palette = image.Palette ?? [];
    for (var i = 0; i + 2 < palette.Length && i < image.PaletteCount * 3; i += 3)
      if (palette[i] != palette[i + 1] || palette[i] != palette[i + 2])
        return false;

    return true;
  }

  /// <summary>Chooses what the samples are stored as, and brings back numbers that were spread to be shown.</summary>
  private static (NetCdfType Type, bool IsUnsigned) _TypeFor(double[][] channels, int depth, Dictionary<string, string> entries, Func<string, double?> number) {
    if (depth == 32)
      return (NetCdfType.Float, false);

    var plain = (depth == 8 ? NetCdfType.Byte : NetCdfType.Short, true);
    if (depth == 8 || !Enum.TryParse<NetCdfType>(entries.GetValueOrDefault(_TYPE), out var type) || !Enum.IsDefined(type) || type == NetCdfType.Char)
      return plain;

    var isUnsigned = NetCdfNumbers.NeedsVersion5(type) ? type != NetCdfType.Int64
      : !NetCdfNumbers.IsFloatingPoint(type) && "true".Equals(entries.GetValueOrDefault(_UNSIGNED), StringComparison.OrdinalIgnoreCase);
    var (least, most) = NetCdfNumbers.RangeOf(type, isUnsigned);
    if (number(_LOWEST) is { } lowest && number(_HIGHEST) is { } highest && lowest <= highest && lowest >= least && highest <= most) {
      foreach (var channel in channels)
        for (var i = 0; i < channel.Length; ++i) {
          var part = channel[i] / ushort.MaxValue;
          var value = lowest * (1 - part) + highest * part;
          channel[i] = Math.Clamp(NetCdfNumbers.IsFloatingPoint(type) ? value : Math.Round(value), lowest, highest);
        }

      return (type, isUnsigned);
    }

    // Whole numbers kept their value, so what they were stored as has to have room for the samples, and show them the same way.
    return !NetCdfNumbers.IsFloatingPoint(type) && !(isUnsigned && NetCdfNumbers.SizeOf(type) == 1) && channels.Max(static c => c.Max()) <= most ? (type, isUnsigned) : plain;
  }

  private static bool _IsFree(double value, HashSet<double> taken, NetCdfType type, bool isUnsigned) {
    var (lowest, highest) = NetCdfNumbers.RangeOf(type, isUnsigned);
    return value >= lowest && value <= highest && (NetCdfNumbers.IsFloatingPoint(type) || double.IsInteger(value))
      && !taken.Contains(type == NetCdfType.Float ? (float)value : value);
  }

  /// <summary>Finds a value for pixels without data that no sample has, or returns <c>null</c> where every one is taken.</summary>
  private static double? _FindFree(HashSet<double> taken, NetCdfType type, bool isUnsigned, double? known) {
    var (lowest, highest) = NetCdfNumbers.RangeOf(type, isUnsigned);
    double[] usual = NetCdfNumbers.IsFloatingPoint(type) ? [NetCdfNumbers.FillValue(type), -9999] : [isUnsigned ? highest : lowest];
    foreach (var value in known is { } first ? usual.Prepend(first) : usual)
      if (_IsFree(value, taken, type, isUnsigned))
        return value;

    // One more than are taken is enough to find a free one. Counting stays exact below 2^24.
    var start = Math.Max(lowest, -16777216);
    for (var i = 0; i <= taken.Count && start + i <= highest; ++i)
      if (_IsFree(start + i, taken, type, isUnsigned))
        return start + i;

    return null;
  }
}
