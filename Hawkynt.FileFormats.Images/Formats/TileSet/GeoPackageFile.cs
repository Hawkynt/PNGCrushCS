using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;
using FileFormat.Sqlite;

namespace FileFormat.TileSet;

/// <summary>A GeoPackage (<c>.gpkg</c>) with raster tiles: maps, and coverages such as heights.</summary>
/// <remarks>
/// Built from GDAL's <c>ogr/ogrsf_frmts/gpkg</c> (MIT); see <c>SPEC.md</c> beside this file. A file that was read is written as
/// it was, with everything else a GeoPackage may hold.
/// </remarks>
[FormatMimeType("application/geopackage+sqlite3")]
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class GeoPackageFile :
    IImageFormatReader<GeoPackageFile>, IImageToRawImage<GeoPackageFile>,
    IImageFromRawImage<GeoPackageFile>, IImageFormatWriter<GeoPackageFile>,
    IImageInfoReader<GeoPackageFile>, IMultiImageFileFormat<GeoPackageFile> {

  private const uint _GPKG = 0x47504B47, _GP10 = 0x47503130, _GP11 = 0x47503131;
  private const int _VERSION = 10200;
  private const int _TILE_SIZE = 256;
  private const int _LARGEST_TILE = 65536;
  private const int _FINEST_ZOOM = 65536;
  private const string _COVERAGE = "2d-gridded-coverage";
  private const string _DEFAULT_TABLE = "picture";
  private const string _PREFIX = "GeoPackage.";

  /// <summary>When the table was changed; always the same, so that the same picture gives the same bytes.</summary>
  private const string _CHANGED = "2000-01-01T00:00:00.000Z";

  static string IImageFormatMetadata<GeoPackageFile>.PrimaryExtension => ".gpkg";
  static string[] IImageFormatMetadata<GeoPackageFile>.FileExtensions => [".gpkg"];
  static GeoPackageFile IImageFormatReader<GeoPackageFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<GeoPackageFile>.ToBytes(GeoPackageFile file) => ToBytes(file);
  static bool? IImageFormatMetadata<GeoPackageFile>.MatchesSignature(ReadOnlySpan<byte> header) => MatchesSignature(header);

  private readonly byte[] _data;
  private readonly List<(TileTable Table, int Level)> _pictures = [];

  private GeoPackageFile(byte[] data, IReadOnlyList<TileTable> tables) {
    (this._data, this.Tables) = (data, tables);
    foreach (var table in tables)
      for (var i = 0; i < table.Levels.Count; ++i)
        if (table.Levels[i].IsPicture)
          this._pictures.Add((table, i));
  }

  /// <summary>The maps and coverages that have tiles, in the order the file lists them.</summary>
  public IReadOnlyList<TileTable> Tables { get; }

  internal static bool IsApplicationId(uint id) => id is _GPKG or _GP10 or _GP11;

  /// <summary>Whether a database says that it is a GeoPackage.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => TileDatabase.ApplicationIdOf(header) is { } id && IsApplicationId(id);

  /// <summary>Reads a GeoPackage from bytes.</summary>
  public static GeoPackageFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a GeoPackage from bytes.</summary>
  public static GeoPackageFile FromSpan(ReadOnlySpan<byte> data) => _Read(data.ToArray());

  private static GeoPackageFile _Read(byte[] data) {
    var database = new SqliteDatabase(data);
    if (!database.HasTable("gpkg_contents"))
      throw new InvalidDataException("The database has no list of contents, so it is no GeoPackage.");

    var sets = _ByName(database, "gpkg_tile_matrix_set", "table_name");
    var coverages = _ByName(database, "gpkg_2d_gridded_coverage_ancillary", "tile_matrix_set_name");
    var matrices = database.Read("gpkg_tile_matrix").ToLookup(static r => r.Text("table_name") ?? "", StringComparer.OrdinalIgnoreCase);
    var scales = database.Read("gpkg_2d_gridded_tile_ancillary").ToLookup(static r => r.Text("tpudt_name") ?? "", StringComparer.OrdinalIgnoreCase);
    var systems = database.Read("gpkg_spatial_ref_sys").GroupBy(static r => r.Integer("srs_id")).ToDictionary(static g => g.Key, static g => g.First());

    List<TileTable> tables = [];
    HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    foreach (var content in database.Read("gpkg_contents")) {
      var isCoverage = _COVERAGE.Equals(content.Text("data_type"), StringComparison.OrdinalIgnoreCase);
      if (!isCoverage && !"tiles".Equals(content.Text("data_type"), StringComparison.OrdinalIgnoreCase)
          || content.Text("table_name") is not { } name || !seen.Add(name) || !sets.TryGetValue(name, out var set))
        continue;

      TileCoverage? coverage = null;
      if (isCoverage) {
        if (!coverages.TryGetValue(name, out var row))
          throw new InvalidDataException($"The GeoPackage does not say what the samples of the coverage {name} are.");
        coverage = _ReadCoverage(name, row);
      }

      if (_ReadTable(database, name, content, set, [.. matrices[name]], coverage, scales[name], systems) is { } table)
        tables.Add(table);
    }

    if (tables.Count == 0)
      throw new InvalidDataException("The GeoPackage has no raster tiles.");

    var result = new GeoPackageFile(data, tables);
    return result._pictures.Count > 0 ? result : throw new InvalidDataException($"No level of the GeoPackage is a picture of at most {TileLevel.MaximumPixels} pixels.");
  }

  private static Dictionary<string, SqliteRow> _ByName(SqliteDatabase database, string table, string column) {
    Dictionary<string, SqliteRow> result = new(StringComparer.OrdinalIgnoreCase);
    foreach (var row in database.Read(table))
      if (row.Text(column) is { } name)
        result.TryAdd(name, row);
    return result;
  }

  private static TileCoverage _ReadCoverage(string name, SqliteRow row) {
    var type = row.Text("datatype");
    var isFloat = "float".Equals(type, StringComparison.OrdinalIgnoreCase);
    if (!isFloat && !"integer".Equals(type, StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException($"The samples of the coverage {name} are of the unknown type {type}.");

    var (scale, offset) = isFloat ? (1, 0) : (row["scale"] == null ? 1 : row.Real("scale"), row.Real("offset"));
    return double.IsFinite(scale) && scale > 0 && double.IsFinite(offset)
      ? new(isFloat, scale, offset, row["data_null"] == null ? null : row.Real("data_null"))
      : throw new InvalidDataException($"The coverage {name} has the scale {scale} and the offset {offset}.");
  }

  private static TileTable? _ReadTable(SqliteDatabase database, string name, SqliteRow content, SqliteRow set, SqliteRow[] matrices, TileCoverage? coverage, IEnumerable<SqliteRow> scales, Dictionary<long, SqliteRow> systems) {
    var (left, top) = (set.Real("min_x"), set.Real("max_y"));
    var (right, bottom) = (set.Real("max_x"), set.Real("min_y"));
    if (!(left < right) || !(bottom < top))
      return null;

    // Bounds in another coordinate system say nothing about places here.
    var (x0, y0, x1, y1) = (left, bottom, right, top);
    if ((content["srs_id"] == null || content.Integer("srs_id") == set.Integer("srs_id"))
        && content["min_x"] != null && content["min_y"] != null && content["max_x"] != null && content["max_y"] != null
        && content.Real("min_x") < content.Real("max_x") && content.Real("min_y") < content.Real("max_y"))
      (x0, y0, x1, y1) = (content.Real("min_x"), content.Real("min_y"), content.Real("max_x"), content.Real("max_y"));

    Dictionary<long, (double Scale, double Offset)> tileScales = [];
    if (coverage is { IsFloat: false })
      foreach (var row in scales)
        tileScales.TryAdd(row.Integer("tpudt_id"), (row["scale"] == null ? 1 : row.Real("scale"), row.Real("offset")));

    var tiles = database.Read(name).ToLookup(static r => r.Integer("zoom_level", -1));
    List<TileLevel> levels = [];
    List<(double, double)> sizes = [];
    foreach (var matrix in matrices.OrderByDescending(static m => m.Integer("zoom_level"))) {
      var (zoom, columns, rows) = (matrix.Integer("zoom_level", -1), matrix.Integer("matrix_width"), matrix.Integer("matrix_height"));
      var (tileWidth, tileHeight) = (matrix.Integer("tile_width"), matrix.Integer("tile_height"));
      var (pixelWidth, pixelHeight) = (matrix.Real("pixel_x_size"), matrix.Real("pixel_y_size"));
      if (zoom is < 0 or > _FINEST_ZOOM || tileWidth is < 1 or > _LARGEST_TILE || tileHeight is < 1 or > _LARGEST_TILE
          || !(pixelWidth > 0) || !(pixelHeight > 0) || levels.Count > 0 && levels[^1].Zoom == zoom)
        continue;

      List<Tile> present = [];
      foreach (var row in tiles[zoom]) {
        var (column, line) = (row.Integer("tile_column", -1), row.Integer("tile_row", -1));
        if (column < 0 || line < 0 || column >= Math.Min(columns, int.MaxValue) || line >= Math.Min(rows, int.MaxValue) || row.Bytes("tile_data") is not { Length: > 0 } tile)
          continue;

        var (scale, offset) = tileScales.GetValueOrDefault(row["id"] == null ? row.Number : row.Integer("id"), (1, 0));
        present.Add(new(column, line, tile, scale, offset));
      }

      if (present.Count == 0)
        continue;

      levels.Add(new((int)zoom, (int)tileWidth, (int)tileHeight, present, ((x0 - left) / pixelWidth, (top - y1) / pixelHeight, (x1 - x0) / pixelWidth, (y1 - y0) / pixelHeight), coverage));
      sizes.Add((pixelWidth, pixelHeight));
    }

    if (levels.Count == 0)
      return null;

    var id = set.Integer("srs_id");
    return new() {
      Name = name, Identifier = content.Text("identifier"), Description = content.Text("description"), IsCoverage = coverage != null,
      MinimumX = left, MaximumY = top, Levels = levels, PixelSizes = sizes,
      ReferenceSystem = id is >= int.MinValue and <= int.MaxValue && systems.TryGetValue(id, out var system)
        ? new((int)id, system.Text("srs_name") ?? "", system.Text("organization") ?? "", (int)Math.Clamp(system.Integer("organization_coordsys_id"), int.MinValue, int.MaxValue), system.Text("definition") ?? "undefined")
        : TileReferenceSystem.Undefined,
    };
  }

  /// <summary>Writes a GeoPackage; one that was read comes out as it was.</summary>
  public static byte[] ToBytes(GeoPackageFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._data[..];
  }

  /// <inheritdoc/>
  public static int ImageCount(GeoPackageFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._pictures.Count;
  }

  /// <summary>Draws the finest level of the first table that is a picture.</summary>
  public static RawImage ToRawImage(GeoPackageFile file) => ToRawImage(file, 0);

  /// <summary>Draws one of the levels that are pictures, table after table, the finest of each first.</summary>
  public static RawImage ToRawImage(GeoPackageFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file._pictures.Count);

    var (table, at) = file._pictures[index];
    var level = table.Levels[at];
    return _Draw(table, at, level.Left, level.Top, (int)level.Width, (int)level.Height);
  }

  /// <summary>Draws a part of any level, also of one too large to be a picture.</summary>
  /// <param name="table">One of the <see cref="Tables"/>.</param>
  /// <param name="level">The place of the level in its list.</param>
  /// <param name="left">The first column, from the left edge of the grid.</param>
  /// <param name="top">The first row, from the upper edge of the grid.</param>
  /// <param name="width">The number of columns.</param>
  /// <param name="height">The number of rows.</param>
  public static RawImage Draw(TileTable table, int level, long left, long top, int width, int height) {
    ArgumentNullException.ThrowIfNull(table);
    TileDatabase.CheckArea(table.Levels[level], left, top, width, height);
    return _Draw(table, level, left, top, width, height);
  }

  /// <summary>The values of a part of a coverage, row after row, with not-a-number for places without data.</summary>
  public static double[] GetValues(TileTable table, int level, long left, long top, int width, int height) {
    ArgumentNullException.ThrowIfNull(table);
    if (!table.IsCoverage)
      throw new ArgumentException($"The table {table.Name} holds pictures and no values.", nameof(table));

    TileDatabase.CheckArea(table.Levels[level], left, top, width, height);
    return TilePicture.Measure(table.Levels[level], left, top, width, height);
  }

  private static RawImage _Draw(TileTable table, int at, long left, long top, int width, int height) {
    var level = table.Levels[at];
    var (pixelWidth, pixelHeight) = table.PixelSizes[at];
    List<TextMetadataEntry> entries = [];
    void Note(string name, string? text) {
      if (!string.IsNullOrEmpty(text))
        entries.Add(new(_PREFIX + name, text));
    }

    Note("table", table.Name);
    Note("identifier", table.Identifier);
    Note("description", table.Description);
    Note("minx", DatumShiftPicture.Text(table.MinimumX + left * pixelWidth));
    Note("maxy", DatumShiftPicture.Text(table.MaximumY - top * pixelHeight));
    Note("pixelwidth", DatumShiftPicture.Text(pixelWidth));
    Note("pixelheight", DatumShiftPicture.Text(pixelHeight));
    Note("srs", table.ReferenceSystem.Id.ToString(CultureInfo.InvariantCulture));
    Note("srsname", table.ReferenceSystem.Name);
    Note("srsorganization", table.ReferenceSystem.Organization);
    Note("srscode", table.ReferenceSystem.Code.ToString(CultureInfo.InvariantCulture));
    Note("srsdefinition", table.ReferenceSystem.Definition);

    var (format, pixels) = table.IsCoverage
      ? (level.HasGaps ? PixelFormat.GrayAlpha32 : PixelFormat.Gray16, _DrawCoverage(level, left, top, width, height))
      : (PixelFormat.Rgba32, TilePicture.Draw(level, left, top, width, height));
    return new() { Width = width, Height = height, Format = format, PixelData = pixels, Metadata = new() { TextEntries = entries } };
  }

  /// <summary>Draws samples as they are, or spread over all shades of grey where they stand for other values.</summary>
  private static byte[] _DrawCoverage(TileLevel level, long left, long top, int width, int height) {
    var values = TilePicture.Measure(level, left, top, width, height, stored: level.IsPlain);
    var (minimum, maximum) = (double.PositiveInfinity, double.NegativeInfinity);
    if (!level.IsPlain)
      foreach (var value in values)
        if (double.IsFinite(value))
          (minimum, maximum) = (Math.Min(minimum, value), Math.Max(maximum, value));

    var span = maximum / 2 - minimum / 2;
    var size = level.HasGaps ? 4 : 2;
    var result = new byte[checked(values.Length * size)];
    for (var i = 0; i < values.Length; ++i) {
      if (double.IsNaN(values[i]))
        continue;

      var sample = level.IsPlain ? values[i]
        : double.IsInfinity(values[i]) ? values[i] > 0 ? ushort.MaxValue : 0
        : span > 0 ? Math.Round((values[i] / 2 - minimum / 2) / span * ushort.MaxValue) : 0;
      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i * size), (ushort)sample);
      if (level.HasGaps)
        result[i * size + 2] = result[i * size + 3] = 255;
    }

    return result;
  }

  /// <summary>Reads the size and depth of the picture. What a database is made of is spread over it, so this needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = FromSpan(header);
      var (table, at) = file._pictures[0];
      var level = table.Levels[at];
      var (bits, mode) = !table.IsCoverage ? (32, nameof(PixelFormat.Rgba32)) : level.HasGaps ? (32, nameof(PixelFormat.GrayAlpha32)) : (16, nameof(PixelFormat.Gray16));
      return new((int)level.Width, (int)level.Height, bits, mode, TilePicture.NameOf(level.Tiles[0].Data), file._pictures.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Makes a GeoPackage of one level from a picture: a coverage from 16-bit grey, else a map of PNG tiles.</summary>
  public static GeoPackageFile FromRawImage(RawImage image) => FromRawImage(image, TileFormat.Png);

  /// <summary>Makes a GeoPackage of one level from a picture.</summary>
  /// <param name="image">The picture. Only as PNG, 16-bit grey becomes a coverage that keeps every sample.</param>
  /// <param name="format">How the tiles are packed.</param>
  public static GeoPackageFile FromRawImage(RawImage image, TileFormat format) {
    TileDatabase.CheckPicture(image);
    var place = _Place.Of(image);
    if (format == TileFormat.Png && image.Format is PixelFormat.Gray16 or PixelFormat.GrayAlpha32 && _TakeSamples(image) is var (samples, gap))
      return _Write(image.Width, image.Height, place, TilePicture.CutSamples<ushort>(samples, image.Width, image.Height, _TILE_SIZE, gap ?? 0, static t => TilePicture.EncodeGray16(t, _TILE_SIZE)), new(false, 1, 0, gap), false);

    return _Write(image.Width, image.Height, place, TilePicture.Cut(image, 0, 0, _TILE_SIZE, format), null, format == TileFormat.WebP);
  }

  /// <summary>Makes a coverage of 32-bit floating-point numbers from values, the highest row first, with not-a-number for places without data.</summary>
  public static GeoPackageFile FromValues(int width, int height, ReadOnlySpan<float> values) {
    if (width < 1 || height < 1 || (long)width * height != values.Length || values.Length > TileLevel.MaximumPixels)
      throw new ArgumentException($"There are {values.Length} values for {width} by {height} places.", nameof(values));

    const float GAP = float.MinValue;
    var samples = values.ToArray();
    foreach (ref var sample in samples.AsSpan())
      if (float.IsNaN(sample))
        sample = GAP;
      else if (sample == GAP)
        throw new ArgumentException($"The value {GAP} stands for places without data.", nameof(values));

    return _Write(width, height, _Place.Of(null), TilePicture.CutSamples<float>(samples, width, height, _TILE_SIZE, GAP, static t => TilePicture.EncodeFloat(t, _TILE_SIZE)), new(true, 1, 0, GAP), false);
  }

  /// <summary>The samples of a grey picture, and the one that stands for transparent pixels; <c>null</c> where there can be none.</summary>
  private static (ushort[] Samples, ushort? Gap)? _TakeSamples(RawImage image) {
    var size = image.Format == PixelFormat.GrayAlpha32 ? 4 : 2;
    var data = image.PixelData.AsSpan();
    var samples = new ushort[image.Width * image.Height];
    List<int> gaps = [];
    var used = new bool[ushort.MaxValue + 1];
    for (var i = 0; i < samples.Length; ++i) {
      var alpha = size == 4 ? BinaryPrimitives.ReadUInt16BigEndian(data[(i * 4 + 2)..]) : ushort.MaxValue;
      if (alpha == 0) {
        gaps.Add(i);
        continue;
      }

      if (alpha != ushort.MaxValue)
        return null;
      samples[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(i * size)..]);
      used[samples[i]] = true;
    }

    if (size == 2)
      return (samples, null);

    // The highest free number, as other software uses 65535.
    var gap = Array.LastIndexOf(used, false);
    if (gap < 0)
      return null;

    foreach (var i in gaps)
      samples[i] = (ushort)gap;
    return (samples, (ushort)gap);
  }

  /// <summary>Where a picture lies, as its text entries say.</summary>
  private sealed record _Place(string Table, string Identifier, string Description, TileReferenceSystem System, double? MinimumX, double? MaximumY, double PixelWidth, double PixelHeight) {

    public static _Place Of(RawImage? image) {
      var entries = image == null ? new Dictionary<string, string>() : DatumShiftPicture.Entries(image, _PREFIX);
      var table = entries.GetValueOrDefault("table") is { Length: > 0 and < 200 } name && !name.Contains('\0')
        && !new[] { "gpkg_", "sqlite_", "rtree_" }.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ? name : _DEFAULT_TABLE;
      var identifier = entries.GetValueOrDefault("identifier") ?? table;
      var description = entries.GetValueOrDefault("description") ?? "";

      double? Number(string key) => DatumShiftPicture.Number(entries, key);
      if (Number("minx") is not { } x || Number("maxy") is not { } y || Number("pixelwidth") is not (> 0 and var width) || Number("pixelheight") is not (> 0 and var height)
          || Number("srs") is not (>= int.MinValue and <= int.MaxValue and var id) || !entries.TryGetValue("srsdefinition", out var definition)
          // Edges that differ by less than a pixel's rounding would not come back.
          || image != null && !(Math.Abs(x) / width < 1L << 40 && Math.Abs(y) / height < 1L << 40 && double.IsFinite(x + width * (image.Width + _TILE_SIZE)) && double.IsFinite(y - height * (image.Height + _TILE_SIZE))))
        return new(table, identifier, description, TileReferenceSystem.Undefined, null, null, 1, 1);

      return new(table, identifier, description, new((int)id, entries.GetValueOrDefault("srsname") ?? "", entries.GetValueOrDefault("srsorganization") ?? "NONE",
        Number("srscode") is >= int.MinValue and <= int.MaxValue and var code ? (int)code : (int)id, definition), x, y, width, height);
    }
  }

  private static GeoPackageFile _Write(int width, int height, _Place place, IEnumerable<Tile> tiles, TileCoverage? coverage, bool isWebP) {
    var (columns, rows) = ((width + _TILE_SIZE - 1) / _TILE_SIZE, (height + _TILE_SIZE - 1) / _TILE_SIZE);
    var (left, top) = (place.MinimumX ?? 0, place.MaximumY ?? height);
    var isExtended = coverage != null || isWebP;

    var writer = new SqliteWriter { ApplicationId = _GPKG, UserVersion = _VERSION };
    GeoPackageSchema.AddTables(writer, place.Table, coverage != null, isExtended);
    GeoPackageSchema.AddReferenceSystems(writer, place.System, coverage != null);

    writer.AddRow("gpkg_contents", ("table_name", place.Table), ("data_type", coverage != null ? _COVERAGE : "tiles"), ("identifier", place.Identifier), ("description", place.Description),
      ("last_change", _CHANGED), ("min_x", left), ("min_y", top - height * place.PixelHeight), ("max_x", left + width * place.PixelWidth), ("max_y", top), ("srs_id", (long)place.System.Id));
    writer.AddRow("gpkg_tile_matrix_set", ("table_name", place.Table), ("srs_id", (long)place.System.Id),
      ("min_x", left), ("min_y", top - rows * _TILE_SIZE * place.PixelHeight), ("max_x", left + columns * _TILE_SIZE * place.PixelWidth), ("max_y", top));
    writer.AddRow("gpkg_tile_matrix", ("table_name", place.Table), ("zoom_level", 0L), ("matrix_width", (long)columns), ("matrix_height", (long)rows),
      ("tile_width", (long)_TILE_SIZE), ("tile_height", (long)_TILE_SIZE), ("pixel_x_size", place.PixelWidth), ("pixel_y_size", place.PixelHeight));

    var id = 0L;
    foreach (var tile in tiles) {
      writer.AddRow(place.Table, ("zoom_level", 0L), ("tile_column", tile.Column), ("tile_row", tile.Row), ("tile_data", tile.Data));
      ++id;
      if (coverage != null)
        writer.AddRow(GeoPackageSchema.TileAncillary, ("tpudt_name", place.Table), ("tpudt_id", id), ("scale", 1d), ("offset", 0d));
    }

    if (coverage != null)
      writer.AddRow(GeoPackageSchema.CoverageAncillary, ("tile_matrix_set_name", place.Table), ("datatype", coverage.IsFloat ? "float" : "integer"), ("scale", 1d), ("offset", 0d), ("precision", 1d),
        ("data_null", coverage.NullSample), ("grid_cell_encoding", "grid-value-is-center"), ("field_name", "Height"), ("quantity_definition", "Height"));
    if (isExtended)
      GeoPackageSchema.AddExtensions(writer, place.Table, coverage != null);

    return _Read(writer.ToBytes());
  }
}
