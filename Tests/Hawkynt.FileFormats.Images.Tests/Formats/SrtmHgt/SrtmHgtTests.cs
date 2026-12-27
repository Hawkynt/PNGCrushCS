using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.SrtmHgt.Tests;

[TestFixture]
public sealed class SrtmHgtTests {

  private const int _SMALL = 1201;
  private const int _LARGE = 3601;

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "SrtmHgtFixtures", name);

  private static string _Sha(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) {
    var data = new byte[width * height * bytesPerPixel];
    for (var i = 0; i < data.Length; ++i)
      data[i] = sample(i);

    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }

  private static T[] _Posts<T>(int width, int height, Func<int, int, T> post) {
    var result = new T[width * height];
    for (var i = 0; i < result.Length; ++i)
      result[i] = post(i % width, i / width);

    return result;
  }

  /// <summary>A small tile of whole heights that repeats the ones given.</summary>
  private static SrtmHgtFile _Tile(params short[] heights) => SrtmHgtFile.Create(_SMALL, _SMALL, _Posts(_SMALL, _SMALL, (x, y) => heights[(x + y * _SMALL) % heights.Length]));

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what GDAL decodes.</summary>
  public sealed record Expected(string Name, string Posts, int Width, int Height, string Type, double[] GeoTransform, string NoData, string Samples) {

    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1], int.Parse(e[2]), int.Parse(e[3]), e[4], e[5..9].Select(static v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray(), e[9], e[10]);
  });

  /// <summary>Tiles this package writes; GDAL has read each under its name.</summary>
  private static readonly Dictionary<string, Func<FileInfo, SrtmHgtFile>> _written = new() {
    ["N10E020.hgt"] = static f => SrtmHgtFile.FromRawImage(_Picture(_SMALL, _SMALL, PixelFormat.Gray8, 1, static i => (byte)(i * 3)), f),
    ["N11E020.hgt"] = static f => SrtmHgtFile.FromRawImage(_Picture(_SMALL, _SMALL, PixelFormat.Gray16, 2, static i => (byte)(i % 2 == 0 ? i / 7 & 127 : i * 37)), f),
    ["N12E020.hgt"] = static f => SrtmHgtFile.FromRawImage(_Picture(_SMALL, _SMALL, PixelFormat.GrayAlpha16, 2, static i => (byte)(i % 2 == 0 ? i * 9 : i % 3 == 0 ? 0 : 255)), f),
    ["S13W120.hgt"] = static _ => SrtmHgtFile.Create(_SMALL, _SMALL, _Posts(_SMALL, _SMALL, static (x, y) => (short)(x * 57 - y * 31)), new(-13, -120)),
    ["N60E020.hgt"] = static f => SrtmHgtFile.FromRawImage(_Picture(1801, _LARGE, PixelFormat.Gray8, 1, static i => (byte)(i / 1801)), f),
    ["N14E020.hgt"] = static f => SrtmHgtFile.FromRawImage(_Picture(_LARGE, _LARGE, PixelFormat.Gray8, 1, static i => (byte)(i / 5)), f),
    ["N15E020.hgt"] = static f => SrtmHgtFile.FromRawImage(_Picture(7201, 7201, PixelFormat.Gray8, 1, static i => (byte)(i / 7201 + i % 7201)), f),
    ["N16E020.hgts"] = static _ => SrtmHgtFile.Create(_Posts(_LARGE, _LARGE, static (x, y) => x % 100 == 99 ? SrtmHgtFile.Void : x / 8f - y / 16f)),
    ["N17E020.swb"] = static f => SrtmHgtFile.FromRawImage(_Picture(_LARGE, _LARGE, PixelFormat.Gray8, 1, static i => (byte)(i / 50000 % 2 * 255)), f),
    ["N17E021.SRTMSWBD.raw.zip"] = static f => SrtmHgtFile.FromRawImage(_Picture(_LARGE, _LARGE, PixelFormat.Gray8, 1, static i => (byte)(i / 70000 % 2 * 255)), f),
    ["N18E020.hgt.gz"] = static f => SrtmHgtFile.FromRawImage(_Picture(_SMALL, _SMALL, PixelFormat.Gray8, 1, static i => (byte)(i / _SMALL)), f),
    ["N19E020.SRTMGL3.hgt.zip"] = static f => SrtmHgtFile.FromRawImage(_Picture(_SMALL, _SMALL, PixelFormat.Gray8, 1, static i => (byte)(i % _SMALL)), f),
  };

  private static string? _PathOf(string name)
    => new[] { _Fixture(name), Path.Combine(Environment.GetEnvironmentVariable("SRTM_CORPUS") ?? "", name) }.FirstOrDefault(File.Exists);

  private static IEnumerable<TestCaseData> Tiles() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenTiles() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(SrtmHgtFile file, Expected expected) {
    Assert.That((file.Width, file.Height), Is.EqualTo((expected.Width, expected.Height)));
    var (type, samples) = file.SampleType switch {
      SrtmHgtSampleType.Byte => ("uint8", _Sha(file.Bytes)),
      SrtmHgtSampleType.Int16 => ("int16", _Sha(MemoryMarshal.AsBytes<short>(file.Elevations))),
      _ => ("float32", _Sha(MemoryMarshal.AsBytes<float>(file.FractionalElevations))),
    };
    Assert.That((type, samples), Is.EqualTo((expected.Type, expected.Samples)));
    Assert.That(type == "uint8" ? "" : SrtmHgtFile.Void.ToString(CultureInfo.InvariantCulture), Is.EqualTo(expected.NoData));

    // GDAL's corner of the picture is that of a pixel around the post, half a post further out.
    var tile = file.Tile!.Value;
    double[] transform = [tile.West - file.LongitudeInterval / 2, file.LongitudeInterval, tile.South + 1 + file.LatitudeInterval / 2, file.LatitudeInterval];
    Assert.That(transform, Is.EqualTo(expected.GeoTransform).Within(1e-9));
  }

  [TestCaseSource(nameof(Tiles))]
  [Category("Unit")]
  public void EveryPostAndThePlace_AgreeWithGdal(Expected expected) {
    if (_PathOf(expected.Name) is not { } path) {
      Assert.Ignore($"SRTM_CORPUS does not point at a folder with {expected.Name}.");
      return;
    }

    var file = SrtmHgtReader.FromFile(new(path));
    _Compare(file, expected);
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.SrtmHgt));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.SrtmHgt));

    // And what is written again is the same posts at the same place.
    var bytes = SrtmHgtWriter.ToBytes(file);
    if (file.Container == SrtmHgtContainer.None)
      Assert.That(_Sha(bytes), Is.EqualTo(expected.Posts));
    var again = SrtmHgtReader.FromBytes(bytes);
    if (file.Container != SrtmHgtContainer.None)
      _Compare(again, expected);
  }

  [TestCaseSource(nameof(WrittenTiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatGdalRead(string name) {
    var written = _written[name](new(name));
    var bytes = SrtmHgtWriter.ToBytes(written);
    if (Environment.GetEnvironmentVariable("UPDATE_SRTM_TILES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore("Written for capture_oracle.py.");
    }

    var expected = _Expected().Single(e => e.Name == name);
    if (written.Container == SrtmHgtContainer.None)
      Assert.That(_Sha(bytes), Is.EqualTo(expected.Posts));
    _Compare(SrtmHgtReader.FromBytes(bytes).At(SrtmHgtTile.FromFileName(name)!.Value), expected);
  }

  // ------------------------------------------------------------------------------------------
  // Names
  // ------------------------------------------------------------------------------------------

  [TestCase("N43W080.hgt", 43, -80)]
  [TestCase("n43w080.SRTMGL1.hgt.zip", 43, -80)]
  [TestCase("S34E018", -34, 18)]
  [TestCase("N00E000.hgt", 0, 0)]
  [Category("Unit")]
  public void ATilesName_SaysWhereItLies(string name, int south, int west)
    => Assert.That(SrtmHgtTile.FromFileName(name), Is.EqualTo(new SrtmHgtTile(south, west)));

  [TestCase("")]
  [TestCase("N43W08")]
  [TestCase("N43W0801.hgt")]
  [TestCase("X43W080.hgt")]
  [TestCase("N43X080.hgt")]
  [TestCase("N4aW080.hgt")]
  [TestCase("N+3W080.hgt")]
  [TestCase("sample.hgt")]
  [Category("Unit")]
  public void OtherNames_SayNothing(string name) => Assert.That(SrtmHgtTile.FromFileName(name), Is.Null);

  [Test]
  [Category("Unit")]
  public void ATile_IsNamedAfterItsCorner() {
    Assert.That(new SrtmHgtTile(43, -80).ToString(), Is.EqualTo("N43W080"));
    Assert.That(new SrtmHgtTile(-1, 6).ToString(), Is.EqualTo("S01E006"));
    Assert.That(new SrtmHgtTile(0, 0).ToString(), Is.EqualTo("N00E000"));
  }

  [Test]
  [Category("Unit")]
  public void TheNameOutside_GoesBeforeTheOneInside() {
    using var folder = new Folder();
    var file = folder.File("S02E003.hgt.gz");
    File.Copy(_Fixture("S01E006.hgt.gz"), file.FullName);
    Assert.That(SrtmHgtReader.FromFile(file).Tile, Is.EqualTo(new SrtmHgtTile(-2, 3)));

    var other = folder.File("shore.hgt.gz");
    File.Copy(_Fixture("S01E006.hgt.gz"), other.FullName);
    Assert.That(SrtmHgtReader.FromFile(other).Tile, Is.EqualTo(new SrtmHgtTile(-1, 6)));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  private static void _Draws(SrtmHgtFile tile, PixelFormat format, params byte[] start) {
    var picture = SrtmHgtFile.ToRawImage(tile);
    Assert.That(picture.Format, Is.EqualTo(format));
    Assert.That(picture.PixelData[..start.Length], Is.EqualTo(start));
  }

  [Test]
  [Category("Unit")]
  public void Heights_AreShownAsTheyAreOrSpread() {
    _Draws(_Tile(0, 1, 255), PixelFormat.Gray8, 0, 1, 255);
    _Draws(_Tile(0, 256, 32767), PixelFormat.Gray16, 0, 0, 1, 0, 127, 255);
    _Draws(_Tile(-100, 0, 100), PixelFormat.Gray16, 0, 0, 128, 0, 255, 255);
    _Draws(_Tile(3, SrtmHgtFile.Void, 5), PixelFormat.GrayAlpha16, 3, 255, 0, 0, 5, 255);
    _Draws(_Tile(SrtmHgtFile.Void), PixelFormat.GrayAlpha16, 0, 0, 0, 0);
    _Draws(_Tile(-7), PixelFormat.Gray16, 0, 0, 0, 0);
  }

  [Test]
  [Category("Unit")]
  public void Fractions_AreSpreadAndWhatIsNoNumberIsAGap() {
    float[] heights = [0.5f, 1.5f, SrtmHgtFile.Void, float.NaN, 1f, float.PositiveInfinity];
    _Draws(SrtmHgtFile.Create(_Posts(_LARGE, _LARGE, (x, y) => heights[(x + y * _LARGE) % 6])), PixelFormat.GrayAlpha32,
      0, 0, 255, 255, 255, 255, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0, 128, 0, 255, 255, 0, 0, 0, 0);
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.GrayAlpha32, 4)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    var alpha = format is PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32;
    var deep = format is PixelFormat.Gray16 or PixelFormat.GrayAlpha32;
    var picture = _Picture(_SMALL, _SMALL, format, bytes, i => alpha && i / bytes % 3 == 1 ? (byte)0
      : alpha && i % bytes >= bytes / 2 ? (byte)255
      : deep && i % 2 == 0 ? (byte)(i * 73 % 127 + 1) : (byte)(i * 73 + 5));
    var back = SrtmHgtFile.ToRawImage(SrtmHgtReader.FromBytes(SrtmHgtWriter.ToBytes(SrtmHgtFile.FromRawImage(picture))));
    Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((_SMALL, _SMALL, format)));
    Assert.That(back.PixelData.AsSpan().SequenceEqual(picture.PixelData), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void SamplesBeyondFifteenBits_AreWrittenWithEight() {
    var file = SrtmHgtFile.FromRawImage(_Picture(_SMALL, _SMALL, PixelFormat.Gray16, 2, static i => (byte)(i / 2 % 3 * 127)));
    Assert.That(file.Elevations[..3], Is.EqualTo(new short[] { 0, 127, 254 }));
  }

  [Test]
  [Category("Unit")]
  public void ATile_SurvivesBeingAPng() {
    using var folder = new Folder();
    var shore = SrtmHgtReader.FromFile(new(_Fixture("S01E006.hgt.gz")));
    var extremes = SrtmHgtFile.Create(_SMALL, _SMALL, _Posts(_SMALL, _SMALL, static (x, y) => (short)Math.Max(-32767, x * 57 - y * 31)), new(5, 6));
    foreach (var tile in new[] { shore, extremes }) {
      var png = FormatRegistry.Write(SrtmHgtFile.ToRawImage(tile), ImageFormat.Png)!;
      var again = SrtmHgtFile.FromRawImage(FormatRegistry.Read(png)!);
      Assert.That(again.Tile, Is.EqualTo(tile.Tile));
      Assert.That(again.Elevations.AsSpan().SequenceEqual(tile.Elevations), Is.True);
    }
  }

  [Test]
  [Category("Unit")]
  public void AFloatingPointPicture_GivesHeightsWithFractions() {
    float[] heights = [0.5f, -3.25f, 8000.125f, float.NaN];
    var picture = new RawImage {
      Width = _LARGE, Height = _LARGE, Format = PixelFormat.GrayF32,
      PixelData = MemoryMarshal.AsBytes<float>(_Posts(_LARGE, _LARGE, (x, y) => heights[(x + y * _LARGE) % 4])).ToArray(),
    };
    var file = SrtmHgtFile.FromRawImage(picture, new FileInfo("N01E002.hgts"));
    Assert.That((file.SampleType, file.Tile), Is.EqualTo((SrtmHgtSampleType.Float32, (SrtmHgtTile?)new SrtmHgtTile(1, 2))));
    Assert.That(file.FractionalElevations[..4], Is.EqualTo(new[] { 0.5f, -3.25f, 8000.125f, SrtmHgtFile.Void }));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Zip(params (string Name, byte[] Data)[] entries) {
    using var stream = new MemoryStream();
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
      foreach (var (name, data) in entries) {
        using var target = archive.CreateEntry(name).Open();
        target.Write(data);
      }

    return stream.ToArray();
  }

  private static byte[] _Changed(string fixture, Action<byte[]> change) {
    var data = File.ReadAllBytes(_Fixture(fixture));
    change(data);
    return data;
  }

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");
    const int size = _SMALL * _SMALL * 2;

    yield return Case("empty", static () => []);
    yield return Case("a post short", static () => new byte[size - 2]);
    yield return Case("a byte long", static () => new byte[size + 1]);
    yield return Case("gzip of no tile", static () => _Changed("S01E006.hgt.gz", static d => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(d.Length - 4), 12345)));
    yield return Case("gzip stating a larger tile", static () => _Changed("S01E006.hgt.gz", static d => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(d.Length - 4), _LARGE * _LARGE * 2)));
    yield return Case("gzip that cannot hold what it states", static () => _Changed("S01E006.hgt.gz", static d => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(d.Length - 4), 7201 * 7201 * 2)));
    yield return Case("gzip damaged inside", static () => _Changed("S01E006.hgt.gz", static d => d.AsSpan(4000, 40).Fill(0xFF)));
    yield return Case("gzip cut off", static () => File.ReadAllBytes(_Fixture("S01E006.hgt.gz"))[..20000]);
    yield return Case("zip cut off", static () => File.ReadAllBytes(_Fixture("N43W080.SRTMGL1.hgt.zip"))[..20000]);
    yield return Case("zip without a tile", static () => _Zip(("readme.txt", new byte[size])));
    yield return Case("zip with an entry of another size", static () => _Zip(("N01E001.hgt", new byte[size - 1])));
    yield return Case("zip with two tiles", static () => _Zip(("N01E001.hgt", new byte[size]), ("N01E002.hgt", new byte[size])));
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenTiles_AreRefused(Func<byte[]> data) {
    var bytes = data();
    Assert.That(() => SrtmHgtReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
    Assert.That(SrtmHgtFile.ReadImageInfo(bytes), Is.Null);

    using var folder = new Folder();
    var file = folder.File("N01E001.hgt");
    File.WriteAllBytes(file.FullName, bytes);
    Assert.That(() => SrtmHgtReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void ShapesThereAreNoTilesOf_AreRefused() {
    Assert.That(() => SrtmHgtFile.FromRawImage(_Picture(64, 64, PixelFormat.Gray8, 1, static _ => 0)), Throws.ArgumentException);
    Assert.That(() => SrtmHgtFile.FromRawImage(_Picture(_SMALL, _SMALL, PixelFormat.Gray8, 1, static _ => 0), new FileInfo("a.swb")), Throws.ArgumentException);
    Assert.That(() => SrtmHgtFile.Create(_SMALL, _SMALL, new short[5]), Throws.ArgumentException);
    Assert.That(() => SrtmHgtFile.Create(new float[5]), Throws.ArgumentException);
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void BarePosts_AreKnownByTheirNumberAndByBeingHeights() {
    static bool? Ask(params short[] heights) => SrtmHgtFile.MatchesSignature(SrtmHgtWriter.ToBytes(_Tile(heights)));
    Assert.That(Ask(-430, SrtmHgtFile.Void, 8849), Is.True);
    Assert.That(Ask(0), Is.Null, "a level surface could be anything");
    Assert.That(Ask(0, 9001), Is.Null);
    Assert.That(Ask(0, -12001), Is.Null);
    Assert.That(SrtmHgtFile.MatchesSignature(SrtmHgtWriter.ToBytes(_Tile(1, 2)).AsSpan(0, 64)), Is.Null);
    Assert.That(SrtmHgtFile.MatchesSignature("PK\x03\x04"u8), Is.Null);
    Assert.That(SrtmHgtFile.MatchesSignature(_Zip(("N01E001.txt", new byte[4]))), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ArchivesAreKnownByTheStartOfTheFile() {
    foreach (var name in new[] { "N43W080.SRTMGL1.hgt.zip", "N43W080.SRTMSWBD.raw.zip", "S01E006.hgt.gz" })
      Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Fixture(name)).AsSpan(0, 64)), Is.EqualTo(ImageFormat.SrtmHgt), name);
  }

  /// <summary>Whatever a tile's first posts look like, its name still makes it a tile.</summary>
  [Test]
  [Category("Unit")]
  public void LevelTiles_AreDetectedByName() {
    using var folder = new Folder();
    foreach (var height in new short[] { 0, 1, 7, 257, -1, -3000, 8000, SrtmHgtFile.Void }) {
      var file = folder.File("N01E001.hgt");
      File.WriteAllBytes(file.FullName, SrtmHgtWriter.ToBytes(_Tile(height)));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.SrtmHgt), height.ToString(CultureInfo.InvariantCulture));
      var picture = FormatRegistry.Read(file)!;
      Assert.That((picture.Width, picture.Height), Is.EqualTo((_SMALL, _SMALL)), height.ToString(CultureInfo.InvariantCulture));
    }
  }

  /// <summary>Starts of rows in real tiles that are the magic of something else.</summary>
  [TestCase("SGI", 474, 474, 474, 475)]
  [TestCase("TrueType", 1, 0, 0, 0)]
  [TestCase("GEM", -1, 1, 3, 3)]
  [TestCase("CGM", 36, 35, 35, 35)]
  [TestCase("JPEG", -40, -40, -39, -39)]
  [TestCase("WSQ", -96, -95, -95, -95)]
  [TestCase("zip", 0x504B, 0x0304, 0, 0)]
  [TestCase("gzip", 0x1F8B, 0x0800, 0, 0)]
  [Category("Unit")]
  public void HeightsThatLookLikeAnotherFormatsMagic_AreStillHeights(string _, int a, int b, int c, int d) {
    using var folder = new Folder();
    var file = folder.File("N01E001.hgt");
    var posts = _Posts<short>(_SMALL, _SMALL, static (x, y) => (short)(x + y));
    ((short[])[(short)a, (short)b, (short)c, (short)d]).CopyTo(posts, 0);
    File.WriteAllBytes(file.FullName, SrtmHgtWriter.ToBytes(SrtmHgtFile.Create(_SMALL, _SMALL, posts)));

    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.SrtmHgt));
    var picture = FormatRegistry.Read(file)!;
    Assert.That((picture.Width, picture.Height), Is.EqualTo((_SMALL, _SMALL)));
  }

  [TestCase("S01E006.hgt.gz", 32, "GrayscaleAlpha", "Gzip")]
  [TestCase("N43W080.SRTMGL1.hgt.zip", 16, "Grayscale", "Zip")]
  [TestCase("N43W080.SRTMSWBD.raw.zip", 8, "Grayscale", "Zip")]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int bits, string mode, string compression) {
    var data = File.ReadAllBytes(_Fixture(name));
    var image = SrtmHgtFile.ToRawImage(SrtmHgtReader.FromBytes(data));
    Assert.That(SrtmHgtFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(image.Width, image.Height, bits, mode, compression)));
    Assert.That((image.PixelData.Length * 8L / (image.Width * image.Height), image.HasAlpha), Is.EqualTo(((long)bits, mode.EndsWith("Alpha"))));
    Assert.That(SrtmHgtFile.ReadImageInfo(data.AsSpan(0, 64)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    using var folder = new Folder();
    var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
    foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.SrtmHgt))
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var file = folder.File(format + extension);
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        Assert.That(() => SrtmHgtReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
      }
  }

  private sealed class Folder : IDisposable {

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("srtm");

    public FileInfo File(string name) => new(Path.Combine(this._directory.FullName, name));

    public void Dispose() => this._directory.Delete(true);
  }
}
