using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Isis3;

/// <summary>A USGS ISIS3 cube (.cub, or .lbl with the samples beside it): images of planets and moons, and maps made of them.</summary>
/// <remarks>
/// Built from GDAL's <c>isis3dataset.cpp</c> (MIT) and from ISIS itself (public domain): <c>SpecialPixel.h</c>,
/// <c>CubeIoHandler.cpp</c> and <c>CubeTileHandler.cpp</c>.
/// <para/>
/// A cube opens with a label, a text that says how large it is, what its samples are, where they begin, and
/// whatever is known about camera, bands and map. The samples follow band after band, in rows or in tiles. A sample
/// times <see cref="Multiplier"/> plus <see cref="Base"/> is the value it stands for. Some samples stand for no
/// value at all: for no data, or for more or less than the instrument or the sample type could hold.
/// <para/>
/// Three bands are one colour picture; otherwise every band is a picture. Whole values from 0 to 65535 are shown
/// as they are, and anything else is spread between the lowest and the highest value of the picture over sixteen
/// bits. Samples without data are transparent, saturated ones black or white. <see cref="ReadBand"/> always gives
/// the samples themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class Isis3File
  : IImageFormatReader<Isis3File>, IImageToRawImage<Isis3File>, IImageFromRawImage<Isis3File>,
    IImageFormatWriter<Isis3File>, IMultiImageFileFormat<Isis3File> {

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "ISIS.";

  private const string _TYPE = "Type";
  private const string _BASE = "Base";
  private const string _MULTIPLIER = "Multiplier";
  private const string _LOWEST = "LowestValue";
  private const string _HIGHEST = "HighestValue";
  private const string _SIZE = "Size";
  private const string _MAPPING = "Mapping";
  private const string _BAND_BIN = "BandBin";

  internal const string LabelExtension = ".lbl";
  private const string _CUBE_EXTENSION = ".cub";

  static string IImageFormatMetadata<Isis3File>.PrimaryExtension => _CUBE_EXTENSION;
  static string[] IImageFormatMetadata<Isis3File>.FileExtensions => [_CUBE_EXTENSION, LabelExtension];
  static FormatCapability IImageFormatMetadata<Isis3File>.Capabilities => FormatCapability.MultiImage;
  static Isis3File IImageFormatReader<Isis3File>.FromSpan(ReadOnlySpan<byte> data) => Isis3Reader.FromSpan(data);
  static Isis3File IImageFormatReader<Isis3File>.FromFile(FileInfo file) => Isis3Reader.FromFile(file);
  static byte[] IImageFormatWriter<Isis3File>.ToBytes(Isis3File file) => Isis3Writer.ToBytes(file);
  static void IImageFormatWriter<Isis3File>.WriteCompanions(Isis3File file, FileInfo target) => Isis3Writer.WriteCompanions(file, target);

  /// <summary>Whether the bytes open with <c>Object = IsisCube</c>, in any spelling and behind any comment.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => Isis3LabelParser.IsStart(header) ? true : null;

  private readonly Isis3Layout _layout;
  private readonly bool _isLittleEndian;
  private readonly byte[] _stored;

  internal Isis3File(Isis3Section label, Isis3Layout layout, Isis3PixelType type, bool isLittleEndian, byte[] stored)
    => (this.Label, this._layout, this.PixelType, this._isLittleEndian, this._stored) = (label, layout, type, isLittleEndian, stored);

  /// <summary>Makes a cube of samples.</summary>
  /// <param name="width">How many columns there are.</param>
  /// <param name="height">How many rows there are.</param>
  /// <param name="bands">The samples of each band as they are stored, top row first. NaN becomes the marker for no data.</param>
  /// <param name="type">What the samples are stored as.</param>
  /// <param name="offset">What is added to every sample, after the multiplication, to get its value.</param>
  /// <param name="multiplier">What every sample is multiplied by to get its value.</param>
  /// <param name="tileSamples">How wide the tiles are, or 0 for a cube without tiles.</param>
  /// <param name="tileLines">How high the tiles are, or 0 for a cube without tiles.</param>
  /// <param name="dataFileName">The file the samples go into, or <c>null</c> to put them behind the label.</param>
  /// <param name="groups">The text of further groups, such as <c>Mapping</c>, from <c>Group =</c> to <c>End_Group</c>.</param>
  public static Isis3File Create(
    int width, int height, IReadOnlyList<double[]> bands, Isis3PixelType type, double offset = 0, double multiplier = 1,
    int tileSamples = 0, int tileLines = 0, string? dataFileName = null, params string[] groups) {
    ArgumentNullException.ThrowIfNull(bands);
    ArgumentNullException.ThrowIfNull(groups);
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(bands.Count, 1, nameof(bands));
    ArgumentOutOfRangeException.ThrowIfNegative(tileSamples);
    ArgumentOutOfRangeException.ThrowIfNegative(tileLines);
    if (!Enum.IsDefined(type))
      throw new ArgumentOutOfRangeException(nameof(type), type, "There are no such samples.");
    if (!double.IsFinite(offset) || !double.IsFinite(multiplier))
      throw new ArgumentException("Base and multiplier have to be numbers.");
    if (tileSamples > 0 != tileLines > 0)
      throw new ArgumentException("Tiles have a width and a height.", nameof(tileLines));
    if (dataFileName != null && (!Isis3Reader.IsPlainName(dataFileName) || dataFileName.Contains('"') && dataFileName.Contains('\'')))
      throw new ArgumentException($"\"{dataFileName}\" is not the name of a file beside the label.", nameof(dataFileName));
    foreach (var group in groups)
      if (Isis3LabelParser.ParseGroup(group, group.Split('=') is [_, var rest, ..] ? rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "" : "") == null)
        throw new ArgumentException("A group has to be the text of one whole group of a label.", nameof(groups));

    var size = SizeOf(type);
    var isTiled = tileSamples > 0;
    var layout = new Isis3Layout(width, height, bands.Count, size, 0, isTiled ? tileSamples : width, isTiled ? tileLines : 1);
    var label = Isis3Writer.Label(layout, type, offset, multiplier, isTiled, dataFileName, groups);
    if (dataFileName == null)
      layout = layout with { Start = label.Length };
    if (layout.Needed > Array.MaxLength)
      throw new ArgumentException($"A cube of {width}x{height} samples in {bands.Count} band(s) is too large.");

    var data = new byte[(int)layout.Needed];
    if (dataFileName == null)
      label.CopyTo(data, 0);

    var nothing = Isis3SpecialPixels.NullOf(type);

    // What tiles have beyond the edge of the cube holds no data either.
    for (var at = (int)layout.Start; nothing != 0 && isTiled && at < data.Length; at += size)
      _Store(data.AsSpan(at), type, nothing);

    for (var band = 0; band < bands.Count; ++band) {
      var samples = bands[band];
      if (samples.Length != (long)width * height)
        throw new ArgumentException($"Band {band + 1} has {samples.Length} samples for {width}x{height}.", nameof(bands));

      for (var i = 0; i < samples.Length; ++i) {
        var sample = double.IsNaN(samples[i]) ? nothing : samples[i];
        if (!_Fits(type, sample))
          throw new ArgumentException($"{sample} is no sample of type {type}.", nameof(bands));

        var (row, column) = Math.DivRem(i, width);
        _Store(data.AsSpan((int)layout.Position(band, row, column)), type, sample);
      }
    }

    return dataFileName == null ? Isis3Reader.FromSpan(data) : Isis3Reader.FromParts(label, data);
  }

  /// <summary>The label as a whole; the cube is described by its section <c>IsisCube</c>.</summary>
  public Isis3Section Label { get; }

  /// <summary>How many samples a row has.</summary>
  public int Width => this._layout.Samples;

  /// <summary>How many rows there are.</summary>
  public int Height => this._layout.Lines;

  /// <summary>How many bands there are.</summary>
  public int Bands => this._layout.Bands;

  /// <summary>What the samples are.</summary>
  public Isis3PixelType PixelType { get; }

  /// <summary>What is added to a sample, after the multiplication, to get the value it stands for.</summary>
  public double Base { get; internal init; }

  /// <summary>What a sample is multiplied by to get the value it stands for.</summary>
  public double Multiplier { get; internal init; } = 1;

  /// <summary>The bytes of the main file: the whole cube, or its label where the samples are in a file of their own.</summary>
  public byte[] Content { get; internal init; } = [];

  /// <summary>The name of the file with the samples, or <c>null</c> where they follow the label.</summary>
  public string? DataFileName { get; internal init; }

  /// <summary>The bytes of the file with the samples, or <c>null</c> where they follow the label.</summary>
  public byte[]? DataFile { get; internal init; }

  /// <summary>Where the cube lies on its map as GDAL's six terms, in the unit of the map, or <c>null</c> where it is no map.</summary>
  /// <remarks>A pixel's upper left corner is at x = [0] + column · [1] and y = [3] + row · [5].</remarks>
  public double[]? GeoTransform
    => this.Label.Section("IsisCube")?.Section(_MAPPING) is { } mapping
       && mapping.Keyword("UpperLeftCornerX")?.Number is { } x && mapping.Keyword("UpperLeftCornerY")?.Number is { } y
       && mapping.Keyword("PixelResolution")?.Number is { } resolution
      ? [x, resolution, 0, y, 0, -resolution]
      : null;

  /// <summary>Reads the samples of a band as they are stored, top row first.</summary>
  /// <param name="band">The band, counted from 0.</param>
  public double[] ReadBand(int band) {
    if (band < 0 || band >= this.Bands)
      throw new ArgumentOutOfRangeException(nameof(band), band, $"The cube has {this.Bands} band(s).");

    var result = new double[this.Width * this.Height];
    var (across, size) = (this._layout.TileSamples, this._layout.SampleSize);
    for (int row = 0, i = 0; row < this.Height; ++row)
      for (var column = 0; column < this.Width;) {
        // The samples of a row lie side by side as far as the tile goes.
        var position = (int)this._layout.Position(band, row, column);
        for (var end = Math.Min(this.Width, column + (long)across); column < end; ++column, ++i, position += size)
          result[i] = this._Load(position);
      }

    return result;
  }

  /// <summary>What a sample stands for: a measurement, no data, or saturation.</summary>
  public Isis3SpecialPixel KindOf(double sample) => Isis3SpecialPixels.KindOf(this.PixelType, sample);

  internal static int SizeOf(Isis3PixelType type) => type switch {
    Isis3PixelType.UnsignedByte => 1,
    Isis3PixelType.UnsignedWord or Isis3PixelType.SignedWord => 2,
    Isis3PixelType.Double => 8,
    _ => 4,
  };

  private double _Load(int position) {
    var at = this._stored.AsSpan(position);
    var isLittle = this._isLittleEndian;
    return this.PixelType switch {
      Isis3PixelType.UnsignedByte => at[0],
      Isis3PixelType.UnsignedWord => isLittle ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at),
      Isis3PixelType.SignedWord => isLittle ? BinaryPrimitives.ReadInt16LittleEndian(at) : BinaryPrimitives.ReadInt16BigEndian(at),
      Isis3PixelType.UnsignedInteger => isLittle ? BinaryPrimitives.ReadUInt32LittleEndian(at) : BinaryPrimitives.ReadUInt32BigEndian(at),
      Isis3PixelType.Real => isLittle ? BinaryPrimitives.ReadSingleLittleEndian(at) : BinaryPrimitives.ReadSingleBigEndian(at),
      _ => isLittle ? BinaryPrimitives.ReadDoubleLittleEndian(at) : BinaryPrimitives.ReadDoubleBigEndian(at),
    };
  }

  private static void _Store(Span<byte> at, Isis3PixelType type, double sample) {
    switch (type) {
      case Isis3PixelType.UnsignedByte:
        at[0] = (byte)sample;
        break;
      case Isis3PixelType.UnsignedWord:
        BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)sample);
        break;
      case Isis3PixelType.SignedWord:
        BinaryPrimitives.WriteInt16LittleEndian(at, (short)sample);
        break;
      case Isis3PixelType.UnsignedInteger:
        BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)sample);
        break;
      case Isis3PixelType.Real:
        BinaryPrimitives.WriteSingleLittleEndian(at, (float)sample);
        break;
      default:
        BinaryPrimitives.WriteDoubleLittleEndian(at, sample);
        break;
    }
  }

  /// <summary>Whether a type can store a number at all, be it a measurement or a marker.</summary>
  private static bool _Fits(Isis3PixelType type, double sample) => type switch {
    Isis3PixelType.UnsignedByte => sample is >= 0 and <= byte.MaxValue && double.IsInteger(sample),
    Isis3PixelType.UnsignedWord => sample is >= 0 and <= ushort.MaxValue && double.IsInteger(sample),
    Isis3PixelType.SignedWord => sample is >= short.MinValue and <= short.MaxValue && double.IsInteger(sample),
    Isis3PixelType.UnsignedInteger => sample is >= 0 and <= uint.MaxValue && double.IsInteger(sample),
    Isis3PixelType.Real => sample is >= float.MinValue and <= float.MaxValue,
    _ => double.IsFinite(sample),
  };

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>How many pictures the bands make.</summary>
  public static int ImageCount(Isis3File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Bands == 3 ? 1 : file.Bands;
  }

  /// <summary>Draws the first picture of the cube.</summary>
  public static RawImage ToRawImage(Isis3File file) => ToRawImage(file, 0);

  /// <summary>Draws one picture of the cube.</summary>
  public static RawImage ToRawImage(Isis3File file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index < 0 || index >= ImageCount(file))
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The cube makes {ImageCount(file)} picture(s).");

    return file._Draw(file.Bands == 3 ? [file.ReadBand(0), file.ReadBand(1), file.ReadBand(2)] : [file.ReadBand(index)]);
  }

  /// <summary>Draws one band in grey or three in colour. A pixel is transparent when none of them has data.</summary>
  private RawImage _Draw(double[][] channels) {
    var count = channels[0].Length;
    var kinds = Array.ConvertAll(channels, c => Array.ConvertAll(c, this.KindOf));
    var (lowest, highest, isWhole) = (double.PositiveInfinity, double.NegativeInfinity, true);
    for (var c = 0; c < channels.Length; ++c)
      for (var i = 0; i < count; ++i)
        if (kinds[c][i] == Isis3SpecialPixel.None) {
          var value = channels[c][i] = channels[c][i] * this.Multiplier + this.Base;
          if (double.IsFinite(value)) {
            lowest = Math.Min(lowest, value);
            highest = Math.Max(highest, value);
          }

          isWhole &= double.IsInteger(value);
        }

    if (lowest > highest)
      lowest = highest = 0;

    // A cube of unsigned words is a sixteen-bit picture, however dark it happens to be.
    var isDirect = isWhole && lowest >= 0 && highest <= ushort.MaxValue;
    var isEight = isDirect && highest <= byte.MaxValue && this.PixelType != Isis3PixelType.UnsignedWord;
    var isGap = new bool[count];
    for (var i = 0; i < count; ++i)
      isGap[i] = Array.TrueForAll(kinds, k => k[i] == Isis3SpecialPixel.Null);

    var hasGaps = Array.IndexOf(isGap, true) >= 0;
    var sampleSize = isEight ? 1 : 2;
    var stride = (channels.Length + (hasGaps ? 1 : 0)) * sampleSize;
    var pixels = new byte[checked(count * stride)];

    // Halved first, so that the span of the largest numbers stays finite.
    var span = highest / 2 - lowest / 2;
    for (int i = 0, at = 0; i < count; ++i, at += stride) {
      if (isGap[i])
        continue;

      for (var c = 0; c < channels.Length; ++c) {
        var value = channels[c][i];
        var share = kinds[c][i] switch {
          Isis3SpecialPixel.HighInstrumentSaturation or Isis3SpecialPixel.HighRepresentationSaturation => 1,
          Isis3SpecialPixel.None => isDirect ? value / ushort.MaxValue : span > 0 ? (value / 2 - lowest / 2) / span : 0,
          _ => 0,
        };
        if (!isEight)
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at + c * 2), (ushort)Math.Round(Math.Clamp(share, 0, 1) * ushort.MaxValue));
        else
          pixels[at + c] = kinds[c][i] == Isis3SpecialPixel.None ? (byte)value : (byte)(share * byte.MaxValue);
      }

      if (hasGaps)
        pixels.AsSpan(at + stride - sampleSize, sampleSize).Fill(255);
    }

    return new() {
      Width = this.Width,
      Height = this.Height,
      Format = (channels.Length, isEight, hasGaps) switch {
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
      Metadata = new() { TextEntries = this._TextEntries(isDirect ? null : (lowest, highest), channels.Length == this.Bands) },
    };
  }

  /// <summary>What a picture cannot show, as keyword-tagged text a writer of any format can keep.</summary>
  /// <param name="range">What the values were spread between, or <c>null</c> where they were not.</param>
  /// <param name="isWhole">Whether the picture has all of the bands, so that their description fits it.</param>
  private List<TextMetadataEntry> _TextEntries((double Lowest, double Highest)? range, bool isWhole) {
    var entries = new List<TextMetadataEntry>();
    void Add(string keyword, object? value) {
      if (value != null)
        entries.Add(new(_KEYWORD_PREFIX + keyword, Convert.ToString(value, CultureInfo.InvariantCulture)!));
    }

    Add(_TYPE, this.PixelType);
    Add(_BASE, this.Base);
    Add(_MULTIPLIER, this.Multiplier);
    if (range is var (lowest, highest)) {
      Add(_LOWEST, lowest);
      Add(_HIGHEST, highest);
    }

    var cube = this.Label.Section("IsisCube");
    if (cube?.Section(_MAPPING) is { } mapping) {
      Add(_SIZE, _SizeText(this.Width, this.Height));
      Add(_MAPPING, mapping.Text);
    }

    if (isWhole)
      Add(_BAND_BIN, cube?.Section(_BAND_BIN)?.Text);

    return entries;
  }

  private static string _SizeText(int width, int height) => string.Create(CultureInfo.InvariantCulture, $"{width}x{height}");

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a cube of a picture, with the samples behind the label.</summary>
  /// <remarks>
  /// Grey pictures become one band and colours three. A cube has no opacity: fully transparent pixels become
  /// samples without data, and partly transparent ones are stored as any other. Samples are stored as a type in
  /// which none of them stands for something else, which is why black and white make a cube of signed words out of
  /// a picture of bytes. A picture that came from a cube gets its map, its sample type and its values back.
  /// </remarks>
  public static Isis3File FromRawImage(RawImage image) => _FromRawImage(image, null);

  /// <summary>Makes a cube of a picture. A <c>.lbl</c> is only the label, and the samples go into a <c>.cub</c> beside it.</summary>
  public static Isis3File FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return _FromRawImage(image, target.Extension.Equals(LabelExtension, StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(target.Name, _CUBE_EXTENSION) : null);
  }

  private static Isis3File _FromRawImage(RawImage image, string? dataFileName) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A cube needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[_KEYWORD_PREFIX.Length..]] = entry.Text;

    var (channels, depth) = _Channels(image);
    var (type, offset, multiplier, samples) = _Restored(channels, depth, entries) ?? _Plain(channels, depth);
    var groups = new List<string>();

    // A map says where the upper left corner is and how large a pixel, which holds for a picture of the same size only.
    if (entries.GetValueOrDefault(_SIZE) == _SizeText(image.Width, image.Height) && Isis3LabelParser.ParseGroup(entries.GetValueOrDefault(_MAPPING), _MAPPING) is { } mapping)
      groups.Add(mapping.Text);
    if (Isis3LabelParser.ParseGroup(entries.GetValueOrDefault(_BAND_BIN), _BAND_BIN) is { } bandBin && bandBin.Keywords.All(k => k.Values.Count == channels.Length))
      groups.Add(bandBin.Text);

    return Create(image.Width, image.Height, samples, type, offset, multiplier, dataFileName: dataFileName, groups: [.. groups]);
  }

  /// <summary>A picture's samples by channel, NaN where it is fully transparent, and how many bits a sample has: 8, 16 or 32.</summary>
  private static (double[][] Channels, int Depth) _Channels(RawImage image) {
    var traits = RawPixelFormats.Get(image.Format);
    var isGray = image.IsIndexed && image.Format != PixelFormat.Indexed16 && _IsGrayPalette(image) || image.Format is
      PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32;
    var hasAlpha = image.HasAlpha;
    var depth = traits.IsFloatingPoint ? 32 : traits.ComponentBitDepth > 8 && !image.IsIndexed ? 16 : 8;
    var pixels = image.EnsureFormat((isGray, hasAlpha, depth) switch {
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

    double Sample(int index) => depth switch {
      8 => pixels[index],
      16 => BinaryPrimitives.ReadUInt16BigEndian(pixels.AsSpan(index * 2)),
      _ => BinaryPrimitives.ReadSingleLittleEndian(pixels.AsSpan(index * 4)),
    };

    var count = image.Width * image.Height;
    var channels = new double[isGray ? 1 : 3][];
    var stride = channels.Length + (hasAlpha ? 1 : 0);
    for (var c = 0; c < channels.Length; ++c) {
      var channel = channels[c] = new double[count];
      for (var i = 0; i < count; ++i)
        channel[i] = hasAlpha && Sample(i * stride + stride - 1) == 0 ? double.NaN : Sample(i * stride + c);
    }

    return (channels, depth);
  }

  private static bool _IsGrayPalette(RawImage image) {
    var palette = image.Palette ?? [];
    for (var i = 0; i + 2 < palette.Length && i < image.PaletteCount * 3; i += 3)
      if (palette[i] != palette[i + 1] || palette[i] != palette[i + 2])
        return false;

    return true;
  }

  private static (double Lowest, double Highest) _Extremes(double[][] channels) {
    var (lowest, highest) = (double.PositiveInfinity, double.NegativeInfinity);
    foreach (var channel in channels)
      foreach (var value in channel)
        if (!double.IsNaN(value))
          (lowest, highest) = (Math.Min(lowest, value), Math.Max(highest, value));

    return (lowest, highest);
  }

  /// <summary>Chooses a type that has room for every sample of a picture without giving any of them a second meaning.</summary>
  private static (Isis3PixelType Type, double Base, double Multiplier, double[][] Samples) _Plain(double[][] channels, int depth) {
    // Numbers beyond the measurements of a type are what its saturation is there for.
    if (depth == 32) {
      var range = Isis3SpecialPixels.RangeOf(Isis3PixelType.Real);
      return (Isis3PixelType.Real, 0, 1, Array.ConvertAll(channels, c => Array.ConvertAll(c, v => v < range.Lowest ? Isis3SpecialPixels.RealTooLow : v > range.Highest ? Isis3SpecialPixels.RealTooHigh : v)));
    }

    var (lowest, highest) = _Extremes(channels);
    if (depth == 8)
      return (lowest < 1 || highest > 254 ? Isis3PixelType.SignedWord : Isis3PixelType.UnsignedByte, 0, 1, channels);

    var (least, most) = Isis3SpecialPixels.RangeOf(Isis3PixelType.UnsignedWord);
    if (lowest >= least && highest <= most || lowest > highest)
      return (Isis3PixelType.UnsignedWord, 0, 1, channels);

    return highest <= most - least
      ? (Isis3PixelType.UnsignedWord, -least, 1, Array.ConvertAll(channels, c => Array.ConvertAll(c, v => v + least)))
      : (Isis3PixelType.Real, 0, 1, channels);
  }

  /// <summary>Brings back the samples of a cube that was turned into a picture, or returns <c>null</c> where the picture is none of one any more.</summary>
  private static (Isis3PixelType Type, double Base, double Multiplier, double[][] Samples)? _Restored(double[][] channels, int depth, Dictionary<string, string> entries) {
    double? Number(string key) => double.TryParse(entries.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
    if (depth == 32 || !Enum.TryParse<Isis3PixelType>(entries.GetValueOrDefault(_TYPE), out var type) || !Enum.IsDefined(type)
        || Number(_BASE) is not { } offset || Number(_MULTIPLIER) is not { } multiplier || multiplier == 0)
      return null;

    var isFraction = type is Isis3PixelType.Real or Isis3PixelType.Double;
    var isSpread = false;
    var (from, to) = (0d, 0d);
    if (Number(_LOWEST) is { } lowest && Number(_HIGHEST) is { } highest)
      (isSpread, from, to) = (lowest <= highest, lowest, highest);
    else {
      // Whole values kept theirs. The type has to show them with as many bits as the picture has.
      var brightest = _Extremes(channels).Highest;
      if (type == Isis3PixelType.UnsignedWord ? depth != 16 : depth == 16 && !(brightest > byte.MaxValue))
        return null;
    }

    var full = depth == 16 ? 65535d : 255d;
    var samples = new double[channels.Length][];
    for (var c = 0; c < channels.Length; ++c) {
      var channel = samples[c] = new double[channels[c].Length];
      for (var i = 0; i < channel.Length; ++i) {
        var value = channels[c][i];
        if (isSpread)
          value = from * (1 - value / full) + to * (value / full);

        var sample = (value - offset) / multiplier;
        if (type == Isis3PixelType.Real)
          sample = (float)sample;
        else if (!isFraction) {
          var whole = Math.Round(sample);

          // A value between two samples was not in the cube.
          if (!isSpread && Math.Abs(whole - sample) > 1e-6)
            return null;

          sample = whole;
        }

        // White is what saturated bytes were drawn in.
        if (!double.IsNaN(sample) && (!_Fits(type, sample) || Isis3SpecialPixels.KindOf(type, sample) != Isis3SpecialPixel.None && !(type == Isis3PixelType.UnsignedByte && sample == 255)))
          return null;

        channel[i] = sample;
      }
    }

    return (type, offset, multiplier, samples);
  }
}
