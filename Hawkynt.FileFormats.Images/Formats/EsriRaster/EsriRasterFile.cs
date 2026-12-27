using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.EsriRaster;

/// <summary>An Esri raster (.bil, .bip, .bsq, .flt with a .hdr beside it): bare samples and a text that describes them.</summary>
/// <remarks>
/// Built from Esri's <em>Extendable Image Formats for ArcView GIS 3.1 and 3.2</em> (July 1999), with GDAL's
/// <c>ehdrdataset.cpp</c> (MIT) for what files in circulation do beyond it.
/// <para/>
/// The data file holds nothing but samples. How many there are, of what type and in which order is in the
/// <c>.hdr</c> file of the same name. A <c>.prj</c> file may name the coordinate system, a <c>.clr</c> file the
/// colours of the values, a <c>.stx</c> file the statistics of the bands, and a world file the place.
/// <para/>
/// Bytes and unsigned 16-bit samples are shown as they are, and fewer than eight bits are spread over eight.
/// Other whole numbers from 0 to 65535 keep their value too. Anything else — negative heights, fractions — is
/// spread between the smallest and the largest value over sixteen bits. A single band with a colour map is shown
/// in its colours. Pixels without data are transparent. <see cref="ReadBand"/> always gives the numbers themselves.
/// <para/>
/// Three bands are one colour picture. With more, that picture of the first three comes first and each band by
/// itself after it; two bands are two pictures.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class EsriRasterFile
  : IImageFormatReader<EsriRasterFile>, IImageToRawImage<EsriRasterFile>, IImageFromRawImage<EsriRasterFile>,
    IImageFormatWriter<EsriRasterFile>, IMultiImageFileFormat<EsriRasterFile> {

  /// <summary>What the header's entries are called when a picture carries them as text.</summary>
  internal const string KeywordPrefix = "EHdr.";

  private const string _LOWEST = "LowestValue";
  private const string _HIGHEST = "HighestValue";
  private const string _PROJECTION = "prj";
  private const string _WORLD_FILE = "world";

  static string IImageFormatMetadata<EsriRasterFile>.PrimaryExtension => ".bil";
  static string[] IImageFormatMetadata<EsriRasterFile>.FileExtensions => [".bil", ".bip", ".bsq", EsriRasterReader.FloatGridExtension, EsriRasterReader.HeaderExtension];
  static FormatCapability IImageFormatMetadata<EsriRasterFile>.Capabilities => FormatCapability.MultiImage;
  static EsriRasterFile IImageFormatReader<EsriRasterFile>.FromSpan(ReadOnlySpan<byte> data) => EsriRasterReader.FromSpan(data);
  static EsriRasterFile IImageFormatReader<EsriRasterFile>.FromFile(FileInfo file) => EsriRasterReader.FromFile(file);
  static byte[] IImageFormatWriter<EsriRasterFile>.ToBytes(EsriRasterFile file) => EsriRasterWriter.ToBytes(file);
  static void IImageFormatWriter<EsriRasterFile>.WriteCompanions(EsriRasterFile file, FileInfo target) => EsriRasterWriter.WriteCompanions(file, target);

  /// <summary>Whether the bytes are the start of a header. The data file has nothing to be recognised by.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => EsriRasterHeader.IsStart(header) ? true : null;

  private readonly EsriRasterPlan _plan;

  internal EsriRasterFile(EsriRasterHeader header, byte[] data, bool isFloatGrid) {
    this._plan = EsriRasterPlan.For(header, data.Length, isFloatGrid);
    this.Header = header;
    this.Data = data;
  }

  /// <summary>Makes a raster of numbers.</summary>
  /// <param name="width">How many columns there are.</param>
  /// <param name="height">How many rows there are.</param>
  /// <param name="bands">The numbers of each band, top row first.</param>
  /// <param name="type">What the numbers are stored as.</param>
  /// <param name="bitsPerSample">How many bits each takes: 1 to 8, 16 or 32, and 32 for floating-point numbers.</param>
  /// <param name="layout">How the bands lie in the data.</param>
  /// <param name="noData">The value that stands for no data.</param>
  /// <param name="geoTransform">Where the raster lies, as GDAL's six terms. A raster that is turned goes into a world file.</param>
  public static EsriRasterFile Create(
    int width, int height, IReadOnlyList<double[]> bands, EsriRasterSampleType type, int bitsPerSample,
    EsriRasterLayout layout = EsriRasterLayout.Bil, double? noData = null, double[]? geoTransform = null) {
    ArgumentNullException.ThrowIfNull(bands);
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(bands.Count, 1, nameof(bands));
    if (bitsPerSample is not (>= 1 and <= 8 or 16 or 32) || type == EsriRasterSampleType.Float && bitsPerSample != 32)
      throw new ArgumentException($"There are no Esri rasters of {type} samples with {bitsPerSample} bits.", nameof(bitsPerSample));
    if (geoTransform is { Length: not 6 })
      throw new ArgumentException("A geotransform has six terms.", nameof(geoTransform));

    var isTurned = geoTransform != null && (geoTransform[2] != 0 || geoTransform[4] != 0);
    var header = EsriRasterHeader.Create(width, height, bands.Count, bitsPerSample, type, layout, noData, isTurned ? null : geoTransform);
    var (lowest, highest) = _RangeOf(type, bitsPerSample);
    var data = new byte[_DataSize(width, height, bands.Count, bitsPerSample, layout)];
    var result = new EsriRasterFile(header, data, false) { WorldFile = isTurned ? _WorldFileOf(geoTransform!) : null };
    for (var band = 0; band < bands.Count; ++band) {
      var values = bands[band];
      if (values.Length != (long)width * height)
        throw new ArgumentException($"Band {band + 1} has {values.Length} values for {width}x{height} cells.", nameof(bands));

      for (var i = 0; i < values.Length; ++i) {
        var value = values[i];
        if (type != EsriRasterSampleType.Float && !(value >= lowest && value <= highest))
          throw new ArgumentException($"{value} does not fit a sample of type {type} with {bitsPerSample} bits.", nameof(bands));

        result._Store(result._Position(band, i), value);
      }
    }

    return result;
  }

  /// <summary>How many bytes the data takes.</summary>
  /// <remarks>
  /// GDAL opens no file of a single byte, and pads those it writes. Samples of fewer than eight bits are not padded:
  /// GDAL does not read them packed, and the size is what tells packed ones from its own.
  /// </remarks>
  private static int _DataSize(int width, int height, int bands, int bits, EsriRasterLayout layout) {
    var size = layout == EsriRasterLayout.Bip ? ((long)width * bits * bands + 7) / 8 * height : ((long)width * bits + 7) / 8 * bands * height;
    return checked((int)(bits < 8 ? size : Math.Max(2, size)));
  }

  /// <summary>What the <c>.hdr</c> file says.</summary>
  public EsriRasterHeader Header { get; }

  /// <summary>The bytes of the data file.</summary>
  public byte[] Data { get; }

  /// <summary>How many columns the raster has.</summary>
  public int Width => this.Header.Columns;

  /// <summary>How many rows the raster has.</summary>
  public int Height => this.Header.Rows;

  /// <summary>How many bands the raster has.</summary>
  public int Bands => this.Header.Bands;

  /// <summary>How many bits a sample has.</summary>
  public int BitsPerSample => this._plan.Bits;

  /// <summary>What the samples are.</summary>
  public EsriRasterSampleType SampleType => this._plan.Type;

  /// <summary>Whether the raster is called by its header, so that the data goes into the file beside it.</summary>
  public bool IsHeaderMain { get; init; }

  /// <summary>The text of the <c>.prj</c> file, which names the coordinate system, or <c>null</c>.</summary>
  public string? Projection { get; init; }

  /// <summary>The text of the <c>.clr</c> file, or <c>null</c>.</summary>
  public string? ColorMapText { get; init; }

  /// <summary>The text of the <c>.stx</c> file, or <c>null</c>.</summary>
  public string? StatisticsText { get; init; }

  /// <summary>The text of the world file, or <c>null</c> where there is none or the header has the place.</summary>
  public string? WorldFile { get; init; }

  /// <summary>The colours of the values.</summary>
  public IReadOnlyList<EsriRasterColor> ColorMap => EsriRasterColor.Parse(this.ColorMapText);

  /// <summary>The statistics of the bands, as the file beside the raster has them.</summary>
  public IReadOnlyList<EsriRasterStatistics> Statistics => EsriRasterStatistics.Parse(this.StatisticsText);

  /// <summary>Where the raster lies as GDAL's six terms, or <c>null</c> where nothing says so.</summary>
  /// <remarks>
  /// A pixel's upper left corner is at x = [0] + column · [1] + row · [2] and y = [3] + column · [4] + row · [5].
  /// Geographic places a projection file gives in seconds (<c>Units DS</c>) are in degrees here.
  /// </remarks>
  public double[]? GeoTransform {
    get {
      var terms = this.Header.GeoTransform ?? _ParseWorldFile(this.WorldFile);
      return terms != null && this._IsInSeconds() ? [.. terms.Select(static t => t / 3600)] : terms;
    }
  }

  private bool _IsInSeconds() {
    string? Value(string keyword)
      => EsriRasterHeader.Lines(this.Projection ?? (this.Header.HasProjection ? this.Header.Text : null)).Select(EsriRasterHeader.Tokens)
        .FirstOrDefault(t => t.Length > 1 && t[0].Equals(keyword, StringComparison.OrdinalIgnoreCase))?[1];

    return "DS".Equals(Value("Units"), StringComparison.OrdinalIgnoreCase) && "GEOGRAPHIC".Equals(Value("Projection"), StringComparison.OrdinalIgnoreCase);
  }

  private static double[]? _ParseWorldFile(string? text) {
    var terms = new List<double>();
    foreach (var line in EsriRasterHeader.Lines(text))
      if (terms.Count < 6 && EsriRasterHeader.TryNumber(line.Trim(), out var term) && double.IsFinite(term))
        terms.Add(term);

    // Six lines: x per column, y per column, x per row, y per row, and the middle of the upper left pixel.
    return terms is [var xColumn, var yColumn, var xRow, var yRow, var x, var y] && (xColumn != 0 || xRow != 0) && (yColumn != 0 || yRow != 0)
      ? [x - (xColumn + xRow) / 2, xColumn, xRow, y - (yColumn + yRow) / 2, yColumn, yRow]
      : null;
  }

  private static string _WorldFileOf(double[] t)
    => string.Concat(new[] { t[1], t[4], t[2], t[5], t[0] + (t[1] + t[2]) / 2, t[3] + (t[4] + t[5]) / 2 }.Select(static v => v.ToString(CultureInfo.InvariantCulture) + "\n"));

  /// <summary>Whether a sample of this value holds no data.</summary>
  /// <remarks>Fractions are compared in single precision too, because headers print the marker with fewer digits than it has.</remarks>
  public bool IsNoData(double value)
    => double.IsNaN(value)
      || this.Header.NoData is { } marker
      && (value == marker || this.SampleType == EsriRasterSampleType.Float && float.IsFinite((float)marker) && (float)value == (float)marker);

  /// <summary>Reads the numbers of a band, top row first.</summary>
  /// <param name="band">The band, counted from 0.</param>
  public double[] ReadBand(int band) {
    if (band < 0 || band >= this.Bands)
      throw new ArgumentOutOfRangeException(nameof(band), band, $"The raster has {this.Bands} band(s).");

    var result = new double[this.Width * this.Height];
    for (var i = 0; i < result.Length; ++i)
      result[i] = this._Load(this._Position(band, i));

    return result;
  }

  /// <summary>Where a sample lies, in bits.</summary>
  private long _Position(int band, int index) {
    var (row, column) = Math.DivRem(index, this.Width);
    return this._plan.Start + band * this._plan.BandStep + row * this._plan.RowStep + column * this._plan.ColumnStep;
  }

  private double _Load(long position) {
    var at = this.Data.AsSpan((int)(position >> 3));
    var isSigned = this.SampleType == EsriRasterSampleType.Signed;
    switch (this._plan.StoredBits) {
      case 8:
        return isSigned ? (sbyte)at[0] : at[0];
      case 16: {
        var bits = this.Header.IsLittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at);
        return isSigned ? (short)bits : bits;
      }
      case 32: {
        var bits = this.Header.IsLittleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(at) : BinaryPrimitives.ReadUInt32BigEndian(at);
        return this.SampleType switch {
          EsriRasterSampleType.Float => (double)BitConverter.UInt32BitsToSingle(bits),
          EsriRasterSampleType.Signed => (int)bits,
          _ => bits,
        };
      }
      case var size: {
        // The first sample is in the high bits, and one may begin in one byte and end in the next.
        var offset = (int)(position & 7);
        var word = at[0] << 8 | (offset + size > 8 ? at[1] : 0);
        var bits = word >> (16 - offset - size) & (1 << size) - 1;
        return isSigned && bits >> (size - 1) != 0 ? bits - (1 << size) : bits;
      }
    }
  }

  /// <summary>Puts a sample into data that is still all zeros there.</summary>
  private void _Store(long position, double value) {
    var at = this.Data.AsSpan((int)(position >> 3));
    switch (this._plan.StoredBits) {
      case 8:
        at[0] = (byte)(int)value;
        break;
      case 16:
        BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)(int)value);
        break;
      case 32:
        BinaryPrimitives.WriteUInt32LittleEndian(at, this.SampleType == EsriRasterSampleType.Float ? BitConverter.SingleToUInt32Bits((float)value) : (uint)(long)value);
        break;
      case var size: {
        var offset = (int)(position & 7);
        var word = ((int)value & (1 << size) - 1) << (16 - offset - size);
        at[0] |= (byte)(word >> 8);
        if (offset + size > 8)
          at[1] |= (byte)word;
        break;
      }
    }
  }

  private static (double Lowest, double Highest) _RangeOf(EsriRasterSampleType type, int bits) => type switch {
    EsriRasterSampleType.Unsigned => (0, (1L << bits) - 1),
    EsriRasterSampleType.Signed => (-(1L << (bits - 1)), (1L << (bits - 1)) - 1),
    _ => (float.MinValue, float.MaxValue),
  };

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>How many pictures the bands make.</summary>
  public static int ImageCount(EsriRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Bands switch {
      1 or 3 => 1,
      2 => 2,
      var bands => bands + 1,
    };
  }

  /// <summary>Draws the first picture of the raster.</summary>
  public static RawImage ToRawImage(EsriRasterFile file) => ToRawImage(file, 0);

  /// <summary>Draws one picture of the raster.</summary>
  public static RawImage ToRawImage(EsriRasterFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index < 0 || index >= ImageCount(file))
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The raster makes {ImageCount(file)} picture(s).");

    if (file.Bands >= 3)
      return index == 0 ? file._Draw([file.ReadBand(0), file.ReadBand(1), file.ReadBand(2)]) : file._Draw([file.ReadBand(index - 1)]);

    var band = file.ReadBand(index);

    // The map is for rasters of one band, and only up to 16 bits have values it could name.
    return file.Bands == 1 && file.BitsPerSample <= 16 && file.ColorMap is { Count: > 0 } colors ? file._DrawInColors(band, colors) : file._Draw([band]);
  }

  /// <summary>How values become samples of a picture.</summary>
  private readonly record struct _Scale(bool IsEight, bool IsDirect, double Lowest, double Highest) {

    /// <summary>Whether the lowest and highest value are what the samples run between.</summary>
    public bool IsSpread => !this.IsDirect;

    public ushort Sample(double value) {
      if (this.IsDirect)
        return (ushort)Math.Clamp(value, 0, 65535);

      // Halved first, so that the span of the largest numbers stays finite.
      var span = this.Highest / 2 - this.Lowest / 2;
      return span > 0 ? (ushort)Math.Round(Math.Clamp((value / 2 - this.Lowest / 2) / span, 0, 1) * 65535) : (ushort)0;
    }
  }

  private _Scale _ScaleOf(double[][] channels) {
    if (this.SampleType == EsriRasterSampleType.Unsigned && this.BitsPerSample <= 16)
      return new(this.BitsPerSample <= 8, true, 0, 0);

    var (lowest, highest, isWhole) = (double.PositiveInfinity, double.NegativeInfinity, true);
    foreach (var channel in channels)
      foreach (var value in channel)
        if (!this.IsNoData(value)) {
          if (double.IsFinite(value)) {
            lowest = Math.Min(lowest, value);
            highest = Math.Max(highest, value);
          }

          isWhole &= double.IsInteger(value);
        }

    if (lowest > highest)
      lowest = highest = 0;

    // A marker only sixteen bits can hold says the picture is a sixteen-bit one, however dark it happens to be.
    var isDirect = isWhole && lowest >= 0 && highest <= 65535;
    return new(isDirect && highest <= 255 && this.Header.NoData is not (> 255 and <= 65535), isDirect, lowest, highest);
  }

  /// <summary>Draws one band in grey or three in colour. A pixel is transparent when none of them has data.</summary>
  private RawImage _Draw(double[][] channels) {
    var scale = this._ScaleOf(channels);
    var count = channels[0].Length;
    var isGap = new bool[count];
    var hasGaps = false;
    for (var i = 0; i < count; ++i)
      hasGaps |= isGap[i] = Array.TrueForAll(channels, c => this.IsNoData(c[i]));

    var sampleSize = scale.IsEight ? 1 : 2;
    var stride = (channels.Length + (hasGaps ? 1 : 0)) * sampleSize;
    var factor = this.BitsPerSample < 8 && this.SampleType == EsriRasterSampleType.Unsigned ? 255d / ((1 << this.BitsPerSample) - 1) : 1;
    var pixels = new byte[checked(count * stride)];
    for (int i = 0, at = 0; i < count; ++i, at += stride) {
      if (isGap[i])
        continue;

      for (var c = 0; c < channels.Length; ++c) {
        var value = channels[c][i];
        if (scale.IsEight)
          pixels[at + c] = (byte)Math.Round(value * factor);
        else
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at + c * 2), double.IsNaN(value) ? (ushort)0 : scale.Sample(value));
      }

      if (hasGaps)
        pixels.AsSpan(at + stride - sampleSize, sampleSize).Fill(255);
    }

    return new() {
      Width = this.Width,
      Height = this.Height,
      Format = (channels.Length, scale.IsEight, hasGaps) switch {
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
      Metadata = new() { TextEntries = this._TextEntries(scale) },
    };
  }

  /// <summary>Draws a band in the colours of its map; a value the map leaves out is black, as Esri has it.</summary>
  private RawImage _DrawInColors(double[] band, IReadOnlyList<EsriRasterColor> colors) {
    var metadata = new ImageMetadata { TextEntries = this._TextEntries(null) };
    if (this.SampleType == EsriRasterSampleType.Unsigned && this.BitsPerSample <= 8) {
      var count = 1 << this.BitsPerSample;
      var palette = new byte[count * 3];
      foreach (var (value, red, green, blue) in colors)
        if (value >= 0 && value < count)
          (palette[value * 3], palette[value * 3 + 1], palette[value * 3 + 2]) = (red, green, blue);

      byte[]? alpha = null;
      if (this.Header.NoData is { } marker && marker >= 0 && marker < count && double.IsInteger(marker)) {
        alpha = new byte[count];
        alpha.AsSpan().Fill(255);
        alpha[(int)marker] = 0;
      }

      return new() {
        Width = this.Width, Height = this.Height, Format = PixelFormat.Indexed8, PixelData = Array.ConvertAll(band, static v => (byte)v),
        Palette = palette, PaletteCount = count, AlphaTable = alpha, Metadata = metadata,
      };
    }

    var known = new Dictionary<double, EsriRasterColor>();
    foreach (var color in colors)
      known[color.Value] = color;

    var hasGaps = Array.Exists(band, this.IsNoData);
    var stride = hasGaps ? 4 : 3;
    var pixels = new byte[checked(band.Length * stride)];
    for (int i = 0, at = 0; i < band.Length; ++i, at += stride) {
      if (this.IsNoData(band[i]))
        continue;

      if (known.TryGetValue(band[i], out var color))
        (pixels[at], pixels[at + 1], pixels[at + 2]) = (color.Red, color.Green, color.Blue);
      if (hasGaps)
        pixels[at + 3] = 255;
    }

    return new() { Width = this.Width, Height = this.Height, Format = hasGaps ? PixelFormat.Rgba32 : PixelFormat.Rgb24, PixelData = pixels, Metadata = metadata };
  }

  /// <summary>What of the header a picture cannot show, as keyword-tagged text a writer of any format can keep.</summary>
  /// <param name="scale">How the values became samples, or <c>null</c> where they became colours.</param>
  private List<TextMetadataEntry> _TextEntries(_Scale? scale) {
    var entries = new List<TextMetadataEntry>();
    void Add(string keyword, object? value) {
      if (value != null)
        entries.Add(new(KeywordPrefix + keyword, Convert.ToString(value, CultureInfo.InvariantCulture)!));
    }

    if (scale != null) {
      Add("NBITS", this.BitsPerSample);
      Add("PIXELTYPE", this.SampleType);
      Add("NODATA", this.Header.NoData);
    }

    // What the samples were spread between, without which the values could not be told from them.
    if (scale is { IsSpread: true } spread) {
      Add(_LOWEST, spread.Lowest);
      Add(_HIGHEST, spread.Highest);
    }

    if (this.Header.GeoTransform is { } place) {
      Add("ULXMAP", place[0] + place[1] * 0.5);
      Add("ULYMAP", place[3] + place[5] * 0.5);
      Add("XDIM", place[1]);
      Add("YDIM", -place[5]);
    }

    Add(_WORLD_FILE, this.WorldFile);
    Add(_PROJECTION, this.Projection);
    return entries;
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Makes a raster of a picture, band interleaved by line.</summary>
  /// <remarks>
  /// Grey pictures become one band, colours three, and pictures with a palette one band and a colour map. The
  /// format has no opacity: fully transparent pixels become pixels without data, marked by a value no other pixel
  /// has, and partly transparent ones stay as opaque as any other. A picture that came from a raster gets its
  /// place, its sample type and, where they were spread to be shown, its values back.
  /// </remarks>
  public static EsriRasterFile FromRawImage(RawImage image) => _FromRawImage(image, EsriRasterLayout.Bil, false, false);

  /// <summary>Makes a raster of a picture, laid out as the name of the file says.</summary>
  /// <remarks><c>.bip</c> and <c>.bsq</c> name their layout, <c>.flt</c> floating-point numbers, and <c>.hdr</c> puts the samples into a <c>.bil</c> beside it.</remarks>
  public static EsriRasterFile FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    var extension = target.Extension.ToLowerInvariant();
    var layout = extension switch {
      ".bip" => EsriRasterLayout.Bip,
      ".bsq" => EsriRasterLayout.Bsq,
      _ => EsriRasterLayout.Bil,
    };
    return _FromRawImage(image, layout, extension == EsriRasterReader.FloatGridExtension, extension == EsriRasterReader.HeaderExtension);
  }

  private static EsriRasterFile _FromRawImage(RawImage image, EsriRasterLayout layout, bool isFloatGrid, bool isHeaderMain) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A raster needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(KeywordPrefix, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[KeywordPrefix.Length..]] = entry.Text;

    double? Number(string key) => entries.TryGetValue(key, out var text) && EsriRasterHeader.TryNumber(text, out var value) && double.IsFinite(value) ? value : null;
    var place = Number("ULXMAP") is { } x && Number("ULYMAP") is { } y && Number("XDIM") is { } width && Number("YDIM") is { } height
      ? new[] { x - width * 0.5, width, 0, y + height * 0.5, 0, -height }
      : null;

    string? colorMap = null;
    EsriRasterFile raster;
    if (!isFloatGrid && image.IsIndexed && image.Format != PixelFormat.Indexed16 && !_IsGrayPalette(image)) {
      var (indices, marker, colors) = _Indices(image);
      colorMap = EsriRasterColor.Format(colors);
      raster = Create(image.Width, image.Height, [indices], EsriRasterSampleType.Unsigned, 8, layout, marker, place);
    } else {
      var (channels, isGap, depth) = _Channels(image);
      var (type, bits) = _TypeFor(channels, isGap, depth, isFloatGrid, entries, Number);
      var marker = _MarkGaps(channels, isGap, Number("NODATA"), depth == 16, ref type, ref bits);
      raster = Create(image.Width, image.Height, channels, type, bits, layout, marker, place);
    }

    return new(raster.Header, raster.Data, false) {
      IsHeaderMain = isHeaderMain,
      ColorMapText = colorMap,
      Projection = entries.GetValueOrDefault(_PROJECTION),
      WorldFile = place == null ? entries.GetValueOrDefault(_WORLD_FILE) : null,
    };
  }

  private static bool _IsGrayPalette(RawImage image) {
    var palette = image.Palette ?? [];
    for (var i = 0; i + 2 < palette.Length && i < image.PaletteCount * 3; i += 3)
      if (palette[i] != palette[i + 1] || palette[i] != palette[i + 2])
        return false;

    return true;
  }

  /// <summary>A palette picture's indices, with every fully transparent one brought down to the first.</summary>
  private static (double[] Indices, double? Marker, EsriRasterColor[] Colors) _Indices(RawImage image) {
    var palette = image.Palette!;
    var alpha = image.AlphaTable ?? [];
    var marker = Array.IndexOf(alpha, (byte)0);
    var pixels = image.Format == PixelFormat.Indexed8 ? image.PixelData : image.EnsureIndexed(PixelFormat.Indexed8, palette, image.AlphaTable).PixelData;
    var indices = new double[image.Width * image.Height];
    for (var i = 0; i < indices.Length; ++i)
      indices[i] = marker >= 0 && pixels[i] < alpha.Length && alpha[pixels[i]] == 0 ? marker : pixels[i];

    var colors = new EsriRasterColor[Math.Min(Math.Min(image.PaletteCount, palette.Length / 3), 256)];
    for (var i = 0; i < colors.Length; ++i)
      colors[i] = new(i, palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]);

    return (indices, marker < 0 ? null : marker, colors);
  }

  /// <summary>A picture's samples by channel, which pixels are fully transparent, and how many bits a sample has.</summary>
  private static (double[][] Channels, bool[] IsGap, int Depth) _Channels(RawImage image) {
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
      channels[c] = new double[count];
      for (var i = 0; i < count; ++i)
        channels[c][i] = Sample(i * stride + c);
    }

    var isGap = new bool[count];
    if (hasAlpha)
      for (var i = 0; i < count; ++i)
        isGap[i] = Sample(i * stride + stride - 1) == 0;

    return (channels, isGap, depth);
  }

  /// <summary>Chooses what samples are stored as, and brings back the values of a raster that was spread to be shown.</summary>
  private static (EsriRasterSampleType Type, int Bits) _TypeFor(
    double[][] channels, bool[] isGap, int depth, bool isFloatGrid, Dictionary<string, string> entries, Func<string, double?> number) {
    var plain = depth == 32 || isFloatGrid ? (EsriRasterSampleType.Float, 32) : (EsriRasterSampleType.Unsigned, depth);
    if (depth == 32 || !Enum.TryParse<EsriRasterSampleType>(entries.GetValueOrDefault("PIXELTYPE"), true, out var type) || !Enum.IsDefined(type)
        || number("NBITS") is not { } stated || stated is not (>= 1 and <= 8 or 16 or 32) || !double.IsInteger(stated) || type == EsriRasterSampleType.Float && stated != 32)
      return plain;

    var bits = (int)stated;
    var (least, most) = _RangeOf(type, bits);
    var full = depth == 16 ? 65535d : 255d;
    if (number(_LOWEST) is { } lowest && number(_HIGHEST) is { } highest && lowest <= highest && lowest >= least && highest <= most) {
      foreach (var channel in channels)
        for (var i = 0; i < channel.Length; ++i) {
          var value = lowest + channel[i] / full * (highest - lowest);
          channel[i] = type == EsriRasterSampleType.Float ? value : Math.Round(value);
        }

      return isFloatGrid ? plain : (type, bits);
    }

    if (isFloatGrid)
      return plain;

    // Fewer than eight bits were spread over eight, and are brought back as long as every sample is still one of theirs.
    if (type == EsriRasterSampleType.Unsigned && bits < 8) {
      var step = 255d / most;
      if (depth != 8 || channels.Any(c => c.Where((v, i) => !isGap[i] && Math.Round(Math.Round(v / step) * step) != v).Any()))
        return plain;

      foreach (var channel in channels)
        for (var i = 0; i < channel.Length; ++i)
          channel[i] = Math.Round(channel[i] / step);

      return (type, bits);
    }

    // Types whose values say how deep the picture is cannot hold a sixteen-bit one too dark to show its depth.
    var largest = channels.Max(c => c.Where((_, i) => !isGap[i]).DefaultIfEmpty().Max());
    var showsDepth = type == EsriRasterSampleType.Unsigned && bits <= 16 ? bits == depth : depth == 8 || largest > 255;
    return showsDepth && largest <= most ? (type, bits) : plain;
  }

  /// <summary>Gives the pixels without data a value that no other pixel has, and returns it.</summary>
  /// <param name="channels">The samples, which are changed.</param>
  /// <param name="isGap">Which pixels hold no data.</param>
  /// <param name="known">The value that stood for no data before.</param>
  /// <param name="isDeep">Whether the picture has sixteen bits a sample.</param>
  /// <param name="type">What the samples are stored as; changed where every value it has is taken.</param>
  /// <param name="bits">How many bits a sample takes; changed along with the type.</param>
  private static double? _MarkGaps(double[][] channels, bool[] isGap, double? known, bool isDeep, ref EsriRasterSampleType type, ref int bits) {
    // A pixel holds no data when all of its samples have the value, so only pixels of equal samples are in the way.
    var taken = new HashSet<double>();
    var largest = 0d;
    for (var i = 0; i < isGap.Length; ++i) {
      if (isGap[i])
        continue;

      var isUniform = true;
      foreach (var channel in channels) {
        isUniform &= channel[i] == channels[0][i];
        largest = Math.Max(largest, channel[i]);
      }

      if (isUniform)
        taken.Add(channels[0][i]);
    }

    var (lowest, highest) = _RangeOf(type, bits);
    bool IsFree(double value) => value >= lowest && value <= highest && (double.IsInteger(value) || value == known) && !taken.Contains(value) && !taken.Contains((float)value);

    // A sixteen-bit picture that is all dark needs a marker which shows its depth where the type does not.
    var needsDeepMarker = isDeep && largest <= 255 && type == EsriRasterSampleType.Float && taken.All(static v => v >= 0 && double.IsInteger(v));
    var hasGaps = Array.IndexOf(isGap, true) >= 0;
    if (!hasGaps && !needsDeepMarker)
      return known is { } kept && IsFree(kept) ? kept : null;

    double? marker = needsDeepMarker ? 65535 : known is { } before && IsFree(before) ? before : null;
    if (marker == null) {
      double[] usual = type == EsriRasterSampleType.Unsigned ? [highest, 0] : [-9999, lowest];
      foreach (var value in usual)
        if (marker == null && IsFree(value))
          marker = value;

      var first = type == EsriRasterSampleType.Float ? -16777216 : lowest;
      for (var value = first; marker == null && value <= highest && value - first <= taken.Count; ++value)
        if (IsFree(value))
          marker = value;
    }

    if (marker == null) {
      // Every value is taken. Twice as many bits with a sign have room for one more.
      (type, bits) = (EsriRasterSampleType.Signed, Math.Min(bits, 16) * 2);
      if (bits < 16)
        bits = 16;

      marker = -9999;
    }

    foreach (var channel in channels)
      for (var i = 0; i < isGap.Length; ++i)
        if (isGap[i])
          channel[i] = marker.Value;

    return marker;
  }
}
