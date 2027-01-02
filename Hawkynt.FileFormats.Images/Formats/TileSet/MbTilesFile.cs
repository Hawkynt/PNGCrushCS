using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;
using FileFormat.Sqlite;

namespace FileFormat.TileSet;

/// <summary>A map of MBTiles (<c>.mbtiles</c>): PNG, JPEG or WebP tiles of the world in spherical Mercator.</summary>
/// <remarks>Built from GDAL's <c>mbtilesdataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file. A file that was read is written as it was.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class MbTilesFile :
    IImageFormatReader<MbTilesFile>, IImageToRawImage<MbTilesFile>,
    IImageFromRawImage<MbTilesFile>, IImageFormatWriter<MbTilesFile>,
    IImageInfoReader<MbTilesFile>, IMultiImageFileFormat<MbTilesFile> {

  private const uint _APPLICATION_ID = 0x4D504258; // MPBX
  private const int _FINEST_ZOOM = 30;
  private const int _FINEST_WRITTEN_ZOOM = 22; // what other software still opens
  private const int _TILE_SIZE = 256;
  private const double _EDGE_LATITUDE = 85.0511287798066;
  private const string _PREFIX = "MBTiles.";
  private const string _ZOOM = "zoom";
  private const string _LEFT = "left";
  private const string _TOP = "top";
  private const string _SIZE = "tilesize";

  static string IImageFormatMetadata<MbTilesFile>.PrimaryExtension => ".mbtiles";
  static string[] IImageFormatMetadata<MbTilesFile>.FileExtensions => [".mbtiles"];
  static MbTilesFile IImageFormatReader<MbTilesFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<MbTilesFile>.ToBytes(MbTilesFile file) => ToBytes(file);
  static bool? IImageFormatMetadata<MbTilesFile>.MatchesSignature(ReadOnlySpan<byte> header) => MatchesSignature(header);

  private readonly byte[] _data;

  private MbTilesFile(byte[] data, IReadOnlyDictionary<string, string> metadata, IReadOnlyList<TileLevel> levels)
    => (this._data, this.Metadata, this.Levels, this.Pictures) = (data, metadata, levels, [.. levels.Where(static l => l.IsPicture)]);

  /// <summary>What the file says about itself: <c>name</c>, <c>format</c>, <c>bounds</c>, <c>attribution</c> and others.</summary>
  public IReadOnlyDictionary<string, string> Metadata { get; }

  /// <summary>The levels, the finest first.</summary>
  public IReadOnlyList<TileLevel> Levels { get; }

  /// <summary>The levels that are pictures of this file.</summary>
  public IReadOnlyList<TileLevel> Pictures { get; }

  /// <summary>Whether a database, or its first page, has the tables of MBTiles and is no GeoPackage.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => TileDatabase.ApplicationIdOf(header) is { } id && (id == _APPLICATION_ID || !GeoPackageFile.IsApplicationId(id) && header.IndexOf("tile_data"u8) >= 0 && header.IndexOf("metadata"u8) >= 0);

  /// <summary>Reads a map from bytes.</summary>
  public static MbTilesFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a map from bytes.</summary>
  public static MbTilesFile FromSpan(ReadOnlySpan<byte> data) => _Read(data.ToArray());

  private static MbTilesFile _Read(byte[] data) {
    var database = new SqliteDatabase(data);
    // A GeoPackage may have a table of the same name and columns, whose rows count the other way.
    if (GeoPackageFile.IsApplicationId(database.ApplicationId) || !database.HasTable("tiles"))
      throw new InvalidDataException("The database has no table of tiles, so it is no MBTiles map.");

    Dictionary<string, string> metadata = new(StringComparer.OrdinalIgnoreCase);
    foreach (var row in database.Read("metadata"))
      if (row["name"] is { } name && row["value"] is { } value)
        metadata.TryAdd(Convert.ToString(name, CultureInfo.InvariantCulture)!, value is byte[] ? row.Text("value")! : Convert.ToString(value, CultureInfo.InvariantCulture)!);

    List<(int Zoom, Tile Tile)> tiles = [];
    foreach (var row in database.Read("tiles")) {
      var (zoom, column, line) = (row.Integer("zoom_level", -1), row.Integer("tile_column", -1), row.Integer("tile_row", -1));
      if (zoom is >= 0 and <= _FINEST_ZOOM && column >= 0 && line >= 0 && column < 1L << (int)zoom && line < 1L << (int)zoom && row.Bytes("tile_data") is { Length: > 0 } tile)
        tiles.Add(((int)zoom, new(column, (1L << (int)zoom) - 1 - line, tile)));
    }

    if (tiles.Count == 0)
      throw new InvalidDataException("The map has no tiles.");

    var byZoom = tiles.GroupBy(static t => t.Zoom, static t => t.Tile).OrderByDescending(static g => g.Key).ToList();
    var first = byZoom[0].First().Data;
    if (TilePicture.SizeOf(first) is not { } size || size.Width != size.Height || TilePicture.NameOf(first) == "TIFF")
      throw new InvalidDataException(metadata.GetValueOrDefault("format") is { } format
        ? $"The tiles of the map are {format} data, which are no square pictures in PNG, JPEG or WebP."
        : "The tiles of the map are no square pictures in PNG, JPEG or WebP.");

    var bounds = _ParseBounds(metadata.GetValueOrDefault("bounds"));
    List<TileLevel> levels = [.. byZoom.Select(level => new TileLevel(level.Key, size.Width, size.Width, level, _ToPixels(bounds, (double)size.Width * (1L << level.Key))))];
    if (!levels.Any(static l => l.IsPicture))
      throw new InvalidDataException($"No level of the map is a picture of at most {TileLevel.MaximumPixels} pixels.");

    return new(data, metadata, levels);
  }

  private static (double West, double South, double East, double North)? _ParseBounds(string? text) {
    var numbers = text?.Split(',').Select(static t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : double.NaN).ToArray();
    return numbers is [var west, var south, var east, var north]
      && west >= -180 && east <= 180 && west < east && south > -89.99 && north < 89.99 && south < north ? (west, south, east, north) : null;
  }

  /// <summary>Where an area lies on a map of the world that has so many pixels to a side.</summary>
  private static (double Left, double Top, double Width, double Height)? _ToPixels((double West, double South, double East, double North)? bounds, double world) {
    if (bounds is not { } area)
      return null;

    var (left, right) = ((area.West + 180) / 360 * world, (area.East + 180) / 360 * world);
    var (top, bottom) = (Math.Max(0, _FromLatitude(area.North) * world), Math.Min(world, _FromLatitude(area.South) * world));
    return (left, top, right - left, bottom - top);
  }

  /// <summary>The place of a latitude between the upper edge of the map, 0, and the lower one, 1.</summary>
  private static double _FromLatitude(double latitude) => 0.5 - Math.Log(Math.Tan(Math.PI / 4 + latitude * Math.PI / 360)) / (2 * Math.PI);

  private static double _ToLatitude(double place) => Math.Clamp(Math.Atan(Math.Exp((0.5 - place) * 2 * Math.PI)) * 360 / Math.PI - 90, -_EDGE_LATITUDE, _EDGE_LATITUDE);

  /// <summary>Writes a map; one that was read comes out as it was.</summary>
  public static byte[] ToBytes(MbTilesFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._data[..];
  }

  /// <inheritdoc/>
  public static int ImageCount(MbTilesFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Pictures.Count;
  }

  /// <summary>Draws the finest level that is a picture.</summary>
  public static RawImage ToRawImage(MbTilesFile file) => ToRawImage(file, 0);

  /// <summary>Draws one of the <see cref="Pictures"/>.</summary>
  public static RawImage ToRawImage(MbTilesFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Pictures.Count);

    var level = file.Pictures[index];
    return file.Draw(level, level.Left, level.Top, (int)level.Width, (int)level.Height);
  }

  /// <summary>Draws a part of any level, also of one too large to be a picture.</summary>
  public RawImage Draw(TileLevel level, long left, long top, int width, int height) {
    TileDatabase.CheckArea(level, left, top, width, height);
    List<TextMetadataEntry> entries = [
      new(_PREFIX + _ZOOM, level.Zoom.ToString(CultureInfo.InvariantCulture)), new(_PREFIX + _LEFT, left.ToString(CultureInfo.InvariantCulture)),
      new(_PREFIX + _TOP, top.ToString(CultureInfo.InvariantCulture)), new(_PREFIX + _SIZE, level.TileWidth.ToString(CultureInfo.InvariantCulture)),
    ];
    entries.AddRange(this.Metadata.Where(static m => !_IsPlace(m.Key)).Select(static m => new TextMetadataEntry(_PREFIX + m.Key, m.Value)));
    return new() {
      Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = TilePicture.Draw(level, left, top, width, height), Metadata = new() { TextEntries = entries },
    };
  }

  private static bool _IsPlace(string name) => name.ToLowerInvariant() is _ZOOM or _LEFT or _TOP or _SIZE;

  /// <summary>Reads the size of the picture. What a database is made of is spread over it, so this needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = FromSpan(header);
      var level = file.Pictures[0];
      return new((int)level.Width, (int)level.Height, 32, nameof(PixelFormat.Rgba32), TilePicture.NameOf(level.Tiles[0].Data), file.Pictures.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Makes a map of one level from a picture, with PNG tiles.</summary>
  public static MbTilesFile FromRawImage(RawImage image) => FromRawImage(image, TileFormat.Png);

  /// <summary>Makes a map of one level from a picture.</summary>
  public static MbTilesFile FromRawImage(RawImage image, TileFormat format) {
    TileDatabase.CheckPicture(image);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var (zoom, size, left, top) = _PlaceOf(image, entries);
    var world = (double)size * (1L << zoom);

    Dictionary<string, string> metadata = new(StringComparer.OrdinalIgnoreCase) { ["name"] = "Picture", ["type"] = "overlay", ["description"] = "", ["version"] = "1" };
    foreach (var (name, text) in entries)
      if (!_IsPlace(name) && name.Length > 0)
        metadata[name] = text;
    metadata["format"] = format switch { TileFormat.Jpeg => "jpg", TileFormat.WebP => "webp", _ => "png" };
    metadata["minzoom"] = metadata["maxzoom"] = zoom.ToString(CultureInfo.InvariantCulture);
    metadata["bounds"] = string.Join(',', new[] { left / world * 360 - 180, _ToLatitude((top + image.Height) / world), (left + image.Width) / world * 360 - 180, _ToLatitude(top / world) }.Select(DatumShiftPicture.Text));
    metadata.Remove("center"); // of the whole map, of which this may be a part

    var writer = new SqliteWriter();
    writer.AddTable("CREATE TABLE metadata (name TEXT, value TEXT)");
    writer.AddTable("CREATE TABLE tiles (zoom_level INTEGER NOT NULL, tile_column INTEGER NOT NULL, tile_row INTEGER NOT NULL, tile_data BLOB NOT NULL, UNIQUE (zoom_level, tile_column, tile_row))");
    foreach (var (name, text) in metadata)
      writer.AddRow("metadata", ("name", name), ("value", text));
    foreach (var tile in TilePicture.Cut(image, left, top, size, format))
      writer.AddRow("tiles", ("zoom_level", (long)zoom), ("tile_column", tile.Column), ("tile_row", (1L << zoom) - 1 - tile.Row), ("tile_data", tile.Data));

    return _Read(writer.ToBytes());
  }

  /// <summary>Where a picture goes: to the place its text entries state, or to the middle of the smallest world that has room for it.</summary>
  private static (int Zoom, int Size, long Left, long Top) _PlaceOf(RawImage image, IReadOnlyDictionary<string, string> entries) {
    long? Number(string name) => DatumShiftPicture.Number(entries, name) is { } number && number == Math.Floor(number) && Math.Abs(number) < 1L << 52 ? (long)number : null;
    if (Number(_ZOOM) is >= 0 and <= _FINEST_WRITTEN_ZOOM and var zoom && Number(_SIZE) is >= 64 and <= 4096 and var size
        && Number(_LEFT) is >= 0 and var left && Number(_TOP) is >= 0 and var top && left + image.Width <= size << (int)zoom && top + image.Height <= size << (int)zoom)
      return ((int)zoom, (int)size, left, top);

    var level = 0;
    while ((long)_TILE_SIZE << level < Math.Max(image.Width, image.Height))
      ++level;
    if (level > _FINEST_WRITTEN_ZOOM)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels is larger than the finest map of the world.", nameof(image));

    long Middle(int pixels) => ((1L << level) - (pixels + _TILE_SIZE - 1) / _TILE_SIZE) / 2 * _TILE_SIZE;
    return (level, _TILE_SIZE, Middle(image.Width), Middle(image.Height));
  }
}
