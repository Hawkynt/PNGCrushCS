using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.MetaRaster;

/// <summary>What the XML header of a raster says.</summary>
public sealed record MetaRasterHeader {

  private const string _ROOT = "MRF_META";
  private const int _USUAL_PAGE = 512;
  private const int _USUAL_QUALITY = 85;

  /// <summary>The largest page taken, in bytes unpacked.</summary>
  private const long _LARGEST_PAGE = 1 << 28;

  /// <summary>The largest header read.</summary>
  internal const int LargestSize = 1 << 22;

  private static readonly (MetaRasterCompression Compression, string Name, string Extension)[] _compressions = [
    (MetaRasterCompression.Png, "PNG", ".ppg"),
    (MetaRasterCompression.Ppng, "PPNG", ".ppg"),
    (MetaRasterCompression.Jpeg, "JPEG", ".pjg"),
    (MetaRasterCompression.Jpng, "JPNG", ".pjp"),
    (MetaRasterCompression.None, "NONE", ".til"),
    (MetaRasterCompression.Deflate, "DEFLATE", ".pzp"),
    (MetaRasterCompression.Tif, "TIF", ".ptf"),
    (MetaRasterCompression.Lerc, "LERC", ".lrc"),
    (MetaRasterCompression.Zstd, "ZSTD", ".pzs"),
    (MetaRasterCompression.Qb3, "QB3", ".pq3"),
  ];

  /// <summary>Columns of the full size.</summary>
  public required int Width { get; init; }

  /// <summary>Rows of the full size.</summary>
  public required int Height { get; init; }

  /// <summary>How many rasters of the same size the file holds.</summary>
  public int Slices { get; init; } = 1;

  /// <summary>Samples a pixel.</summary>
  public int Bands { get; init; } = 1;

  /// <summary>Columns of a tile.</summary>
  public required int PageWidth { get; init; }

  /// <summary>Rows of a tile.</summary>
  public required int PageHeight { get; init; }

  /// <summary>Whether every band has tiles of its own.</summary>
  public bool IsSeparate { get; init; }

  /// <summary>How the tiles are packed.</summary>
  public MetaRasterCompression Compression { get; init; }

  /// <summary>What the samples are.</summary>
  public MetaRasterSampleType SampleType { get; init; }

  /// <summary>Whether bare samples have their high byte first.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>The values that stand for no data, one for all bands or one for each; empty where none is stated.</summary>
  public IReadOnlyList<double> NoData { get; init; } = [];

  /// <summary>The colours of the values, four bytes each: red, green, blue, alpha.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>What the bands are, e.g. <c>MULTISPECTRAL</c> or <c>YCC</c>.</summary>
  public string? Photometric { get; init; }

  /// <summary>How well lossy tiles are kept, 1 to 100.</summary>
  public int Quality { get; init; } = _USUAL_QUALITY;

  /// <summary>How much smaller each overview is than the one before, or 0 where there are none.</summary>
  public int OverviewScale { get; init; }

  /// <summary>Where the raster lies: the smallest x and y and the largest ones.</summary>
  public IReadOnlyList<double>? BoundingBox { get; init; }

  /// <summary>The coordinate system as well-known text.</summary>
  public string? Projection { get; init; }

  /// <summary>The file with the tiles where it is not named like the header.</summary>
  public string? DataFile { get; init; }

  /// <summary>What is added to the place of every tile.</summary>
  public long DataOffset { get; init; }

  /// <summary>The file with the index where it is not named like the header.</summary>
  public string? IndexFile { get; init; }

  /// <summary>Where the index starts in its file.</summary>
  public long IndexOffset { get; init; }

  /// <summary>The raster this one keeps copies of, or <c>null</c>.</summary>
  public string? CachedSource { get; init; }

  /// <summary>Further settings by their names.</summary>
  public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

  /// <summary>What the data file's name ends in.</summary>
  public string DataExtension => _compressions[(int)this.Compression].Extension;

  internal int PageBands => this.IsSeparate ? 1 : this.Bands;
  internal int SampleSize => MetaRasterSamples.SizeOf(this.SampleType);
  internal int PageBytes => this.PageWidth * this.PageHeight * this.PageBands * this.SampleSize;
  internal bool IsDeflated => this.Compression == MetaRasterCompression.Deflate || this.IsOn("DEFLATE") && !this.IsZstd;
  internal bool IsZstd => this.Compression == MetaRasterCompression.Zstd || this.IsOn("ZSTD");

