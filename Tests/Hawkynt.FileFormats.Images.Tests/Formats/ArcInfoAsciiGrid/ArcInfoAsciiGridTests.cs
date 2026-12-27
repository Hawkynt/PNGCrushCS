using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ArcInfoAsciiGrid.Tests;

[TestFixture]
public sealed class ArcInfoAsciiGridTests {

  private const string _Head = "ncols 3\nnrows 2\nxllcorner 10\nyllcorner 20\ncellsize 5\n";

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "ArcInfoAsciiGridFixtures", name);

  private static ArcInfoAsciiGridFile _Read(string text) => ArcInfoAsciiGridReader.FromBytes(Encoding.ASCII.GetBytes(text));

  private static ArcInfoAsciiGridFile _Again(ArcInfoAsciiGridFile file) => ArcInfoAsciiGridReader.FromBytes(ArcInfoAsciiGridWriter.ToBytes(file));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>The grids whose written form is kept as a fixture for GDAL to have read.</summary>
  private static readonly Dictionary<string, Func<ArcInfoAsciiGridFile>> _Written = new() {
    ["written-gray8.asc"] = () => ArcInfoAsciiGridFile.FromRawImage(_Picture(17, 5, PixelFormat.Gray8, 1, i => (byte)(i * 3))),
    ["written-gray16.asc"] = () => ArcInfoAsciiGridFile.FromRawImage(_Picture(9, 4, PixelFormat.Gray16, 2, i => (byte)(i * 37))),
    ["written-gray16-dark.asc"] = () => ArcInfoAsciiGridFile.FromRawImage(_Picture(5, 2, PixelFormat.Gray16, 2, i => (byte)(i % 2 * i))),
    ["written-alpha.asc"] = () => ArcInfoAsciiGridFile.FromRawImage(_Picture(4, 3, PixelFormat.GrayAlpha16, 2, i => (byte)(i % 2 == 0 ? i * 9 : i % 3 == 0 ? 0 : 255))),
    ["written-1x1.asc"] = () => ArcInfoAsciiGridFile.FromRawImage(_Picture(1, 1, PixelFormat.Gray8, 1, _ => 7)),
    ["written-dxdy.asc"] = () => new() {
      Width = 3, Height = 2, LowerLeftX = 440720.5, LowerLeftY = -12.25, IsXCenter = true, IsYCenter = true, CellWidth = 60, CellHeight = 50,
      NoData = -32768, Values = [-32768, -5, 12, 70000, 0, -1],
    },
    ["written-float.asc"] = () => new() {
      Width = 3, Height = 2, LowerLeftX = 0.1, LowerLeftY = -1e-7, CellWidth = 1 / 3d, CellHeight = 1 / 3d, IsFloatingPoint = true,
      NoData = double.NaN, Values = [double.NaN, 1, 2, 1e20, -3.0517578125e-5, 0.5],
    },
  };

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> Grids() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(Grids))]
  [Category("Unit")]
  public void EveryCellAndTheHeaderAgreeWithGdal(string[] expected) {
    var file = ArcInfoAsciiGridReader.FromFile(new(_Fixture(expected[0])));
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    Assert.That((file.Width, file.Height), Is.EqualTo((int.Parse(expected[1]), int.Parse(expected[2]))));
    Assert.That(file.IsFloatingPoint, Is.EqualTo(expected[3] != "int32"));

    // GDAL keeps single precision unless the no-data value needs more.
    double Stored(double v) => double.IsNaN(v) ? BitConverter.Int64BitsToDouble(0x7FF8000000000000) : expected[3] == "float32" ? (float)v : v;
    var cells = file.Values.Select(Stored).ToArray();
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(cells))), Is.EqualTo(expected[9]).IgnoreCase);

    if (expected[4] == "None")
      Assert.That(file.NoData, Is.Null);
    else
      Assert.That(Stored(file.NoData!.Value), Is.EqualTo(expected[4] == "nan" ? double.NaN : Number(4)));

    var left = file.LowerLeftX!.Value - (file.IsXCenter ? file.CellWidth / 2 : 0);
    var bottom = file.LowerLeftY!.Value - (file.IsYCenter ? file.CellHeight / 2 : 0);
    Assert.That(new[] { left, file.CellWidth, bottom + file.Height * file.CellHeight, file.CellHeight },
      Is.EqualTo(new[] { Number(5), Number(6), Number(7), Number(8) }).Within(1e-9));
  }

  [Test]
  [Category("Unit")]
  public void TheWriterStillWritesWhatGdalRead() {
    // Set to the fixture folder after a change to the writer; then run capture_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_ARC_INFO_GRID_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, make) in _Written)
        File.WriteAllBytes(Path.Combine(folder, name), ArcInfoAsciiGridWriter.ToBytes(make()));

    Assert.That(_Expected().Select(static e => e[0]).Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written.Keys));
    foreach (var (name, make) in _Written)
      Assert.That(Encoding.ASCII.GetString(ArcInfoAsciiGridWriter.ToBytes(make())), Is.EqualTo(File.ReadAllText(_Fixture(name)).ReplaceLineEndings("\n")), name);
  }

  [TestCaseSource(nameof(Grids))]
  [Category("Unit")]
  public void ReadWriteRead_KeepsEveryNumber(string[] expected) {
    var file = ArcInfoAsciiGridReader.FromFile(new(_Fixture(expected[0])));
    var again = _Again(file);
    Assert.That(again.Values, Is.EqualTo(file.Values));
    Assert.That((again.NoData, again.IsFloatingPoint, again.LowerLeftX, again.LowerLeftY, again.IsXCenter, again.IsYCenter, again.CellWidth, again.CellHeight),
      Is.EqualTo((file.NoData, file.IsFloatingPoint, file.LowerLeftX, file.LowerLeftY, file.IsXCenter, file.IsYCenter, file.CellWidth, file.CellHeight)));
    Assert.That(ArcInfoAsciiGridFile.ToRawImage(again).PixelData, Is.EqualTo(ArcInfoAsciiGridFile.ToRawImage(file).PixelData));
  }

  // ------------------------------------------------------------------------------------------
  // Reading
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void WholeNumbersThatFit_AreShownAsTheyAre() {
    var small = ArcInfoAsciiGridFile.ToRawImage(_Read(_Head + "0 1 2 3 4 255"));
    Assert.That((small.Width, small.Height, small.Format), Is.EqualTo((3, 2, PixelFormat.Gray8)));
    Assert.That(small.PixelData, Is.EqualTo(new byte[] { 0, 1, 2, 3, 4, 255 }));

    var large = ArcInfoAsciiGridFile.ToRawImage(_Read(_Head + "0 1 2 3 256 65535"));
    Assert.That(large.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(large.PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 1, 0, 2, 0, 3, 1, 0, 255, 255 }));
  }

  [TestCase("-100 0 100 -100 0 100")]
  [TestCase("0 50000 100000 0 50000 100000")]
  [TestCase("0.0 0.25 0.5 0 .25 5e-1")]
  [TestCase("0,0 0,25 0,5 0 ,25 5e-1")]
  [Category("Unit")]
  public void OtherNumbers_AreSpreadFromSmallestToLargest(string cells) {
    var image = ArcInfoAsciiGridFile.ToRawImage(_Read(_Head + cells));
    Assert.That(image.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0, 0, 0x80, 0, 255, 255, 0, 0, 0x80, 0, 255, 255 }));
  }

  [TestCase("NODATA_value -1\n", "-1 5 6 7 8 9")]
  [TestCase("nodata_VALUE nan\n", "NaN 5 6 7 8 9")]
  [TestCase("", "-9999 5 6 7 8 9")]
  [TestCase("", "null 5 6 7 8 9")]
  [Category("Unit")]
  public void CellsWithoutData_AreTransparent(string marker, string cells) {
    var file = _Read(_Head + marker + cells);
    var image = ArcInfoAsciiGridFile.ToRawImage(file);
    if (file.IsFloatingPoint)
      Assert.That(image.Format, Is.EqualTo(PixelFormat.Gray16).Or.EqualTo(PixelFormat.GrayAlpha32));
    else
      Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0, 0, 5, 255, 6, 255, 7, 255, 8, 255, 9, 255 }));

    Assert.That(image.HasAlpha, Is.True);
    Assert.That(ArcInfoAsciiGridFile.ToRawImage(_Again(file)).PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void TheMarkerIsRecognisedWithFewerDigits() {
    var file = _Read(_Head + "NODATA_value -3.4028234663852886e+38\n-3.402823e+38 -3.4028235e+38 1.5 2 3 4");
    Assert.That(file.Values.Select(file.IsNoData), Is.EqualTo(new[] { false, true, false, false, false, false }));
  }

  [Test]
  [Category("Unit")]
  public void KeywordsComeInAnyOrderAndCase_AndUnknownLinesAreSkipped() {
    var file = _Read("NROWS 2\r\nNCOLS\t3\r\nDY 4\r\nDX 2\r\nYLLCENTER 7\r\nXLLCENTER 6\r\nremark two words 12\r\n1 2\r\n3 4 5\r\n6\r\n");
    Assert.That((file.Width, file.Height, file.CellWidth, file.CellHeight), Is.EqualTo((3, 2, 2d, 4d)));
    Assert.That((file.LowerLeftX, file.IsXCenter, file.LowerLeftY, file.IsYCenter), Is.EqualTo((6d, true, 7d, true)));
    Assert.That(file.Values, Is.EqualTo(new double[] { 1, 2, 3, 4, 5, 6 }));
  }

  [TestCase("")]
  [TestCase("ncols")]
  [TestCase("ncols 3\nnrows 2\n1 2 3 4 5 6")]
  [TestCase("ncols 3\ncellsize 1\n1 2 3")]
  [TestCase("ncols 0\nnrows 2\ncellsize 1\n1 2")]
  [TestCase("ncols -3\nnrows 2\ncellsize 1\n1 2")]
  [TestCase("ncols 2.5\nnrows 2\ncellsize 1\n1 2")]
  [TestCase("ncols 3\nnrows 2\ncellsize 0\n1 2 3 4 5 6")]
  [TestCase("ncols 3\nnrows 2\ndx 1\n1 2 3 4 5 6")]
  [TestCase("ncols 3\nnrows 2\ncellsize nan\n1 2 3 4 5 6")]
  [TestCase("ncols 2147483647\nnrows 2147483647\ncellsize 1\n1 2 3 4 5 6")]
  [TestCase(_Head + "1 2 3 4 5")]
  [TestCase(_Head + "1 2 3 4 5         ")]
  [TestCase(_Head + "1 2 3 4 5 6 7")]
  [TestCase(_Head + "1 2 3 4 5 6x")]
  [TestCase(_Head + "1 2 3 4 5 1,234,567")]
  [TestCase(_Head)]
  [Category("Unit")]
  public void BrokenGrids_AreRefused(string text)
    => Assert.That(() => _Read(text), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  [Category("Unit")]
  public void GreyPictures_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var (width, height) in new[] { (1, 1), (7, 3), (64, 33) })
      foreach (var dark in new[] { false, true }) {
        var picture = _Picture(width, height, format, bytes, i => dark && bytes == 2 && i % 2 == 0 ? (byte)0 : (byte)(i * 73 + 5));
        var back = ArcInfoAsciiGridFile.ToRawImage(_Again(ArcInfoAsciiGridFile.FromRawImage(picture)));
        Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
        Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
      }
  }

  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.GrayAlpha32, 4)]
  [Category("Unit")]
  public void TransparentPixels_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var dark in new[] { false, true }) {
      var picture = _Picture(6, 5, format, bytes, i => {
        var isOpaque = i / bytes % 3 != 0;
        return !isOpaque ? (byte)0 : i % bytes >= bytes / 2 ? (byte)255 : dark && bytes == 4 && i % 4 == 0 ? (byte)0 : (byte)(i * 7);
      });
      var back = ArcInfoAsciiGridFile.ToRawImage(_Again(ArcInfoAsciiGridFile.FromRawImage(picture)));
      Assert.That(back.Format, Is.EqualTo(format));
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
    }
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderAndTheCoordinateSystem_SurviveBeingAPicture() {
    var file = ArcInfoAsciiGridReader.FromFile(new(_Fixture("case_sensitive.ASC")));
    Assert.That(file.Projection, Does.StartWith("Projection    ALBERS"));

    var again = ArcInfoAsciiGridFile.FromRawImage(ArcInfoAsciiGridFile.ToRawImage(file));
    Assert.That((again.LowerLeftX, again.LowerLeftY, again.CellWidth, again.CellHeight, again.NoData, again.Projection),
      Is.EqualTo((file.LowerLeftX, file.LowerLeftY, file.CellWidth, file.CellHeight, file.NoData, file.Projection)));

    var uneven = _Written["written-dxdy.asc"]();
    again = ArcInfoAsciiGridFile.FromRawImage(ArcInfoAsciiGridFile.ToRawImage(uneven));
    Assert.That((again.LowerLeftX, again.LowerLeftY, again.IsXCenter, again.IsYCenter, again.CellWidth, again.CellHeight),
      Is.EqualTo((uneven.LowerLeftX, uneven.LowerLeftY, true, true, 60d, 50d)));
  }

  [Test]
  [Category("Unit")]
  public void WritingAFile_PutsTheCoordinateSystemBesideIt() {
    var directory = Directory.CreateTempSubdirectory("aaigrid");
    try {
      var picture = FormatRegistry.Read(new FileInfo(_Fixture("pixel_per_line.asc")))!;
      var target = new FileInfo(Path.Combine(directory.FullName, "heights.asc"));
      Assert.That(FormatRegistry.Write(picture, ImageFormat.ArcInfoAsciiGrid, target), Is.True);
      Assert.That(File.ReadAllBytes(Path.Combine(directory.FullName, "heights.prj")), Is.EqualTo(File.ReadAllBytes(_Fixture("pixel_per_line.prj"))));
      Assert.That(ArcInfoAsciiGridReader.FromFile(target).Projection, Is.EqualTo(ArcInfoAsciiGridReader.FromFile(new(_Fixture("pixel_per_line.asc"))).Projection));
    } finally {
      directory.Delete(true);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(Grids))]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    var image = ArcInfoAsciiGridFile.ToRawImage(ArcInfoAsciiGridReader.FromBytes(data));
    var info = ArcInfoAsciiGridFile.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((image.Width, image.Height, 1)));
    Assert.That(info.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(image.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderReader_GivesTheSizeOfAFileItSeesOnlyTheStartOf() {
    var info = ArcInfoAsciiGridFile.ReadImageInfo("ncols 40000\nnrows 30000\ncellsize 1\n1 2 3 4 55"u8)!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((40000, 30000)));
    Assert.That(ArcInfoAsciiGridFile.ReadImageInfo("%PDF-1.7 nothing of the kind"u8), Is.Null);
  }

  [TestCaseSource(nameof(Grids))]
  [Category("Unit")]
  public void RealGrids_AreDetected(string[] expected) {
    Assert.That(FormatRegistry.DetectFromFile(new(_Fixture(expected[0]))), Is.EqualTo(ImageFormat.ArcInfoAsciiGrid));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Fixture(expected[0])).AsSpan(0, 32)), Is.EqualTo(ImageFormat.ArcInfoAsciiGrid));
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("aaigrid");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, i => (byte)(i * 5));
      foreach (var extension in new[] { ".asc", ".grd" })
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(directory.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => ArcInfoAsciiGridReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }

      // An Atari screen of forty by twenty-four characters keeps its extension.
      var screen = new FileInfo(Path.Combine(directory.FullName, "screen.asc"));
      File.WriteAllBytes(screen.FullName, Enumerable.Range(0, 960).Select(static i => (byte)(i * 11)).ToArray());
      Assert.That(FormatRegistry.DetectFromFile(screen), Is.EqualTo(ImageFormat.AsciiMaker));
    } finally {
      directory.Delete(true);
    }
  }

  [TestCase("ncols of text", false)]
  [TestCase("ncolsize 12", false)]
  [TestCase("dx dy", false)]
  [TestCase(" ncols 12", false)]
  [TestCase("north: 4928010", false)]
  [TestCase("DSAA\n5 5", false)]
  [TestCase("cellsize ,5", true)]
  [TestCase("xllcorner\t-180", true)]
  [Category("Unit")]
  public void TheSignature_NeedsAKeywordAndANumber(string text, bool expected)
    => Assert.That(ArcInfoAsciiGridFile.MatchesSignature(Encoding.ASCII.GetBytes(text)), Is.EqualTo(expected));
}
