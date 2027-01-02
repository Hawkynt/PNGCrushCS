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

namespace FileFormat.ExchangeGrid.Tests;

[TestFixture]
[Category("Unit")]
public sealed class ExchangeGridTests {

  private const double _Gap = double.NaN;

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "ExchangeGridFixtures", name);

  private static GxfGridFile _Gxf(string text) => GxfGridFile.FromBytes(Encoding.Latin1.GetBytes(text));
  private static GrassAsciiGridFile _Grass(string text) => GrassAsciiGridFile.FromBytes(Encoding.Latin1.GetBytes(text));
  private static string _Text(byte[] data) => Encoding.UTF8.GetString(data);

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  private static RawImage _Gray8 => _Picture(17, 5, PixelFormat.Gray8, 1, static i => (byte)(i * 3));
  private static RawImage _Gray16 => _Picture(9, 4, PixelFormat.Gray16, 2, static i => (byte)(i * 37));
  private static RawImage _Alpha => _Picture(4, 3, PixelFormat.GrayAlpha16, 2, static i => (byte)(i % 2 == 0 ? i * 9 : i % 3 == 0 ? 0 : 255));

  /// <summary>What a test needs of a grid in any of the formats.</summary>
  private sealed record _Grid(int Width, int Height, double[] Values, RawImage Picture, ImageInfo? Info, byte[] Again, double? Left, double? Top);

  private static _Grid _Read(string name, byte[] data) {
    switch (Path.GetExtension(name)) {
      case ".gxf":
        var gxf = GxfGridFile.FromBytes(data);
        // GDAL counts the place of a point as the middle of a cell, and the origin from the first point.
        return new(gxf.Width, gxf.Height, gxf.GetValues(), GxfGridFile.ToRawImage(gxf), GxfGridFile.ReadImageInfo(data), GxfGridFile.ToBytes(gxf),
          gxf.Sense == 1 ? gxf.OriginX - gxf.PointSeparation / 2 : null, gxf.Sense == 1 ? gxf.OriginY + (gxf.Height - 0.5) * gxf.RowSeparation : null);
      case ".sigdem":
        var sigdem = SigdemFile.FromBytes(data);
        return new(sigdem.Width, sigdem.Height, sigdem.GetValues(), SigdemFile.ToRawImage(sigdem), SigdemFile.ReadImageInfo(data), SigdemFile.ToBytes(sigdem), sigdem.MinimumX, sigdem.MaximumY);
      default:
        var grass = GrassAsciiGridFile.FromBytes(data);
        return new(grass.Width, grass.Height, grass.GetValues(), GrassAsciiGridFile.ToRawImage(grass), GrassAsciiGridFile.ReadImageInfo(data), GrassAsciiGridFile.ToBytes(grass), grass.West, grass.North);
    }
  }

  private static readonly (string Extension, Func<RawImage, byte[]> Write)[] _Writers = [
    (".gxf", static image => GxfGridFile.ToBytes(GxfGridFile.FromRawImage(image))),
    (".asc", static image => GrassAsciiGridFile.ToBytes(GrassAsciiGridFile.FromRawImage(image))),
    (".sigdem", static image => SigdemFile.ToBytes(SigdemFile.FromRawImage(image))),
  ];

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>The grids whose written form is kept as a fixture for GDAL to have read.</summary>
  private static IEnumerable<(string Name, byte[] Data)> _Written() {
    foreach (var (extension, write) in _Writers) {
      yield return ("written-gray8" + extension, write(_Gray8));
      yield return ("written-gray16" + extension, write(_Gray16));
      yield return ("written-alpha" + extension, write(_Alpha));
    }

    // Runs of values and gaps, in rows longer than a line.
    var values = Enumerable.Range(0, 60 * 7).Select(static i => i % 60 is > 20 and < 41 ? _Gap : i % 60 < 9 ? 2.5 : Math.Round(Math.Sin(i) * 1000, 2)).ToArray();
    foreach (var sense in new[] { 1, -1, 2, -2, 3, -3, 4, -4 }) {
      var packed = GxfGridFile.FromValues(60, 7, values, Math.Abs(sense));
      yield return ($"written-sense{sense}.gxf", GxfGridFile.ToBytes(new() {
        Width = 60, Height = 7, Sense = sense, Digits = packed.Digits, Scale = packed.Scale, Offset = packed.Offset, Numbers = packed.Numbers,
        OriginX = 100, OriginY = -50, PointSeparation = 2, RowSeparation = 5,
      }));
    }

    yield return ("written-plain.gxf", GxfGridFile.ToBytes(new() {
      Width = 4, Height = 3, Title = "\"Höhe\" #1", Comments = ["A remark", "another one \\"], UnitLength = "\"ftUS\",0.3048006096012", ValueUnit = "n T", Dummy = "-12.5",
      MapProjection = ["\"NAD27 / Ohio North\"", "\"NAD27\",6378206.4,0.082271854,0", "\"Lambert Conic Conformal (2SP)\",40.4333333333,41.7,39.6666666667,-82.5,609601.22,0"],
      MapDatumTransform = "\"NAD27 to WGS 84 (6)\",-8,159,175,0,0,0,1", Scale = 0.25, Offset = -3, MinimumNumber = -12, MaximumNumber = 1e20, OtherObjects = ["##MINE", "1 2"],
      OriginX = 0.1, OriginY = 1 / 3d, PointSeparation = 1e-5, RowSeparation = 0.5, Numbers = [-1, -12, _Gap, 1e20, -1 / 3d, 0, 1, 2, 3, 4, 5, -12.25],
    }));
    yield return ("written-heights.asc", GrassAsciiGridFile.ToBytes(new() {
      Width = 3, Height = 2, North = 4299000.5, South = 4247000, East = 1e-7, West = -1 / 3d, Null = "1e30", Type = "double", Multiplier = 0.5,
      Numbers = [_Gap, 1.25, -1 / 3d, 1e20, -12345.75, 0],
    }));
    yield return ("written-heights.sigdem", SigdemFile.ToBytes(new() {
      Width = 3, Height = 2, Version = 2, EpsgCode = 32633, OffsetZ = -7.25, ScaleZ = 300, MinimumX = 1.5, MaximumX = 31.5, MinimumY = -20, MaximumY = 40, CellWidth = 10, CellHeight = 30,
      Numbers = [int.MinValue, int.MaxValue, 0, 1, -1, int.MinValue + 1],
    }));
  }

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> Grids() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(Grids))]
  public void EveryValueAndThePlace_AgreeWithGdal(string[] expected) {
    var grid = _Read(expected[0], File.ReadAllBytes(_Fixture(expected[0])));
    Assert.That((grid.Width, grid.Height), Is.EqualTo((int.Parse(expected[2]), int.Parse(expected[3]))));

    // One kind of not-a-number and of zero, as the script that captured GDAL's reading has them.
    var cells = Array.ConvertAll(grid.Values, static v => double.IsNaN(v) ? BitConverter.Int64BitsToDouble(0x7FF8000000000000) : v + 0.0);
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(cells))), Is.EqualTo(expected[11]).IgnoreCase);
    if (grid.Left is { } left)
      Assert.That(left, Is.EqualTo(double.Parse(expected[7], CultureInfo.InvariantCulture)).Within(1e-9));
    if (grid.Top is { } top)
      Assert.That(top, Is.EqualTo(double.Parse(expected[10], CultureInfo.InvariantCulture)).Within(1e-9));
  }

  [Test]
  public void TheWriters_StillWriteWhatGdalRead() {
    // Set to the fixture folder after a change to a writer; then run capture_exchange_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_EXCHANGE_GRID_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, data) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name), data);

    Assert.That(_Expected().Select(static e => e[0]).Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written().Select(static w => w.Name)));
    foreach (var (name, data) in _Written())
      Assert.That(data, Is.EqualTo(File.ReadAllBytes(_Fixture(name))), name);
  }

  [TestCaseSource(nameof(Grids))]
  public void AGridWrittenAgain_IsTheSameGrid(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    var grid = _Read(expected[0], data);
    Assert.That(_Read(expected[0], grid.Again).Values, Is.EqualTo(grid.Values));
    if (expected[0].StartsWith("written-"))
      Assert.That(grid.Again, Is.EqualTo(data));
  }

  [TestCaseSource(nameof(Grids))]
  public void TheHeaderReader_AgreesWithThePicture(string[] expected) {
    var grid = _Read(expected[0], File.ReadAllBytes(_Fixture(expected[0])));
    var info = grid.Info!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((grid.Picture.Width, grid.Picture.Height, 1)));
    Assert.That(info.BitsPerPixel, Is.EqualTo(grid.Picture.PixelData.Length * 8 / (info.Width * info.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(grid.Picture.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
  }

  [Test]
  public void TheHeaderReader_NeedsOnlyTheStartOfAFile() {
    var gxf = File.ReadAllBytes(_Fixture("baker-excerpt.gxf"));
    var packed = File.ReadAllBytes(_Fixture("written-sense3.gxf"));
    var grass = File.ReadAllBytes(_Fixture("written-gray8.asc"));
    var sigdem = File.ReadAllBytes(_Fixture("written-gray8.sigdem"));
    for (var cut = 1; cut < 90; ++cut) {
      Assert.That((GxfGridFile.ReadImageInfo(gxf[..^cut])?.Width, GxfGridFile.ReadImageInfo(gxf[..^cut])?.Height), Is.EqualTo((237, 5)));
      Assert.That(GxfGridFile.ReadImageInfo(packed[..^cut])?.Width, Is.EqualTo(60));
      Assert.That(GrassAsciiGridFile.ReadImageInfo(grass[..^cut])?.Width, Is.EqualTo(17));
      Assert.That(SigdemFile.ReadImageInfo(sigdem[..^cut])?.Width, Is.EqualTo(17));
    }

    Assert.That(GxfGridFile.ReadImageInfo(gxf[..300]), Is.Null);
    Assert.That(GrassAsciiGridFile.ReadImageInfo(grass[..30]), Is.Null);
    Assert.That(SigdemFile.ReadImageInfo(sigdem[..131]), Is.Null);
  }

  [Test]
  public void TheHeaderReader_CountsALastNumberWithoutALineEnd() {
    Assert.That(GrassAsciiGridFile.ReadImageInfo("north: 1\nsouth: 0\neast: 2\nwest: 0\nrows: 1\ncols: 2\n1 -"u8)!.Value.Width, Is.EqualTo(2));
    Assert.That(GxfGridFile.ReadImageInfo("#POINTS\n2\n#ROWS\n1\n#GRID\n1 300"u8)!.Value.BitsPerPixel, Is.EqualTo(16));
    Assert.That(GrassAsciiGridFile.ReadImageInfo("north: 1\nsouth: 0\neast: 2\nwest: 0\nrows: 1\ncols: 2\n1 300"u8)!.Value.BitsPerPixel, Is.EqualTo(16));
  }

  // ------------------------------------------------------------------------------------------
  // As a picture
  // ------------------------------------------------------------------------------------------

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  public void GreyPictures_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var (extension, write) in _Writers)
      foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 1), (7, 3), (64, 33) })
        foreach (var dark in new[] { false, true }) {
          var picture = _Picture(width, height, format, bytes, i => dark && bytes == 2 && i % 2 == 0 ? (byte)0 : (byte)(i * 73 + 5));
          var back = _Read(extension, write(picture)).Picture;
          Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)), extension);
          Assert.That(back.PixelData, Is.EqualTo(picture.PixelData), extension);
        }
  }

  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.GrayAlpha32, 4)]
  public void TransparentPixels_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var (extension, write) in _Writers)
      foreach (var dark in new[] { false, true }) {
        var picture = _Picture(6, 5, format, bytes, i => {
          var isOpaque = i / bytes % 3 != 0;
          return !isOpaque ? (byte)0 : i % bytes >= bytes / 2 ? (byte)255 : dark && bytes == 4 && i % 4 == 0 ? (byte)0 : (byte)(i * 7);
        });
        var back = _Read(extension, write(picture)).Picture;
        Assert.That(back.Format, Is.EqualTo(format), extension);
        Assert.That(back.PixelData, Is.EqualTo(picture.PixelData), extension);
      }
  }

  [Test]
  public void ThePlaceAndTheTexts_SurviveBeingAPicture() {
    var first = GxfGridFile.FromBytes(File.ReadAllBytes(_Fixture("written-plain.gxf")));
    var gxf = GxfGridFile.FromRawImage(GxfGridFile.ToRawImage(first));
    Assert.That((gxf.OriginX, gxf.OriginY, gxf.PointSeparation, gxf.RowSeparation), Is.EqualTo((first.OriginX, first.OriginY, first.PointSeparation, first.RowSeparation)));
    Assert.That((gxf.Title, gxf.UnitLength, gxf.ValueUnit, gxf.MapDatumTransform), Is.EqualTo((first.Title, first.UnitLength, first.ValueUnit, first.MapDatumTransform)));
    Assert.That(gxf.Comments.Where(static c => !c.StartsWith("Grey")), Is.EqualTo(first.Comments));
    Assert.That(gxf.MapProjection, Is.EqualTo(first.MapProjection));
    Assert.That(gxf.OtherObjects, Is.EqualTo(first.OtherObjects));

    // Rows that run up are columns of the picture.
    var upright = GxfGridFile.FromRawImage(GxfGridFile.ToRawImage(new() { Width = 1, Height = 2, Sense = -1, PointSeparation = 3, RowSeparation = 4, Numbers = [1, 2] }));
    Assert.That((upright.Sense, upright.PointSeparation, upright.RowSeparation), Is.EqualTo((1, 4d, 3d)));

    var grass = GrassAsciiGridFile.FromRawImage(GrassAsciiGridFile.ToRawImage(new() { Width = 2, Height = 1, North = 0.1, South = -5, East = 7.3, West = 1 / 3d, Numbers = [1, 2] }));
    Assert.That((grass.North, grass.South, grass.East, grass.West), Is.EqualTo((0.1, -5d, 7.3, 1 / 3d)));

    var sigdem = SigdemFile.FromRawImage(SigdemFile.ToRawImage(new() {
      Width = 2, Height = 1, EpsgCode = 32633, MinimumX = 0.1, MaximumX = 7.3, MinimumY = -5, MaximumY = 1 / 3d, CellWidth = 3.6, CellHeight = 5.3, Projection = "x", Numbers = [1, 2],
    }));
    Assert.That((sigdem.EpsgCode, sigdem.Projection, sigdem.MinimumX, sigdem.MaximumX, sigdem.MinimumY, sigdem.MaximumY, sigdem.CellWidth), Is.EqualTo((32633, "x", 0.1, 7.3, -5d, 1 / 3d, 3.6)));
  }

  // ------------------------------------------------------------------------------------------
  // GXF
  // ------------------------------------------------------------------------------------------

  /// <summary>The small grid every example of the description stores.</summary>
  private static readonly double[] _Small = [.. Enumerable.Range(0, 24).Select(static i => (3 - i / 6) * 10d + i % 6)];

  [TestCase("#POINTS\n6\n#ROWS\n4\n#GRID\n0 1 2 3 4 5\n10 11 12 13 14 15\n20 21 22 23 24 25\n30 31 32 33 34 35\n", TestName = "{m}(the least there is)")]
  [TestCase("A remark\r\n#points\r\n\r\n  6  \r\nskipped\r\n#rows\r\n4\r\n#GRID\r\n0 1 2 3\r\n4 5\r\n10 11 12 13\r\n14 15\r\n20 21 22 23\r\n24 25\r\n30 31 32 33\r\n34 35", TestName = "{m}(rows over two lines)")]
  [TestCase("#POIN\n4\n#ROWS\n6\n#SENS\n-1\n#GRID\n0 10 20 30\n1 11 21 31\n2 12 22 32\n3 13 23 33\n4 14 24 34\n5 15 25 35\n", TestName = "{m}(rows that run up)")]
  [TestCase("#POIN\n4\n#ROWS\n6\n#SENS\n2\n#GRID\n30 20 10 0\n31 21 11 1\n32 22 12 2\n33 23 13 3\n34 24 14 4\n35 25 15 5\n", TestName = "{m}(rows that run down)")]
  [TestCase("#POIN\n6\n#ROWS\n4\n#SENS\n3\n#GRID\n35 34 33 32 31 30\n25 24 23 22 21 20\n15 14 13 12 11 10\n5 4 3 2 1 0\n", TestName = "{m}(from the upper right to the left)")]
  [TestCase("#POIN\n4\n#ROWS\n6\n#SENS\n4\n#GRID\n5 15 25 35\n4 14 24 34\n3 13 23 33\n2 12 22 32\n1 11 21 31\n0 10 20 30\n", TestName = "{m}(from the lower right up)")]
  [TestCase("#POIN\n6\n#ROWS\n4\n#TRANSFORM\n0.5 -10, \"m\"\n#GRID\n20 22 24 26 28 30\n40 42 44 46 48 50\n60 62 64 66 68 70\n80 82 84 86 88 90\n", TestName = "{m}(plain numbers are transformed)")]
  [TestCase("#POIN\n6\n#ROWS\n4\n#GTYPE\n1\n#GRID\n%&'()*\n$ a remark\n/0123\n4  \n9:;<=>\nCDEFGH\n", TestName = "{m}(base 90, with a remark)")]
  public void TheGridOfTheDescription_IsReadInEveryOrder(string text) {
    var file = _Gxf(text);
    Assert.That((file.Width, file.Height), Is.EqualTo((6, 4)));
    Assert.That(file.GetValues(), Is.EqualTo(_Small));
    Assert.That(GxfGridFile.FromBytes(GxfGridFile.ToBytes(file)).GetValues(), Is.EqualTo(_Small));
  }

  [Test]
  public void ThePackedExampleOfTheDescription_IsItsPlainOne() {
    // Given the description's grid of 5 by 4 points in both forms.
    var packed = _Gxf("#POINTS\n5\n#ROWS\n4\n#TRANSFORM\n0.005,-3.835000000000000\n#GTYPE\n 3\n#GRID\n(L2(/.()H)0@*&,\n(bZ(Er(*v(-B*3P\n(Vx(p2(Ft((:*Sb\n(FD(n.(W^'^4*Pt\n").GetValues();
    var plain = _Gxf("#POINTS\n5\n#ROWS\n4\n#GRID\n135.28 122.21 119.64 163.25 199.15\n145.38 132.45 120.32 121.41 205.18\n140.13 151.48 132.91 119.12 219.67\n132.67 150.56 140.45 102.89 218.41\n").GetValues();

    // The plain form has two decimals, the packed one steps of 0.005.
    Assert.That(packed, Is.EqualTo(plain).Within(0.0051));
  }

  [Test]
  public void Runs_MayBeBrokenBetweenLines() {
    var file = _Gxf("#POINTS\n12\n#ROWS\n2\n#GTYPE\n2\n#GRID\n\"\"\n%/\n!!%&%'\n%%\"\"\n%0%&\n");
    Assert.That(file.Numbers, Is.EqualTo(new[] { 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, _Gap, _Gap, _Gap, _Gap, _Gap, _Gap, _Gap, _Gap, _Gap, _Gap, 1, 2 }));
  }

  [TestCase("-999.0", "-999.0 -999 -9.99E2 5", 3)]
  [TestCase("*", "* 7 * 5", 2)]
  [TestCase("-1e32", "-1 7 -1e+32 5", 1)]
  public void PointsWithoutData_AreToldByTextAndNumber(string dummy, string row, int gaps) {
    var file = _Gxf($"#POINTS\n4\n#ROWS\n1\n#DUMMY\n{dummy}\n#GRID\n{row}\n");
    Assert.That(file.Numbers.Count(double.IsNaN), Is.EqualTo(gaps));
    Assert.That(GxfGridFile.FromBytes(GxfGridFile.ToBytes(file)).Numbers, Is.EqualTo(file.Numbers));
  }

  [Test]
  public void LongLinesOfTheHeader_AreContinued() {
    var text = string.Join(',', Enumerable.Range(100, 60)) + " # end";
    var file = new GxfGridFile { Width = 1, Height = 1, Numbers = [1], Title = new('x', 200), MapProjection = ["name", text, "method"], UnitLength = "m,1" };
    var written = GxfGridFile.ToBytes(file);
    Assert.That(_Text(written).Split('\n').Max(static l => l.Length), Is.LessThanOrEqualTo(80));

    var again = GxfGridFile.FromBytes(written);
    Assert.That((again.Title, again.MapProjection[1]), Is.EqualTo((file.Title, text)));
    Assert.That(_Gxf("#UNIT_LENGTH\nm,\\  \n1\\\n#POINTS\n1\n#ROWS\n1\n#GRID\n1").UnitLength, Is.EqualTo("m,1"));
  }

  [Test]
  public void ValuesSpreadOverAllDigits_KeepWhatTheDigitsHold() {
    double[] values = [-118.5, 0, _Gap, 4000.25, 17.125, 3999];
    for (var digits = 1; digits <= GxfGridFile.MostDigits; ++digits) {
      var file = GxfGridFile.FromBytes(GxfGridFile.ToBytes(GxfGridFile.FromValues(3, 2, values, digits)));
      Assert.That(file.GetValues(), Is.EqualTo(values).Within(Math.Max(1e-9, file.Scale * 0.51)), $"{digits} digits");
    }

    Assert.That(GxfGridFile.FromValues(2, 1, [5, 5]).GetValues(), Is.EqualTo(new[] { 5d, 5d }));
    Assert.That(GxfGridFile.FromValues(1, 1, [_Gap]).GetValues(), Is.EqualTo(new[] { _Gap }));
    Assert.That(() => GxfGridFile.FromValues(1, 1, [1], 9), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => GxfGridFile.FromValues(1, 1, [double.PositiveInfinity]), Throws.ArgumentException);
  }

  [Test]
  public void AGridOfTheUsgs_KeepsItsHeader() {
    var file = GxfGridFile.FromBytes(File.ReadAllBytes(_Fixture("baker-excerpt.gxf")));
    Assert.That((file.Width, file.Height, file.Dummy, file.UnitLength, file.Sense), Is.EqualTo((237, 5, "-1e32", "km,1000", 1)));
    Assert.That(file.Comments, Is.Empty);
  }

  private const string _Head = "#POINTS\n2\n#ROWS\n2\n";

  [TestCase("")]
  [TestCase("#")]
  [TestCase("#POINTS\n2\n#ROWS\n2\n")]
  [TestCase("#ROWS\n2\n#GRID\n1 2\n3 4\n")]
  [TestCase("#POINTS\n0\n#ROWS\n2\n#GRID\n")]
  [TestCase("#POINTS\n#ROWS\n2\n#GRID\n")]
  [TestCase("#POINTS\n2147483647\n#ROWS\n2147483647\n#GRID\n1 2\n")]
  [TestCase("#POINTS\n100000\n#ROWS\n100\n#GTYPE\n3\n#GRID\n\"\"\"%%/!!!\n")]
  [TestCase(_Head + "#SENSE\n5\n#GRID\n1 2\n3 4\n")]
  [TestCase(_Head + "#SENSE\n0\n#GRID\n1 2\n3 4\n")]
  [TestCase(_Head + "#GTYPE\n9\n#GRID\n1 2\n3 4\n")]
  [TestCase(_Head + "#GTYPE\n-1\n#GRID\n1 2\n3 4\n")]
  [TestCase(_Head + "#XORIGIN\nnan\n#GRID\n1 2\n3 4\n")]
  [TestCase(_Head + "#TRANSFORM\nx\n#GRID\n1 2\n3 4\n")]
  [TestCase(_Head + "#GRID\n1 2\n3\n")]
  [TestCase(_Head + "#GRID\n1 2 3\n4\n")]
  [TestCase(_Head + "#GRID\n1 2\n3 4 5\n")]
  [TestCase(_Head + "#GRID\n1 2\n3 x\n")]
  [TestCase(_Head + "#GRID\n1 2\n3 inf\n")]
  [TestCase(_Head + "#GTYPE\n2\n#GRID\n%%%%\n%%%\n")]
  [TestCase(_Head + "#GTYPE\n2\n#GRID\n%%%%%%\n%%\n")]
  [TestCase(_Head + "#GTYPE\n2\n#GRID\n%%%$\n%%%%\n")]
  [TestCase(_Head + "#GTYPE\n2\n#GRID\n\"\"%(%%\n%%%%\n")]
  [TestCase(_Head + "#GTYPE\n2\n#GRID\n\"\"%%%%\n%%%%\n")]
  [TestCase(_Head + "#GTYPE\n2\n#GRID\n\"\"%'\"\"\n%%%%\n")]
  public void BrokenExchangeFiles_AreRefused(string text)
    => Assert.That(() => _Gxf(text), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  public void GridsGxfCannotHold_AreRefused() {
    static void Refuses(GxfGridFile file) => Assert.That(() => GxfGridFile.ToBytes(file), Throws.ArgumentException);
    Refuses(new() { Width = 2, Height = 1, Numbers = [1] });
    Refuses(new() { Width = 1, Height = 1, Numbers = [double.PositiveInfinity] });
    Refuses(new() { Width = 1, Height = 1, Numbers = [5], Dummy = "5.0" });
    Refuses(new() { Width = 1, Height = 1, Numbers = [5], Dummy = "a b" });
    Refuses(new() { Width = 1, Height = 1, Numbers = [5], Sense = 0 });
    Refuses(new() { Width = 1, Height = 1, Numbers = [90], Digits = 1 });
    Refuses(new() { Width = 1, Height = 1, Numbers = [0.5], Digits = 1 });
    Refuses(new() { Width = 1, Height = 1, Numbers = [-1], Digits = 1 });
    Refuses(new() { Width = 1, Height = 1, Numbers = [1], Scale = _Gap });
    Refuses(new() { Width = 1, Height = 1, Numbers = [1], Title = "a\nb" });
    Refuses(new() { Width = 1, Height = 1, Numbers = [1], Comments = ["#POINTS"] });
    Refuses(new() { Width = 1, Height = 1, Numbers = [1], UnitLength = "m,1\\" });
    Refuses(new() { Width = 1, Height = 1, Numbers = [1], MapProjection = ["a", "b", "c", "d"] });
    Refuses(new() { Width = 1, Height = 1, Numbers = [1], OtherObjects = ["no label"] });
  }

  [TestCase("#POINTS\n2\n#ROWS\n2\n", true)]
  [TestCase("free text\r\n#ROWS\r\n  12\r\n#poin\r\n3", true)]
  [TestCase("free text\n#POINTS\n2\n#RO", null)]
  [TestCase("#TITLE                     ", null)]
  [TestCase("#POINTS\n2\n#GRID\n1 2", false)]
  [TestCase("#POINTS of view\nare many\n", false)]
  [TestCase("#POINTS\n2\0", false)]
  public void TheSignature_IsTheSizeUnderItsLabels(string text, bool? expected)
    => Assert.That(GxfGridFile.MatchesSignature(Encoding.ASCII.GetBytes(text)), Is.EqualTo(expected));

  // ------------------------------------------------------------------------------------------
  // GRASS ASCII
  // ------------------------------------------------------------------------------------------

  private const string _Region = "north: 30\nsouth: 10\neast: 9\nwest: -1\nrows: 2\ncols: 3\n";

  [TestCase("1 2 3\n4 * 6\n", TestName = "{m}(the usual word)")]
  [TestCase("1 2\n3 4\n*\n6", TestName = "{m}(rows over several lines)")]
  [TestCase("null: -9999\n1 2 3\n4 -9999.0 6\n", TestName = "{m}(a number)")]
  [TestCase("null: none\ntype: float\nanything: else\n1.0 2 3\n4 NONE 6\n", TestName = "{m}(a word and a type)")]
  [TestCase("multiplier: 2.\n0.5 1 1.5\n2 1.70141E+038 3\n", TestName = "{m}(a multiplier and the blank of Surfer)")]
  public void GrassGrids_AreReadRowByRow(string rest) {
    var file = _Grass(_Region + rest);
    Assert.That((file.Width, file.Height, file.North, file.South, file.East, file.West), Is.EqualTo((3, 2, 30d, 10d, 9d, -1d)));
    Assert.That(file.GetValues(), Is.EqualTo(new[] { 1, 2, 3, 4, _Gap, 6 }));
    Assert.That(GrassAsciiGridFile.FromBytes(GrassAsciiGridFile.ToBytes(file)).GetValues(), Is.EqualTo(file.GetValues()));
  }

  [Test]
  public void EdgesInDegrees_AreAngles() {
    var file = _Grass("north: 45:30:36N\nsouth: 10:15S\neast: 12e\nwest: 100:00:00.9W\nrows: 1\ncols: 1\n5\n");
    Assert.That((file.North, file.South, file.East), Is.EqualTo((45.51, -10.25, 12d)));
    Assert.That(file.West, Is.EqualTo(-100.00025).Within(1e-12));
  }

  [TestCase("")]
  [TestCase("north: 30\nsouth: 10\neast: 9\nwest: -1\nrows: 2\n1 2\n3 4\n")]
  [TestCase("north: 30X\nsouth: 10\neast: 9\nwest: -1\nrows: 1\ncols: 1\n1\n")]
  [TestCase("north: 30:61N\nsouth: 10\neast: 9\nwest: -1\nrows: 1\ncols: 1\n1\n")]
  [TestCase("north: 30\nsouth: 10\neast: 9\nwest: -1\nrows: 2147483647\ncols: 2147483647\n1\n")]
  [TestCase("north: 30\nsouth: 10\neast: 9\nwest: -1\nrows: 0\ncols: 1\n1\n")]
  [TestCase(_Region + "1 2 3\n4 5\n")]
  [TestCase(_Region + "1 2 3\n4 5 6 7\n")]
  [TestCase(_Region + "1 2 3\n4 x 6\n")]
  [TestCase(_Region + "multiplier: x\n1 2 3\n4 5 6\n")]
  [TestCase(_Region + "type: picture\n1 2 3\n4 5 6\n")]
  [TestCase(_Region + "null: a:b\n1 2 3\n4 5 6\n")]
  public void BrokenGrassGrids_AreRefused(string text)
    => Assert.That(() => _Grass(text), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  public void GridsGrassCannotHold_AreRefused() {
    static void Refuses(GrassAsciiGridFile file) => Assert.That(() => GrassAsciiGridFile.ToBytes(file), Throws.ArgumentException);
    Refuses(new() { Width = 2, Height = 1, Numbers = [1] });
    Refuses(new() { Width = 1, Height = 1, Numbers = [double.NegativeInfinity] });
    Refuses(new() { Width = 1, Height = 1, Numbers = [5], Null = "5.0" });
    Refuses(new() { Width = 1, Height = 1, Numbers = [5], Null = "no data" });
    Refuses(new() { Width = 2, Height = 1, Numbers = [-9999, _Gap] });
    Refuses(new() { Width = 1, Height = 1, Numbers = [5], Type = "byte" });
    Refuses(new() { Width = 1, Height = 1, Numbers = [5], North = _Gap });
  }

  [TestCase(_Region, true)]
  [TestCase("ROWS:3\ncols:  7\n", true)]
  [TestCase("north:      220600\nsou", null)]
  [TestCase("north: 1", null)]
  [TestCase("north: up\nsouth: down\n", false)]
  [TestCase("north: 1\ncolour: 2\n", false)]
  [TestCase("ncols 4\nnrows 5\n", false)]
  [TestCase("", false)]
  public void TheSignature_IsTwoLinesOfARegion(string text, bool? expected)
    => Assert.That(GrassAsciiGridFile.MatchesSignature(Encoding.ASCII.GetBytes(text)), Is.EqualTo(expected));

  // ------------------------------------------------------------------------------------------
  // SIGDEM
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Heights_AreNumbersInStepsFromTheLowestRowUp() {
    // Given a header laid out by hand.
    var data = new byte[132 + 16];
    "SIGDEM"u8.CopyTo(data);
    data[7] = 2;
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), 3005);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(44), 100);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(52), 4);
    BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(92), 77);
    data[111] = data[115] = 2;
    foreach (var (i, number) in new[] { 1, int.MinValue, -2, 8 }.Index())
      BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(132 + i * 4), number);

    var file = SigdemFile.FromBytes(data);
    Assert.That((file.Version, file.EpsgCode, file.MaximumY), Is.EqualTo(((short)2, 3005, 77d)));
    Assert.That(file.GetValues(), Is.EqualTo(new[] { 99.5, 102, 100.25, _Gap }));
    Assert.That(SigdemFile.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  public void HeightsInMetres_AreRoundedToTheScale() {
    var file = SigdemFile.FromValues(2, 2, [1.2345, -7, _Gap, 8848.86], 100, 10);
    Assert.That(file.Numbers, Is.EqualTo(new[] { -877, -1700, int.MinValue, 883886 }));
    Assert.That((file.MinimumZ, file.MaximumZ), Is.EqualTo((-7d, 8848.86)).Within(1e-9));
    Assert.That(() => SigdemFile.FromValues(1, 1, [3e6]), Throws.ArgumentException);
    Assert.That(() => SigdemFile.FromValues(1, 1, [1], 0), Throws.InstanceOf<ArgumentException>());
  }

  [Test]
  public void TheCoordinateSystem_LiesBesideAGridWithoutACode() {
    var directory = Directory.CreateTempSubdirectory("sigdem");
    try {
      var target = new FileInfo(Path.Combine(directory.FullName, "a.sigdem"));
      var projection = new FileInfo(Path.ChangeExtension(target.FullName, ".prj"));
      void Write(SigdemFile file) {
        File.WriteAllBytes(target.FullName, SigdemFile.ToBytes(file));
        SigdemFile.WriteCompanions(file, target);
      }

      Write(new() { Width = 1, Height = 1, Numbers = [1], EpsgCode = 4326 });
      Assert.That(File.Exists(projection.FullName), Is.False);

      Write(new() { Width = 1, Height = 1, Numbers = [1] });
      Assert.That(SigdemFile.FromFile(target).Projection, Does.StartWith("LOCAL_CS"));

      Write(new() { Width = 1, Height = 1, Numbers = [1], Projection = "PROJCS[\"Ü\"]" });
      Assert.That(SigdemFile.FromFile(target).Projection, Is.EqualTo("PROJCS[\"Ü\"]"));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  public void BrokenSigdemGrids_AreRefused() {
    var data = File.ReadAllBytes(_Fixture("written-heights.sigdem"));
    for (var length = 0; length < data.Length; ++length)
      Assert.That(() => SigdemFile.FromBytes(data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} bytes");

    foreach (var (at, value) in new[] { (0, 'X'), (7, 3), (7, 0), (44, 0x7F), (52, 0x7F), (108, 0x80), (108, 0x7F), (111, 0), (115, 0), (115, 3) }) {
      var broken = (byte[])data.Clone();
      broken[at] = (byte)value;
      if (at is 44 or 52)
        broken[at + 1] = 0xF0;
      Assert.That(() => SigdemFile.FromBytes(broken), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty, $"{value} at {at}");
    }

    Assert.That(() => SigdemFile.ToBytes(new() { Width = 2, Height = 1, Numbers = [1] }), Throws.ArgumentException);
    Assert.That(() => SigdemFile.ToBytes(new() { Width = 1, Height = 1, Numbers = [1], Version = 3 }), Throws.ArgumentException);
    Assert.That(() => SigdemFile.ToBytes(new() { Width = 1, Height = 1, Numbers = [1], ScaleZ = _Gap }), Throws.ArgumentException);
  }
}
