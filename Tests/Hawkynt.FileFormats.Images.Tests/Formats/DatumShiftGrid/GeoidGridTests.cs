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

namespace FileFormat.DatumShiftGrid.Tests;

/// <summary>Geoid grids of NRCan (.byn, .err) and of the International Service for the Geoid (.isg).</summary>
[TestFixture]
[Category("Unit")]
public sealed class GeoidGridTests {

  private const string _MADEIRA = "Madeira_2015_GEOMAD_gravG_20210203.isg";
  private const string _GHANA = "Ghana_2017_GGG2017_gravG_20220616.isg";

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "DatumShiftGridFixtures", name));

  private static bool _IsIsg(string name) => name.EndsWith(".isg", StringComparison.Ordinal);

  private static byte[] _Again(string name, byte[] data) => _IsIsg(name) ? IsgGridFile.ToBytes(IsgGridFile.FromBytes(data)) : BynGridFile.ToBytes(BynGridFile.FromBytes(data));

  private static RawImage _Draw(string name, byte[] data) => _IsIsg(name) ? IsgGridFile.ToRawImage(IsgGridFile.FromBytes(data)) : BynGridFile.ToRawImage(BynGridFile.FromBytes(data));

  private static ImageInfo? _Info(string name, ReadOnlySpan<byte> data) => _IsIsg(name) ? IsgGridFile.ReadImageInfo(data) : BynGridFile.ReadImageInfo(data);

  private static byte[] _Write(string name, RawImage picture) => _IsIsg(name) ? IsgGridFile.ToBytes(IsgGridFile.FromRawImage(picture)) : BynGridFile.ToBytes(BynGridFile.FromRawImage(picture));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  private static BynGridFile _Byn(int[] numbers, int width, bool isShort = false, bool isLittleEndian = true, double factor = 1000, bool isScaled = false, int south = -7200, int west = 3600)
    => new() {
      South = south, North = south + (numbers.Length / width - 1) * 60, West = west, East = west + (width - 1) * 90, LatitudeStep = 60, LongitudeStep = 90,
      IsShort = isShort, IsLittleEndian = isLittleEndian, Factor = factor, IsScaled = isScaled, Numbers = numbers,
    };

  private static string _Isg(string fields, string values) => $"begin_of_head ====\n{fields}\nend_of_head ====\n{values}";

  private static IsgGridFile _ReadIsg(string text) => IsgGridFile.FromBytes(Encoding.UTF8.GetBytes(text));

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<(string Name, Func<byte[]> Make)> _Written() {
    foreach (var name in new[] { "byn", "isg" }) {
      yield return ($"written-geoid-gray8.{name}", () => _Write("." + name, _Picture(25, 5, PixelFormat.Gray8, 1, static i => (byte)(i * 2))));
      yield return ($"written-geoid-gray16.{name}", () => _Write("." + name, _Picture(24, 4, PixelFormat.Gray16, 2, static i => (byte)(i * 37))));
      yield return ($"written-geoid-gaps.{name}", () => _Write("." + name, _Picture(7, 3, PixelFormat.GrayAlpha16, 2, static i => (byte)(i % 6 == 1 ? 0 : 255 - i % 2))));
    }

    foreach (var isLittleEndian in new[] { false, true }) {
      var order = isLittleEndian ? "little" : "big";
      yield return ($"written-int16-{order}.byn", () => BynGridFile.ToBytes(_Byn([short.MinValue, short.MaxValue, 0, -1, 300, 5], 3, isShort: true, isLittleEndian: isLittleEndian)));
      yield return ($"written-int32-{order}.err", () => BynGridFile.ToBytes(_Byn([int.MinValue, int.MaxValue, 0, -1, 70000, 9999000], 2, isLittleEndian: isLittleEndian)));
    }

    yield return ("written-edges.isg", static () => IsgGridFile.ToBytes(new() {
      Width = 3, Height = 2, Comment = "Édition 1", Values = [-0.5, 12.34567890123, double.NaN, 1e-7, -9998.9999, 3],
      Header = "model name : Étoile\nlat min = -1.0\nlat max = 0.0\nlon min = 10.0\nlon max = 10.75\ndelta lat = 0.5\ndelta lon = 0.25\nnrows = 2\nncols = 3\nnodata = -9999.0000\nISG format = 1.01",
    }));
  }

  private static IEnumerable<string[]> _Expected()
    => Encoding.UTF8.GetString(_Fixture("expected-geoid.tsv")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static l => l.Split('\t'));

  private static IEnumerable<string> Names() => _Expected().Select(static e => e[0]);

  private static IEnumerable<TestCaseData> Grids() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(Grids))]
  public void EveryValueAndThePlace_AgreeWithGdal(string[] expected) {
    var data = _Fixture(expected[0]);
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    byte[] cells;
    (int, int) size;
    double[] place;
    if (_IsIsg(expected[0])) {
      var grid = IsgGridFile.FromBytes(data);
      var (south, west, latitudeStep, longitudeStep) = grid.GetPlace()!.Value;
      cells = MemoryMarshal.AsBytes<float>(Array.ConvertAll(grid.Values, static v => double.IsNaN(v) ? -9999f : (float)v)).ToArray();
      size = (grid.Width, grid.Height);
      place = [west, longitudeStep, south + (grid.Height - 1) * latitudeStep, latitudeStep];
    } else {
      var grid = BynGridFile.FromBytes(data);
      var unit = grid.DegreesPerUnit;
      cells = MemoryMarshal.AsBytes<int>(grid.Numbers).ToArray();
      size = (grid.Width, grid.Height);
      place = [grid.West * unit, grid.LongitudeStep * unit, grid.North * unit, grid.LatitudeStep * unit];
      Assert.That((grid.IsShort ? "int16" : "int32", grid.NoDataNumber), Is.EqualTo((expected[4], Number(10))));
      Assert.That(1 / grid.Factor, Is.EqualTo(Number(9)).Within(1e-15));
    }

    Assert.That(size, Is.EqualTo(((int)Number(2), (int)Number(3))));
    Assert.That(Convert.ToHexString(SHA256.HashData(cells)), Is.EqualTo(expected[11]).IgnoreCase);
    // GDAL gives the outer edge of the outermost cells; what follows are the nodes in their middle.
    Assert.That(place, Is.EqualTo(new[] { Number(5) + Number(6) / 2, Number(6), Number(7) - Number(8) / 2, Number(8) }).Within(1e-5));
  }

  [Test]
  public void TheWriters_StillWriteWhatGdalRead() {
    // Set to the fixture folder after a change to a writer; then run capture_geoid_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_SHIFT_GRID_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, make) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name), make());

    Assert.That(Names().Where(static n => n.StartsWith("written-", StringComparison.Ordinal)), Is.EquivalentTo(_Written().Select(static w => w.Name)));
    foreach (var (name, make) in _Written())
      Assert.That(make(), Is.EqualTo(_Fixture(name)), name);
  }

  [TestCaseSource(nameof(Names))]
  public void AFileWrittenAgain_IsTheSame(string name) {
    var data = _Fixture(name);
    var again = _Again(name, data);
    if (!_IsIsg(name)) {
      Assert.That(again, Is.EqualTo(data));
      return;
    }

    // Texts may be spaced otherwise.
    var (first, second) = (IsgGridFile.FromBytes(data), IsgGridFile.FromBytes(again));
    Assert.That((second.Header, second.Comment, second.Width), Is.EqualTo((first.Header, first.Comment, first.Width)));
    Assert.That(second.Values, Is.EqualTo(first.Values));
    Assert.That(_Again(name, again), Is.EqualTo(again));
  }

  // ------------------------------------------------------------------------------------------
  // BYN
  // ------------------------------------------------------------------------------------------

  [Test]
  public void TheHeaderOfARealBynGrid_IsRead() {
    var grid = BynGridFile.FromBytes(_Fixture("cgg2013ai08_reduced.byn"));
    Assert.That((grid.South, grid.North, grid.West, grid.East, grid.LatitudeStep, grid.LongitudeStep), Is.EqualTo((42000, 318000, -606000, -42000, (short)12000, (short)12000)));
    Assert.That((grid.Width, grid.Height, grid.Factor, grid.VerticalDatum, grid.StaticSystem, grid.IsLittleEndian), Is.EqualTo((48, 24, 1000d, (short)2, (short)1, false)));
    Assert.That(grid.GetValues()[0], Is.EqualTo(11.706));
  }

  [Test]
  public void BoundariesAndNodes_GoTogetherAsNRCanStates() {
    BynGridFile Grid(int north, short step) => new() { North = north, East = 0, LatitudeStep = step };
    Assert.That(new[] { Grid(0, 7).Height, Grid(70, 7).Height, Grid(69, 7).Height, Grid(68, 7).Height, Grid(70, 1).Height, Grid(-1, 7).Height, Grid(70, 0).Height }, Is.EqualTo(new[] { 1, 11, 11, 10, 71, 0, 0 }));
  }

  [Test]
  public void NodesWithoutDataOfByn_DependOnTheirSize() {
    Assert.That(_Byn([32767, 9999000], 2, isShort: true).GetValues(), Is.EqualTo(new[] { double.NaN, 9999 }));
    Assert.That(_Byn([32767, 9999000], 2).GetValues(), Is.EqualTo(new[] { 32.767, double.NaN }));
  }

  [Test]
  public void ScaledBoundaries_AreThousandsOrThousandths() {
    Assert.That(_Byn([1], 1).DegreesPerUnit, Is.EqualTo(1 / 3600d));
    Assert.That(_Byn([1], 1, isScaled: true, south: 162, west: -100).DegreesPerUnit, Is.EqualTo(1000 / 3600d));
    Assert.That(_Byn([1], 1, isScaled: true, south: 162000000, west: -100).DegreesPerUnit, Is.EqualTo(0.001 / 3600));
    var grid = _Byn([1, 2], 2, isScaled: true, south: 162000000, west: -100);
    Assert.That(BynGridFile.FromBytes(BynGridFile.ToBytes(grid)).IsScaled, Is.True);
  }

  [Test]
  public void TheHeaderOfAByn_SurvivesBeingAPicture() {
    var grid = new BynGridFile {
      South = 60, North = 60, West = -90, East = -54, LatitudeStep = 30, IsGlobal = true, Type = 1, Factor = 100, IsShort = true, VerticalDatum = 4, StaticSystem = 2, StaticFrame = 2022,
      Data = 3, SubType = 4, Datum = 2, Ellipsoid = 7, IsLittleEndian = false, Potential = 62636856.88, GravitationalConstant = 3.986004418e14, TideSystem = 2, Realization = 2014,
      Epoch = 2007.1f, PointType = 1, Numbers = [300, 25500],
    };
    Assert.That(BynGridFile.ToBytes(BynGridFile.FromRawImage(BynGridFile.ToRawImage(grid))), Is.EqualTo(BynGridFile.ToBytes(grid)));
  }

  // ------------------------------------------------------------------------------------------
  // ISG
  // ------------------------------------------------------------------------------------------

  [Test]
  public void AngleSigns_AreReadAsDegrees() {
    var fields = "coord units : dms\nlat min = -1°30'00\"\nlat max = -1°00'00\"\nlon min = 119°50'00\"\nlon max = 119°50'45\"\ndelta lat = 30'00\"\ndelta lon = 45\"\nnrows = 2\nncols = 2\nISG format = 2.0";
    var place = _ReadIsg(_Isg(fields, "1 2\n3 4")).GetPlace()!.Value;
    Assert.That(new[] { place.South, place.West, place.LatitudeStep, place.LongitudeStep }, Is.EqualTo(new[] { -1.5, 119 + 50 / 60d, 0.5, 45 / 3600d }).Within(1e-12));
  }

  [Test]
  public void VersionOneStatesEdges_AndVersionTwoNodes_UnlessTheDistanceSaysOtherwise() {
    double West(string version, string maximum, string step)
      => _ReadIsg(_Isg($"lat min = 0\nlat max = 1\ndelta lat = 1\nlon min = 10\nlon max = {maximum}\ndelta lon = {step}\nnrows = 1\nncols = 4\nISG format = {version}", "1 2 3 4")).GetPlace()!.Value.West;

    Assert.That(West("1.0", "14", "1"), Is.EqualTo(10.5));
    Assert.That(West("1.0", "13", "1"), Is.EqualTo(10));
    Assert.That(West("2.0", "13", "1"), Is.EqualTo(10));
    Assert.That(West("2.0", "14", "1"), Is.EqualTo(10.5));
  }

  [Test]
  public void GridsInMetres_AreReadWithoutAPlace() {
    var grid = IsgGridFile.FromBytes(_Fixture("macas-excerpt.isg"));
    Assert.That((grid.Width, grid.Height, grid.GetPlace()), Is.EqualTo((10, 8, ((double, double, double, double)?)null)));
    Assert.That(grid.Header, Does.Contain("UTM zone 17S"));
    var again = IsgGridFile.FromBytes(_Again(".isg", _Fixture("macas-excerpt.isg")));
    Assert.That((again.Header, again.Comment), Is.EqualTo((grid.Header, grid.Comment)));
    Assert.That(again.Values, Is.EqualTo(grid.Values));
  }

  [TestCase("N-to-S, W-to-E", "1 2 3 4 5 6")]
  [TestCase("N-S, W-E", "1 2 3 4 5 6")]
  [TestCase("N-to-S, E-to-W", "3 2 1 6 5 4")]
  [TestCase("S-to-N, W-to-E", "4 5 6 1 2 3")]
  [TestCase("S-to-N, E-to-W", "6 5 4 3 2 1")]
  public void EveryOrderOfRows_IsReadAndWritten(string order, string values) {
    var grid = _ReadIsg(_Isg($"data ordering : {order}\nnrows = 2\nncols = 3", values));
    Assert.That(grid.Values, Is.EqualTo(new double[] { 1, 2, 3, 4, 5, 6 }));
    var written = Encoding.UTF8.GetString(IsgGridFile.ToBytes(grid));
    Assert.That(written[written.LastIndexOf('=')..].Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries)[1..].Select(static v => v[..1]), Is.EqualTo(values.Split(' ')));
  }

  [Test]
  public void WideNumbersWithoutABlankBetweenThem_AreTold() {
    // As in Papua New Guinea's model of 1994 and that of the Weddell Sea.
    var grid = _ReadIsg(_Isg("nrows = 1\nncols = 5\nnodata = -9999.0000", "-9999.0000-9999.0000   69.2800-0.0233 1e-3"));
    Assert.That(grid.Values, Is.EqualTo(new[] { double.NaN, double.NaN, 69.28, -0.0233, 0.001 }));
  }

  [Test]
  public void TextsInLatin1AndForeignLineEnds_AreRead() {
    var grid = IsgGridFile.FromBytes(Encoding.Latin1.GetBytes(_Isg("model name : Île\nnrows = 1\nncols = 1", "1\b\n").Replace("\n", "\r\n")));
    Assert.That((grid.Header, grid.Values[0]), Is.EqualTo(("model name : Île\nnrows = 1\nncols = 1", 1d)));
  }

  [Test]
  public void CommentAndHeaderOfAnIsg_SurviveBeingAPicture() {
    var file = new IsgGridFile { Width = 2, Height = 1, Comment = "Licence\n\nCite: É\n", Header = "model name : A\nnrows = 1\nncols = 2\nnodata = -9999.0000", Values = [3, double.NaN] };
    var image = IsgGridFile.ToRawImage(file);
    var again = IsgGridFile.FromRawImage(image);
    Assert.That((again.Comment, again.Header), Is.EqualTo((file.Comment, file.Header)));
    Assert.That(again.Values, Is.EqualTo(file.Values));

    // A picture of another size keeps the model's description, but not its place.
    var wide = IsgGridFile.FromRawImage(new() { Width = 3, Height = 1, Format = PixelFormat.Gray8, PixelData = [1, 2, 3], Metadata = image.Metadata });
    Assert.That(wide.Header, Does.Contain("model name     : A\n").And.Contain("ncols          =           3\n"));
  }

  [TestCase("data format : sparse\nnrows = 1\nncols = 3", "sparse")]
  [TestCase("data ordering : lat, lon, N\nnrows = 1\nncols = 3", "lat, lon, N")]
  [TestCase("data ordering : W-to-E, N-to-S\nnrows = 1\nncols = 3", "W-to-E")]
  [TestCase("nrows = 1", "ncols")]
  [TestCase("nrows = 0\nncols = 3", "nrows")]
  [TestCase("nrows = 70000\nncols = 70000", "70000x70000")]
  [TestCase("nrows = 1\nncols = 2", "More")]
  [TestCase("nrows = 1\nncols = 4", "nodes")]
  [TestCase("nrows = 1\nncols = 3\nnodata = none", "none")]
  public void IsgHeadersThatMakeNoGrid_AreRefusedByName(string fields, string named)
    => Assert.That(() => _ReadIsg(_Isg(fields, "1 2 3")), Throws.TypeOf<InvalidDataException>().With.Message.Contains(named));

  [TestCase("1 2 x")]
  [TestCase("1 2 1e999")]
  [TestCase("1 2 1;5")]
  public void WordsAmongIsgValues_AreRefused(string values)
    => Assert.That(() => _ReadIsg(_Isg("nrows = 1\nncols = 3", values)), Throws.TypeOf<InvalidDataException>());

  // ------------------------------------------------------------------------------------------
  // Values as a picture
  // ------------------------------------------------------------------------------------------

  [Test]
  public void GreyPictures_ComeBackAsTheyWere([Values(".byn", ".isg")] string name) {
    foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 3), (23, 1), (64, 33) })
      foreach (var (format, bytes) in new[] { (PixelFormat.Gray8, 1), (PixelFormat.Gray16, 2) }) {
        var picture = _Picture(width, height, format, bytes, static i => (byte)(i * 73 + 5));
        var back = _Draw(name, _Write(name, picture));
        Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
        Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
      }

    var all = _Picture(256, 256, PixelFormat.Gray16, 2, static i => (byte)(i % 2 == 0 ? i >> 9 : i >> 1));
    Assert.That(_Draw(name, _Write(name, all)).PixelData, Is.EqualTo(all.PixelData));
  }

  [Test]
  public void TransparentPixels_StayTransparent([Values(".byn", ".isg")] string name) {
    var back = _Draw(name, _Write(name, _Picture(4, 1, PixelFormat.GrayAlpha16, 2, static i => (byte)(i == 1 ? 0 : 200))));
    Assert.That(back.Format, Is.EqualTo(PixelFormat.GrayAlpha16));
    Assert.That(back.PixelData, Is.EqualTo(new byte[] { 0, 0, 200, 255, 200, 255, 200, 255 }));
  }

  [TestCase("cgg2013ai08_reduced.byn")]
  [TestCase(_MADEIRA)]
  public void APlaceThatDoesNotFitThePicture_IsReplaced(string name) {
    var image = _Draw(name, _Fixture(name));
    var tall = new RawImage { Width = image.Width, Height = 5000, Format = PixelFormat.Gray8, PixelData = new byte[image.Width * 5000], Metadata = image.Metadata };
    Assert.That(_Draw(name, _Write(name, tall)).Height, Is.EqualTo(5000));
  }

  [TestCase(1, 1)]
  [TestCase(40000, 1)]
  [TestCase(1, 40001)]
  public void PicturesOfAnyShape_LieOnTheGlobe(int width, int height) {
    var picture = _Picture(width, height, PixelFormat.Gray8, 1, static i => (byte)i);
    foreach (var name in new[] { ".byn", ".isg" })
      Assert.That(_Draw(name, _Write(name, picture)).PixelData, Is.EqualTo(picture.PixelData), name);

    var place = IsgGridFile.FromRawImage(picture).GetPlace()!.Value;
    Assert.That(place.South + (height - 1) * place.LatitudeStep, Is.LessThanOrEqualTo(90.0001));
    Assert.That(place.LatitudeStep, Is.EqualTo(place.LongitudeStep).Within(1e-9));
  }

  [Test]
  public void PicturesTallerThanTheGlobe_AreRefusedAsByn()
    => Assert.That(() => BynGridFile.FromRawImage(_Picture(1, 324100, PixelFormat.Gray8, 1, static _ => 0)), Throws.ArgumentException.With.Message.Contains("324100"));

  // ------------------------------------------------------------------------------------------
  // Broken files and headers
  // ------------------------------------------------------------------------------------------

  [TestCase("written-int16-big.byn")]
  [TestCase("written-int32-little.err")]
  [TestCase("cgg2013ai08_reduced.byn")]
  public void BynFilesCutAnywhereOrTooLong_AreRefused(string name) {
    var data = _Fixture(name);
    for (var length = 0; length < data.Length; ++length)
      Assert.That(() => _Again(name, data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} bytes");
    Assert.That(() => _Again(name, [.. data, 0]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  public void IsgFilesCutBeforeTheLastValue_AreRefused() {
    var data = _Fixture("test.isg");
    var end = data.AsSpan().LastIndexOf("-9999"u8);
    for (var length = 0; length < end; ++length)
      Assert.That(() => IsgGridFile.FromBytes(data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} bytes");
  }

  [TestCase(0, 0x7F, 0xFF, 0xFF, 0x7F)]
  [TestCase(4, 0, 0, 0, 0x80)]
  [TestCase(12, 0xFF, 0xFF, 0xFF, 0x7F)]
  [TestCase(16, 0, 0)]
  [TestCase(18, 0, 0x80)]
  [TestCase(20, 2)]
  [TestCase(22, 10)]
  [TestCase(30, 0, 0)]
  [TestCase(31, 0xC0)]
  [TestCase(30, 0xF0, 0x7F)]
  [TestCase(32, 3)]
  [TestCase(34, 5)]
  [TestCase(40, 4)]
  [TestCase(42, 10)]
  [TestCase(44, 3)]
  [TestCase(46, 8)]
  [TestCase(48, 2)]
  [TestCase(50, 2)]
  public void WrongBytesInABynHeader_AreRefused(int at, params int[] values) {
    var data = _Fixture("written-int32-little.err");
    for (var i = 0; i < values.Length; ++i)
      data[at + i] = (byte)values[i];

    // A factor of zero needs all of its bytes cleared.
    if (at == 30 && values[0] == 0)
      data.AsSpan(24, 8).Clear();

    Assert.That(() => BynGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
    Assert.That((BynGridFile.MatchesSignature(data), BynGridFile.ReadImageInfo(data)), Is.EqualTo(((bool?)false, (ImageInfo?)null)));
  }

  [Test]
  public void GridsTheFilesCannotHold_AreRefused() {
    Assert.That(() => BynGridFile.ToBytes(_Byn([40000], 1, isShort: true)), Throws.ArgumentException);
    Assert.That(() => BynGridFile.ToBytes(_Byn([1], 1, factor: 0)), Throws.ArgumentException);
    Assert.That(() => BynGridFile.ToBytes(_Byn([1], 1, south: 400000)), Throws.ArgumentException);
    Assert.That(() => BynGridFile.ToBytes(new() { East = 36, Numbers = [1] }), Throws.ArgumentException);

    const string header = "nrows = 1\nncols = 1\nnodata = -9999.0000";
    foreach (var (text, comment, value) in new[] {
      (header, "", -9999d), (header, "", double.PositiveInfinity), ("nrows = 1\nncols = 1", "", double.NaN), ("nrows = 1\nncols = 2", "", 1), ("nrows = 1", "", 1),
      (header + "\nend_of_head", "", 1), (header, "a\nbegin_of_head", 1),
    })
      Assert.That(() => IsgGridFile.ToBytes(new() { Width = 1, Height = 1, Header = text, Comment = comment, Values = [value] }), Throws.ArgumentException, $"{text} {value}");
    Assert.That(() => IsgGridFile.ToBytes(new() { Width = 2, Height = 1, Values = [1] }), Throws.ArgumentException);
  }

  [TestCaseSource(nameof(Names))]
  public void TheHeaderReader_AgreesWithThePicture(string name) {
    var data = _Fixture(name);
    var image = _Draw(name, data);
    var info = _Info(name, data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((image.Width, image.Height, 1)));
    Assert.That(info.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(image.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
  }

  [TestCase("cgg2013ai08_reduced.byn", 80)]
  [TestCase(_GHANA, 3000)]
  public void TheHeaderReader_NeedsOnlyTheStartOfAFile(string name, int length) {
    var data = _Fixture(name);
    var image = _Draw(name, data);
    var info = _Info(name, data.AsSpan(0, length))!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((image.Width, image.Height)));
    Assert.That(_Info(name, data.AsSpan(0, 79)), Is.Null);
  }

  [Test]
  public void OnlyTheirOwnFiles_AreRecognised() {
    foreach (var name in Names()) {
      var data = _Fixture(name);
      Assert.That(BynGridFile.MatchesSignature(data), Is.EqualTo(!_IsIsg(name)), name);
      Assert.That(IsgGridFile.MatchesSignature(data), Is.EqualTo(_IsIsg(name)), name);
    }

    Assert.That((BynGridFile.MatchesSignature(new byte[79]), BynGridFile.MatchesSignature(new byte[80])), Is.EqualTo(((bool?)null, (bool?)false)));
    // A long comment may still come to the header; the extension decides.
    Assert.That((IsgGridFile.MatchesSignature("A comment\n"u8), IsgGridFile.MatchesSignature("see begin_of_head"u8)), Is.EqualTo(((bool?)null, (bool?)null)));
  }
}
