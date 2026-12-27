using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;

namespace FileFormat.SrtmHgt;

/// <summary>A tile of the Shuttle Radar Topography Mission (.hgt): heights in metres over one degree by one degree.</summary>
/// <remarks>
/// Converted from GDAL's <c>frmts/srtmhgt</c> (MIT).
/// <para/>
/// The file is nothing but posts, rows from north to south and each from west to east, with the edges shared
/// between neighbours. Its size alone says how many there are and of what type, and its name where they lie:
/// <c>N43W080.hgt</c> has its south-west post at 43° north and 80° west. Tiles travel under gzip and in zip
/// archives as well, and both keep the name inside. The same names and sizes carry the mission's water masks
/// (<c>.swb</c>, <c>.raw</c>, one byte a post) and NASADEM's heights with fractions (<c>.hgts</c>).
/// <para/>
/// The heights are measurements, not brightnesses, so the picture is one way of looking at them. Whole heights
/// of which none is negative are shown as they are, up to 255 as eight bits and otherwise as sixteen; others are
/// spread between the lowest and the highest over sixteen bits. Posts without data are transparent. The arrays
/// always hold the values themselves.
/// </remarks>
[FormatDetectionPriority(1000)]
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class SrtmHgtFile
  : IImageFormatReader<SrtmHgtFile>, IImageToRawImage<SrtmHgtFile>, IImageFromRawImage<SrtmHgtFile>,
    IImageFormatWriter<SrtmHgtFile>, IImageInfoReader<SrtmHgtFile> {

  /// <summary>The height that stands for no data.</summary>
  public const short Void = short.MinValue;

  /// <summary>What the tile's place and range are called when a picture carries them as text.</summary>
  internal const string KeywordPrefix = "HGT.";

  private const string _TILE = KeywordPrefix + "Tile";
  private const string _LOWEST = KeywordPrefix + "LowestElevation";
  private const string _HIGHEST = KeywordPrefix + "HighestElevation";

  /// <summary>Lower than the deepest trench, for telling a tile from other data of its size.</summary>
  private const int _LOWEST_ON_EARTH = -12000;

  /// <summary>Higher than the highest mountain.</summary>
  private const int _HIGHEST_ON_EARTH = 9000;

  static string IImageFormatMetadata<SrtmHgtFile>.PrimaryExtension => ".hgt";
  static string[] IImageFormatMetadata<SrtmHgtFile>.FileExtensions => [".hgt", ".hgts", ".swb", ".hgt.gz", ".hgt.zip", ".raw.zip"];

  static VideoMode[] IImageFormatMetadata<SrtmHgtFile>.VideoModes => [
    new("3 arc seconds", [(1201, 1201)]),
    new("1 arc second", [(3601, 3601)]),
    new("1 arc second, 2 from west to east", [(1801, 3601)]),
    new("Half an arc second", [(7201, 7201)]),
  ];

  static SrtmHgtFile IImageFormatReader<SrtmHgtFile>.FromSpan(ReadOnlySpan<byte> data) => SrtmHgtReader.FromSpan(data);
  static SrtmHgtFile IImageFormatReader<SrtmHgtFile>.FromFile(FileInfo file) => SrtmHgtReader.FromFile(file);
  static byte[] IImageFormatWriter<SrtmHgtFile>.ToBytes(SrtmHgtFile file) => SrtmHgtWriter.ToBytes(file);

  internal SrtmHgtFile(SrtmHgtLayout layout, SrtmHgtTile? tile, SrtmHgtContainer container) {
    this.Layout = layout;
    this.Tile = tile;
    this.Container = container;
  }

  /// <summary>Makes a tile of heights in whole metres.</summary>
  /// <param name="width">How many posts a row has: 1201, 1801, 3601 or 7201.</param>
  /// <param name="height">How many rows there are: 1201 or 7201 with as many posts, or 3601 with 1801 or 3601.</param>
  /// <param name="elevations">The heights, north-west post first, then eastwards; <see cref="Void"/> for no data.</param>
  /// <param name="tile">Where the tile lies.</param>
  /// <param name="container">What the tile is put in.</param>
  public static SrtmHgtFile Create(int width, int height, short[] elevations, SrtmHgtTile? tile = null, SrtmHgtContainer container = SrtmHgtContainer.None) {
    ArgumentNullException.ThrowIfNull(elevations);
    return new(_Layout(width, height, SrtmHgtSampleType.Int16, elevations.Length), tile, container) { Elevations = elevations };
  }

  /// <summary>Makes a tile of heights with fractions, 3601 posts by 3601.</summary>
  /// <param name="elevations">The heights in metres, north-west post first, then eastwards; <see cref="Void"/> for no data.</param>
  /// <param name="tile">Where the tile lies.</param>
  /// <param name="container">What the tile is put in.</param>
  public static SrtmHgtFile Create(float[] elevations, SrtmHgtTile? tile = null, SrtmHgtContainer container = SrtmHgtContainer.None) {
    ArgumentNullException.ThrowIfNull(elevations);
    return new(_Layout(3601, 3601, SrtmHgtSampleType.Float32, elevations.Length), tile, container) { FractionalElevations = elevations };
  }

  /// <summary>Makes a mask of one byte a post, 3601 posts by 3601.</summary>
  /// <param name="bytes">The posts, north-west first, then eastwards; a water mask has 255 for water and 0 for land.</param>
  /// <param name="tile">Where the tile lies.</param>
  /// <param name="container">What the tile is put in.</param>
  public static SrtmHgtFile Create(byte[] bytes, SrtmHgtTile? tile = null, SrtmHgtContainer container = SrtmHgtContainer.None) {
    ArgumentNullException.ThrowIfNull(bytes);
    return new(_Layout(3601, 3601, SrtmHgtSampleType.Byte, bytes.Length), tile, container) { Bytes = bytes };
  }

  private static SrtmHgtLayout _Layout(int width, int height, SrtmHgtSampleType type, int posts) {
    if (!SrtmHgtLayout.Exists(width, height, type))
      throw new ArgumentException($"There are no SRTM tiles of {width}x{height} posts of {type}: whole heights come as 1201x1201, 1801x3601, 3601x3601 and 7201x7201, fractions and masks as 3601x3601 only.", nameof(width));
    if (posts != width * height)
      throw new ArgumentException($"There are {posts} values for {width}x{height} posts.", nameof(posts));

    return new(width, height, type);
  }

  /// <summary>Whether the bytes are a tile, as far as bytes without a header can say.</summary>
  /// <remarks>
  /// An archive is known by the name of what it holds. Bare posts are known by their number and by all of them
  /// being heights found on Earth, so only the whole file will do; a prefix or a level surface gets no opinion.
  /// </remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (SrtmHgtLayout.OfSize(header.Length) is { SampleType: SrtmHgtSampleType.Int16 })
      return _LooksLikeHeights(header) ? true : null;

    return SrtmHgtReader.PeekName(header) is { } name && SrtmHgtReader.IsTileName(name) && SrtmHgtTile.FromFileName(Path.GetFileName(name)) != null ? true : null;
  }

  private static bool _LooksLikeHeights(ReadOnlySpan<byte> posts) {
    var first = BinaryPrimitives.ReadInt16BigEndian(posts);
    var isLevel = true;
    for (var i = 0; i < posts.Length; i += 2) {
      var value = BinaryPrimitives.ReadInt16BigEndian(posts[i..]);
      if (value != Void && value is < _LOWEST_ON_EARTH or > _HIGHEST_ON_EARTH)
        return false;

      isLevel &= value == first;
    }

    return !isLevel;
  }

  internal SrtmHgtLayout Layout { get; }

  /// <summary>How many posts a row has.</summary>
  public int Width => this.Layout.Width;

  /// <summary>How many rows there are.</summary>
  public int Height => this.Layout.Height;

  /// <summary>What the posts are stored as, which says which of the three arrays holds them.</summary>
  public SrtmHgtSampleType SampleType => this.Layout.SampleType;

  /// <summary>What the tile lies in.</summary>
  public SrtmHgtContainer Container { get; }

  /// <summary>Where the tile lies, or <c>null</c> where neither the file nor an archive around it is named after a tile.</summary>
  public SrtmHgtTile? Tile { get; }

  /// <summary>Degrees from one post to the next eastwards.</summary>
  public double LongitudeInterval => 1d / (this.Width - 1);

  /// <summary>Degrees from one row to the next southwards.</summary>
  public double LatitudeInterval => 1d / (this.Height - 1);

  /// <summary>Whole heights in metres, north-west post first, then eastwards; <see cref="Void"/> for no data. Empty for other sample types.</summary>
  public short[] Elevations { get; internal init; } = [];

  /// <summary>Heights with fractions in metres in the same order; <see cref="Void"/> for no data. Empty for other sample types.</summary>
  public float[] FractionalElevations { get; internal init; } = [];

  /// <summary>The posts of a mask in the same order. Empty for other sample types.</summary>
  public byte[] Bytes { get; internal init; } = [];

  /// <summary>The same posts at another place.</summary>
  internal SrtmHgtFile At(SrtmHgtTile tile) => new(this.Layout, tile, this.Container) {
    Elevations = this.Elevations,
    FractionalElevations = this.FractionalElevations,
    Bytes = this.Bytes,
  };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    // Nothing but the size of the whole says what this is, and only the posts how deep the picture gets.
    SrtmHgtFile file;
    try {
      file = SrtmHgtReader.FromSpan(header);
    } catch (InvalidDataException) {
      return null;
    }

    var scale = _Scale.Of(file);
    var bits = scale.IsEight ? 8 : 16;
    var compression = file.Container switch {
      SrtmHgtContainer.Gzip => "Gzip",
      SrtmHgtContainer.Zip => "Zip",
      _ => "None",
    };
    return new ImageInfo(file.Width, file.Height, scale.HasGaps ? bits * 2 : bits, scale.HasGaps ? "GrayscaleAlpha" : "Grayscale", compression);
  }

  /// <summary>How heights become grey samples.</summary>
  private readonly record struct _Scale(bool IsEight, bool IsDirect, bool HasGaps, float Lowest, float Highest) {

    public static _Scale Of(SrtmHgtFile file) => file.SampleType switch {
      SrtmHgtSampleType.Byte => new(true, true, false, 0, 255),
      SrtmHgtSampleType.Int16 => _OfWhole(file.Elevations),
      _ => _OfFractional(file.FractionalElevations),
    };

    private static _Scale _OfWhole(short[] elevations) {
      var lowest = short.MaxValue;
      var highest = short.MinValue;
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

    private static _Scale _OfFractional(float[] elevations) {
      var lowest = float.PositiveInfinity;
      var highest = float.NegativeInfinity;
      var gaps = false;
      foreach (var value in elevations)
        if (IsGap(value))
          gaps = true;
        else {
          lowest = Math.Min(lowest, value);
          highest = Math.Max(highest, value);
        }

      if (lowest > highest)
        lowest = highest = 0;

      return new(false, false, gaps, lowest, highest);
    }

    /// <summary>Whether a post has no height: the marker, and what is no number, which cannot be drawn either.</summary>
    public static bool IsGap(float value) => value == Void || !float.IsFinite(value);

    public ushort Sample(float value)
      => (ushort)(this.IsDirect ? value : this.Highest > this.Lowest ? Math.Round(((double)value - this.Lowest) * 65535d / ((double)this.Highest - this.Lowest)) : 0);
  }

  /// <summary>Draws the tile in grey with north at the top and posts without data transparent.</summary>
  public static RawImage ToRawImage(SrtmHgtFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var scale = _Scale.Of(file);
    var entries = new List<TextMetadataEntry>();
    if (file.Tile is { } tile)
      entries.Add(new(_TILE, tile.ToString()));

    // What the samples were spread between, without which negative heights could not be told from them.
    if (!scale.IsDirect) {
      entries.Add(new(_LOWEST, scale.Lowest.ToString("R", CultureInfo.InvariantCulture)));
      entries.Add(new(_HIGHEST, scale.Highest.ToString("R", CultureInfo.InvariantCulture)));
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
      PixelData = file.SampleType == SrtmHgtSampleType.Byte ? file.Bytes[..] : _Draw(file, scale),
      Metadata = new() { TextEntries = entries },
    };
  }

  private static byte[] _Draw(SrtmHgtFile file, _Scale scale) {
    var sampleSize = scale.IsEight ? 1 : 2;
    var stride = scale.HasGaps ? sampleSize * 2 : sampleSize;
    var isWhole = file.SampleType == SrtmHgtSampleType.Int16;
    var pixels = new byte[file.Width * file.Height * stride];
    for (int i = 0, at = 0; at < pixels.Length; ++i, at += stride) {
      var value = isWhole ? file.Elevations[i] : file.FractionalElevations[i];
      if (_Scale.IsGap(value))
        continue;

      var sample = scale.Sample(value);
      if (scale.IsEight)
        pixels[at] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at), sample);

      if (scale.HasGaps)
        pixels.AsSpan(at + sampleSize, sampleSize).Fill(255);
    }

    return pixels;
  }

  /// <summary>Makes a tile of whole heights from a picture's grey samples.</summary>
  /// <remarks>
  /// Colours become grey. Fully transparent pixels become posts without data; partly transparent ones stay as
  /// opaque as any other. A height has fifteen bits, so a sixteen-bit picture with samples above 32767 is
  /// written with eight. A picture that came from a tile gets its place and negative heights back.
  /// </remarks>
  public static SrtmHgtFile FromRawImage(RawImage image) => _FromRawImage(image, ".hgt", null);

  static SrtmHgtFile IImageFromRawImage<SrtmHgtFile>.FromRawImage(RawImage image, string extension) => _FromRawImage(image, extension, null);

  /// <summary>As <see cref="FromRawImage(RawImage)"/>, with the sample type, container and place the file's name states.</summary>
  /// <remarks>
  /// <c>.hgts</c> takes heights with fractions, as a floating-point picture has them; <c>.swb</c> and
  /// <c>.raw.zip</c> take eight-bit samples as they are. All three exist as 3601x3601 only.
  /// </remarks>
  public static SrtmHgtFile FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return _FromRawImage(image, target.Name, SrtmHgtTile.FromFileName(target.Name));
  }

  private static SrtmHgtFile _FromRawImage(RawImage image, string name, SrtmHgtTile? tile) {
    ArgumentNullException.ThrowIfNull(image);
    bool Ends(string extension) => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    var container = Ends(".gz") ? SrtmHgtContainer.Gzip : Ends(".zip") ? SrtmHgtContainer.Zip : SrtmHgtContainer.None;
    var type = Ends(".hgts") ? SrtmHgtSampleType.Float32 : Ends(".swb") || Ends(".raw.zip") ? SrtmHgtSampleType.Byte : SrtmHgtSampleType.Int16;
    var layout = _Layout(image.Width, image.Height, type, image.Width * image.Height);

    float? lowest = null;
    float? highest = null;
    foreach (var (keyword, text, _, _, _) in image.Metadata?.TextEntries ?? [])
      if (keyword.Equals(_TILE, StringComparison.OrdinalIgnoreCase))
        tile ??= SrtmHgtTile.FromFileName(text);
      else if (keyword.Equals(_LOWEST, StringComparison.OrdinalIgnoreCase))
        lowest = _Number(text);
      else if (keyword.Equals(_HIGHEST, StringComparison.OrdinalIgnoreCase))
        highest = _Number(text);

    if (type == SrtmHgtSampleType.Byte)
      return new(layout, tile, container) { Bytes = image.EnsureFormat(PixelFormat.Gray8).PixelData[..] };

    var heights = _Heights(image, lowest, highest, type == SrtmHgtSampleType.Float32);
    return type == SrtmHgtSampleType.Float32
      ? new(layout, tile, container) { FractionalElevations = heights }
      : new(layout, tile, container) { Elevations = Array.ConvertAll(heights, static h => (short)Math.Round(h)) };
  }

  private static float? _Number(string text)
    => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is > short.MinValue and <= short.MaxValue ? value : null;

  /// <summary>Turns a picture's samples into heights.</summary>
  private static float[] _Heights(RawImage image, float? lowest, float? highest, bool isFractional) {
    var alpha = image.HasAlpha;
    var result = new float[image.Width * image.Height];
    if (isFractional && image.IsFloatingPoint) {
      // Such samples have no white to scale by; in a height they are metres.
      var samples = image.EnsureFormat(alpha ? PixelFormat.GrayAlphaF32 : PixelFormat.GrayF32).PixelData;
      var step = alpha ? 8 : 4;
      for (int i = 0, at = 0; i < result.Length; ++i, at += step) {
        var value = BinaryPrimitives.ReadSingleLittleEndian(samples.AsSpan(at));
        result[i] = !float.IsFinite(value) || alpha && !(BinaryPrimitives.ReadSingleLittleEndian(samples.AsSpan(at + 4)) > 0) ? Void : value;
      }

      return result;
    }

    var deep = RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
    var isSpread = lowest <= highest && (lowest < 0 || isFractional);
    var gray = _Gray(image, deep, alpha);
    if (deep && !isSpread && _Largest(gray, alpha) > short.MaxValue) {
      deep = false;
      gray = _Gray(image, deep, alpha);
    }

    var sampleSize = deep ? 2 : 1;
    var stride = alpha ? sampleSize * 2 : sampleSize;
    var full = deep ? 65535d : 255d;
    for (int i = 0, at = 0; i < result.Length; ++i, at += stride) {
      if (alpha && gray.AsSpan(at + sampleSize, sampleSize).IndexOfAnyExcept((byte)0) < 0) {
        result[i] = Void;
        continue;
      }

      var sample = deep ? BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(at)) : gray[at];
      result[i] = isSpread ? (float)(lowest!.Value + sample / full * ((double)highest!.Value - lowest.Value)) : sample;
    }

    return result;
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
}
