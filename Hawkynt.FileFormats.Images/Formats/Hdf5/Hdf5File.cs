using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.NetCdf;

namespace FileFormat.Hdf5;

/// <summary>An HDF5 file (.h5, .hdf5, .he5, netCDF-4 .nc): groups and arrays of numbers with attributes, as science and satellites deliver them.</summary>
/// <remarks>
/// Built from The HDF Group's <em>HDF5 File Format Specification</em> and <em>HDF5 Image and Palette Specification</em>.
/// The structures of a file were converted from PureHDF (MIT) and the HDF5 library (BSD-3-Clause), Szip from libaec
/// (BSD-2-Clause), and what makes a raster of a dataset from GDAL's HDF5 driver (MIT).
/// <para/>
/// Images that say so come first, with their palette, their arrangement and their origin. All other datasets of two or
/// more dimensions follow, each band a picture. Bytes and words without a sign are shown as they are, and so are other
/// whole numbers where all of the dataset lies between 0 and 65535. Anything else is spread over sixteen bits between
/// the lowest and the highest number of the whole dataset. What holds no data is transparent. Files of netCDF-4 are
/// shown by the rules of <see cref="NetCdfFile"/>.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class Hdf5File
  : IImageFormatReader<Hdf5File>, IImageToRawImage<Hdf5File>, IImageFromRawImage<Hdf5File>,
    IImageFormatWriter<Hdf5File>, IImageInfoReader<Hdf5File>, IMultiImageFileFormat<Hdf5File> {

  /// <summary>The attribute that refers to the opacity of an image, for which the specification has nothing.</summary>
  internal const string ALPHA = "ALPHA";

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "HDF5.";
  private const string _NETCDF_PREFIX = "netCDF.";

  private const string _VARIABLE = "Variable";
  private const string _TYPE = "Type";
  private const string _UNSIGNED = "Unsigned";
  private const string _LOWEST = "Lowest";
  private const string _HIGHEST = "Highest";
  private const string _NO_DATA = "NoData";
  private const string _GEO_TRANSFORM = "GeoTransform";
  private const string _SPATIAL_REF = "spatial_ref";

  /// <summary>Attributes that say what the numbers are, and how a grid is projected.</summary>
  private static readonly string[] _describing = ["long_name", "standard_name", "units", "Projection", "ProjParams", "ZoneCode", "SphereCode"];
  private static readonly string[] _factors = ["scale_factor", "add_offset"];

  /// <summary>The types that pictures bring back, by the names both formats give them.</summary>
  private static readonly (string Name, NetCdfType Type)[] _types = [
    ("Int8", NetCdfType.Byte), ("UInt8", NetCdfType.UByte), ("Int16", NetCdfType.Short), ("UInt16", NetCdfType.UShort), ("Int32", NetCdfType.Int), ("UInt32", NetCdfType.UInt),
    ("Int64", NetCdfType.Int64), ("UInt64", NetCdfType.UInt64), ("Float16", NetCdfType.Float), ("Float32", NetCdfType.Float), ("Float64", NetCdfType.Double),
  ];

  private readonly object _lock = new();
  private readonly Dictionary<Hdf5Raster, _Scale> _scales = [];
  private (Hdf5Dataset Dataset, byte[] Data)? _last;
  private IReadOnlyList<_Picture>? _pictures;

  static string IImageFormatMetadata<Hdf5File>.PrimaryExtension => ".h5";
  static string[] IImageFormatMetadata<Hdf5File>.FileExtensions => [".h5", ".hdf5", ".he5", ".nc"];
  static FormatCapability IImageFormatMetadata<Hdf5File>.Capabilities => FormatCapability.MultiImage;
  static Hdf5File IImageFormatReader<Hdf5File>.FromSpan(ReadOnlySpan<byte> data) => Hdf5Reader.FromSpan(data);
  static byte[] IImageFormatWriter<Hdf5File>.ToBytes(Hdf5File file) => Hdf5Writer.ToBytes(file);

  /// <summary>Whether the signature is at the start, or at 512, 1024, 2048 and so on behind a user block.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => Hdf5Storage.FindSignature(header) >= 0 ? true : null;

  /// <summary>The version of the superblock, 0 to 3. Files are written with version 2.</summary>
  public int Version { get; init; } = 2;

  /// <summary>What precedes the HDF5 data: nothing, or 512 bytes or a power of two above that anyone may use.</summary>
  public byte[] UserBlock { get; init; } = [];

  /// <summary>The outermost group.</summary>
  public Hdf5Group Root { get; init; } = new();

  /// <summary>The datasets that can be shown, as rasters.</summary>
  public IReadOnlyList<Hdf5Raster> Rasters => field ??= Hdf5Raster.FindAll(this.Root);

  /// <summary>Finds an object by its path, or returns <c>null</c>.</summary>
  public Hdf5Object? Find(string path) => this.Root.Find(path);

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>A run of pictures from one place: a raster, or a group of a netCDF-4 file.</summary>
  private sealed record _Picture(int Count, Hdf5Raster? Raster, NetCdfFile? File);

  private IReadOnlyList<_Picture> _Pictures {
    get {
      lock (this._lock) {
        if (this._pictures != null)
          return this._pictures;

        var files = Hdf5NetCdf.ReadAll(this.Root);
        return this._pictures = files.Length > 0
          ? [.. files.Select(static f => new _Picture(NetCdfFile.ImageCount(f), null, f))]
          : [.. this.Rasters.Select(static r => new _Picture(r.Pictures, r, null))];
      }
    }
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (Hdf5Storage.FindSignature(header) < 0)
      return null;

    try {
      var file = Hdf5Reader.FromSpan(header);
      if (file._Pictures is not [var first, ..])
        return null;

      var count = (int)Math.Min(file._Pictures.Sum(static p => (long)p.Count), int.MaxValue);
      if (first.File != null)
        return NetCdfFile.InfoOf(first.File) is { } info ? info with { FrameCount = count } : null;

      var raster = first.Raster!;
      var isIndexed = raster.Kind == Hdf5RasterKind.Indexed;
      var isColor = raster.Kind == Hdf5RasterKind.Color;
      return new ImageInfo(raster.Width, raster.Height, (isIndexed || _IsEight(raster) ? 8 : 16) * (isColor ? 3 : 1), isIndexed ? "Indexed" : isColor ? "RGB" : "Grayscale", raster.Dataset.Compression ?? "None", count);
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
      // The structures are spread over the whole file, of which only the start may be here.
      return null;
    }
  }

  /// <summary>How many pictures all the rasters make together.</summary>
  public static int ImageCount(Hdf5File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._Pictures.Aggregate(0, static (sum, p) => checked(sum + p.Count));
  }

  /// <summary>Draws the first picture of the first raster.</summary>
  public static RawImage ToRawImage(Hdf5File file) => ToRawImage(file, 0);

  /// <summary>Draws a picture, all of the first raster first.</summary>
  public static RawImage ToRawImage(Hdf5File file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (file._Pictures.Count == 0)
      throw new InvalidDataException("This HDF5 file has no dataset of numbers with two dimensions that could be shown.");

    ArgumentOutOfRangeException.ThrowIfNegative(index);
    var rest = index;
    foreach (var (count, raster, inner) in file._Pictures) {
      if (rest < count)
        return inner != null ? NetCdfFile.ToRawImage(inner, rest) : file._Draw(raster!, rest);

      rest -= count;
    }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"The file makes {ImageCount(file)} picture(s).");
  }

  private static bool _IsEight(Hdf5Raster raster) => raster.Kind == Hdf5RasterKind.Bitmap || raster.Type is { IsFraction: false, IsSigned: false, Precision: <= 8 };

  /// <summary>How the numbers of a raster become samples.</summary>
  private sealed record _Scale(bool IsDirect, double Lowest, double Highest) {

    public ushort Sample(double value) {
      if (this.IsDirect)
        return (ushort)Math.Clamp(value, 0, ushort.MaxValue);

      // Halved first, so that the span of the largest numbers stays finite.
      var span = this.Highest / 2 - this.Lowest / 2;
      return span > 0 && !double.IsNaN(value) ? (ushort)Math.Round(Math.Clamp((value / 2 - this.Lowest / 2) / span, 0, 1) * ushort.MaxValue) : (ushort)0;
    }
  }

  /// <summary>The values of a dataset; those asked for last are kept, as its bands are mostly drawn one after the other.</summary>
  private byte[] _Read(Hdf5Dataset dataset) {
    lock (this._lock) {
      if (this._last is not { } last || last.Dataset != dataset)
        this._last = last = (dataset, dataset.ReadData());

      return last.Data;
    }
  }

  private static bool _IsNoData(double value, double? marker, bool isSingle) => double.IsNaN(value) || marker is { } none && (value == none || isSingle && (float)value == (float)none);

  private _Scale _ScaleOf(Hdf5Raster raster, byte[] data) {
    lock (this._lock)
      if (this._scales.TryGetValue(raster, out var known))
        return known;

    var type = raster.Type;
    _Scale result;
    if (type is { IsFraction: false, IsSigned: false, Precision: <= 16 })
      result = new(true, 0, 0);
    else {
      var marker = raster.NoData;
      var isSingle = type is { IsFraction: true, Size: 4 };
      var (lowest, highest) = (double.PositiveInfinity, double.NegativeInfinity);
      for (var picture = 0; picture < raster.Pictures; ++picture)
        for (var channel = 0; channel < raster.Channels; ++channel) {
          // The fourth channel is opacity.
          if (channel == 3)
            continue;

          var start = raster.StartOf(picture, channel);
          for (var row = 0; row < raster.Height; ++row)
            for (var column = 0; column < raster.Width; ++column) {
              var value = type.ReadNumber(data.AsSpan((int)(start + raster.PlaceOf(column, row)), type.Size));
              if (!double.IsFinite(value) || _IsNoData(value, marker, isSingle))
                continue;

              lowest = Math.Min(lowest, value);
              highest = Math.Max(highest, value);
            }
        }

      if (lowest > highest)
        lowest = highest = 0;

      result = new(!type.IsFraction && lowest >= 0 && highest <= ushort.MaxValue, lowest, highest);
    }

    lock (this._lock)
      return this._scales[raster] = result;
  }

  private RawImage _Draw(Hdf5Raster raster, int picture) {
    var dataset = raster.Dataset;
    var isImage = Hdf5Raster.IsImage(dataset);
    var model = isImage && raster.Kind == Hdf5RasterKind.Color ? dataset.TextOf("IMAGE_COLORMODEL")?.Trim().ToUpperInvariant() ?? "RGB" : "RGB";
    if (model is not ("RGB" or "CMY"))
      throw new NotSupportedException($"The HDF5 image {raster.Name} has colours of the model {model}, which is not converted.");

    var data = this._Read(dataset);
    if (raster.Kind == Hdf5RasterKind.Indexed)
      return this._DrawIndexed(raster, picture, data);

    var type = raster.Type;
    var scale = this._ScaleOf(raster, data);
    var isBitmap = raster.Kind == Hdf5RasterKind.Bitmap;
    var isEight = _IsEight(raster);
    var full = isEight ? byte.MaxValue : ushort.MaxValue;
    var isInverted = model == "CMY" || isImage && raster.Kind != Hdf5RasterKind.Color && dataset.Attribute("IMAGE_WHITE_IS_ZERO")?.Number is 1;
    var colors = Math.Min(raster.Channels, 3);
    var marker = raster.NoData;
    var isSingle = type is { IsFraction: true, Size: 4 };
    var seeThrough = isImage && dataset.Attribute("IMAGE_TRANSPARENCY")?.Numbers is { Length: > 0 } key ? key : null;
    var opacity = this._OpacityOf(raster, picture);

    var starts = Enumerable.Range(0, raster.Channels).Select(c => raster.StartOf(picture, c)).ToArray();
    var values = new double[raster.Channels];
    var hasAlpha = opacity != null || raster.Channels == 4;

    // Whether anything is transparent decides about the layout of the pixels, and is only known at the end.
    bool IsGap(ReadOnlySpan<double> pixel) {
      var isNone = true;
      var isKey = seeThrough != null;
      for (var c = 0; c < colors; ++c) {
        isNone &= _IsNoData(pixel[c], marker, isSingle);
        isKey &= isKey && pixel[c] == seeThrough![Math.Min(c, seeThrough.Length - 1)];
      }

      return isNone || isKey;
    }

    void Fetch(int column, int row) {
      var place = raster.PlaceOf(column, row);
      for (var c = 0; c < values.Length; ++c)
        values[c] = type.ReadNumber(data.AsSpan((int)(starts[c] + place), type.Size));
    }

    if (!hasAlpha && (type.IsFraction || marker != null || seeThrough != null))
      for (var i = 0; i < raster.Width * raster.Height && !hasAlpha; ++i) {
        Fetch(i % raster.Width, i / raster.Width);
        hasAlpha = IsGap(values);
      }

    var size = isEight ? 1 : 2;
    var pixels = new byte[checked(raster.Width * raster.Height * (colors + (hasAlpha ? 1 : 0)) * size)];
    var to = 0;
    void Put(int sample) {
      if (isEight)
        pixels[to] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(to), (ushort)sample);

      to += size;
    }

    // Bytes and words that are shown as they are, as most pictures have, need not become numbers in between.
    if (!hasAlpha && !isInverted && !isBitmap && type is { IsPlain: true, IsFraction: false, IsSigned: false, Size: <= 2 }) {
      var (high, low) = type.Size == 1 ? (0, 0) : type.IsBigEndian ? (0, 1) : (1, 0);
      for (var row = 0; row < raster.Height; ++row) {
        var place = raster.PlaceOf(0, row);
        var step = raster.PlaceOf(1, row) - place;
        for (var column = 0; column < raster.Width; ++column, place += step)
          foreach (var start in starts) {
            pixels[to++] = data[start + place + high];
            if (size == 2)
              pixels[to++] = data[start + place + low];
          }
      }

      return Finish();
    }

    for (var row = 0; row < raster.Height; ++row)
      for (var column = 0; column < raster.Width; ++column) {
        Fetch(column, row);
        var isGap = hasAlpha && IsGap(values);
        for (var c = 0; c < colors; ++c) {
          var sample = isBitmap ? values[c] != 0 ? full : 0 : scale.Sample(values[c]);
          Put(isGap ? 0 : isInverted ? full - sample : sample);
        }

        if (hasAlpha)
          Put(isGap ? 0 : (int)Math.Round((opacity?.Invoke(column, row) ?? (raster.Channels == 4 ? _PartOf(type, values[3]) : 1)) * full));
      }

    return Finish();

    RawImage Finish() => new() {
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

  /// <summary>How much of full a number is: of the largest for whole ones, else of 1.</summary>
  private static double _PartOf(Hdf5DataType type, double value) => double.IsNaN(value) ? 0 : Math.Clamp(type.IsFraction ? value : value / type.Range.Highest, 0, 1);

  /// <summary>Finds the opacity that belongs to an image, or returns <c>null</c>.</summary>
  private Func<int, int, double>? _OpacityOf(Hdf5Raster raster, int picture) {
    if (raster.Dataset.Attribute(ALPHA)?.References is not [var id, ..] || this.Root.Descend().OfType<Hdf5Dataset>().FirstOrDefault(d => d.Id == id) is not { } dataset
        || Hdf5Raster.Of(dataset).FirstOrDefault() is not { Kind: Hdf5RasterKind.Numbers } alpha || (alpha.Width, alpha.Height) != (raster.Width, raster.Height) || picture >= alpha.Pictures)
      return null;

    var data = dataset.ReadData();
    var start = alpha.StartOf(picture, 0);
    return (column, row) => _PartOf(alpha.Type, alpha.Type.ReadNumber(data.AsSpan((int)(start + alpha.PlaceOf(column, row)), alpha.Type.Size)));
  }

  private RawImage _DrawIndexed(Hdf5Raster raster, int picture, byte[] data) {
    var id = raster.Dataset.Attribute("PALETTE")!.References[0];
    if (this.Root.Descend().OfType<Hdf5Dataset>().FirstOrDefault(d => d.Id == id) is not { Dimensions: [> 0 and var count, 3], Type.IsNumber: true } dataset)
      throw new InvalidDataException($"The palette of the HDF5 image {raster.Name} is not in the file or not one of three colours.");
    if (dataset.TextOf("PAL_TYPE")?.Trim() is "RANGEINDEX")
      throw new NotSupportedException($"The palette of the HDF5 image {raster.Name} has ranges of values for its colours, which is not converted.");
    if (dataset.TextOf("PAL_COLORMODEL")?.Trim() is { } model and not "RGB")
      throw new NotSupportedException($"The palette of the HDF5 image {raster.Name} has colours of the model {model}, which is not converted.");

    // Longer palettes than bytes can point into are only as good as their first 256 colours.
    var used = (int)Math.Min(count, 256);
    var colors = dataset.ReadData();
    var palette = new byte[768];
    for (var i = 0; i < used * 3; ++i)
      palette[i] = (byte)Math.Round(_PartOf(dataset.Type, dataset.Type.ReadNumber(colors.AsSpan(i * dataset.Type.Size, dataset.Type.Size))) * byte.MaxValue);

    var start = raster.StartOf(picture, 0);
    var pixels = new byte[checked(raster.Width * raster.Height)];
    var highest = used - 1;
    for (int row = 0, to = 0; row < raster.Height; ++row)
      for (var column = 0; column < raster.Width; ++column) {
        var value = raster.Type.ReadNumber(data.AsSpan((int)(start + raster.PlaceOf(column, row)), raster.Type.Size));
        if (value is < 0 or > 255)
          throw new NotSupportedException($"The HDF5 image {raster.Name} has the palette entry {value}; only the first 256 are read.");

        highest = Math.Max(highest, (int)value);
        pixels[to++] = (byte)value;
      }

    byte[]? opacity = null;
    foreach (var none in new[] { raster.NoData, raster.Dataset.Attribute("IMAGE_TRANSPARENCY")?.Number })
      if (none is >= 0 and <= 255 && double.IsInteger(none.Value) && none <= highest) {
        opacity ??= [.. Enumerable.Repeat(byte.MaxValue, highest + 1)];
        opacity[(int)none] = 0;
      }

    return new() {
      Width = raster.Width, Height = raster.Height, Format = PixelFormat.Indexed8, PixelData = pixels,
      Palette = palette[..((highest + 1) * 3)], PaletteCount = highest + 1, AlphaTable = opacity,
      Metadata = new() { TextEntries = _TextEntries(raster, new(true, 0, 0)) },
    };
  }

  /// <summary>What a picture cannot show, as text with keywords that a writer of any format can keep.</summary>
  private static List<TextMetadataEntry> _TextEntries(Hdf5Raster raster, _Scale scale) {
    var entries = new List<TextMetadataEntry>();
    void Add(string keyword, object? value) {
      if (value != null)
        entries.Add(new(_KEYWORD_PREFIX + keyword, Convert.ToString(value, CultureInfo.InvariantCulture)!));
    }

    Add(_VARIABLE, raster.Name);
    Add(_TYPE, raster.Type);
    Add(_NO_DATA, raster.NoData);

    // What the samples were spread between, without which the numbers could not be told from them.
    if (!scale.IsDirect) {
      Add(_LOWEST, scale.Lowest);
      Add(_HIGHEST, scale.Highest);
    }

    foreach (var name in _factors)
      Add(name, raster.Dataset.Attribute(name)?.Number);
    foreach (var name in _describing)
      Add(name, raster.Projection.FirstOrDefault(p => p.Name == name).Value ?? raster.Dataset.TextOf(name));

    Add(_GEO_TRANSFORM, raster.GeoTransform is { } terms ? Hdf5Eos.Join(terms) : null);
    Add(_SPATIAL_REF, raster.CoordinateSystem);
    return entries;
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a file with one image.</summary>
  /// <remarks>
  /// The image is one of the <em>HDF5 Image and Palette Specification</em>: indexed with its palette, grey, or red,
  /// green and blue side by side. Eight and sixteen bits stay as they are, floating-point samples too. Transparent
  /// pixels of a grey picture get a value no other pixel has, which is stated as <c>_FillValue</c>, and one
  /// transparent colour of a palette is <c>IMAGE_TRANSPARENCY</c>; any other opacity becomes a dataset of its own that
  /// the image refers to. A picture that came from an HDF5 or netCDF file gets its name, type, place and, where they
  /// were spread to be shown, its numbers back.
  /// </remarks>
  public static Hdf5File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("An HDF5 image needs a picture of at least one pixel.", nameof(image));

    var entries = _EntriesOf(image);
    var attributes = new List<Hdf5Attribute> {
      Hdf5Attribute.Of("CLASS", "IMAGE"), Hdf5Attribute.Of("IMAGE_VERSION", "1.2"), Hdf5Attribute.Of("DISPLAY_ORIGIN", "UL"),
    };
    foreach (var key in _describing.Append(_SPATIAL_REF))
      if (entries.GetValueOrDefault(key) is { Length: > 0 and < 60000 } text)
        attributes.Add(Hdf5Attribute.Of(key, text));
    foreach (var key in _factors)
      if (NetCdfFile.NumberOf(entries, key) is { } value)
        attributes.Add(Hdf5Attribute.Of(key, Hdf5DataType.Float(8), value));

    if (entries.GetValueOrDefault(_GEO_TRANSFORM)?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(static t => Hdf5Numbers.TryParse(t, out var term) ? term : double.NaN).ToArray() is { Length: 6 } terms && Array.TrueForAll(terms, double.IsFinite))
      attributes.Add(Hdf5Attribute.Of(_GEO_TRANSFORM, Hdf5DataType.Float(8), terms));

    var path = _PathFrom(entries.GetValueOrDefault(_VARIABLE));
    var helpers = new List<Hdf5Dataset>();
    var dataset = _Indexed(image, attributes, helpers) ?? _Plain(image, entries, attributes, helpers);

    // What belongs to the image lies beside it, under names made from its own.
    var name = path[^1];
    Hdf5Link[] links = [new(name, dataset), .. helpers.Select(h => new Hdf5Link($"{name}_{(h.Says("CLASS", "PALETTE") ? "palette" : "alpha")}", h))];
    var root = new Hdf5Group { Links = links };
    for (var i = path.Length - 2; i >= 0; --i)
      root = new() { Links = [new(path[i], root)] };

    Hdf5Reader.NameAll(root);
    return new() { Root = root };
  }

  private static Dictionary<string, string> _EntriesOf(RawImage image) {
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var prefix in new[] { _NETCDF_PREFIX, _KEYWORD_PREFIX })
      foreach (var entry in image.Metadata?.TextEntries ?? [])
        if (entry.Keyword.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
          result[entry.Keyword[prefix.Length..]] = entry.Text;

    if (Array.Find(_types, t => t.Name == result.GetValueOrDefault(_TYPE)) is { Name: not null } known)
      result[_TYPE] = known.Type.ToString();

    return result;
  }

  private static string[] _PathFrom(string? text) {
    var parts = text?.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
    return parts.Length is > 0 and <= 32 && Array.TrueForAll(parts, static p => p != "." && p.Length <= 1024 && !string.IsNullOrWhiteSpace(p) && !p.Any(char.IsControl)) ? parts : ["image"];
  }

  /// <summary>Makes an image with a palette, or returns <c>null</c> where the picture has none or its opacity needs more than one entry.</summary>
  private static Hdf5Dataset? _Indexed(RawImage image, List<Hdf5Attribute> attributes, List<Hdf5Dataset> helpers) {
    if (!image.IsIndexed || image.Format == PixelFormat.Indexed16 || image.Palette is not { Length: >= 3 } colors)
      return null;

    var pixels = image.EnsureFormat(PixelFormat.Indexed8).PixelData;
    var count = Math.Clamp(Math.Min(image.PaletteCount, colors.Length / 3), 1, 256);
    var opacity = image.AlphaTable ?? [];
    var clear = Enumerable.Range(0, Math.Min(opacity.Length, count)).Where(i => opacity[i] < byte.MaxValue).ToArray();
    if (clear.Length > 1 || clear.Length == 1 && opacity[clear[0]] != 0 || pixels.AsSpan().IndexOfAnyInRange((byte)Math.Min(count, 255), byte.MaxValue) >= 0 && count < 256)
      return null;

    var bytes = Hdf5DataType.Integer(1, false);
    var palette = new Hdf5Dataset {
      Type = bytes, Dimensions = [count, 3], Data = colors[..(count * 3)],
      Attributes = [Hdf5Attribute.Of("CLASS", "PALETTE"), Hdf5Attribute.Of("PAL_VERSION", "1.2"), Hdf5Attribute.Of("PAL_COLORMODEL", "RGB"), Hdf5Attribute.Of("PAL_TYPE", "STANDARD8")],
    };
    helpers.Add(palette);
    attributes.Add(Hdf5Attribute.Of("IMAGE_SUBCLASS", "IMAGE_INDEXED"));
    attributes.Add(Hdf5Attribute.Of("PALETTE", palette));
    if (clear is [var index])
      attributes.Add(Hdf5Attribute.Of("IMAGE_TRANSPARENCY", bytes, index));

    return _Dataset(image, bytes, 1, pixels[..(image.Width * image.Height)], attributes);
  }

  private static Hdf5Dataset _Plain(RawImage image, Dictionary<string, string> entries, List<Hdf5Attribute> attributes, List<Hdf5Dataset> helpers) {
    var (channels, alpha, depth, kind, isUnsigned, marker) = NetCdfFile.Plan(image, entries, false);
    var size = NetCdfNumbers.SizeOf(kind);
    var type = NetCdfNumbers.IsFloatingPoint(kind) ? Hdf5DataType.Float(size) : Hdf5DataType.Integer(size, !isUnsigned);
    var isColor = channels.Length > 1;
    attributes.Add(Hdf5Attribute.Of("IMAGE_SUBCLASS", isColor ? "IMAGE_TRUECOLOR" : "IMAGE_GRAYSCALE"));
    if (isColor) {
      attributes.Add(Hdf5Attribute.Of("INTERLACE_MODE", "INTERLACE_PIXEL"));
      attributes.Add(Hdf5Attribute.Of("IMAGE_COLORMODEL", "RGB"));
    } else
      attributes.Add(Hdf5Attribute.Of("IMAGE_WHITE_IS_ZERO", Hdf5DataType.Integer(1, false), 0));

    if (marker is { } none)
      attributes.Add(Hdf5Attribute.Of("_FillValue", type, none));
    if (alpha != null) {
      var alphaType = depth == 32 ? Hdf5DataType.Float(4) : Hdf5DataType.Integer(depth / 8, false);
      var opacity = _Dataset(image, alphaType, 1, Hdf5Numbers.ToBytes(alphaType, alpha), []);
      helpers.Add(opacity);
      attributes.Add(Hdf5Attribute.Of(ALPHA, opacity));
    }

    var data = new byte[checked(channels[0].Length * channels.Length * size)];
    for (int i = 0, at = 0; i < channels[0].Length; ++i)
      foreach (var channel in channels) {
        Hdf5Numbers.Write(data.AsSpan(at), type, channel[i]);
        at += size;
      }

    return _Dataset(image, type, channels.Length, data, attributes);
  }

  /// <summary>Puts pixels into a dataset, in compressed chunks of whole rows unless there are few.</summary>
  private static Hdf5Dataset _Dataset(RawImage image, Hdf5DataType type, int channels, byte[] data, IReadOnlyList<Hdf5Attribute> attributes) {
    const int fewBytes = 4096;
    const int bytesPerChunk = 1 << 20;
    long[] dimensions = channels == 1 ? [image.Height, image.Width] : [image.Height, image.Width, channels];
    long[]? chunk = data.Length < fewBytes ? null : [.. dimensions];
    if (chunk != null)
      chunk[0] = Math.Clamp(bytesPerChunk / (data.Length / image.Height), 1, image.Height);

    return new() {
      Type = type, Dimensions = dimensions, Data = data, Attributes = attributes, ChunkDimensions = chunk,
      Filters = chunk == null ? [] : [.. type.Size > 1 ? [new Hdf5Filter(Hdf5Filter.Shuffle, "", [(uint)type.Size])] : Array.Empty<Hdf5Filter>(), new(Hdf5Filter.Deflate, "", [6])],
    };
  }
}
