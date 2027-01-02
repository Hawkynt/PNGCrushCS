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

namespace FileFormat.TerrainGrid.Tests;

[TestFixture]
[Category("Unit")]
public sealed class TerrainGridTests {

  /// <summary>A ZMap Plus header of two columns with three rows, for values of eight characters with two decimals.</summary>
  private const string _Head = "! remark\n@GRID FILE, GRID, 2\n8, -999.25, , 2, 1\n3, 2, 0, 200, 0, 300\n0.0, 0.0, 0.0\n@\n";

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TerrainGridFixtures", name);

  private static ZMapGridFile _Text(string text) => ZMapGridFile.FromBytes(Encoding.Latin1.GetBytes(text));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  private static RawImage _Gray8 => _Picture(17, 5, PixelFormat.Gray8, 1, static i => (byte)(i * 3));
  private static RawImage _Gray16 => _Picture(9, 4, PixelFormat.Gray16, 2, static i => (byte)(i * 37));
  private static RawImage _Alpha => _Picture(4, 3, PixelFormat.GrayAlpha16, 2, static i => (byte)(i % 2 == 0 ? i * 9 : i % 3 == 0 ? 0 : 255));

  /// <summary>Draws a file of either format.</summary>
  private static RawImage _Draw(byte[] data) => data[0] == 'b' ? BinaryTerrainFile.ToRawImage(BinaryTerrainFile.FromBytes(data)) : ZMapGridFile.ToRawImage(ZMapGridFile.FromBytes(data));

  private static ImageInfo? _Info(byte[] data) => data[0] == 'b' ? BinaryTerrainFile.ReadImageInfo(data) : ZMapGridFile.ReadImageInfo(data);

