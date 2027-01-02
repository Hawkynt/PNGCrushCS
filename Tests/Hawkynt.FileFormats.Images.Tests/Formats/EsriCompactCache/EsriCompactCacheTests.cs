using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Png;
using FileFormat.TileSet;

namespace FileFormat.EsriCompactCache.Tests;

[TestFixture]
[Category("Unit")]
public sealed class EsriCompactCacheTests {

  private static readonly string _Folder = Path.Combine(AppContext.BaseDirectory, "EsriCompactCacheFixtures");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_Folder, name));

  private static EsriCompactCacheFile _Open(string name)
    => name == "osgearth-L00.bundle" ? EsriCompactCacheFile.FromParts(_Fixture(name), _Fixture("osgearth-L00.bundlx")) : EsriCompactCacheFile.FromBytes(_Fixture(name));

  private DirectoryInfo _scratch = null!;

  [SetUp]
  public void CreateScratch() => this._scratch = Directory.CreateTempSubdirectory("cache");

  [TearDown]
  public void DeleteScratch() => this._scratch.Delete(true);

  private FileInfo _Put(string name, byte[] data) {
    var file = new FileInfo(Path.Combine(this._scratch.FullName, name));
    file.Directory!.Create();
    File.WriteAllBytes(file.FullName, data);
    return file;
  }

  #region files of others

  public static IEnumerable<TestCaseData> WhatGdalReads()
    => File.ReadLines(Path.Combine(_Folder, "expected.tsv")).Select(static l => l.Split('\t'))
      .Select(static c => new TestCaseData(c[0], int.Parse(c[1]), int.Parse(c[2]), int.Parse(c[3]), int.Parse(c[4]), int.Parse(c[5]), c[6]).SetName($"Reads_{c[0]}_level{c[1]}_AsGdalDoes"));

  [TestCaseSource(nameof(WhatGdalReads))]
  public void EveryLevel_ReadsAsGdalDoes(string name, int number, int left, int top, int width, int height, string hash) {
    var file = _Open(name);
    var pixels = file.Draw(file.Levels.Single(l => l.Zoom == number), left, top, width, height).PixelData;
    for (var i = 0; i < pixels.Length; i += 4)
      if (pixels[i + 3] == 0)
        pixels.AsSpan(i, 4).Clear();

    Assert.That(Convert.ToHexStringLower(SHA256.HashData(pixels)), Is.EqualTo(hash));
  }

  [Test]
  public void TilesWithTheirSizeOverTheirFirstBytes_AreRestored() {
    // Levels 0 and 1 of Esri's sample are so; GDAL fails at them.
    var file = EsriCompactCacheFile.FromBytes(_Fixture("esri-usa.tpkx"));
    Assert.That(file.Levels.Select(static l => (l.Zoom, l.Width, l.Height)), Is.EqualTo(new[] { (2, 317L, 241L), (1, 159L, 121L), (0, 80L, 61L) }));
    Assert.That(EsriCompactCacheFile.ImageCount(file), Is.EqualTo(3));

    // Half the size of the next level, they show the same land: most places with a colour have one there as well.
    for (var i = 1; i < 3; ++i) {
      var (coarse, fine) = (EsriCompactCacheFile.ToRawImage(file, i), EsriCompactCacheFile.ToRawImage(file, i - 1));
      var (same, all) = (0, 0);
      for (var y = 1; y < coarse.Height - 1; ++y)
        for (var x = 1; x < coarse.Width - 1; ++x)
          if (2 * y < fine.Height && 2 * x < fine.Width) {
            ++all;
            if (coarse.PixelData[(y * coarse.Width + x) * 4 + 3] > 0 == fine.PixelData[(2 * y * fine.Width + 2 * x) * 4 + 3] > 0)
              ++same;
          }

      Assert.That(same, Is.GreaterThan(all * 8 / 10), i.ToString(CultureInfo.InvariantCulture));
    }
  }

  [Test]
  public void ThePackageOfEsri_TellsItsScheme() {
    var scheme = EsriCompactCacheFile.FromBytes(_Fixture("esri-usa.tpkx")).Scheme!;
    Assert.That((scheme.Name, scheme.Wkid, scheme.LatestWkid, scheme.TileFormat, scheme.Dpi, scheme.Levels.Count), Is.EqualTo(("Usa", 102100, 3857, "PNG", 96d, 24)));
    Assert.That((scheme.OriginX, scheme.OriginY, scheme.Levels[2].Resolution), Is.EqualTo((-20037508.342787001, 20037508.342787001, 39135.7584820001)));
  }

  [Test]
  public void AFileThatWasRead_IsWrittenAsItWas() {
    var data = _Fixture("esri-usa.tpkx");
    Assert.That(EsriCompactCacheFile.ToBytes(EsriCompactCacheFile.FromBytes(data)), Is.EqualTo(data));
  }

  private FileInfo _PutOsgearth() {
    this._Put("_alllayers/L00/R0000C0000.bundle", _Fixture("osgearth-L00.bundle"));
    this._Put("_alllayers/L00/R0000C0000.bundlx", _Fixture("osgearth-L00.bundlx"));
    this._Put("conf.cdi", _Fixture("osgearth-conf.cdi"));
    return this._Put("conf.xml", _Fixture("osgearth-conf.xml"));
  }

  [Test]
  public void AFolder_OpensByItsConfXml_AndABundleByEitherOfItsFiles() {
    var conf = this._PutOsgearth();
    var cache = EsriCompactCacheFile.FromFile(conf);
    var level = cache.Levels.Single();
    Assert.That((level.Zoom, level.Width, level.Height, level.TileCount, cache.TileFormat), Is.EqualTo((0, 256L, 322L, 2, "JPEG")));
    Assert.That((cache.Scheme!.TileFormat, cache.Scheme.Wkid), Is.EqualTo(("JPEG", 102100)));
    var picture = EsriCompactCacheFile.ToRawImage(cache);

    foreach (var name in new[] { "R0000C0000.bundle", "R0000C0000.bundlx" }) {
      var bundle = EsriCompactCacheFile.FromFile(new(Path.Combine(this._scratch.FullName, "_alllayers", "L00", name)));
      var shown = EsriCompactCacheFile.ToRawImage(bundle);
      Assert.That((shown.Width, shown.Height), Is.EqualTo((256, 512)));
      Assert.That(shown.PixelData[..picture.PixelData.Length], Is.EqualTo(picture.PixelData));
    }

    File.Delete(Path.Combine(this._scratch.FullName, "_alllayers", "L00", "R0000C0000.bundlx"));
    Assert.That(() => EsriCompactCacheFile.FromFile(new(Path.Combine(this._scratch.FullName, "_alllayers", "L00", "R0000C0000.bundle"))), Throws.TypeOf<FileNotFoundException>());
    Assert.That(() => EsriCompactCacheFile.FromFile(conf), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  public void ACacheOfManyFiles_IsWrittenAsAPackage_WithItsTilesAsTheyAre() {
    var cache = EsriCompactCacheFile.FromFile(this._PutOsgearth());
    var package = EsriCompactCacheFile.FromBytes(EsriCompactCacheFile.ToBytes(cache));
    Assert.That((package.Levels[0].Width, package.Levels[0].Height, package.TileFormat), Is.EqualTo((256L, 322L, "JPEG")));
    Assert.That(package.Scheme!.Extent, Is.EqualTo(cache.Scheme!.Extent));
    Assert.That(EsriCompactCacheFile.ToRawImage(package).PixelData, Is.EqualTo(EsriCompactCacheFile.ToRawImage(cache).PixelData));

    var alone = _Open("osgearth-L00.bundle");
    Assert.That(EsriCompactCacheFile.ToRawImage(EsriCompactCacheFile.FromBytes(EsriCompactCacheFile.ToBytes(alone))).PixelData, Is.EqualTo(EsriCompactCacheFile.ToRawImage(alone).PixelData));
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
      if (format == PixelFormat.Rgba32)
        data[i * 4 + 3] = (x + y) % 7 == 0 ? (byte)99 : (byte)255;
    }

    return new() { Width = width, Height = height, Format = format, PixelData = data, Metadata = new() { TextEntries = [.. entries.Select(static e => new TextMetadataEntry("EsriCompactCache." + e.Name, e.Text))] } };
  }

  private static readonly (string, string)[] _Place = [
    ("level", "3"), ("left", "130"), ("top", "70"), ("tilesize", "128"), ("resolution", "0.25"), ("scale", "1000000"), ("originx", "-180"), ("originy", "90"), ("wkid", "4326"), ("latestwkid", "4326"),
    ("dpi", "72"), ("name", "Höhen \"A\""), ("description", "Words")
  ];

  private static EsriCompactCacheFile _Write(string name) => EsriCompactCacheFile.FromRawImage(name == "written-rgb.tpkx" ? _Picture(PixelFormat.Rgb24, 300, 40) : _Picture(PixelFormat.Rgba32, 40, 200, _Place));

  [TestCase("written-rgb.tpkx")]
  [TestCase("written-placed.tpkx")]
  public void TheWriter_StillWritesWhatGdalHasRead(string name) {
    var file = _Write(name);
    if (Environment.GetEnvironmentVariable("UPDATE_COMPACT_CACHE_FIXTURES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), EsriCompactCacheFile.ToBytes(file));
      return;
    }

    // Each release of .NET packs PNG data in its own way, so the files are the same only but for the tiles.
    var expected = EsriCompactCacheFile.FromBytes(_Fixture(name));
    Assert.That(file.Scheme! with { Levels = [] }, Is.EqualTo(expected.Scheme! with { Levels = [] }));
    Assert.That(file.Scheme!.Levels, Is.EqualTo(expected.Scheme!.Levels));
    Assert.That(EsriCompactCacheFile.ToRawImage(file).PixelData, Is.EqualTo(EsriCompactCacheFile.ToRawImage(expected).PixelData));
  }

  [Test]
  public void Pictures_ComeBack([Values(PixelFormat.Rgba32, PixelFormat.Rgb24, PixelFormat.Gray8)] PixelFormat format, [Values(1, 256, 257)] int width, [Values(1, 31)] int height, [Values] bool hasPlace) {
    var image = _Picture(format, width, height, hasPlace ? _Place : []);
    var data = EsriCompactCacheFile.ToBytes(EsriCompactCacheFile.FromRawImage(image));
    var shown = EsriCompactCacheFile.ToRawImage(EsriCompactCacheFile.FromBytes(data));
    Assert.That((shown.Width, shown.Height), Is.EqualTo((width, height)));
    Assert.That(shown.PixelData, Is.EqualTo(image.ToRgba32()));
    Assert.That(EsriCompactCacheFile.ToBytes(EsriCompactCacheFile.FromRawImage(shown)), Is.EqualTo(data));

    var info = EsriCompactCacheFile.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height, info.BitsPerPixel, info.Compression), Is.EqualTo((width, height, 32, "PNG")));
  }

  [Test]
  public void JpegTiles_AreNearThePicture_AndNotUsedWhereSomethingIsTransparent() {
    var image = _Picture(PixelFormat.Gray8, 256, 256);
    var file = EsriCompactCacheFile.FromRawImage(image, TileFormat.Jpeg);
    Assert.That((file.TileFormat, file.Scheme!.TileFormat), Is.EqualTo(("JPEG", "JPEG")));
    Assert.That(EsriCompactCacheFile.ToRawImage(file).PixelData.Zip(image.ToRgba32(), static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(8));

    file = EsriCompactCacheFile.FromRawImage(_Picture(PixelFormat.Gray8, 255, 256), TileFormat.Jpeg);
    Assert.That((file.TileFormat, file.Scheme!.TileFormat), Is.EqualTo(("PNG", "MIXED")));
    Assert.That(() => EsriCompactCacheFile.FromRawImage(image, TileFormat.WebP), Throws.InstanceOf<ArgumentException>());
  }

  [Test]
  public void APicture_KeepsItsPlace() {
    var file = _Write("written-placed.tpkx");
    var level = file.Levels.Single();
    Assert.That((level.Zoom, level.Left, level.Top, level.Width, level.Height, level.TileWidth), Is.EqualTo((3, 130L, 70L, 40L, 200L, 128)));
    Assert.That((file.Scheme!.Name, file.Scheme.Description, file.Scheme.Wkid, file.Scheme.Dpi), Is.EqualTo(("Höhen \"A\"", "Words", 4326, 72d)));
    Assert.That(file.Scheme.Extent, Is.EqualTo(new CompactCacheExtent(-180 + 130 * 0.25, 90 - 270 * 0.25, -180 + 170 * 0.25, 90 - 70 * 0.25)));
  }

  [TestCase("level", "99")]
  [TestCase("left", "-1")]
  [TestCase("top", "1e300")]
  [TestCase("tilesize", "3")]
  [TestCase("resolution", "0")]
  [TestCase("originx", "nan")]
  public void APlaceThatCannotBe_IsLeftAside(string name, string text) {
    var image = _Picture(PixelFormat.Rgb24, 30, 20, [.. _Place.Where(e => e.Item1 != name), (name, text)]);
    var file = EsriCompactCacheFile.FromRawImage(image);
    Assert.That(file.Scheme!.Wkid, Is.EqualTo(102100));
    Assert.That(EsriCompactCacheFile.ToRawImage(file).PixelData, Is.EqualTo(image.ToRgba32()));
  }

  [Test]
  public void TheBundle_IsThatOfTheDescription() {
    using var archive = new ZipArchive(new MemoryStream(EsriCompactCacheFile.ToBytes(_Write("written-placed.tpkx"))));
    Assert.That(archive.Entries.Select(static e => e.FullName), Is.EqualTo(new[] { "iteminfo.json", "root.json", "tile/L03/R0000C0000.bundle" }));
    Assert.That(archive.Entries.Select(static e => e.CompressedLength), Is.EqualTo(archive.Entries.Select(static e => e.Length)), "nothing is packed");
    using var stream = archive.Entries[2].Open();
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    var bundle = copy.ToArray();
    uint At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bundle.AsSpan(offset));
    Assert.That(Enumerable.Range(0, 16).Where(static i => i is not (2 or 6)).Select(i => At(i * 4)), Is.EqualTo(new uint[] { 3, 16384, 5, 0, 0, 0, 40, 0, 131092, 3, 16, 16384, 5, 131072 }));
    Assert.That(At(24), Is.EqualTo(bundle.Length));

    // The picture lies in the columns 1, rows 0 to 2. The entry of a tile is that of its row, then of its column.
    var entry = BinaryPrimitives.ReadUInt64LittleEndian(bundle.AsSpan(64 + 8 * (128 * 2 + 1)));
    Assert.That(At((int)(entry & 0xFF_FFFF_FFFF) - 4), Is.EqualTo((uint)(entry >> 40)));
    Assert.That(Enumerable.Range(0, 16384).Where(i => BinaryPrimitives.ReadUInt64LittleEndian(bundle.AsSpan(64 + 8 * i)) != 0), Is.EqualTo(new[] { 1, 129, 257 }));
  }

  #endregion

  #region made by hand

  private static byte[] _Tile(byte value, int size = 2) {
    var data = new byte[size * size];
    data.AsSpan().Fill(value);
    return PngWriter.ToBytes(PngFile.FromRawImage(new RawImage { Width = size, Height = size, Format = PixelFormat.Gray8, PixelData = data }));
  }

  private static byte[] _Text(string text) => Encoding.UTF8.GetBytes(text);

  private static byte[] _Conf(string storage, int size = 2, int packet = 128, string origin = "<X>0</X><Y>100</Y>") => _Text($"""
    <?xml version="1.0" encoding="utf-8"?>
    <CacheInfo xmlns:typens="http://www.esri.com/schemas/ArcGIS/10.1">
      <TileCacheInfo><SpatialReference><WKID>32633</WKID></SpatialReference><TileOrigin>{origin}</TileOrigin><TileCols>{size}</TileCols><TileRows>{size}</TileRows>
        <LODInfos><LODInfo><LevelID>0</LevelID><Scale>20</Scale><Resolution>2</Resolution></LODInfo><LODInfo><LevelID>1</LevelID><Scale>10</Scale><Resolution>1</Resolution></LODInfo></LODInfos></TileCacheInfo>
      <TileImageInfo><CacheTileFormat>PNG</CacheTileFormat></TileImageInfo>
      <CacheStorageInfo><StorageFormat>{storage}</StorageFormat><PacketSize>{packet}</PacketSize></CacheStorageInfo>
    </CacheInfo>
    """);

  private static byte[] _Zip(params (string Name, byte[] Data)[] parts) {
    using var result = new MemoryStream();
    using (var archive = new ZipArchive(result, ZipArchiveMode.Create, true))
      foreach (var (name, data) in parts) {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(data);
      }

    return result.ToArray();
  }

  /// <summary>A bundle of version 1, as packages have it: sizes of missing tiles and tiles in the order of the index.</summary>
  private static (byte[] Bundle, byte[] Index) _FirstVersion(params (int Column, int Row, byte[] Data)[] tiles) {
    using var bundle = new MemoryStream();
    using var index = new MemoryStream();
    using var writer = new BinaryWriter(bundle);
    foreach (var number in new[] { 3, 16384, 0, 5, 0, 0, 0, 0, 40, 0, 16, 0, 127, 0, 127 })
      writer.Write(number);
    foreach (var number in new[] { 3, 16, 16384, 5 })
      index.Write(BitConverter.GetBytes(number));
    for (var column = 0; column < 128; ++column)
      for (var row = 0; row < 128; ++row) {
        index.Write(BitConverter.GetBytes(bundle.Position).AsSpan(0, 5));
        var data = tiles.FirstOrDefault(t => t.Column == column && t.Row == row).Data ?? [];
        writer.Write(data.Length);
        writer.Write(data);
      }

    index.Write(new byte[16]);
    return (bundle.ToArray(), index.ToArray());
  }

  private static byte[] _Shades(RawImage image) => [.. Enumerable.Range(0, image.Width * image.Height).Select(i => image.PixelData[i * 4 + 3] == 0 ? (byte)0 : image.PixelData[i * 4])];

  [Test]
  public void AnOlderPackage_HasItsIndexDownTheColumns() {
    var (bundle, index) = _FirstVersion((0, 1, _Tile(10)), (1, 0, _Tile(20)));
    var data = _Zip(("esriinfo/item.pkinfo", [1]), ("v101/Map/conf.xml", _Conf("esriMapCacheStorageModeCompact")), ("v101/Map/_alllayers/L01/R0000C0080.bundle", bundle), ("v101/Map/_alllayers/L01/R0000C0080.bundlx", index));
    var file = EsriCompactCacheFile.FromBytes(data);
    var image = EsriCompactCacheFile.ToRawImage(file);
    Assert.That((file.Levels[0].Left, image.Width, image.Height), Is.EqualTo((256L, 4, 4)));
    Assert.That(_Shades(image), Is.EqualTo(new byte[] { 0, 0, 20, 20, 0, 0, 20, 20, 10, 10, 0, 0, 10, 10, 0, 0 }));
    Assert.That(EsriCompactCacheFile.ToBytes(file), Is.EqualTo(data));
  }

  [TestCase("1", 0, 2, 4)]
  [TestCase("1.5", 1, 2, 3)]
  [TestCase("-9", 0, 0, 4)]
  public void TheEnvelope_CutsThePicture(string west, int left, int top, int width) {
    // Level 1 has pixels of size 1, and its upper edge is at 100.
    var tiles = new[] { (0, 0, _Tile(1)), (1, 0, _Tile(2)), (0, 1, _Tile(3)), (1, 1, _Tile(4)) };
    var north = west == "-9" ? "120" : "98";
    var envelope = _Text($"<EnvelopeN><XMin>{(west == "1" ? "0" : west)}</XMin><YMin>96</YMin><XMax>4</XMax><YMax>{north}</YMax></EnvelopeN>");
    var level = EsriCompactCacheFile.FromBytes(_Zip(("conf.xml", _Conf("esriMapCacheStorageModeCompactV2")), ("conf.cdi", envelope), ("_alllayers/L01/R0000C0000.bundle", CompactCacheBundle.Write(tiles)))).Levels.Single();
    Assert.That((level.Left, level.Top, level.Width), Is.EqualTo(((long)left, (long)top, (long)width)));
  }

  [Test]
  public void AnEnvelopeInAnotherCoordinateSystem_IsLeftAside() {
    var envelope = _Text("<EnvelopeN><XMin>0</XMin><YMin>99</YMin><XMax>1</XMax><YMax>100</YMax><SpatialReference><WKID>4326</WKID></SpatialReference></EnvelopeN>");
    var file = EsriCompactCacheFile.FromBytes(_Zip(("conf.xml", _Conf("esriMapCacheStorageModeCompactV2")), ("conf.cdi", envelope), ("_alllayers/L01/R0000C0000.bundle", CompactCacheBundle.Write([(0, 0, _Tile(1))]))));
    Assert.That((file.Scheme!.Extent, file.Levels[0].Width), Is.EqualTo(((CompactCacheExtent?)null, 2L)));
  }

  [Test]
  public void AnExplodedCache_HasAFileForEachTile() {
    this._Put("_AllLayers/L00/R00000000/C00000000.png", _Tile(5));
    this._Put("_AllLayers/L01/R0000000a/C00000000.png", _Tile(6));
    this._Put("_AllLayers/L01/R0000000b/C00000001.png", _Tile(7));
    var file = EsriCompactCacheFile.FromFile(this._Put("Conf.xml", _Conf("esriMapCacheStorageModeExploded", packet: 0)));
    Assert.That(file.Levels.Select(static l => (l.Zoom, l.Top, l.TileCount)), Is.EqualTo(new[] { (1, 20L, 2), (0, 0L, 1) }));
    Assert.That(_Shades(EsriCompactCacheFile.ToRawImage(file)), Is.EqualTo(new byte[] { 6, 6, 0, 0, 6, 6, 0, 0, 0, 0, 7, 7, 0, 0, 7, 7 }));
  }

  [Test]
  public void ABundleAlone_IsPlacedByItsName_AndCutIntoBlocksIfItIsTooLarge() {
    var far = this._Put("L07/R0080C0100.bundle", CompactCacheBundle.Write([(3, 2, _Tile(1))]));
    var level = EsriCompactCacheFile.FromFile(far).Levels.Single();
    Assert.That((level.Zoom, level.Left, level.Top), Is.EqualTo((7, (256 + 3) * 2L, (128 + 2) * 2L)));

    // Opposite corners of 128 by 128 tiles of 256 by 256 pixels are 2^30 pixels.
    var wide = EsriCompactCacheFile.FromBytes(CompactCacheBundle.Write([(0, 0, _Tile(1, 256)), (127, 0, _Tile(2, 256)), (127, 127, _Tile(3, 256))]));
    Assert.That(wide.Levels.Select(static l => (l.Left / 256, l.Top / 256, l.Width)), Is.EqualTo(new[] { (0L, 0L, 256L), (127L, 0L, 256L), (127L, 127L, 256L) }));
    Assert.That(EsriCompactCacheFile.ToRawImage(wide, 2).PixelData[0], Is.EqualTo(3));
  }

  [Test]
  public void LevelsTooLargeForAPicture_AreLeftOut() {
    // The scheme has tiles of 256, and the bundles of level 1 are far apart.
    var far = CompactCacheBundle.Write([(0, 0, _Tile(1, 256))]);
    var file = EsriCompactCacheFile.FromBytes(_Zip(
      ("conf.xml", _Conf("esriMapCacheStorageModeCompactV2", 256)), ("_alllayers/L00/R0000C0000.bundle", far), ("_alllayers/L01/R0000C0000.bundle", far), ("_alllayers/L01/R8000C8000.bundle", far)));
    Assert.That(file.Levels.Single().Zoom, Is.Zero);
  }

  [Test]
  public void WhatIsNoPicture_IsRefused() {
    void Refuses(string words, Func<EsriCompactCacheFile> open) => Assert.That(() => EsriCompactCacheFile.ToRawImage(open()), Throws.TypeOf<InvalidDataException>().With.Message.Contains(words), words);

    Func<EsriCompactCacheFile> Cache(byte[] conf, params (int, int, byte[])[] tiles) => () => EsriCompactCacheFile.FromBytes(_Zip(("conf.xml", conf), ("_alllayers/L01/R0000C0000.bundle", CompactCacheBundle.Write(tiles))));

    var conf = _Conf("esriMapCacheStorageModeCompactV2");
    Refuses("elevations in LERC", Cache(conf, (0, 0, _Text("Lerc2 and more"))));
    Refuses("vector tiles", Cache(conf, (0, 0, [0x1F, 0x8B, 8, 0, 0])));
    Refuses("no pictures", Cache(conf, (0, 0, [1, 2, 3])));
    Refuses("no tiles", Cache(conf));
    Refuses("says its tiles are 2 by 2", Cache(conf, (0, 0, _Tile(1, 3))));
    Refuses("one of 3 by 3", Cache(conf, (0, 0, _Tile(1)), (1, 0, _Tile(1, 3))));
    Refuses("bundles of 64", Cache(_Conf("esriMapCacheStorageModeCompactV2", packet: 64), (0, 0, _Tile(1))));
    Refuses("no storage format", Cache(_Conf("other"), (0, 0, _Tile(1))));
    Refuses("no origin", Cache(_Conf("esriMapCacheStorageModeCompactV2", origin: ""), (0, 0, _Tile(1))));
    Refuses("damaged", Cache(_Text("<CacheInfo>"), (0, 0, _Tile(1))));
    Refuses("damaged", Cache(_Text("<!DOCTYPE CacheInfo [<!ENTITY a \"b\">]><CacheInfo/>"), (0, 0, _Tile(1))));
    Refuses("damaged", () => EsriCompactCacheFile.FromBytes(_Zip(("root.json", _Text("{")), ("tile/L00/R0000C0000.bundle", [1]))));
    Refuses("no bundle of tiles", () => EsriCompactCacheFile.FromBytes(_Zip(("conf.xml", conf), ("_alllayers/L01/R0000C0000.bundle", [1]))));
    Refuses("There is no Esri cache", () => EsriCompactCacheFile.FromBytes(_Zip(("readme.txt", [1]))));
    Refuses("only the index", () => EsriCompactCacheFile.FromBytes(_Fixture("osgearth-L00.bundlx")));
    Refuses("opened by name", () => EsriCompactCacheFile.FromBytes(_Fixture("osgearth-L00.bundle")));
    Refuses("no Esri cache", () => EsriCompactCacheFile.FromBytes([]));
    Assert.That(EsriCompactCacheFile.ReadImageInfo([1, 2, 3]), Is.Null);
  }

  [Test]
  public void DamagedBundles_AreRefused() {
    var bundle = CompactCacheBundle.Write([(0, 0, _Tile(1)), (1, 0, _Tile(2))]);
    foreach (var length in new[] { 63, 64, CompactCacheBundle.IndexedLength - 1, CompactCacheBundle.IndexedLength, bundle.Length - 1 })
      Assert.That(() => EsriCompactCacheFile.ToRawImage(EsriCompactCacheFile.FromBytes(bundle[..length])), Throws.TypeOf<InvalidDataException>(), length.ToString(CultureInfo.InvariantCulture));

    // Many tiles of nearly the whole file each would need far more memory than the file has bytes.
    var large = CompactCacheBundle.Write([(0, 0, _Tile(1)), (1, 0, new byte[100000])]);
    for (var i = 1; i < 100; ++i)
      BinaryPrimitives.WriteUInt64LittleEndian(large.AsSpan(64 + 8 * i), 90000UL << 40 | (ulong)CompactCacheBundle.IndexedLength + (ulong)i);
    Assert.That(() => EsriCompactCacheFile.ToRawImage(EsriCompactCacheFile.FromBytes(large)), Throws.TypeOf<InvalidDataException>().With.Message.Contains("upon each other"));

    var (first, index) = _FirstVersion((0, 0, _Tile(1)));
    Assert.That(() => EsriCompactCacheFile.FromParts(first[..1000], index), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => EsriCompactCacheFile.FromParts(first, index[..1000]), Throws.TypeOf<InvalidDataException>());
  }

  #endregion
}
