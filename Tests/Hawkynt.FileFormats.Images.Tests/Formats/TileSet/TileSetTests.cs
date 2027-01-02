using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Png;
using FileFormat.Sqlite;

namespace FileFormat.TileSet.Tests;

[TestFixture]
[Category("Unit")]
public sealed class TileSetTests {

  private static readonly string _Folder = Path.Combine(AppContext.BaseDirectory, "TileSetFixtures");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_Folder, name));

  #region files of others

  public static IEnumerable<TestCaseData> WhatGdalReads()
    => File.ReadLines(Path.Combine(_Folder, "expected.tsv")).Select(static l => l.Split('\t'))
      .Select(static c => new TestCaseData(c[0], c[1], int.Parse(c[2]), int.Parse(c[3]), int.Parse(c[4]), c[5]).SetName($"Reads_{c[0]}_{c[1]}_level{c[2]}_AsGdalDoes"));

  [TestCaseSource(nameof(WhatGdalReads))]
  public void EveryLevel_ReadsAsGdalDoes(string name, string table, int zoom, int width, int height, string hash) {
    var data = _Fixture(name);
    byte[] pixels;
    int levelWidth, levelHeight;
    if (table.Length == 0) {
      var map = MbTilesFile.FromBytes(data);
      var level = map.Levels.Single(l => l.Zoom == zoom);
      var picture = MbTilesFile.ToRawImage(map, map.Pictures.ToList().IndexOf(level));
      (levelWidth, levelHeight, pixels) = (picture.Width, picture.Height, picture.PixelData);
    } else {
      var set = GeoPackageFile.FromBytes(data).Tables.Single(t => t.Name == table);
      var at = set.Levels.ToList().FindIndex(l => l.Zoom == zoom);
      var level = set.Levels[at];
      (levelWidth, levelHeight) = ((int)level.Width, (int)level.Height);
      pixels = set.IsCoverage
        ? MemoryMarshal.AsBytes<double>(Array.ConvertAll(GeoPackageFile.GetValues(set, at, level.Left, level.Top, levelWidth, levelHeight), v => double.IsNaN(v) ? BitConverter.Int64BitsToDouble(0x7FF8000000000000) : (name == "made-int16.gpkg" ? Math.Floor(v + 0.5) : v) + 0.0)).ToArray()
        : GeoPackageFile.Draw(set, at, level.Left, level.Top, levelWidth, levelHeight).PixelData;
    }

    Assert.That((levelWidth, levelHeight), Is.EqualTo((width, height)));
    if (pixels.Length == width * height * 4)
      for (var i = 0; i < pixels.Length; i += 4)
        if (pixels[i + 3] == 0)
          pixels.AsSpan(i, 4).Clear();

    if (hash[0] == '~') {
      var means = hash[1..].Split(',').Select(static m => double.Parse(m, CultureInfo.InvariantCulture)).ToArray();
      Assert.That(Enumerable.Range(0, 4).Select(c => pixels.Where((_, i) => i % 4 == c).Average(static p => p)), Is.EqualTo(means).Within(0.5));
      return;
    }

    Assert.That(Convert.ToHexStringLower(SHA256.HashData(pixels)), Is.EqualTo(hash));
  }

  [TestCase("gdal-byte.mbtiles")]
  [TestCase("gdal-world-webp.mbtiles")]
  [TestCase("made-view.mbtiles")]
  [TestCase("made-colours.gpkg")]
  [TestCase("made-float.gpkg")]
  public void AFileThatWasRead_IsWrittenAsItWas(string name) {
    var data = _Fixture(name);
    Assert.That(name.EndsWith(".gpkg") ? GeoPackageFile.ToBytes(GeoPackageFile.FromBytes(data)) : MbTilesFile.ToBytes(MbTilesFile.FromBytes(data)), Is.EqualTo(data));
  }

  [Test]
  public void EveryLevel_IsAPicture_TheFinestFirst() {
    var map = MbTilesFile.FromBytes(_Map(null, (0, 0, 0, _Tile(9)), (1, 0, 0, _Tile(1)), (1, 1, 1, _Tile(2))));
    Assert.That(map.Pictures.Select(static l => l.Zoom), Is.EqualTo(new[] { 1, 0 }));
    Assert.That(MbTilesFile.ImageCount(map), Is.EqualTo(2));
    Assert.That(MbTilesFile.ToRawImage(map, 0).Width, Is.EqualTo(2 * MbTilesFile.ToRawImage(map, 1).Width));
    Assert.That(() => MbTilesFile.ToRawImage(map, 2), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void WhatTheFileSays_IsKept() {
    var map = MbTilesFile.FromBytes(_Fixture("made-view.mbtiles"));
    Assert.That(map.Metadata["name"], Is.EqualTo("view"));
    Assert.That(_Entry(MbTilesFile.ToRawImage(map), "MBTiles.name"), Is.EqualTo("view"));

    var table = GeoPackageFile.FromBytes(_Fixture("made-int16.gpkg")).Tables.Single();
    Assert.That((table.ReferenceSystem.Organization, table.ReferenceSystem.Code), Is.EqualTo(("EPSG", 32633)));
    Assert.That((table.MinimumX, table.MaximumY, table.PixelSizes[0]), Is.EqualTo((500000d, 5000000d, (20d, 20d))));
  }

  [Test]
  public void HeaderInformation_IsThatOfThePicture() {
    Assert.That(MbTilesFile.ReadImageInfo(_Fixture("made-view.mbtiles"))!.Value.Width, Is.EqualTo(1024));
    var info = GeoPackageFile.ReadImageInfo(_Fixture("made-float.gpkg"))!.Value;
    Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((150, 90, 32)));
    Assert.That(MbTilesFile.ReadImageInfo("SQLite format 3\0"u8), Is.Null);
    Assert.That(GeoPackageFile.ReadImageInfo(default), Is.Null);
  }

  #endregion

  #region written files

  private static RawImage _Picture(PixelFormat format, int width, int height, params (string Name, string Text)[] entries) {
    var size = RawImage.BitsPerPixel(format) / 8;
    var data = new byte[width * height * size];
    for (var i = 0; i < width * height; ++i) {
      var (x, y) = (i % width, i / width);
      for (var c = 0; c < size; ++c)
        data[i * size + c] = (byte)(x * (c + 1) + y * 3);
      var isGap = (x + y) % 7 == 0;
      if (format == PixelFormat.Rgba32)
        data[i * 4 + 3] = isGap ? (byte)99 : (byte)255;
      else if (format == PixelFormat.GrayAlpha32) {
        data[i * 4 + 2] = data[i * 4 + 3] = isGap ? (byte)0 : (byte)255;
        if (isGap)
          data[i * 4] = data[i * 4 + 1] = 0;
      }
    }

    return new() { Width = width, Height = height, Format = format, PixelData = data, Metadata = new() { TextEntries = [.. entries.Select(static e => new TextMetadataEntry(e.Name, e.Text))] } };
  }

  private static string? _Entry(RawImage image, string name) => image.Metadata?.TextEntries?.FirstOrDefault(e => e.Keyword == name).Text;

  private static readonly (string, string)[] _MapPlace = [("MBTiles.zoom", "9"), ("MBTiles.left", "70100"), ("MBTiles.top", "45001"), ("MBTiles.tilesize", "256"), ("MBTiles.name", "Höhen"), ("MBTiles.attribution", "nobody")];

  private static readonly (string, string)[] _TablePlace = [
    ("GeoPackage.table", "my \"own\" table"), ("GeoPackage.identifier", "Name"), ("GeoPackage.description", "Words"), ("GeoPackage.minx", "500000.5"), ("GeoPackage.maxy", "5000000.25"),
    ("GeoPackage.pixelwidth", "12.5"), ("GeoPackage.pixelheight", "25"), ("GeoPackage.srs", "0"), ("GeoPackage.srsname", "Undefined geographic SRS"), ("GeoPackage.srsorganization", "NONE"),
    ("GeoPackage.srscode", "0"), ("GeoPackage.srsdefinition", "undefined")
  ];

  private static byte[] _Write(string name) => name switch {
    "written-rgb.mbtiles" => MbTilesFile.ToBytes(MbTilesFile.FromRawImage(_Picture(PixelFormat.Rgb24, 300, 40))),
    "written-alpha.mbtiles" => MbTilesFile.ToBytes(MbTilesFile.FromRawImage(_Picture(PixelFormat.Rgba32, 40, 30, _MapPlace))),
    "written-webp.mbtiles" => MbTilesFile.ToBytes(MbTilesFile.FromRawImage(_Picture(PixelFormat.Rgba32, 40, 30), TileFormat.WebP)),
    "written-alpha.gpkg" => GeoPackageFile.ToBytes(GeoPackageFile.FromRawImage(_Picture(PixelFormat.Rgba32, 300, 40))),
    "written-webp.gpkg" => GeoPackageFile.ToBytes(GeoPackageFile.FromRawImage(_Picture(PixelFormat.Rgb24, 40, 30), TileFormat.WebP)),
    "written-gray16.gpkg" => GeoPackageFile.ToBytes(GeoPackageFile.FromRawImage(_Picture(PixelFormat.Gray16, 30, 270))),
    "written-alpha16.gpkg" => GeoPackageFile.ToBytes(GeoPackageFile.FromRawImage(_Picture(PixelFormat.GrayAlpha32, 40, 30))),
    "written-float.gpkg" => GeoPackageFile.ToBytes(GeoPackageFile.FromValues(40, 30, _Values(40, 30))),
    _ => throw new ArgumentOutOfRangeException(nameof(name))
  };

  private static float[] _Values(int width, int height) => [.. Enumerable.Range(0, width * height).Select(static i => i % 11 == 0 ? float.NaN : i * -0.37f + 100)];

  [TestCase("written-rgb.mbtiles")]
  [TestCase("written-alpha.mbtiles")]
  [TestCase("written-webp.mbtiles")]
  [TestCase("written-alpha.gpkg")]
  [TestCase("written-webp.gpkg")]
  [TestCase("written-gray16.gpkg")]
  [TestCase("written-alpha16.gpkg")]
  [TestCase("written-float.gpkg")]
  public void TheWriters_StillWriteWhatGdalHasRead(string name) {
    var data = _Write(name);
    if (Environment.GetEnvironmentVariable("UPDATE_TILE_SET_FIXTURES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), data);
      return;
    }

    var fixture = _Fixture(name);
    if (!name.Contains("webp") && !name.Contains("float")) {
      // Each release of .NET packs PNG data in its own way, so only what is in the tiles is the same.
      Assert.That(_Contents(data), Is.EqualTo(_Contents(fixture)));
      var (shown, expected) = name.EndsWith(".gpkg")
        ? (GeoPackageFile.ToRawImage(GeoPackageFile.FromBytes(data)), GeoPackageFile.ToRawImage(GeoPackageFile.FromBytes(fixture)))
        : (MbTilesFile.ToRawImage(MbTilesFile.FromBytes(data)), MbTilesFile.ToRawImage(MbTilesFile.FromBytes(fixture)));
      Assert.That((shown.Width, shown.Height, shown.Format), Is.EqualTo((expected.Width, expected.Height, expected.Format)));
      Assert.That(shown.PixelData, Is.EqualTo(expected.PixelData));
    } else
      Assert.That(data, Is.EqualTo(fixture));
  }

  /// <summary>The rows of every table, without the data of the tiles.</summary>
  private static List<string> _Contents(byte[] data) {
    var database = new SqliteDatabase(data);
    List<string> result = [database.ApplicationId.ToString(CultureInfo.InvariantCulture)];
    foreach (var table in new[] { "metadata", "tiles", "gpkg_spatial_ref_sys", "gpkg_contents", "gpkg_tile_matrix_set", "gpkg_tile_matrix", "gpkg_extensions", GeoPackageSchema.CoverageAncillary, GeoPackageSchema.TileAncillary, "picture" })
      if (database.HasTable(table))
        result.AddRange(database.Read(table).Select(r => $"{table} {r.Number}: {string.Join('|', _Columns.Select(c => r[c]).Select(static v => Convert.ToString(v, CultureInfo.InvariantCulture)))}"));
    return result;
  }

  private static readonly string[] _Columns = [
    "name", "value", "zoom_level", "tile_column", "tile_row", "srs_id", "srs_name", "definition", "table_name", "data_type", "identifier", "description", "last_change", "min_x", "min_y", "max_x", "max_y",
    "matrix_width", "matrix_height", "tile_width", "tile_height", "pixel_x_size", "pixel_y_size", "extension_name", "scope", "tile_matrix_set_name", "datatype", "scale", "offset", "data_null", "tpudt_name", "tpudt_id"
  ];

  [Test]
  public void Pictures_ComeBack(
    [Values(PixelFormat.Rgba32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayAlpha32)] PixelFormat format,
    [Values(TileFormat.Png, TileFormat.WebP)] TileFormat tiles, [Values(1, 256, 257)] int width, [Values(1, 31)] int height, [Values] bool hasPlace
  ) {
    var image = _Picture(format, width, height, hasPlace ? [.. _MapPlace, .. _TablePlace] : []);

    var map = MbTilesFile.ToRawImage(MbTilesFile.FromBytes(MbTilesFile.ToBytes(MbTilesFile.FromRawImage(image, tiles))));
    Assert.That((map.Width, map.Height), Is.EqualTo((width, height)));
    Assert.That(map.PixelData, Is.EqualTo(image.ToRgba32()));

    var set = GeoPackageFile.ToRawImage(GeoPackageFile.FromBytes(GeoPackageFile.ToBytes(GeoPackageFile.FromRawImage(image, tiles))));
    Assert.That((set.Width, set.Height), Is.EqualTo((width, height)));
    if (tiles == TileFormat.Png && format is PixelFormat.Gray16 or PixelFormat.GrayAlpha32 && tiles == TileFormat.Png && !(format == PixelFormat.GrayAlpha32 && width * height == 1))
      Assert.That(set.PixelData, Is.EqualTo(image.PixelData));
    else
      Assert.That(set.ToRgba32(), Is.EqualTo(image.ToRgba32()));
  }

  [Test]
  public void JpegTiles_AreNearThePicture() {
    var image = _Picture(PixelFormat.Gray8, 256, 256);
    foreach (var shown in new[] { MbTilesFile.ToRawImage(MbTilesFile.FromRawImage(image, TileFormat.Jpeg)), GeoPackageFile.ToRawImage(GeoPackageFile.FromRawImage(image, TileFormat.Jpeg)) })
      Assert.That(shown.PixelData.Zip(image.ToRgba32(), static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(8));
    Assert.That(MbTilesFile.FromRawImage(image, TileFormat.Jpeg).Metadata["format"], Is.EqualTo("jpg"));
  }

  [Test]
  public void APicture_KeepsItsPlace() {
    var map = MbTilesFile.FromRawImage(_Picture(PixelFormat.Rgb24, 300, 40, _MapPlace));
    var level = map.Levels.Single();
    Assert.That((level.Zoom, level.Left, level.Top, level.Width, level.Height), Is.EqualTo((9, 70100L, 45001L, 300L, 40L)));
    Assert.That(map.Metadata["name"], Is.EqualTo("Höhen"));
    Assert.That(map.Metadata["attribution"], Is.EqualTo("nobody"));

    var set = GeoPackageFile.FromRawImage(_Picture(PixelFormat.Rgb24, 300, 40, _TablePlace));
    var table = set.Tables.Single();
    Assert.That((table.Name, table.Identifier, table.Description, table.MinimumX, table.MaximumY, table.PixelSizes[0], table.ReferenceSystem.Id),
      Is.EqualTo(("my \"own\" table", "Name", "Words", 500000.5, 5000000.25, (12.5, 25d), 0)));
  }

  [TestCase("MBTiles.zoom", "99")]
  [TestCase("MBTiles.left", "-1")]
  [TestCase("MBTiles.top", "1e300")]
  [TestCase("MBTiles.tilesize", "3")]
  [TestCase("GeoPackage.table", "gpkg_contents")]
  [TestCase("GeoPackage.minx", "1e300")]
  [TestCase("GeoPackage.pixelwidth", "0")]
  [TestCase("GeoPackage.srs", "nan")]
  public void APlaceThatCannotBe_IsLeftAside(string name, string text) {
    var image = _Picture(PixelFormat.Rgb24, 30, 20, [.. _MapPlace.Concat(_TablePlace).Where(e => e.Item1 != name), (name, text)]);
    Assert.That(MbTilesFile.ToRawImage(MbTilesFile.FromRawImage(image)).PixelData, Is.EqualTo(image.ToRgba32()));
    Assert.That(GeoPackageFile.ToRawImage(GeoPackageFile.FromRawImage(image)).PixelData, Is.EqualTo(image.ToRgba32()));
  }

  [Test]
  public void Values_ComeBackAsNumbers() {
    var values = _Values(270, 20);
    var file = GeoPackageFile.FromBytes(GeoPackageFile.ToBytes(GeoPackageFile.FromValues(270, 20, values)));
    Assert.That(GeoPackageFile.GetValues(file.Tables[0], 0, 0, 0, 270, 20).Select(static v => (float)v), Is.EqualTo(values));
    Assert.That(() => GeoPackageFile.FromValues(2, 1, [1f, float.MinValue]), Throws.ArgumentException);
    Assert.That(() => GeoPackageFile.FromValues(2, 2, [1f]), Throws.ArgumentException);
  }

  [Test]
  public void EverySampleUsed_LeavesNoneForTransparentPixels() {
    var data = new byte[65537 * 4];
    for (var i = 0; i < 65536; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(i * 4), (uint)i << 16 | 0xFFFF);
    var image = new RawImage { Width = 65537, Height = 1, Format = PixelFormat.GrayAlpha32, PixelData = data };
    var file = GeoPackageFile.FromRawImage(image);
    Assert.That(file.Tables[0].IsCoverage, Is.False);
    Assert.That(GeoPackageFile.ToRawImage(file).PixelData, Is.EqualTo(image.ToRgba32()));
  }

  #endregion

  #region made by hand

  private static byte[] _Tile(byte value, int size = 2, PixelFormat format = PixelFormat.Gray8) {
    var data = new byte[size * size * RawImage.BitsPerPixel(format) / 8];
    data.AsSpan().Fill(value);
    return PngWriter.ToBytes(PngFile.FromRawImage(new RawImage { Width = size, Height = size, Format = format, PixelData = data }));
  }

  private static byte[] _Map(string? bounds, params (long Zoom, long Column, long Row, byte[]? Data)[] tiles) {
    var writer = new SqliteWriter();
    writer.AddTable("CREATE TABLE metadata (name TEXT, value TEXT)");
    writer.AddTable("CREATE TABLE tiles (zoom_level INTEGER, tile_column INTEGER, tile_row INTEGER, tile_data BLOB)");
    if (bounds != null)
      writer.AddRow("metadata", ("name", "bounds"), ("value", bounds));
    foreach (var (zoom, column, row, data) in tiles)
      writer.AddRow("tiles", ("zoom_level", zoom), ("tile_column", column), ("tile_row", row), ("tile_data", data));
    return writer.ToBytes();
  }

  [Test]
  public void Rows_CountFromBelow_AndMissingTilesAreTransparent() {
    var image = MbTilesFile.ToRawImage(MbTilesFile.FromBytes(_Map(null, (1, 0, 0, _Tile(10)), (1, 1, 1, _Tile(20)), (1, 0, 1, null), (1, 1, 0, []), (1, 2, 0, _Tile(30)))));
    Assert.That((image.Width, image.Height), Is.EqualTo((4, 4)));
    Assert.That(Enumerable.Range(0, 16).Select(i => image.PixelData[i * 4]), Is.EqualTo(new byte[] { 0, 0, 20, 20, 0, 0, 20, 20, 10, 10, 0, 0, 10, 10, 0, 0 }));
    Assert.That(Enumerable.Range(0, 16).Select(i => image.PixelData[i * 4 + 3]), Is.EqualTo(new byte[] { 0, 0, 255, 255, 0, 0, 255, 255, 255, 255, 0, 0, 255, 255, 0, 0 }));
  }

  [TestCase("0,0,180,85.0511287798066", 2, 0, 2, 2)]
  [TestCase("0,0,90,85.0511287798066", 2, 0, 1, 2)]
  [TestCase("-180,-85,180,91", 0, 0, 4, 4)]
  [TestCase("10,10,5,20", 0, 0, 4, 4)]
  [TestCase("here", 0, 0, 4, 4)]
  public void StatedBounds_CutThePicture(string bounds, int left, int top, int width, int height) {
    var level = MbTilesFile.FromBytes(_Map(bounds, (1, 0, 0, _Tile(1)), (1, 1, 0, _Tile(2)), (1, 0, 1, _Tile(3)), (1, 1, 1, _Tile(4)))).Levels.Single();
    Assert.That((level.Left, level.Top, level.Width, level.Height), Is.EqualTo(((long)left, (long)top, (long)width, (long)height)));
  }

  [Test]
  public void BoundsWithFewTiles_AreKept_UnlessTheyAreTheWholeWorldOfAFineLevel() {
    var level = MbTilesFile.FromBytes(_Map("-180,-85.0511,180,85.0511", (3, 2, 3, _Tile(1)))).Levels.Single();
    Assert.That((level.Left, level.Width, level.IsPicture), Is.EqualTo((0L, 16L, true)));
    level = MbTilesFile.FromBytes(_Map("-180,-85.0511,180,85.0511", (20, 2, 3, _Tile(1)))).Levels.Single();
    Assert.That((level.Left, level.Width, level.IsPicture), Is.EqualTo((4L, 2L, true)));
  }

  [Test]
  public void TilesFarApart_AreNoPicture_ButCanBeDrawn() {
    const long LAST = (1 << 24) - 1;
    var map = MbTilesFile.FromBytes(_Map(null, (24, 0, LAST, _Tile(1, 256)), (24, LAST, 0, _Tile(2, 256)), (0, 0, 0, _Tile(3, 256))));
    Assert.That(map.Pictures.Single().Zoom, Is.Zero);
    var corner = map.Draw(map.Levels[0], (LAST + 1) * 256 - 1, (LAST + 1) * 256 - 1, 1, 1);
    Assert.That(corner.PixelData, Is.EqualTo(new byte[] { 2, 2, 2, 255 }));
    Assert.That(() => MbTilesFile.FromBytes(_Map(null, (24, 0, LAST, _Tile(1, 256)), (24, LAST, 0, _Tile(2, 256)))), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  public void MapsThatAreNoPictures_AreRefused() {
    Assert.That(() => MbTilesFile.FromBytes(_Map(null)), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => MbTilesFile.FromBytes(_Map(null, (0, 0, 0, [0x1F, 0x8B, 8, 0, 0, 0, 0, 0]))), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => MbTilesFile.FromBytes(_Fixture("made-colours.gpkg")), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => GeoPackageFile.FromBytes(_Fixture("gdal-byte.mbtiles")), Throws.TypeOf<InvalidDataException>());
    var other = MbTilesFile.FromBytes(_Map(null, (1, 0, 0, _Tile(1)), (1, 1, 0, _Tile(1, 3))));
    Assert.That(() => MbTilesFile.ToRawImage(other), Throws.TypeOf<InvalidDataException>().With.Message.Contains("3 by 3"));
    var data = _Fixture("made-int16.gpkg");
    foreach (var length in new[] { 0, 15, 99, 100, 4096, 12288 })
      Assert.That(() => GeoPackageFile.ToRawImage(GeoPackageFile.FromBytes(data[..length])), Throws.TypeOf<InvalidDataException>(), length.ToString(CultureInfo.InvariantCulture));
  }

  private static byte[] _Package(long boundsSystem, double maximumX, string? datatype = null, double scale = 1, double offset = 0, double? gap = null, double tileScale = 1, double tileOffset = 0, byte[]? tile = null) {
    var writer = new SqliteWriter { ApplicationId = 0x47504B47, UserVersion = 10200 };
    GeoPackageSchema.AddTables(writer, "t", datatype != null, datatype != null);
    GeoPackageSchema.AddReferenceSystems(writer, TileReferenceSystem.Undefined, datatype != null);
    writer.AddRow("gpkg_contents", ("table_name", "t"), ("data_type", datatype != null ? "2d-gridded-coverage" : "tiles"), ("identifier", "t"), ("last_change", ""),
      ("min_x", 0d), ("min_y", 0d), ("max_x", maximumX), ("max_y", 20d), ("srs_id", boundsSystem));
    writer.AddRow("gpkg_tile_matrix_set", ("table_name", "t"), ("srs_id", -1L), ("min_x", 0d), ("min_y", 0d), ("max_x", 40d), ("max_y", 20d));
    writer.AddRow("gpkg_tile_matrix", ("table_name", "t"), ("zoom_level", 3L), ("matrix_width", 2L), ("matrix_height", 1L), ("tile_width", 2L), ("tile_height", 2L), ("pixel_x_size", 10d), ("pixel_y_size", 10d));
    writer.AddRow("t", ("zoom_level", 3L), ("tile_column", 0L), ("tile_row", 0L), ("tile_data", tile ?? _Tile(1)));
    writer.AddRow("t", ("zoom_level", 3L), ("tile_column", 1L), ("tile_row", 0L), ("tile_data", tile ?? _Tile(2)));
    writer.AddRow("t", ("zoom_level", 3L), ("tile_column", 2L), ("tile_row", 0L), ("tile_data", tile ?? _Tile(3)));
    if (datatype != null) {
      writer.AddRow(GeoPackageSchema.CoverageAncillary, ("tile_matrix_set_name", "t"), ("datatype", datatype), ("scale", scale), ("offset", offset), ("data_null", gap));
      writer.AddRow(GeoPackageSchema.TileAncillary, ("tpudt_name", "t"), ("tpudt_id", 2L), ("scale", tileScale), ("offset", tileOffset));
    }

    return writer.ToBytes();
  }

  [TestCase(-1, 30, 3)]
  [TestCase(4326, 30, 4)]
  [TestCase(-1, 40, 4)]
  public void Bounds_CountOnlyInTheCoordinateSystemOfTheTiles(long system, double maximumX, int width)
    => Assert.That(GeoPackageFile.ToRawImage(GeoPackageFile.FromBytes(_Package(system, maximumX))).Width, Is.EqualTo(width));

  [Test]
  public void Coverages_AreScaledTwice() {
    var file = GeoPackageFile.FromBytes(_Package(-1, 40, "integer", 0.5, -10, 7, 3, 1, _Tile(1, format: PixelFormat.Gray16)));
    var values = GeoPackageFile.GetValues(file.Tables[0], 0, 0, 0, 4, 1);
    Assert.That(values, Is.EqualTo(new[] { 257 * 0.5 - 10, 257 * 0.5 - 10, (257 * 3 + 1) * 0.5 - 10, (257 * 3 + 1) * 0.5 - 10 }));

    // The values are no samples any more, so the picture spreads them over all shades.
    var image = GeoPackageFile.ToRawImage(file);
    Assert.That(Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadUInt16BigEndian(image.PixelData.AsSpan(i * RawImage.BitsPerPixel(image.Format) / 8))), Is.EqualTo(new ushort[] { 0, 0, 65535, 65535 }));
  }

  [Test]
  public void TheSampleWithoutData_IsTransparent() {
    var file = GeoPackageFile.FromBytes(_Package(-1, 40, "integer", 0.5, -10, 257, tile: _Tile(1, format: PixelFormat.Gray16)));
    Assert.That(GeoPackageFile.GetValues(file.Tables[0], 0, 0, 0, 4, 2), Is.All.NaN);
    Assert.That(GeoPackageFile.ToRawImage(file).PixelData, Is.All.Zero);
  }

  [Test]
  public void CoveragesThatSayNothingClear_AreRefused() {
    Assert.That(() => GeoPackageFile.FromBytes(_Package(-1, 40, "complex")), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => GeoPackageFile.FromBytes(_Package(-1, 40, "integer", 0)), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => GeoPackageFile.ToRawImage(GeoPackageFile.FromBytes(_Package(-1, 40, "float"))), Throws.TypeOf<InvalidDataException>());
    var map = GeoPackageFile.FromBytes(_Package(-1, 40));
    Assert.That(() => GeoPackageFile.GetValues(map.Tables[0], 0, 0, 0, 1, 1), Throws.ArgumentException);
  }

  #endregion
}
