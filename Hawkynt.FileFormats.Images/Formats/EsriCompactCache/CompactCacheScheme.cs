using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.EsriCompactCache;

/// <summary>One level of a tiling scheme.</summary>
/// <param name="Level">Its number; 0 is the coarsest.</param>
/// <param name="Resolution">The width and height of a pixel, in the units of the coordinate system.</param>
/// <param name="Scale">The scale of the map.</param>
public readonly record struct CompactCacheLevel(int Level, double Resolution, double Scale);

/// <summary>An area in the units of a coordinate system.</summary>
public readonly record struct CompactCacheExtent(double MinimumX, double MinimumY, double MaximumX, double MaximumY);

/// <summary>How a cache divides the map into tiles.</summary>
public sealed record CompactCacheScheme {

  /// <summary>The width of a tile.</summary>
  public int TileWidth { get; init; } = 256;

  /// <summary>The height of a tile.</summary>
  public int TileHeight { get; init; } = 256;

  /// <summary>The left edge of the grid of tiles.</summary>
  public double OriginX { get; init; }

  /// <summary>The upper edge of the grid of tiles.</summary>
  public double OriginY { get; init; }

  /// <summary>The levels, the coarsest first. Not every one of them needs to have tiles.</summary>
  public IReadOnlyList<CompactCacheLevel> Levels { get; init; } = [];

  /// <summary>Esri's number of the coordinate system, or 0.</summary>
  public int Wkid { get; init; }

  /// <summary>The newer number of the same coordinate system, mostly that of EPSG, or 0.</summary>
  public int LatestWkid { get; init; }

  /// <summary>The coordinate system as well-known text, if it is stated.</summary>
  public string? WellKnownText { get; init; }

  /// <summary>The dots per inch the scales are for.</summary>
  public double Dpi { get; init; } = 96;

  /// <summary>The stated format of the tiles, such as <c>PNG32</c>.</summary>
  public string? TileFormat { get; init; }

  /// <summary>The name of the map, if it is stated.</summary>
  public string? Name { get; init; }

  /// <summary>What the map shows, if it is stated.</summary>
  public string? Description { get; init; }

  /// <summary>The area the map covers, if it is stated in the coordinate system of the tiles.</summary>
  public CompactCacheExtent? Extent { get; init; }

  /// <summary>Where the bundles of a tile package are.</summary>
  internal string BundlePath { get; init; } = "tile";

  private const int _BUNDLE_SIDE = CompactCacheBundle.Side;
  private const int _LARGEST_TILE = 8192;
  private const double _MERCATOR_EDGE = 20037508.342787001;
  private const double _MERCATOR_RESOLUTION = 156543.03392800014;
  private const double _MERCATOR_SCALE = 591657527.591555;

  /// <summary>The scale that goes with a resolution in metres at 96 dots per inch.</summary>
  internal static double ScaleOf(double resolution) => resolution * (_MERCATOR_SCALE / _MERCATOR_RESOLUTION);

  /// <summary>The scheme of most maps on the web, down to a level. Level 0 is the world in one tile.</summary>
  internal static CompactCacheScheme WebMercator(int finest, int tileSize) => new() {
    TileWidth = tileSize, TileHeight = tileSize, OriginX = -_MERCATOR_EDGE, OriginY = _MERCATOR_EDGE, Wkid = 102100, LatestWkid = 3857,
    Levels = LevelsTo(finest, Math.ScaleB(_MERCATOR_RESOLUTION * 256 / tileSize, -finest), Math.ScaleB(_MERCATOR_SCALE * 256 / tileSize, -finest)),
  };

  /// <summary>Levels down to one of them, each twice as fine as the one before.</summary>
  internal static IReadOnlyList<CompactCacheLevel> LevelsTo(int finest, double resolution, double scale)
    => [.. Enumerable.Range(0, finest + 1).Select(level => new CompactCacheLevel(level, Math.ScaleB(resolution, finest - level), Math.ScaleB(scale, finest - level)))];

  internal CompactCacheLevel? LevelOf(int level) {
    foreach (var one in this.Levels)
      if (one.Level == level)
        return one;

    return null;
  }