  private static readonly Func<RawImage, byte[]>[] _Writers = [
    static image => BinaryTerrainFile.ToBytes(BinaryTerrainFile.FromRawImage(image)),
    static image => ZMapGridFile.ToBytes(ZMapGridFile.FromRawImage(image)),
  ];

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>The grids whose written form is kept as a fixture for GDAL to have read.</summary>
  private static IEnumerable<(string Name, byte[] Data)> _Written() {
    yield return ("written-gray8.bt", _Writers[0](_Gray8));
    yield return ("written-gray16.bt", _Writers[0](_Gray16));
    yield return ("written-alpha.bt", _Writers[0](_Alpha));
    yield return ("written-gray8.zmap", _Writers[1](_Gray8));
    yield return ("written-gray16.zmap", _Writers[1](_Gray16));
    yield return ("written-alpha.zmap", _Writers[1](_Alpha));
    yield return ("written-int16-1.2.bt", BinaryTerrainFile.ToBytes(new() {
      MinorVersion = 2, Width = 3, Height = 2, NumberType = BinaryTerrainNumbers.Int16, UtmZone = -33, Datum = 23,
      Left = 1.5, Right = 91.5, Bottom = -20, Top = 40, Numbers = [-32768, 32767, 1, 2, 3, -4],
    }));
    yield return ("written-int32-1.3.bt", BinaryTerrainFile.ToBytes(new() {
      Width = 2, Height = 3, NumberType = BinaryTerrainNumbers.Int32, HorizontalUnits = 2, Datum = 6269, Scale = 0.3048f,
      Left = -1e6, Right = 1e6, Bottom = 0.25, Top = 7.75, Numbers = [int.MinValue, int.MaxValue, 0, -32768, 70000, -1],
    }));
    yield return ("written-single-1.3.bt", BinaryTerrainFile.ToBytes(new() {
      Width = 3, Height = 2, NumberType = BinaryTerrainNumbers.Single, Left = 10, Right = 13, Bottom = 50, Top = 52, HorizontalUnits = 0, Datum = 6326,
      Scale = 2, Numbers = [0.5, -32768, 3e38f, 1e-30f, -7.25, 0],
    }));
    yield return ("written-heights.zmap", ZMapGridFile.ToBytes(new() {
      Width = 3, Height = 2, MinimumX = 0.1, MaximumX = 7.3, MinimumY = -1e-7, MaximumY = 1 / 3d, NoData = -9999, FieldWidth = 9, Decimals = 2, ValuesPerLine = 5,
      Name = "Höhen", Comments = [" first", ""], Values = [double.NaN, 1.25, -1 / 3d, 1e20, -12345.75, 0],
    }));
  }

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> Grids() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(Grids))]
  public void EveryNumberAndTheBoundaries_AgreeWithGdal(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    double[] numbers, bounds;
    (int, int) size;
    if (expected[1] == "BT") {
      var file = BinaryTerrainFile.FromBytes(data);
      (size, numbers, bounds) = ((file.Width, file.Height), file.Numbers, [file.Left, file.Right, file.Bottom, file.Top]);
      Assert.That(expected[4], Is.EqualTo(file.NumberType switch { BinaryTerrainNumbers.Int16 => "int16", BinaryTerrainNumbers.Int32 => "int32", _ => "float32" }));
    } else {
      var file = ZMapGridFile.FromBytes(data);
      (size, bounds) = ((file.Width, file.Height), [file.MinimumX, file.MaximumX, file.MinimumY, file.MaximumY]);
      numbers = [.. file.Values.Select(v => double.IsNaN(v) ? file.NoData!.Value : v)];
      Assert.That(file.NoData, Is.EqualTo(Number(9)));
    }

    Assert.That(size, Is.EqualTo((int.Parse(expected[2]), int.Parse(expected[3]))));
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(numbers))), Is.EqualTo(expected[10]).IgnoreCase);
    Assert.That(bounds, Is.EqualTo(new[] { Number(5), Number(6), Number(7), Number(8) }).Within(1e-9));
  }

  [Test]
  public void TheWriters_StillWriteWhatGdalRead() {
    // Set to the fixture folder after a change to a writer; then run capture_terrain_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_TERRAIN_GRID_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, data) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name), data);

    Assert.That(_Expected().Select(static e => e[0]).Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written().Select(static w => w.Name)));
    foreach (var (name, data) in _Written())
      Assert.That(data, Is.EqualTo(File.ReadAllBytes(_Fixture(name))), name);
  }

  [TestCaseSource(nameof(Grids))]
  public void AGridWrittenAgain_IsTheSameGrid(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    if (expected[1] == "BT") {
      Assert.That(BinaryTerrainFile.ToBytes(BinaryTerrainFile.FromBytes(data)), Is.EqualTo(data));
      return;
    }

    var file = ZMapGridFile.FromBytes(data);
    var written = ZMapGridFile.ToBytes(file);
    var again = ZMapGridFile.FromBytes(written);
    Assert.That(again.Values, Is.EqualTo(file.Values));
    Assert.That((again.Name, again.NoData, again.Decimals, again.FieldWidth, again.ValuesPerLine), Is.EqualTo((file.Name, file.NoData, file.Decimals, file.FieldWidth, file.ValuesPerLine)));
    Assert.That((again.MinimumX, again.MaximumX, again.MinimumY, again.MaximumY), Is.EqualTo((file.MinimumX, file.MaximumX, file.MinimumY, file.MaximumY)));
    Assert.That(again.Comments, Is.EqualTo(file.Comments));
    if (expected[0].StartsWith("written-"))
      Assert.That(written, Is.EqualTo(data));
  }

  [TestCaseSource(nameof(Grids))]
  public void TheHeaderReader_AgreesWithThePicture(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    var image = _Draw(data);
    var info = _Info(data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((image.Width, image.Height, 1)));
    Assert.That(info.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(image.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
  }

  [TestCase("crater-excerpt.bt", 256, 24, 20)]
  [TestCase("crater-excerpt.bt", 300, 24, 20)]
  [TestCase("NStopo-excerpt.dat", 420, 5, 208)]
  [TestCase("NStopo-excerpt.dat", 5000, 5, 208)]
  public void TheHeaderReader_NeedsOnlyTheStartOfAFile(string name, int length, int width, int height) {
    var data = File.ReadAllBytes(_Fixture(name));
    var info = _Info(data[..length])!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((width, height)));
    Assert.That(_Info(data[..100]), Is.Null);
  }

  // ------------------------------------------------------------------------------------------
  // As a picture
  // ------------------------------------------------------------------------------------------

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  public void GreyPictures_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var write in _Writers)
      foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 1), (7, 3), (64, 33) })
        foreach (var dark in new[] { false, true }) {
          var picture = _Picture(width, height, format, bytes, i => dark && bytes == 2 && i % 2 == 0 ? (byte)0 : (byte)(i * 73 + 5));
          var back = _Draw(write(picture));
          Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
          Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
        }
  }

  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.GrayAlpha32, 4)]
  public void TransparentPixels_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var write in _Writers)
      foreach (var dark in new[] { false, true }) {
        var picture = _Picture(6, 5, format, bytes, i => {
          var isOpaque = i / bytes % 3 != 0;
          return !isOpaque ? (byte)0 : i % bytes >= bytes / 2 ? (byte)255 : dark && bytes == 4 && i % 4 == 0 ? (byte)0 : (byte)(i * 7);
        });
        var back = _Draw(write(picture));
        Assert.That(back.Format, Is.EqualTo(format));
        Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
      }
  }

  [Test]
  public void ThePlaceAndTheTexts_SurviveBeingAPicture() {
    var terrain = BinaryTerrainFile.FromRawImage(BinaryTerrainFile.ToRawImage(new() {
      Width = 2, Height = 1, Left = 0.1, Right = 7.3, Bottom = -5, Top = 1 / 3d, HorizontalUnits = 3, UtmZone = -7, Datum = 6269, Scale = 0.3048f,
      Projection = "LOCAL_CS[\"x\"]", Numbers = [1, 2],
    }));
    Assert.That((terrain.Left, terrain.Right, terrain.Bottom, terrain.Top), Is.EqualTo((0.1, 7.3, -5d, 1 / 3d)));
    Assert.That((terrain.HorizontalUnits, terrain.UtmZone, terrain.Datum, terrain.Scale, terrain.Projection), Is.EqualTo(((short)3, (short)-7, (short)6269, 0.3048f, "LOCAL_CS[\"x\"]")));

    var map = ZMapGridFile.FromRawImage(ZMapGridFile.ToRawImage(new() {
      Width = 2, Height = 1, MinimumX = 0.1, MaximumX = 7.3, MinimumY = -5, MaximumY = 1 / 3d, Name = "Top", Comments = ["a", "", " b"], Values = [1, 2],
    }));
    Assert.That((map.MinimumX, map.MaximumX, map.MinimumY, map.MaximumY, map.Name), Is.EqualTo((0.1, 7.3, -5d, 1 / 3d, "Top")));
    Assert.That(map.Comments, Is.EqualTo(new[] { "a", "", " b" }));
  }

  // ------------------------------------------------------------------------------------------
  // Binary Terrain
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Numbers_RunUpTheColumnsFromTheWest() {
    var data = new byte[256 + 12];
    "binterr1.1"u8.CopyTo(data);
    data[10] = 2;
    data[14] = 3;
    data[18] = 2;
    for (var i = 0; i < 6; ++i)
      data[256 + i * 2] = (byte)(i + 1);

    Assert.That(BinaryTerrainFile.FromBytes(data).Numbers, Is.EqualTo(new double[] { 3, 6, 2, 5, 1, 4 }));
  }

  [Test]
  public void TheFirstVersion_HasItsOwnHeader() {
    // Given a header laid out by hand after the description of version 1.0.
    var data = new byte[256 + 8];
    "binterr1.0"u8.CopyTo(data);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 1);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 2);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), 4);
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(22), 1);
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(24), -12);
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(26 + i * 4), 100.5f + i);
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(42), 1);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(256), 1.5f);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(260), -2.25f);

    var file = BinaryTerrainFile.FromBytes(data);
    Assert.That((file.MinorVersion, file.NumberType, file.HorizontalUnits, file.UtmZone), Is.EqualTo((0, BinaryTerrainNumbers.Single, (short)1, (short)-12)));
    Assert.That((file.Left, file.Right, file.Bottom, file.Top), Is.EqualTo((100.5, 101.5, 102.5, 103.5)));
    Assert.That(file.Numbers, Is.EqualTo(new[] { -2.25, 1.5 }));
    Assert.That(BinaryTerrainFile.ToBytes(file), Is.EqualTo(data));
  }

  [TestCase(0f, 3d)]
  [TestCase(1f, 3d)]
  [TestCase(0.5f, 1.5)]
  public void Heights_AreNumbersTimesTheScale(float scale, double expected) {
    var file = BinaryTerrainFile.FromBytes(BinaryTerrainFile.ToBytes(new() { Width = 2, Height = 1, Scale = scale, Numbers = [3, -32768] }));
    Assert.That(file.Scale, Is.EqualTo(scale));
    Assert.That(file.GetHeights(), Is.EqualTo(new[] { expected, double.NaN }));
  }

  [Test]
  public void TheUnusedRestOfAHeader_IsKept() {
    var data = File.ReadAllBytes(_Fixture("written-int16-1.2.bt"));
    data[62] = 7;
    data[255] = 9;
    Assert.That(BinaryTerrainFile.ToBytes(BinaryTerrainFile.FromBytes(data)), Is.EqualTo(data));
  }

  [Test]
  public void TheCoordinateSystem_LiesBesideTheFile() {
    var directory = Directory.CreateTempSubdirectory("terrain");
    try {
      var target = new FileInfo(Path.Combine(directory.FullName, "a.bt"));
      var file = new BinaryTerrainFile { Width = 1, Height = 1, Numbers = [1], Projection = "PROJCS[\"Ü\"]" };
      File.WriteAllBytes(target.FullName, BinaryTerrainFile.ToBytes(file));
      BinaryTerrainFile.WriteCompanions(file, target);
      var again = BinaryTerrainFile.FromFile(target);
      Assert.That((again.HasExternalProjection, again.Projection), Is.EqualTo((true, file.Projection)));

      // A header that refers to no such file has none, whatever lies there.
      File.WriteAllBytes(target.FullName, BinaryTerrainFile.ToBytes(new() { Width = 1, Height = 1, Numbers = [1] }));
      Assert.That(BinaryTerrainFile.FromFile(target).Projection, Is.Null);
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  public void BinaryTerrainCutAnywhere_IsRefused() {
    foreach (var name in new[] { "crater-excerpt.bt", "written-int16-1.2.bt" }) {
      var data = File.ReadAllBytes(_Fixture(name));
      for (var length = 0; length < data.Length; ++length)
        Assert.That(() => BinaryTerrainFile.FromBytes(data[..length]), Throws.TypeOf<InvalidDataException>(), $"{name}, {length} bytes");
    }
  }

  [TestCase(9, '4')]
  [TestCase(7, '2')]
  [TestCase(10, 0)]
  [TestCase(13, 0x80)]
  [TestCase(13, 0x7F)]
  [TestCase(17, 0x7F)]
  [TestCase(18, 3)]
  [TestCase(18, 8)]
  [TestCase(20, 1)]
  public void WrongNumbersInABinaryHeader_AreRefused(int at, int value) {
    var data = File.ReadAllBytes(_Fixture("written-int16-1.2.bt"));
    data[at] = (byte)value;
    Assert.That(() => BinaryTerrainFile.FromBytes(data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
  }

  [Test]
  public void GridsBinaryTerrainCannotHold_AreRefused() {
    static byte[] Write(BinaryTerrainNumbers type, double number) => BinaryTerrainFile.ToBytes(new() { Width = 1, Height = 1, NumberType = type, Numbers = [number] });
    Assert.That(() => Write(BinaryTerrainNumbers.Int16, 32768), Throws.ArgumentException);
    Assert.That(() => Write(BinaryTerrainNumbers.Int16, 0.5), Throws.ArgumentException);
    Assert.That(() => Write(BinaryTerrainNumbers.Int32, double.NaN), Throws.ArgumentException);
    Assert.That(() => Write(BinaryTerrainNumbers.Single, 1e300), Throws.ArgumentException);
    Assert.That(() => BinaryTerrainFile.ToBytes(new() { Width = 2, Height = 1, Numbers = [1] }), Throws.ArgumentException);
    Assert.That(() => BinaryTerrainFile.ToBytes(new() { MinorVersion = 4, Width = 1, Height = 1, Numbers = [1] }), Throws.ArgumentException);
    Assert.That(() => BinaryTerrainFile.ToBytes(new() { Width = 1, Height = 1, Numbers = [1], Reserved = new byte[191] }), Throws.ArgumentException);
  }

  // ------------------------------------------------------------------------------------------
  // ZMap Plus
  // ------------------------------------------------------------------------------------------

  [TestCase("    1.00    2.00\n    3.00\n    4.00    5.00\n    6.00\n", TestName = "{m}(a new line for each column)")]
  [TestCase("    1.00    2.00\n    3.00    4.00\n    5.00    6.00\n", TestName = "{m}(columns without a new line)")]
  [TestCase("1.0 2.0 3.0 4.0 5.0 6.0", TestName = "{m}(fields narrower than stated)")]
  [TestCase("     100     200\r\n     300\r\n     400     500\r\n     600\r\n", TestName = "{m}(decimal points left out)")]
  [TestCase("+ Grid data starts here\n\n    1.00    2.00\n    3.00\n!x\n    4.00    5.00\n    6.00", TestName = "{m}(remarks and empty lines between)")]
  [TestCase("  1.0E+0  0.2E+1\n      3.\n+4.00000+5.00000\n    6.00\n", TestName = "{m}(exponents and signs)")]
  public void Values_RunDownTheColumnsFromTheWest(string values)
    => Assert.That(_Text(_Head + values).Values, Is.EqualTo(new double[] { 1, 4, 2, 5, 3, 6 }));

  [Test]
  public void ValuesWithoutBlanksBetween_AreParted() {
    Assert.That(_Text(_Head + "12345.25-1234.50\n    3.00\n-1234.7598765.43\n-999.25  \n").Values, Is.EqualTo(new[] { 12345.25, -1234.75, -1234.5, 98765.43, 3, double.NaN }));

    var file = _Text(_Head.Replace("2, 1\n", "2, 4\n") + "   12345.25-1234.50\n       3.00\n   -1234.7598765.43\n       6.00");
    Assert.That(file.Values, Is.EqualTo(new[] { 12345.25, -1234.75, -1234.5, 98765.43, 3, 6 }));
    Assert.That(ZMapGridFile.FromBytes(ZMapGridFile.ToBytes(file)).Values, Is.EqualTo(file.Values));
  }

  [TestCase("8, -999.25, , 2, 1", "-999.25", "-99925")]
  [TestCase("8, -999, , 2, 1", "-999", "-999.00")]
  [TestCase("8, 1E+30, , 2, 1", "1.0E+30", "1e30")]
  [TestCase("8, , VOID, 2, 1", "VOID", "void")]
  public void NodesWithoutData_AreTransparent(string format, string first, string second) {
    var file = _Text(_Head.Replace("8, -999.25, , 2, 1", format) + $"{first,8}{5.0,8:F2}\n{6.0,8:F2}\n{second,8}{7.0,8:F2}\n{8.0,8:F2}");
    Assert.That(file.Values, Is.EqualTo(new[] { double.NaN, double.NaN, 5, 7, 6, 8 }));
    Assert.That(ZMapGridFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 0, 5, 255, 7, 255, 6, 255, 8, 255 }));
    Assert.That(ZMapGridFile.FromBytes(ZMapGridFile.ToBytes(file)).Values, Is.EqualTo(file.Values));
  }

  [Test]
  public void HeaderLines_MayEndWithACommaAndHoldCommasInTheName() {
    var file = _Text("@a, b ,GRID, 1,\n8, 1E+30, , 2, 1,\n1, 1, 0, 1, 0, 1,\n0, 0, 0,\n@\n1.00");
    Assert.That((file.Name, file.ValuesPerLine, file.Values[0]), Is.EqualTo(("a,b", 1, 1d)));
    Assert.That(_Text("@a,GRID, 1\n\n8, 9, NO DATA, 2, 1\n\n1, 1, 0, 1, 0, 1\n@\n1.00"), Has.Property("NoDataText").EqualTo("NO DATA").And.Property("Values").EqualTo(new[] { 1d }));
  }

  [Test]
  public void ALandmarkGrid_IsAMapOfAlaska() {
    var file = ZMapGridFile.FromBytes(File.ReadAllBytes(_Fixture("NStopo-excerpt.dat")));
    Assert.That(file.Name, Is.EqualTo(@".\DATA\NStopo.dat"));
    Assert.That(file.Comments[1], Is.EqualTo(" Created/converted by Oasis Montaj, Geosoft Inc."));

    // Nodes lie 3000 metres apart in the twin of this grid in another format, so the boundaries are those of the outermost nodes.
    Assert.That((file.MaximumX - file.MinimumX) / (file.Width - 1), Is.EqualTo(3000));
    Assert.That((file.MaximumY - file.MinimumY) / (file.Height - 1), Is.EqualTo(3000));
  }

  [TestCase("")]
  [TestCase("!")]
  [TestCase("@GRID FILE, GRID, 2")]
  [TestCase("@GRID FILE, POIN, 2\n8, 1, , 2, 1\n1, 1, 0, 1, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("@GRID FILE, GRID, 0\n8, 1, , 2, 1\n1, 1, 0, 1, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("@GRID FILE, GRID, 2\n0, 1, , 2, 1\n1, 1, 0, 1, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("@GRID FILE, GRID, 2\n8, 1, 2, 1\n1, 1, 0, 1, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("@GRID FILE, GRID, 2\n8, 1, , 2, 1\n-1, 1, 0, 1, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("@GRID FILE, GRID, 2\n8, 1, , 2, 1\n2147483647, 2147483647, 0, 1, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("@GRID FILE, GRID, 2\n8, 1, , 2, 1\n1, 1, 0, x, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("@GRID FILE, GRID, 2\n8, 1, , 2, 1\n1, 1, 0, 1, 0, 1\n0, 0, 0\n1.00")]
  [TestCase("@GRID FILE, GRID, 2\n8, 1, , 2, 255\n1, 2, 0, 1, 0, 1\n0, 0, 0\n@\n1234567.1234567.")]
  [TestCase("@GRID FILE, GRID, 2\n8, , NO DATA, 2, 1\n1, 1, 0, 1, 0, 1\n0, 0, 0\n@\n1.00")]
  [TestCase("\n@GRID FILE, GRID, 2\n8, 1, , 2, 1")]
  [TestCase(_Head)]
  [TestCase(_Head + "    1.00    2.00\n    3.00\n    4.00    5.00\n")]
  [TestCase(_Head + "    1.00    2.00\n    3.00\n    4.00    5.00\n    6.00    7.00\n")]
  [TestCase(_Head + "    1.00    2.00\n    3.00\n    4.00    5.00\n    6.0x\n")]
  [TestCase(_Head + "12345678901.00    2.00\n    3.00\n    4.00    5.00\n")]
  [TestCase(_Head + "12345.25-1234.50        -1234.50\n    3.00\n    4.00    5.00\n    6.00")]
  [TestCase(_Head + "     inf    2.00\n    3.00\n    4.00    5.00\n    6.00\n")]
  public void BrokenTexts_AreRefused(string text)
    => Assert.That(() => _Text(text), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  public void AGridCutWithinAnyValueButTheLast_IsRefused() {
    var data = File.ReadAllBytes(_Fixture("rms-surface.zmap"));
    var last = data.AsSpan().TrimEnd("\r\n "u8).LastIndexOf((byte)' ') + 1;
    for (var length = 0; length <= last; ++length)
      Assert.That(() => ZMapGridFile.FromBytes(data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} bytes");
  }

  [Test]
  public void GridsZMapPlusCannotHold_AreRefused() {
    static void Refuses(ZMapGridFile file) => Assert.That(() => ZMapGridFile.ToBytes(file), Throws.ArgumentException);
    Refuses(new() { Width = 2, Height = 1, Values = [1] });
    Refuses(new() { Width = 1, Height = 1, Values = [double.PositiveInfinity] });
    Refuses(new() { Width = 1, Height = 1, Values = [5], NoData = 5 });
    Refuses(new() { Width = 1, Height = 1, Values = [5], MaximumX = double.NaN });
    Refuses(new() { Width = 1, Height = 1, Values = [5], Name = "a\nb" });
    Refuses(new() { Width = 1, Height = 1, Values = [5], Comments = ["a\rb"] });
    Refuses(new() { Width = 1, Height = 1, Values = [5], NoDataText = "no data" });
    Refuses(new() { Width = 1, Height = 1, Values = [5], FieldWidth = 0 });
  }

  [TestCase("!", null)]
  [TestCase("! a remark\n! ano", null)]
  [TestCase("! a remark\n@GRID FI", null)]
  [TestCase("! a remark\r\n@GRID FILE, GRID, 4\r\n", true)]
  [TestCase("@GRID FILE,grid,4", true)]
  [TestCase("@GRID FILE, POINT, 4\n", false)]
  [TestCase("! a remark\nncols 4\n", false)]
  [TestCase("ncols 4", false)]
  public void TheSignature_IsTheFirstLineThatIsNoRemark(string text, bool? expected)
    => Assert.That(ZMapGridFile.MatchesSignature(Encoding.ASCII.GetBytes(text)), Is.EqualTo(expected));
}