  /// <summary>Whether the last of two or four bands says how opaque a pixel is.</summary>
  internal bool HasAlpha => this.Bands is 2 or 4 && this.SampleType is MetaRasterSampleType.Byte or MetaRasterSampleType.UInt16 && !this.IsMultispectral;

  private bool IsMultispectral => "MULTISPECTRAL".Equals(this.Photometric, StringComparison.OrdinalIgnoreCase) || this.IsOn("MULTISPECTRAL");

  internal bool IsOn(string option) => this.Options.TryGetValue(option, out var value) && value.ToUpperInvariant() is not ("NO" or "FALSE" or "OFF" or "0");

  /// <summary>The value that stands for no data in a band, or <c>null</c>.</summary>
  public double? NoDataOf(int band) => this.NoData.Count == 0 ? null : this.NoData[Math.Min(band, this.NoData.Count - 1)];

  /// <summary>Whether bytes are the start of such a header.</summary>
  internal static bool IsStart(ReadOnlySpan<byte> data) {
    if (data.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf]))
      data = data[3..];

    return data.StartsWith("<MRF_META>"u8);
  }

  /// <summary>Reads a header.</summary>
  /// <exception cref="InvalidDataException">The text is no header, or describes a raster that cannot be.</exception>
  public static MetaRasterHeader Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    XElement root;
    try {
      using var reader = XmlReader.Create(new StringReader(text.TrimStart('\ufeff').TrimEnd('\0')), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      root = XElement.Load(reader);
    } catch (XmlException exception) {
      throw new InvalidDataException("The header of the raster is no valid XML: " + exception.Message, exception);
    }

    if (!_Is(root, _ROOT) || _Child(root, "Raster") is not { } raster)
      throw new InvalidDataException("The XML does not describe a raster.");

    var size = _Child(raster, "Size") ?? throw new InvalidDataException("The raster's header states no size.");
    var (width, height, bands) = (_Count(size, "x", null), _Count(size, "y", null), _Count(size, "c", 1));
    var page = _Child(raster, "PageSize");
    var pageBands = page == null ? bands : _Count(page, "c", bands);
    if (pageBands != 1 && pageBands != bands)
      throw new InvalidDataException($"Tiles with {pageBands} of {bands} bands are not supported.");

    var geo = _Child(root, "GeoTags");
    var box = _Child(geo, "BoundingBox");
    var (dataFile, indexFile) = (_Child(raster, "DataFile"), _Child(raster, "IndexFile"));
    var sets = _Child(root, "Rsets");
    var compression = _CompressionOf(_Text(raster, "Compression"));
    var type = _TypeOf(_Text(raster, "DataType"));
    var values = _Child(raster, "DataValues");
    var result = new MetaRasterHeader {
      Width = width,
      Height = height,
      Slices = _Count(size, "z", 1),
      Bands = bands,
      PageWidth = page == null ? Math.Min(_USUAL_PAGE, width) : _Count(page, "x", Math.Min(_USUAL_PAGE, width)),
      PageHeight = page == null ? Math.Min(_USUAL_PAGE, height) : _Count(page, "y", Math.Min(_USUAL_PAGE, height)),
      IsSeparate = pageBands != bands,
      Compression = compression,
      SampleType = type,
      IsBigEndian = compression is MetaRasterCompression.None or MetaRasterCompression.Deflate && _Text(raster, "NetByteOrder")?.ToUpperInvariant() is "TRUE" or "YES" or "ON",
      NoData = _Numbers(_Attribute(values, "NoData") ?? _Text(values, "NoData")),
      Palette = pageBands == 1 && _Child(raster, "Palette") is { } palette ? _ReadPalette(palette) : null,
      Photometric = _Text(raster, "Photometric"),
      Quality = _Number(_Text(raster, "Quality")) is { } quality and >= 0 and <= 100 ? (int)quality : _USUAL_QUALITY,
      OverviewScale = "uniform".Equals(_Attribute(sets, "model"), StringComparison.OrdinalIgnoreCase) ? _ScaleOf(sets!) : 0,
      BoundingBox = _ReadBox(box),
      Projection = _Text(geo, "Projection") ?? _Text(root, "Projection"),
      DataFile = _NameIn(dataFile),
      DataOffset = _OffsetIn(dataFile),
      IndexFile = _NameIn(indexFile),
      IndexOffset = _OffsetIn(indexFile),
      CachedSource = _Text(_Child(root, "CachedSource"), "Source"),
      Options = _ReadOptions(_Text(root, "Options")),
    };

    if ((long)result.PageWidth * result.PageHeight > _LARGEST_PAGE || (long)result.PageWidth * result.PageHeight * result.PageBands * result.SampleSize > _LARGEST_PAGE)
      throw new InvalidDataException($"Tiles of {result.PageWidth}x{result.PageHeight} pixels in {result.PageBands} band(s) are too large.");

    return result;
  }

  /// <summary>Writes the header as GDAL does.</summary>
  public override string ToString() {
    static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    var raster = new XElement("Raster",
      new XElement("Size", new XAttribute("x", this.Width), new XAttribute("y", this.Height), this.Slices > 1 ? new XAttribute("z", this.Slices) : null, new XAttribute("c", this.Bands)),
      new XElement("PageSize", new XAttribute("x", this.PageWidth), new XAttribute("y", this.PageHeight), new XAttribute("c", this.PageBands)),
      new XElement("Compression", _compressions[(int)this.Compression].Name),
      this.DataFile == null ? null : new XElement("DataFile", this.DataFile),
      this.IndexFile == null ? null : new XElement("IndexFile", this.IndexFile),
      new XElement("DataType", this.SampleType));
    if (this.NoData.Count > 0)
      raster.Add(new XElement("DataValues", new XAttribute("NoData", string.Join(' ', this.NoData.Select(Number)))));
    if (this.Photometric != null)
      raster.Add(new XElement("Photometric", this.Photometric));
    if (this.Palette is { } colors) {
      // The count is always stated: GDAL takes 255 where it is not.
      var palette = new XElement("Palette", new XAttribute("Size", colors.Length / 4));
      for (var i = 0; i + 4 <= colors.Length; i += 4)
        palette.Add(new XElement("Entry", new XAttribute("c1", colors[i]), new XAttribute("c2", colors[i + 1]), new XAttribute("c3", colors[i + 2]), colors[i + 3] == 255 ? null : new XAttribute("c4", colors[i + 3])));

      raster.Add(palette);
    }

    if (this.Compression is MetaRasterCompression.None or MetaRasterCompression.Deflate && this.SampleSize > 1)
      raster.Add(new XElement("NetByteOrder", this.IsBigEndian ? "TRUE" : "FALSE"));
    if (this.Quality != _USUAL_QUALITY)
      raster.Add(new XElement("Quality", this.Quality));

    var root = new XElement(_ROOT, raster);
    if (this.OverviewScale > 0)
      root.Add(new XElement("Rsets", new XAttribute("model", "uniform"), new XAttribute("scale", this.OverviewScale)));
    if (this.BoundingBox is [var left, var bottom, var right, var top])
      root.Add(new XElement("GeoTags",
        new XElement("BoundingBox", new XAttribute("minx", Number(left)), new XAttribute("miny", Number(bottom)), new XAttribute("maxx", Number(right)), new XAttribute("maxy", Number(top))),
        this.Projection == null ? null : new XElement("Projection", _Printable(this.Projection))));
    else if (this.Projection != null)
      root.Add(new XElement("GeoTags", new XElement("Projection", _Printable(this.Projection))));
    if (this.Options.Count > 0)
      root.Add(new XElement("Options", string.Join(' ', this.Options.Select(static o => o.Key + "=" + o.Value))));

    return root + "\n";
  }

  /// <summary>The text without the characters XML cannot have.</summary>
  private static string _Printable(string text) => string.Concat(text.Where(XmlConvert.IsXmlChar));

  private static bool _Is(XElement element, string name) => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

  private static XElement? _Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => _Is(e, name));

  private static string? _Text(XElement? parent, string name) => _Child(parent, name)?.Value.Trim() is { Length: > 0 } text ? text : null;

  private static string? _Attribute(XElement? element, string name) => element?.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

  private static string? _NameIn(XElement? element)
    => string.Concat(element?.Nodes().OfType<XText>().Select(static t => t.Value) ?? []).Trim() is { Length: > 0 } name ? name : null;

  private static long _OffsetIn(XElement? element) => _Number(_Attribute(element, "offset")) is { } offset and >= 0 and < long.MaxValue / 2 ? (long)offset : 0;

  /// <summary>A number as it is written in a header; words are those C prints.</summary>
  private static double? _Number(string? text) => text?.Trim().ToLowerInvariant() switch {
    null or "" => null,
    "nan" or "-nan" => double.NaN,
    "inf" or "+inf" or "infinity" => double.PositiveInfinity,
    "-inf" or "-infinity" => double.NegativeInfinity,
    var number => double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null,
  };

  private static double[] _Numbers(string? text)
    => [.. (text ?? "").Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries).Select(_Number).OfType<double>()];

  private static int _Count(XElement element, string name, int? usual) {
    if (_Attribute(element, name) is not { } text)
      return usual ?? throw new InvalidDataException($"The raster's header leaves out {element.Name.LocalName} {name}.");

    return _Number(text) is { } number and >= 1 and <= int.MaxValue ? (int)number : throw new InvalidDataException($"The raster's header states {element.Name.LocalName} {name}=\"{text}\".");
  }

  private static int _ScaleOf(XElement sets) => _Number(_Attribute(sets, "scale")) switch {
    null => 2,
    { } scale and >= 2 and <= int.MaxValue => (int)scale,
    var scale => throw new InvalidDataException($"The raster's header states overviews at a scale of {scale}."),
  };

  private static double[]? _ReadBox(XElement? box)
    => _Number(_Attribute(box, "minx")) is { } left && _Number(_Attribute(box, "miny")) is { } bottom && _Number(_Attribute(box, "maxx")) is { } right && _Number(_Attribute(box, "maxy")) is { } top
      ? [left, bottom, right, top]
      : null;

  private static MetaRasterCompression _CompressionOf(string? name) {
    foreach (var (compression, known, _) in _compressions)
      if (known.Equals(name ?? "PNG", StringComparison.OrdinalIgnoreCase))
        return compression;

    throw new InvalidDataException($"The raster's tiles are packed as {name}, which is unknown.");
  }

  private static MetaRasterSampleType _TypeOf(string? name) {
    foreach (var type in Enum.GetValues<MetaRasterSampleType>())
      if (type.ToString().Equals(name ?? nameof(MetaRasterSampleType.Byte), StringComparison.OrdinalIgnoreCase))
        return type;

    return "UInt8".Equals(name, StringComparison.OrdinalIgnoreCase) ? MetaRasterSampleType.Byte : throw new InvalidDataException($"The raster has samples of type {name}, which is not supported.");
  }

  private static Dictionary<string, string> _ReadOptions(string? text) {
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var option in (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
      if (option.IndexOfAny([':', '=']) is > 0 and var at)
        result[option[..at]] = option[(at + 1)..];

    return result;
  }

  /// <summary>Reads the colours; between two entries that leave some out the colours change evenly.</summary>
  private static byte[] _ReadPalette(XElement element) {
    var count = _Attribute(element, "Size") is null ? 256 : _Count(element, "Size", 256);
    if (count > 256)
      throw new InvalidDataException($"The raster has a palette of {count} colours.");

    var result = new byte[count * 4];
    for (var i = 0; i < count; ++i)
      result[i * 4 + 3] = 255;

    var last = -1;
    foreach (var entry in element.Elements().Where(static e => _Is(e, "Entry"))) {
      var index = _Number(_Attribute(entry, "idx")) ?? last + 1;
      if (!(index > last && index < count))
        throw new InvalidDataException($"The raster's palette has an entry {index} after entry {last} and {count} colours.");

      var at = (int)index;
      byte Channel(string name, byte usual) => _Number(_Attribute(entry, name)) is { } value ? (byte)Math.Clamp(value, 0, 255) : usual;
      byte[] color = [Channel("c1", 0), Channel("c2", 0), Channel("c3", 0), Channel("c4", 255)];
      color.CopyTo(result, at * 4);
      if (last >= 0)
        for (var i = last + 1; i < at; ++i)
          for (var c = 0; c < 4; ++c) {
            var start = result[last * 4 + c];
            result[i * 4 + c] = (byte)(0.5 + start + (i - last) * (double)(color[c] - start) / (at - last));
          }

      last = at;
    }

    return result;
  }
}