  /// <summary>The stated area in whole pixels from the upper left corner of the grid of a level, the cut ones included.</summary>
  internal (double Left, double Top, double Width, double Height)? BoundsOf(int level) {
    const double NEARLY = 0.001;
    if (this.Extent is not { } area || this.LevelOf(level) is not { } one)
      return null;

    var (left, top) = (Math.Floor((area.MinimumX - this.OriginX) / one.Resolution + NEARLY), Math.Floor((this.OriginY - area.MaximumY) / one.Resolution + NEARLY));
    return (left, top, Math.Ceiling((area.MaximumX - this.OriginX) / one.Resolution - left - NEARLY), Math.Ceiling((this.OriginY - area.MinimumY) / one.Resolution - top - NEARLY));
  }

  private CompactCacheScheme _Checked() {
    if (this.TileWidth is <= 0 or > _LARGEST_TILE || this.TileHeight is <= 0 or > _LARGEST_TILE)
      throw new InvalidDataException($"The cache has tiles of {this.TileWidth} by {this.TileHeight} pixels.");
    if (!double.IsFinite(this.OriginX) || !double.IsFinite(this.OriginY))
      throw new InvalidDataException("The cache has no origin of its tiles.");
    if (this.Levels.Any(static l => l.Level < 0 || !double.IsFinite(l.Resolution) || l.Resolution <= 0))
      throw new InvalidDataException("The cache has a level without a resolution.");

    return this.Extent is { } area && !(double.IsFinite(area.MinimumX) && double.IsFinite(area.MinimumY) && double.IsFinite(area.MaximumX) && double.IsFinite(area.MaximumY) && area.MinimumX < area.MaximumX && area.MinimumY < area.MaximumY)
      ? this with { Extent = null }
      : this;
  }

