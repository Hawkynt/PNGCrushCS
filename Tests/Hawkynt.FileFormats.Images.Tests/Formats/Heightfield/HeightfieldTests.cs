using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Heightfield.Tests;

[TestFixture]
[Category("Unit")]
public sealed class HeightfieldTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "HeightfieldFixtures", name);

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  private static RawImage _Gray8 => _Picture(17, 5, PixelFormat.Gray8, 1, static i => (byte)(i * 3));
  private static RawImage _Gray16 => _Picture(9, 4, PixelFormat.Gray16, 2, static i => (byte)(i * 37));

  private static readonly Func<RawImage, byte[]>[] _Writers = [
    static i => TerragenFile.ToBytes(TerragenFile.FromRawImage(i)),
    static i => LevellerFile.ToBytes(LevellerFile.FromRawImage(i)),
    static i => Hf2File.ToBytes(Hf2File.FromRawImage(i)),
  ];

  private static (RawImage Image, ImageInfo? Info, byte[] Again) _Draw(byte[] data) {
    if (data.AsSpan().StartsWith("TERRAGEN"u8)) {
      var terrain = TerragenFile.FromBytes(data);
      return (TerragenFile.ToRawImage(terrain), TerragenFile.ReadImageInfo(data), TerragenFile.ToBytes(terrain));
    }

    if (data.AsSpan().StartsWith("trrn"u8)) {
      var leveller = LevellerFile.FromBytes(data);
      return (LevellerFile.ToRawImage(leveller), LevellerFile.ReadImageInfo(data), LevellerFile.ToBytes(leveller));
    }

    var field = Hf2File.FromBytes(data);
    return (Hf2File.ToRawImage(field), Hf2File.ReadImageInfo(data), Hf2File.ToBytes(field));
  }

  private static byte[] _Number(int number) => _Bytes(4, b => BinaryPrimitives.WriteInt32LittleEndian(b, number));
  private static byte[] _Number(double number) => _Bytes(8, b => BinaryPrimitives.WriteDoubleLittleEndian(b, number));

  private static byte[] _Bytes(int length, Action<byte[]> fill) {
    var data = new byte[length];
    fill(data);
    return data;
  }

  private static byte[] _Extents(short unit, params double[] bounds) => [(byte)unit, 0, .. bounds.SelectMany(static b => _Number(b))];

  private static LevellerTag[] _Axis(int axis, int style, int fixedEnd, double v0, double v1) => [
    new($"coordsys_da{axis}_style", _Number(style)), new($"coordsys_da{axis}_fixedend", _Number(fixedEnd)),
    new($"coordsys_da{axis}_v0", _Number(v0)), new($"coordsys_da{axis}_v1", _Number(v1)),
  ];

  private static LevellerFile _Placed(int kind, params LevellerTag[] axes) => new() {
    Width = 3, Height = 5, Values = [.. Enumerable.Range(0, 15).Select(static i => i / 4d - 1)],
    Tags = [
      new("csclass", _Number(kind)), new("coordsys_units", _Number(0x6D000000)), new("coordsys_haselevm", _Number(1)), new("coordsys_em_scale", _Number(0.5)),
      new("coordsys_em_base", _Number(-20d)), new("coordsys_em_units", _Number(0x73667400)), .. axes,
    ],
  };

  private static Hf2File _Tiled(bool isCompressed) => new() {
    Width = 11, Height = 10, TileSize = 8, VerticalPrecision = 0.5f, HorizontalScale = 25, IsCompressed = isCompressed,
    Blocks = [new("bin", "georef-extents", _Extents(1, 1000, 1275, -500, -250)), new("bin", "georef-utm", [0xDF, 0xFF]), new("txt", "app-name", "test\0"u8.ToArray())],
    TileScales = [0.5f, 1, 0.001f, 2], TileOffsets = [100, -3.25f, 0, 1e6f],
    Steps = [.. Enumerable.Range(0, 110).Select(static i => i < 30 ? i * 1_000_003 : i < 60 ? i * i * (i % 2 * 2 - 1) : i)],
  };

  /// <summary>The heightfields whose written form is kept as a fixture for GDAL to have read.</summary>
  private static IEnumerable<(string Name, byte[] Data)> _Written() {
    string[] names = ["terragen.ter", "leveller.ter", "hf2.hf2"];
    for (var i = 0; i < names.Length; ++i) {
      yield return ("written-gray8-" + names[i], _Writers[i](_Gray8));
      yield return ("written-gray16-" + names[i], _Writers[i](_Gray16));
    }

    yield return ("written-heights-terragen.ter", TerragenFile.ToBytes(new() {
      Width = 3, Height = 5, ScaleX = 12.5f, ScaleY = 12.5f, ScaleZ = 12.5f, PlanetRadius = 3390, CurveMode = 1, HeightScale = -77, BaseHeight = 1234,
      Elevations = [.. Enumerable.Range(0, 15).Select(static i => (short)(i * 4681 - 32768))],
    }));
    yield return ("written-fixed-point-leveller.ter", LevellerFile.ToBytes(new() {
      Version = 5, Width = 3, Height = 2, Values = [-32768, 0.5, 1.25, 100, -0.0625, 255.75],
      Tags = [new("hf_worldspacing", _Number(2.5)), new("hf_worldspacinglabell", _Number(7)), new("hf_worldspacinglabeld", "ft feet"u8.ToArray())],
    }));
    yield return ("written-ends-leveller.ter", LevellerFile.ToBytes(_Placed(1, [.. _Axis(0, 0, 0, 90, 10), .. _Axis(1, 0, 1, -7, 13)])));
    yield return ("written-length-leveller.ter", LevellerFile.ToBytes(_Placed(1, [.. _Axis(0, 1, 0, 90, -80), .. _Axis(1, 1, 1, -20, 13)])));
    yield return ("written-distance-leveller.ter", LevellerFile.ToBytes(_Placed(1, [.. _Axis(0, 2, 1, -20, 10), .. _Axis(1, 2, 0, -7, 10)])));
    yield return ("written-tiles.hf2", Hf2File.ToBytes(_Tiled(false)));
    yield return ("written-heights.hf2", Hf2File.ToBytes(Hf2File.FromHeights(9, 17, [.. Enumerable.Range(0, 153).Select(static i => MathF.Sqrt(i) * 100 - 500)], 0.25f, 8)));
  }

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> Fields() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  // ------------------------------------------------------------------------------------------
  // All three
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(Fields))]
  public void EveryHeightAndThePlace_AgreeWithGdal(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    double[] numbers, cells;
    (int, int) size;
    switch (expected[1]) {
      case "Terragen":
        var terrain = TerragenFile.FromBytes(data);
        (size, cells) = ((terrain.Width, terrain.Height), Array.ConvertAll(terrain.Elevations, static e => (double)e));
        numbers = [0, terrain.ScaleY, 0, terrain.ScaleY, terrain.ScaleY / 65536d * terrain.HeightScale, (double)terrain.ScaleY * terrain.BaseHeight];
        Assert.That(terrain.GetHeights(), Is.EqualTo(cells.Select(c => c * numbers[4] + numbers[5]).ToArray()).Within(1e-9));
        break;
      case "Leveller":
        var leveller = LevellerFile.FromBytes(data);
        (size, cells) = ((leveller.Width, leveller.Height), leveller.Values);
        var place = leveller.GetPlacement() ?? new(0, 0, 1, 1);
        numbers = [place.X, place.StepX, place.Y, place.StepY, leveller.ElevationScale, leveller.ElevationBase];

        // GDAL scales the heights of old documents, but does not tell their unit.
        if (leveller.Version >= 7)
          Assert.That(leveller.ElevationUnit, Is.EqualTo(expected[11]));
        break;
      default:
        var field = Hf2File.FromBytes(data);
        (size, cells) = ((field.Width, field.Height), field.GetHeights());
        numbers = field.GetExtents() is { } e
          ? [e.Left, (e.Right - e.Left) / field.Width, e.Top, -(e.Top - e.Bottom) / field.Height, 1, 0]
          : [0, field.HorizontalScale, 0, field.HorizontalScale, 1, 0];
        break;
    }

    Assert.That(size, Is.EqualTo((int.Parse(expected[2]), int.Parse(expected[3]))));
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(cells))), Is.EqualTo(expected[12]).IgnoreCase);
    Assert.That(numbers, Is.EqualTo(expected[5..11].Select(static t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray()).Within(1e-9));
  }

  [Test]
  public void TheWriters_StillWriteWhatGdalRead() {
    // Set to the fixture folder after a change to a writer; then run capture_heightfield_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_HEIGHTFIELD_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, data) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name), data);

    Assert.That(_Expected().Select(static e => e[0]).Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written().Select(static w => w.Name)));
    foreach (var (name, data) in _Written())
      Assert.That(data, Is.EqualTo(File.ReadAllBytes(_Fixture(name))), name);
  }

  [TestCaseSource(nameof(Fields))]
  public void AHeightfieldWrittenAgain_IsTheSame(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    var (image, _, again) = _Draw(data);
    Assert.That(_Draw(again).Image.PixelData, Is.EqualTo(image.PixelData));

    // Terragen leaves the order and number of its chunks open, and gzip how it packs.
    if (expected[0] is not ("terragen-float32.ter" or "gdal-terragen.ter" or "gdal-degrees.hfz"))
      Assert.That(again, Is.EqualTo(data));
  }

  [TestCaseSource(nameof(Fields))]
  public void TheHeaderReader_AgreesWithThePicture(string[] expected) {
    var (image, info, _) = _Draw(File.ReadAllBytes(_Fixture(expected[0])));
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((image.Width, image.Height, 1)));
    Assert.That(info.Value.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.Value.ColorMode, Is.EqualTo("Grayscale"));
    Assert.That(info.Value.Compression, Is.EqualTo(expected[0].EndsWith(".hfz") ? "GZip" : "None"));
  }

  [Test]
  public void TheHeaderReader_NeedsOnlyTheStartOfAFile() {
    foreach (var (name, missing, tooLittle) in new[] { ("realistic-excerpt.ter", 900, 70), ("written-tiles.hf2", 150, 40), ("written-ends-leveller.ter", 50, 30) }) {
      var data = File.ReadAllBytes(_Fixture(name));
      var whole = _Draw(data).Image;
      ImageInfo? Info(byte[] bytes) => name.Contains("leveller") ? LevellerFile.ReadImageInfo(bytes) : name.EndsWith(".hf2") ? Hf2File.ReadImageInfo(bytes) : TerragenFile.ReadImageInfo(bytes);
      var start = Info(data[..^missing]);
      Assert.That((start?.Width, start?.Height), Is.EqualTo((whole.Width, whole.Height)), name);
      Assert.That(Info(data[..tooLittle]), Is.Null, name);
    }
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  public void GreyPictures_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var write in _Writers)
      foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 1), (7, 3), (257, 300) })
        foreach (var dark in new[] { false, true }) {
          var picture = _Picture(width, height, format, bytes, i => dark && bytes == 2 && i % 2 == 0 ? (byte)0 : (byte)(i * 73 + 5));
          var (back, info, _) = _Draw(write(picture));
          Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
          Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
          Assert.That(info!.Value.BitsPerPixel, Is.EqualTo(bytes * 8));
        }
  }

  [Test]
  public void TransparentPixels_BecomeHeightZero() {
    foreach (var write in _Writers)
      Assert.That(_Draw(write(new() { Width = 3, Height = 1, Format = PixelFormat.GrayAlpha16, PixelData = [9, 255, 7, 0, 5, 200] })).Image.PixelData, Is.EqualTo(new byte[] { 9, 0, 5 }));
  }

  [Test]
  public void ThePlaceAndTheTexts_SurviveBeingAPicture() {
    var terrain = TerragenFile.FromRawImage(TerragenFile.ToRawImage(TerragenFile.FromBytes(File.ReadAllBytes(_Fixture("written-heights-terragen.ter")))));
    Assert.That((terrain.ScaleX, terrain.ScaleY, terrain.ScaleZ, terrain.PlanetRadius, terrain.CurveMode), Is.EqualTo((12.5f, 12.5f, 12.5f, 3390f, 1u)));

    var placed = _Placed(2, [new("coordsys_wktl", _Number(8)), new("coordsys_wktd", "GEOGCS[]"u8.ToArray()), .. _Axis(0, 0, 0, 90, 10), .. _Axis(1, 0, 1, -7, 13)]);
    var leveller = LevellerFile.FromRawImage(LevellerFile.ToRawImage(placed));
    Assert.That((leveller.GetPlacement(), leveller.ElevationScale, leveller.ElevationBase, leveller.ElevationUnit, leveller.CoordinateSystem), Is.EqualTo((placed.GetPlacement(), 0.5, -20d, "sft", "GEOGCS[]")));

    var tiled = _Tiled(false);
    var field = Hf2File.FromRawImage(Hf2File.ToRawImage(tiled));
    Assert.That((field.HorizontalScale, field.GetExtents()), Is.EqualTo((25f, tiled.GetExtents())));
    Assert.That(field.Blocks.Select(static b => (b.Type, b.Name, Convert.ToHexString(b.Data))), Is.EquivalentTo(tiled.Blocks.Select(static b => (b.Type, b.Name, Convert.ToHexString(b.Data)))));
  }

  [Test]
  public void AFileCutAnywhere_IsRefused() {
    foreach (var name in new[] { "realistic-excerpt.ter", "written-ends-leveller.ter", "written-tiles.hf2", "written-fixed-point-leveller.ter" }) {
      var data = File.ReadAllBytes(_Fixture(name));

      // What follows the last elevation of a Terragen terrain is padding and an end mark.
      var length = data.Length - (name.StartsWith("realistic") ? 6 : 0);
      for (var i = 0; i < length; ++i)
        Assert.That(() => _Draw(data[..i]), Throws.TypeOf<InvalidDataException>(), $"{name}, {i} bytes");
    }
  }

  // ------------------------------------------------------------------------------------------
  // Terragen
  // ------------------------------------------------------------------------------------------

  private static byte[] _Terragen(params byte[][] parts) => [.. "TERRAGENTERRAIN "u8, .. parts.SelectMany(static p => p)];

  [Test]
  public void TerragenRows_RunFromTheSouth_AndHeightsFollowTheFormula() {
    var file = TerragenFile.FromBytes(_Terragen([.. "SIZE"u8, 1, 0, 0, 0], [.. "SCAL"u8, 0, 0, 0, 64, 0, 0, 0, 64, 0, 0, 0, 64], [.. "ALTW"u8, 0, 1, 10, 0, 0, 0, 0, 1, 0, 2, 0, 255]));
    Assert.That((file.Width, file.Height), Is.EqualTo((2, 2)));
    Assert.That(file.Elevations, Is.EqualTo(new short[] { 512, -256, 0, 256 }));

    // Two metres to a unit, 256 units to 65536 steps, from 10 units on.
    Assert.That(file.GetHeights(), Is.EqualTo(new double[] { 24, 18, 20, 22 }));
  }

  [Test]
  public void TerragenChunks_MayBeMissingUnknownOrInAnotherOrder() {
    var file = TerragenFile.FromBytes(_Terragen([.. "YPTS"u8, 1, 0, 0, 0], [.. "XPTS"u8, 2, 0, 0, 0], [.. "NOTE"u8, 1, 2, 3, 4], [.. "SIZE"u8, 0, 0, 0, 0], [.. "ALTW"u8, 1, 0, 0, 0, 7, 0, 8, 0]));
    Assert.That((file.Width, file.Height, file.ScaleX, file.PlanetRadius, file.CurveMode), Is.EqualTo((2, 1, 30f, 6370f, 0u)));
    Assert.That(file.Elevations, Is.EqualTo(new short[] { 7, 8 }));
  }

  [Test]
  public void BrokenTerragenFiles_AreRefused() {
    void Refuses(params byte[][] parts) => Assert.That(() => TerragenFile.FromBytes(_Terragen(parts)), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
    Refuses([.. "ALTW"u8, 1, 0, 0, 0, 7, 0]);
    Refuses([.. "SIZE"u8, 0, 0, 0, 0], [.. "XPTS"u8, 0, 0, 0, 0], [.. "ALTW"u8, 1, 0, 0, 0, 7, 0]);
    Refuses([.. "SIZE"u8, 255, 255, 0, 0], [.. "ALTW"u8, 1, 0, 0, 0, 7, 0]);
    Refuses([.. "SIZE"u8, 0, 0, 0, 0], [.. "EOF "u8]);
    Assert.That(() => TerragenFile.ToBytes(new() { Width = 2, Height = 1, Elevations = [1] }), Throws.ArgumentException);
    Assert.That(() => TerragenFile.ToBytes(new() { Width = 65536, Height = 1, Elevations = new short[65536] }), Throws.ArgumentException);
  }

  // ------------------------------------------------------------------------------------------
  // Leveller
  // ------------------------------------------------------------------------------------------

  [Test]
  public void ALevellerDocument_KeepsEveryTag() {
    var file = LevellerFile.FromBytes(File.ReadAllBytes(_Fixture("leveller-ter6test.ter")));
    Assert.That((file.Version, file.Width, file.Height, file.ElevationScale, file.ElevationUnit), Is.EqualTo((6, 64, 96, 10d, "ft")));
    Assert.That(file.Tags, Has.Count.GreaterThan(50));
    Assert.That(file.Tags[0].Name, Is.EqualTo("flightPrefs_vellinear"));
  }

  [Test]
  public void OldLevellerHeights_AreWholeNumbersOf65536Parts() {
    var file = new LevellerFile { Version = 4, Width = 2, Height = 1, Values = [1.5, -2.25] };
    var data = LevellerFile.ToBytes(file);
    Assert.That(data[^8..], Is.EqualTo(new byte[] { 0, 128, 1, 0, 0, 192, 253, 255 }));
    Assert.That(LevellerFile.FromBytes(data).Values, Is.EqualTo(file.Values));
    Assert.That(() => LevellerFile.ToBytes(new() { Version = 5, Width = 1, Height = 1, Values = [32768] }), Throws.ArgumentException);
  }

  [Test]
  public void LevellerHeights_AreScaledAndShifted()
    => Assert.That(_Placed(0).GetElevations()[..3], Is.EqualTo(new[] { -20.5, -20.375, -20.25 }));

  [Test]
  public void BrokenLevellerFiles_AreRefused() {
    var good = new LevellerFile { Width = 2, Height = 1, Values = [1, 2] };
    foreach (var (at, value) in new (int, byte)[] { (4, 3), (4, 13), (5, 0), (5, 65), (14, 0), (14, 3), (17, 128), (39, 7), (39, 12), (42, 255) }) {
      var data = LevellerFile.ToBytes(good);
      data[at] = value;
      Assert.That(() => LevellerFile.FromBytes(data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty, $"{at}: {value}");
    }

    Assert.That(() => LevellerFile.ToBytes(new() { Width = 2, Height = 1, Values = [1] }), Throws.ArgumentException);
    Assert.That(() => LevellerFile.ToBytes(new() { Version = 13, Width = 1, Height = 1, Values = [1] }), Throws.ArgumentException);
    Assert.That(() => LevellerFile.ToBytes(new() { Width = 1, Height = 1, Values = [1e300] }), Throws.ArgumentException);
    Assert.That(() => LevellerFile.ToBytes(new() { Width = 1, Height = 1, Values = [1], Tags = [new("", [])] }), Throws.ArgumentException);
  }

  // ------------------------------------------------------------------------------------------
  // HF2
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Hf2Rows_RunFromTheSouth_InDifferencesOfTheirOwnSize() {
    byte[] data = [
      .. "HF2"u8, 0, 0, 0, 3, 0, 0, 0, 3, 0, 0, 0, 8, 0, 0, 0, 128, 63, 0, 0, 128, 63, 0, 0, 0, 0, 0, 0,
      0, 0, 0, 63, 0, 0, 32, 65,
      1, 10, 0, 0, 0, 255, 2,
      2, 0, 0, 0, 0, 0, 1, 0, 255,
      4, 1, 0, 0, 0, 0, 0, 1, 0, 255, 255, 255, 255,
    ];
    Assert.That(() => Hf2File.FromBytes(data), Throws.TypeOf<InvalidDataException>(), "the header is two bytes too short");
    data = [.. data[..14], 8, 0, 0, 0, 128, 63, 0, 0, 128, 63, 0, 0, 0, 0, .. data[30..]];
    var file = Hf2File.FromBytes(data);
    Assert.That(file.Steps, Is.EqualTo(new[] { 1, 65537, 65536, 0, 256, 0, 10, 9, 11 }));
    Assert.That(file.GetHeights()[6..], Is.EqualTo(new[] { 15, 14.5, 15.5 }));
    Assert.That(Hf2File.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  public void Hf2UnderGzip_IsTheSameHeightfield() {
    var packed = Hf2File.ToBytes(_Tiled(true));
    Assert.That(packed[..2], Is.EqualTo(new byte[] { 0x1F, 0x8B }));
    Assert.That(Hf2File.MatchesSignature(packed), Is.True);
    var file = Hf2File.FromBytes(packed);
    Assert.That(file.IsCompressed, Is.True);
    Assert.That(file.Steps, Is.EqualTo(_Tiled(false).Steps));
  }

  [TestCase(0.01f, 256)]
  [TestCase(0.5f, 8)]
  [TestCase(100f, 9)]
  public void HeightsInMetres_ComeBackWithinHalfAStep(float precision, int tileSize) {
    var heights = Enumerable.Range(0, 31 * 20).Select(static i => MathF.Sin(i * 0.7f) * 800 + i).ToArray();
    var back = Hf2File.FromBytes(Hf2File.ToBytes(Hf2File.FromHeights(31, 20, heights, precision, tileSize))).GetHeights();
    Assert.That(back, Is.EqualTo(Array.ConvertAll(heights, static h => (double)h)).Within(precision / 2 + 2e-4));
  }

  [Test]
  public void BrokenHf2Files_AreRefused() {
    var good = Hf2File.ToBytes(new() { Width = 3, Height = 1, TileSize = 8, Blocks = [new("txt", "a", [1])], Steps = [int.MaxValue, 0, 5], TileScales = [1], TileOffsets = [0] });
    foreach (var (at, value) in new (int, byte)[] { (2, 0), (4, 1), (6, 0), (9, 128), (13, 127), (14, 7), (24, 24), (24, 26), (48, 2), (61, 3), (61, 0), (69, 127) }) {
      var data = (byte[])good.Clone();
      data[at] = value;
      Assert.That(() => Hf2File.FromBytes(data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty, $"{at}: {value}");
    }

    Hf2File Field(int tileSize, int[] steps, params Hf2Block[] blocks) => new() { Width = steps.Length, Height = 1, TileSize = tileSize, Steps = steps, TileScales = [1], TileOffsets = [0], Blocks = blocks };
    Assert.That(() => Hf2File.ToBytes(Field(7, [1])), Throws.ArgumentException);
    Assert.That(() => Hf2File.ToBytes(Field(8, [int.MinValue, 1])), Throws.ArgumentException);
    Assert.That(() => Hf2File.ToBytes(Field(8, new int[9])), Throws.ArgumentException);
    Assert.That(() => Hf2File.ToBytes(Field(8, [1], new Hf2Block("txt", "a name with more than 16", []))), Throws.ArgumentException);
    Assert.That(() => Hf2File.FromHeights(1, 1, [float.NaN]), Throws.ArgumentException);
    Assert.That(() => Hf2File.FromHeights(2, 1, [0, 1e9f], 0.001f), Throws.ArgumentException);
    Assert.That(() => Hf2File.FromHeights(1, 1, [0], 0), Throws.InstanceOf<ArgumentException>());
  }
}