  private static void _CheckStorage(string? format, double packet) {
    if (format == null || !format.StartsWith("esriMapCacheStorageMode", StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException("The scheme names no storage format of an Esri cache.");
    if (!format.EndsWith("Exploded", StringComparison.OrdinalIgnoreCase) && packet != _BUNDLE_SIDE)
      throw new InvalidDataException($"The cache has bundles of {packet} by {packet} tiles. Only {_BUNDLE_SIDE} by {_BUNDLE_SIDE} are known.");
  }

  private static bool _IsSameSystem(int wkid, int latest, CompactCacheScheme scheme)
    => wkid == 0 && latest == 0 || wkid != 0 && (wkid == scheme.Wkid || wkid == scheme.LatestWkid) || latest != 0 && (latest == scheme.Wkid || latest == scheme.LatestWkid);

  #region conf.xml

  private static XElement _Parse(byte[] data, string name) {
    try {
      using var reader = XmlReader.Create(new MemoryStream(data, false), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      return XDocument.Load(reader).Root ?? throw new InvalidDataException($"{name} is empty.");
    } catch (XmlException failure) {
      throw new InvalidDataException($"{name} is damaged: {failure.Message}", failure);
    }
  }

  private static XElement? _Find(XElement? parent, params string[] path)
    => path.Aggregate(parent, static (at, name) => at?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)));

  private static double? _Number(XElement? parent, params string[] path)
    => double.TryParse(_Find(parent, path)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

  private static int _Whole(double? number) => number is >= 0 and <= int.MaxValue and var value ? (int)value : 0;

  /// <summary>Reads the scheme of a cache folder or an older package.</summary>
  /// <param name="configuration"><c>conf.xml</c>.</param>
  /// <param name="envelope"><c>conf.cdi</c>, if there is one.</param>
  public static CompactCacheScheme FromXml(byte[] configuration, byte[]? envelope) {
    var root = _Parse(configuration, "conf.xml");
    if (_Find(root, "TileCacheInfo") is not { } tiles)
      throw new InvalidDataException("conf.xml is not that of an Esri cache.");

    _CheckStorage(_Find(root, "CacheStorageInfo", "StorageFormat")?.Value.Trim(), _Number(root, "CacheStorageInfo", "PacketSize") ?? _BUNDLE_SIDE);
    var scheme = new CompactCacheScheme {
      TileWidth = _Whole(_Number(tiles, "TileCols") ?? 256),
      TileHeight = _Whole(_Number(tiles, "TileRows") ?? 256),
      OriginX = _Number(tiles, "TileOrigin", "X") ?? double.NaN,
      OriginY = _Number(tiles, "TileOrigin", "Y") ?? double.NaN,
      Dpi = _Number(tiles, "DPI") ?? 96,
      Wkid = _Whole(_Number(tiles, "SpatialReference", "WKID")),
      LatestWkid = _Whole(_Number(tiles, "SpatialReference", "LatestWKID")),
      WellKnownText = _Find(tiles, "SpatialReference", "WKT")?.Value is { Length: > 0 } text ? text : null,
      TileFormat = _Find(root, "TileImageInfo", "CacheTileFormat")?.Value.Trim(),
      Levels = [.. (_Find(tiles, "LODInfos")?.Elements() ?? []).Select(static l => new CompactCacheLevel(_Number(l, "LevelID") is >= 0 and <= 99 and var level ? (int)level : -1, _Number(l, "Resolution") ?? 0, _Number(l, "Scale") ?? 0)).OrderBy(static l => l.Level)],
    };

    if (envelope != null) {
      var area = _Parse(envelope, "conf.cdi");
      if (_IsSameSystem(_Whole(_Number(area, "SpatialReference", "WKID")), _Whole(_Number(area, "SpatialReference", "LatestWKID")), scheme)
          && _Number(area, "XMin") is { } west && _Number(area, "YMin") is { } south && _Number(area, "XMax") is { } east && _Number(area, "YMax") is { } north)
        scheme = scheme with { Extent = new(west, south, east, north) };
    }

    return scheme._Checked();
  }

  #endregion

  #region root.json

  private static JsonElement? _Find(JsonElement? parent, params string[] path) {
    foreach (var name in path)
      if (parent is not { ValueKind: JsonValueKind.Object } at || !at.TryGetProperty(name, out var next))
        return null;
      else
        parent = next;

    return parent;
  }

  private static double? _Number(JsonElement? parent, params string[] path) => _Find(parent, path) switch {
    { ValueKind: JsonValueKind.Number } value when value.TryGetDouble(out var number) => number,
    { ValueKind: JsonValueKind.String } value when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
    _ => null
  };

  private static string? _Text(JsonElement? parent, params string[] path) => _Find(parent, path) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;

  /// <summary>Reads the scheme of a tile package, its <c>root.json</c>.</summary>
  public static CompactCacheScheme FromJson(byte[] data) {
    try {
      using var document = JsonDocument.Parse(data.AsMemory(data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0));
      var root = document.RootElement;
      _CheckStorage(_Text(root, "storageInfo", "storageFormat"), _Number(root, "storageInfo", "packetSize") ?? _BUNDLE_SIDE);
      var levels = _Find(root, "tileInfo", "lods") is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().ToList() : [];
      var system = _Find(root, "spatialReference") ?? _Find(root, "tileInfo", "spatialReference");
      var scheme = new CompactCacheScheme {
        TileWidth = _Whole(_Number(root, "tileInfo", "cols") ?? 256),
        TileHeight = _Whole(_Number(root, "tileInfo", "rows") ?? 256),
        OriginX = _Number(root, "tileInfo", "origin", "x") ?? double.NaN,
        OriginY = _Number(root, "tileInfo", "origin", "y") ?? double.NaN,
        Dpi = _Number(root, "tileInfo", "dpi") ?? 96,
        Wkid = _Whole(_Number(system, "wkid")),
        LatestWkid = _Whole(_Number(system, "latestWkid")),
        WellKnownText = _Text(system, "wkt"),
        TileFormat = _Text(root, "tileImageInfo", "format"),
        Name = _Text(root, "name"),
        Description = _Text(root, "serviceDescription"),
        BundlePath = _Text(root, "tileBundlesPath") ?? "tile",
        Levels = [.. levels.Select(static l => new CompactCacheLevel(_Number(l, "level") is >= 0 and <= 99 and var level ? (int)level : -1, _Number(l, "resolution") ?? 0, _Number(l, "scale") ?? 0)).OrderBy(static l => l.Level)],
      };

      if (_Find(root, "fullExtent") is { } area && _IsSameSystem(_Whole(_Number(area, "spatialReference", "wkid")), _Whole(_Number(area, "spatialReference", "latestWkid")), scheme)
          && _Number(area, "xmin") is { } west && _Number(area, "ymin") is { } south && _Number(area, "xmax") is { } east && _Number(area, "ymax") is { } north)
        scheme = scheme with { Extent = new(west, south, east, north) };
      return scheme._Checked();
    } catch (Exception failure) when (failure is JsonException or InvalidOperationException) {
      throw new InvalidDataException($"root.json is damaged: {failure.Message}", failure);
    }
  }

  private void _WriteSystem(Utf8JsonWriter json, string name) {
    json.WriteStartObject(name);
    if (this.Wkid > 0 || this.LatestWkid > 0) {
      json.WriteNumber("wkid", this.Wkid > 0 ? this.Wkid : this.LatestWkid);
      json.WriteNumber("latestWkid", this.LatestWkid > 0 ? this.LatestWkid : this.Wkid);
    } else if (this.WellKnownText != null)
      json.WriteString("wkt", this.WellKnownText);
    json.WriteEndObject();
  }

  private void _WriteExtent(Utf8JsonWriter json, string name) {
    if (this.Extent is not { } area)
      return;

    json.WriteStartObject(name);
    json.WriteNumber("xmin", area.MinimumX);
    json.WriteNumber("ymin", area.MinimumY);
    json.WriteNumber("xmax", area.MaximumX);
    json.WriteNumber("ymax", area.MaximumY);
    this._WriteSystem(json, "spatialReference");
    json.WriteEndObject();
  }

  private static byte[] _Write(Action<Utf8JsonWriter> write) {
    using var result = new MemoryStream();
    using (var json = new Utf8JsonWriter(result)) {
      json.WriteStartObject();
      write(json);
      json.WriteEndObject();
    }

    return result.ToArray();
  }

  /// <summary>The <c>root.json</c> of a package with tiles from one level to another.</summary>
  internal byte[] ToJson(int coarsest, int finest) => _Write(json => {
    json.WriteStartObject("tileImageInfo");
    json.WriteString("format", this.TileFormat ?? "MIXED");
    json.WriteNumber("compressionQuality", 0);
    json.WriteEndObject();
    json.WriteString("name", this.Name ?? "Picture");
    json.WriteNumber("version", 1.0);
    json.WriteString("serviceDescription", this.Description ?? "");
    json.WriteString("tileBundlesPath", "./tile");
    this._WriteSystem(json, "spatialReference");
    json.WriteNumber("minLOD", coarsest);
    json.WriteNumber("maxLOD", finest);
    json.WriteNumber("minScale", this.LevelOf(coarsest)?.Scale ?? 0);
    json.WriteNumber("maxScale", this.LevelOf(finest)?.Scale ?? 0);
    json.WriteBoolean("resampling", true);
    this._WriteExtent(json, "initialExtent");
    this._WriteExtent(json, "fullExtent");
    json.WriteStartObject("tileInfo");
    json.WriteNumber("rows", this.TileHeight);
    json.WriteNumber("cols", this.TileWidth);
    json.WriteNumber("dpi", this.Dpi);
    json.WriteStartObject("origin");
    json.WriteNumber("x", this.OriginX);
    json.WriteNumber("y", this.OriginY);
    json.WriteEndObject();
    this._WriteSystem(json, "spatialReference");
    json.WriteStartArray("lods");
    foreach (var level in this.Levels) {
      json.WriteStartObject();
      json.WriteNumber("level", level.Level);
      json.WriteNumber("resolution", level.Resolution);
      json.WriteNumber("scale", level.Scale);
      json.WriteEndObject();
    }

    json.WriteEndArray();
    json.WriteEndObject();
    json.WriteStartObject("storageInfo");
    json.WriteString("storageFormat", "esriMapCacheStorageModeCompactV2");
    json.WriteNumber("packetSize", _BUNDLE_SIDE);
    json.WriteEndObject();
  });

  /// <summary>The <c>iteminfo.json</c> of a package.</summary>
  internal byte[] ToItemJson(Guid identity) => _Write(json => {
    json.WriteString("name", this.Name ?? "Picture");
    json.WriteString("guid", identity.ToString("D").ToUpperInvariant());
    json.WriteNumber("version", 1.0);
    json.WriteNumber("created", 0);
    json.WriteString("snippet", "");
    json.WriteString("description", this.Description ?? "");
    json.WriteString("summary", "");
    json.WriteString("title", this.Name ?? "Picture");
    json.WriteStartArray("tags");
    json.WriteEndArray();
    json.WriteString("type", "Compact Tile Package");
    json.WriteStartArray("typeKeywords");
    foreach (var word in new[] { "Compact Tile Package", "Tile Package", "tpkx" })
      json.WriteStringValue(word);
    json.WriteEndArray();
    this._WriteExtent(json, "extent");
  });

  #endregion
}
