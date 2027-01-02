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

namespace FileFormat.SurferGrid.Tests;

[TestFixture]
[Category("Unit")]
public sealed class SurferGridTests {

  private const string _Head = "DSAA\n3 2\n10 20\n30 40\n0 9\n";

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "SurferGridFixtures", name);

  private static SurferAsciiGridFile _Text(string text) => SurferAsciiGridFile.FromBytes(Encoding.ASCII.GetBytes(text));

  /// <summary>The three files, each with what a test asks of it.</summary>
  private sealed record _Kind(string Magic, string Name, Func<byte[], SurferGrid> Read, Func<SurferGrid, byte[]> Write, Func<SurferGrid, RawImage> Draw, Func<RawImage, SurferGrid> Make, Func<byte[], ImageInfo?> Info);

  private static readonly _Kind[] _Kinds = [
    new("DSAA", "text", SurferAsciiGridFile.FromBytes, g => SurferAsciiGridFile.ToBytes((SurferAsciiGridFile)g), g => SurferAsciiGridFile.ToRawImage((SurferAsciiGridFile)g), SurferAsciiGridFile.FromRawImage, d => SurferAsciiGridFile.ReadImageInfo(d)),
    new("DSBB", "six", Surfer6GridFile.FromBytes, g => Surfer6GridFile.ToBytes((Surfer6GridFile)g), g => Surfer6GridFile.ToRawImage((Surfer6GridFile)g), Surfer6GridFile.FromRawImage, d => Surfer6GridFile.ReadImageInfo(d)),
    new("DSRB", "seven", Surfer7GridFile.FromBytes, g => Surfer7GridFile.ToBytes((Surfer7GridFile)g), g => Surfer7GridFile.ToRawImage((Surfer7GridFile)g), Surfer7GridFile.FromRawImage, d => Surfer7GridFile.ReadImageInfo(d)),
  ];

  private static _Kind _KindOf(byte[] data) => _Kinds.Single(kind => data.AsSpan().StartsWith(Encoding.ASCII.GetBytes(kind.Magic)));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>The grids whose written form is kept as a fixture for GDAL to have read.</summary>
  private static IEnumerable<(string Name, Func<SurferGrid> Make, _Kind Kind)> _Written() {
    foreach (var kind in _Kinds) {
      yield return ($"written-{kind.Name}-gray8.grd", () => kind.Make(_Picture(17, 5, PixelFormat.Gray8, 1, i => (byte)(i * 3))), kind);
      yield return ($"written-{kind.Name}-gray16.grd", () => kind.Make(_Picture(9, 4, PixelFormat.Gray16, 2, i => (byte)(i * 37))), kind);
      yield return ($"written-{kind.Name}-alpha.grd", () => kind.Make(_Picture(4, 3, PixelFormat.GrayAlpha16, 2, i => (byte)(i % 2 == 0 ? i * 9 : i % 3 == 0 ? 0 : 255))), kind);
      yield return ($"written-{kind.Name}-1x1.grd", () => kind.Make(_Picture(1, 1, PixelFormat.Gray8, 1, _ => 7)), kind);
    }

    double[] heights = [double.NaN, 1, 2, 1e20, -3.0517578125e-5, 0.5];
    yield return ("written-text-heights.grd", () => new SurferAsciiGridFile { Width = 3, Height = 2, MinimumX = 0.1, MaximumX = 7.3, MinimumY = -1e-7, MaximumY = 1 / 3d, Values = heights }, _Kinds[0]);
    yield return ("written-six-heights.grd", () => new Surfer6GridFile { Width = 3, Height = 2, MinimumX = 0.1, MaximumX = 7.3, MinimumY = -1e-7, MaximumY = 1 / 3d, Values = heights }, _Kinds[1]);
    yield return ("written-seven-heights.grd", () => new Surfer7GridFile {
      Version = 2, Width = 3, Height = 2, MinimumX = 0.1, MinimumY = -1e-7, ColumnSpacing = 3.6, RowSpacing = 1 / 3d, Rotation = 12.5, BlankValue = -9999, Values = heights,
      LeadingSections = [new(0x31323334, [1, 2, 3])], TrailingSections = Surfer7Fault.ToSections([new([(1, 2), (3, 4.5)]), new([(0, 0), (1, 0), (1, 1)])]),
    }, _Kinds[2]);
  }

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> Grids() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(Grids))]
  public void EveryValueAndThePlace_AgreeWithGdal(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    var kind = _KindOf(data);
    var file = kind.Read(data);
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    Assert.That(kind.Name, Is.EqualTo(expected[1] switch { "GSAG" => "text", "GSBG" => "six", _ => "seven" }));
    Assert.That((file.Width, file.Height), Is.EqualTo((int.Parse(expected[2]), int.Parse(expected[3]))));
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(file.Values))), Is.EqualTo(expected[10]).IgnoreCase);
    Assert.That(file.IsNoData(Number(5)), Is.True);
    if (file.Width == 1 || file.Height == 1)
      return;

    // GDAL gives the outer edge of the outermost cells, the files the nodes in their middle.
    var bounds = file.Bounds;
    Assert.That(new[] { bounds.MinimumX, bounds.MaximumX, bounds.MinimumY, bounds.MaximumY }, Is.EqualTo(new[] {
      Number(6) + Number(7) / 2, Number(6) + Number(7) * (file.Width - 0.5), Number(8) - Number(9) * (file.Height - 0.5), Number(8) - Number(9) / 2,
    }).Within(1e-9));
  }

  [Test]
  public void TheWriters_StillWriteWhatGdalRead() {
    // Set to the fixture folder after a change to a writer; then run capture_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_SURFER_GRID_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, make, kind) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name), kind.Write(make()));

    Assert.That(_Expected().Select(static e => e[0]).Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written().Select(static w => w.Name)));
    foreach (var (name, make, kind) in _Written())
      Assert.That(kind.Write(make()), Is.EqualTo(File.ReadAllBytes(_Fixture(name))), name);
  }

  [TestCaseSource(nameof(Grids))]
  public void AGridWrittenAgain_IsTheSameFile(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    var kind = _KindOf(data);
    var again = kind.Write(kind.Read(data));
    if (expected[0] == "vendor-example.grd")
      Assert.That(kind.Read(again).Values, Is.EqualTo(kind.Read(data).Values));
    else
      Assert.That(again, Is.EqualTo(data));
  }

  [Test]
  public void TheThreeFilesOfGdal_ShowTheSamePicture() {
    var pictures = new[] { "gsg_ascii.grd", "gsg_binary.grd", "gsg_7binary.grd" }.Select(static name => {
      var data = File.ReadAllBytes(_Fixture(name));
      return _KindOf(data).Draw(_KindOf(data).Read(data));
    }).ToArray();

    Assert.That(pictures[0].Format, Is.EqualTo(PixelFormat.Gray8));
    // The last row of the file is the highest one, which is drawn on top.
    Assert.That(pictures[0].PixelData.Take(5), Is.EqualTo(new byte[] { 107, 123, 132, 115, 132 }));
    Assert.That(pictures[1].PixelData, Is.EqualTo(pictures[0].PixelData));
    Assert.That(pictures[2].PixelData, Is.EqualTo(pictures[0].PixelData));
  }

  // ------------------------------------------------------------------------------------------
  // Values as a picture
  // ------------------------------------------------------------------------------------------

  [Test]
  public void TheFirstRowOfAFile_IsTheLowestOfThePicture() {
    var file = _Text(_Head + "1 2 3\n4 5 6");
    Assert.That(file.Values, Is.EqualTo(new double[] { 4, 5, 6, 1, 2, 3 }));
    Assert.That(SurferAsciiGridFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 4, 5, 6, 1, 2, 3 }));
  }

  [TestCase("-100 0 100 -100 0 100")]
  [TestCase("0 50000 100000 0 50000 100000")]
  [TestCase("0.0 0.25 0.5 0 .25 5e-1")]
  public void NumbersThatAreNoSamples_AreSpreadFromSmallestToLargest(string values) {
    var image = SurferAsciiGridFile.ToRawImage(_Text(_Head + values));
    Assert.That(image.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0, 0, 0x80, 0, 255, 255, 0, 0, 0x80, 0, 255, 255 }));
  }

  [TestCase("1.70141e38")]
  [TestCase("1.70141E+038")]
  [TestCase("1.701410009187828E+38")]
  [TestCase("1.7014118e38")]
  public void NodesWithoutData_AreTransparent(string blank) {
    var image = SurferAsciiGridFile.ToRawImage(_Text(_Head + $"5 6 7 {blank} 8 9"));
    Assert.That(image.Format, Is.EqualTo(PixelFormat.GrayAlpha16));
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0, 0, 8, 255, 9, 255, 5, 255, 6, 255, 7, 255 }));
  }

  [TestCase(1, true)]
  [TestCase(2, false)]
  public void TheVersion_SaysWhetherValuesBeyondTheBlankValueAreData(int version, bool isNoData) {
    var file = Surfer7GridFile.FromBytes(Surfer7GridFile.ToBytes(new() { Version = version, Width = 3, Height = 1, BlankValue = 100, Values = [7, 100, 200] }));
    Assert.That(file.Values.Select(file.IsNoData), Is.EqualTo(new[] { false, true, isNoData }));
    Assert.That(file.MaximumZ, Is.EqualTo(isNoData ? 7 : 200));
  }

  [Test]
  public void AGridWithoutAnyData_StatesTheBlankValueAsItsRange() {
    foreach (var kind in _Kinds) {
      var grid = kind.Read(kind.Write(kind.Make(_Picture(3, 2, PixelFormat.GrayAlpha16, 2, _ => 0))));
      Assert.That((grid.MinimumZ, grid.MaximumZ), Is.EqualTo((SurferGrid.DefaultBlankValue, SurferGrid.DefaultBlankValue)), kind.Name);
      Assert.That(kind.Draw(grid).PixelData, Is.All.Zero, kind.Name);
    }
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  public void GreyPictures_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var kind in _Kinds)
      foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 3), (64, 33) })
        foreach (var dark in new[] { false, true }) {
          var picture = _Picture(width, height, format, bytes, i => dark && bytes == 2 && i % 2 == 0 ? (byte)0 : (byte)(i * 73 + 5));
          var back = kind.Draw(kind.Read(kind.Write(kind.Make(picture))));
          Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)), kind.Name);
          Assert.That(back.PixelData, Is.EqualTo(picture.PixelData), kind.Name);
        }
  }

  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.GrayAlpha32, 4)]
  public void TransparentPixels_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    foreach (var kind in _Kinds)
      foreach (var dark in new[] { false, true }) {
        var picture = _Picture(6, 5, format, bytes, i => {
          var isOpaque = i / bytes % 3 != 0;
          return !isOpaque ? (byte)0 : i % bytes >= bytes / 2 ? (byte)255 : dark && bytes == 4 && i % 4 == 0 ? (byte)0 : (byte)(i * 7);
        });
        var back = kind.Draw(kind.Read(kind.Write(kind.Make(picture))));
        Assert.That(back.Format, Is.EqualTo(format), kind.Name);
        Assert.That(back.PixelData, Is.EqualTo(picture.PixelData), kind.Name);
      }
  }

  [Test]
  public void ThePlaceOfAGrid_SurvivesBeingAPicture() {
    foreach (var (name, make, kind) in _Written().Where(static w => w.Name.EndsWith("heights.grd"))) {
      var grid = make();
      var again = kind.Make(kind.Draw(grid));
      Assert.That(again.Bounds, Is.EqualTo(grid.Bounds), name);
      if (grid is Surfer7GridFile { Rotation: var rotation })
        Assert.That(((Surfer7GridFile)again).Rotation, Is.EqualTo(rotation));
    }

    // And from one of the files to another.
    var six = Surfer6GridFile.FromRawImage(Surfer7GridFile.ToRawImage(Surfer7GridFile.FromBytes(File.ReadAllBytes(_Fixture("gsg_7binary.grd")))));
    Assert.That(six.Bounds, Is.EqualTo(new SurferGridBounds(440750, 441890, 3750150, 3751290)));
  }

  // ------------------------------------------------------------------------------------------
  // Sections of Surfer 7
  // ------------------------------------------------------------------------------------------

  [Test]
  public void OtherSections_AreKept_AndFaultLinesRead() {
    var file = Surfer7GridFile.FromBytes(File.ReadAllBytes(_Fixture("written-seven-heights.grd")));
    Assert.That((file.Version, file.Rotation, file.BlankValue), Is.EqualTo((2, 12.5, -9999d)));
    Assert.That(file.LeadingSections.Single().Tag, Is.EqualTo(0x31323334u));
    Assert.That(file.LeadingSections.Single().Data, Is.EqualTo(new byte[] { 1, 2, 3 }));

    var faults = Surfer7Fault.ReadFrom(file.TrailingSections);
    Assert.That(faults.Select(static f => f.Points.Count), Is.EqualTo(new[] { 2, 3 }));
    Assert.That(faults[0].Points, Is.EqualTo(new[] { (1d, 2d), (3d, 4.5d) }));
    Assert.That(faults[1].Points, Is.EqualTo(new[] { (0d, 0d), (1d, 0d), (1d, 1d) }));
    Assert.That(Surfer7Fault.ReadFrom([]), Is.Empty);
  }

  [Test]
  public void FaultLinesWithinTheirSection_AreReadAsWell() {
    var apart = Surfer7Fault.ToSections([new([(1, 2), (3, 4.5)])]);
    var faults = Surfer7Fault.ReadFrom([new(apart[0].Tag, [.. apart[0].Data, .. apart[1].Data])]);
    Assert.That(faults.Single().Points, Is.EqualTo(new[] { (1d, 2d), (3d, 4.5d) }));
  }

  [Test]
  public void BrokenFaultSections_AreRefused() {
    var sections = Surfer7Fault.ToSections([new([(1, 2), (3, 4.5)])]);
    Assert.That(() => Surfer7Fault.ReadFrom([sections[0]]), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => Surfer7Fault.ReadFrom([new(sections[0].Tag, [1, 0])]), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => Surfer7Fault.ReadFrom([sections[0], new(sections[1].Tag, sections[1].Data[..^1])]), Throws.TypeOf<InvalidDataException>());
    foreach (var (at, value) in new[] { (0, -1), (0, 1), (4, 3), (4, -1) }) {
      var data = (byte[])sections[1].Data.Clone();
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
      Assert.That(() => Surfer7Fault.ReadFrom([sections[0], new(sections[1].Tag, data)]), Throws.TypeOf<InvalidDataException>(), $"{value} at {at}");
    }
  }

  // ------------------------------------------------------------------------------------------
  // Broken files and headers
  // ------------------------------------------------------------------------------------------

  [TestCase("")]
  [TestCase("DSAA")]
  [TestCase("DSAAX\n1 1\n0 1\n0 1\n0 1\n5")]
  [TestCase("DSAA\n0 2\n0 1\n0 1\n0 1\n1 2")]
  [TestCase("DSAA\n2.5 2\n0 1\n0 1\n0 1\n1 2 3 4 5")]
  [TestCase("DSAA\n-3 -2\n0 1\n0 1\n0 1\n1 2 3 4 5 6")]
  [TestCase("DSAA\n2147483647 2147483647\n0 1\n0 1\n0 1\n1 2 3")]
  [TestCase("DSAA\n1 1\n0 x\n0 1\n0 1\n5")]
  [TestCase("DSAA\n1 1\n0 1\n0 1\n0")]
  [TestCase(_Head)]
  [TestCase(_Head + "1 2 3 4 5")]
  [TestCase(_Head + "1 2 3 4 5         ")]
  [TestCase(_Head + "1 2 3 4 5 6 7")]
  [TestCase(_Head + "1 2 3 4 5 6x")]
  public void BrokenTextGrids_AreRefused(string text)
    => Assert.That(() => _Text(text), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [TestCase("gsg_binary.grd")]
  [TestCase("gsg_7binary.grd")]
  [TestCase("written-seven-heights.grd")]
  public void BinaryGridsCutAnywhere_AreRefused(string name) {
    var data = File.ReadAllBytes(_Fixture(name));
    var kind = _KindOf(data);
    // A file that ends where a section behind the values would begin is a whole one.
    var whole = name == "written-seven-heights.grd" ? new[] { 159, 175 } : [];
    for (var length = 0; length < data.Length; ++length)
      if (!whole.Contains(length))
        Assert.That(() => kind.Read(data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} bytes");
  }

  [TestCase("gsg_binary.grd", 4, 0)]
  [TestCase("gsg_binary.grd", 4, 0x7FFF7FFF)]
  [TestCase("gsg_binary.grd", 4, -1)]
  [TestCase("gsg_7binary.grd", 4, 0)]
  [TestCase("gsg_7binary.grd", 8, 3)]
  [TestCase("gsg_7binary.grd", 16, 71)]
  [TestCase("gsg_7binary.grd", 20, 0)]
  [TestCase("gsg_7binary.grd", 20, int.MaxValue)]
  [TestCase("gsg_7binary.grd", 24, -1)]
  [TestCase("gsg_7binary.grd", 92, 0x49544C46)]
  [TestCase("gsg_7binary.grd", 96, 3199)]
  [TestCase("gsg_7binary.grd", 96, 3201)]
  public void WrongNumbersInABinaryHeader_AreRefused(string name, int at, int value) {
    var data = File.ReadAllBytes(_Fixture(name));
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
    Assert.That(() => _KindOf(data).Read(data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
  }

  [Test]
  public void GridsTheFilesCannotHold_AreRefused() {
    Assert.That(() => Surfer6GridFile.ToBytes(new() { Width = 32768, Height = 1, Values = new double[32768] }), Throws.ArgumentException);
    Assert.That(() => Surfer6GridFile.ToBytes(new() { Width = 1, Height = 1, Values = [-1e300] }), Throws.ArgumentException);
    Assert.That(() => Surfer7GridFile.ToBytes(new() { Width = 1, Height = 1, Values = [1], Version = 3 }), Throws.ArgumentException);
    Assert.That(() => SurferAsciiGridFile.ToBytes(new() { Width = 2, Height = 1, Values = [1] }), Throws.ArgumentException);
    Assert.That(() => SurferAsciiGridFile.ToBytes(new() { Width = 1, Height = 1, MaximumX = double.NaN, Values = [1] }), Throws.ArgumentException);
    Assert.That(Surfer6GridFile.FromBytes(Surfer6GridFile.ToBytes(new() { Width = 32767, Height = 1, Values = new double[32767] })).Width, Is.EqualTo(32767));
  }

  [TestCaseSource(nameof(Grids))]
  public void TheHeaderReader_AgreesWithThePicture(string[] expected) {
    var data = File.ReadAllBytes(_Fixture(expected[0]));
    var kind = _KindOf(data);
    var image = kind.Draw(kind.Read(data));
    var info = kind.Info(data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((image.Width, image.Height, 1)));
    Assert.That(info.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(image.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
  }

  [Test]
  public void TheHeaderReader_NeedsOnlyTheStartOfAFile() {
    foreach (var name in new[] { "gsg_ascii.grd", "gsg_binary.grd", "gsg_7binary.grd" }) {
      var data = File.ReadAllBytes(_Fixture(name));
      var info = _KindOf(data).Info(data[..130])!.Value;
      Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((20, 20, 8)), name);
      Assert.That(_KindOf(data).Info(data[..20]), Is.Null, name);
    }
  }

  [TestCase("DSAA", null)]
  [TestCase("DSAA\r\n20 20", true)]
  [TestCase("DSAA 5 5", true)]
  [TestCase("DSAAB", false)]
  [TestCase("DSBB", false)]
  [TestCase("ncols 4", false)]
  public void TheTextSignature_IsAWordOfItsOwn(string text, bool? expected)
    => Assert.That(SurferAsciiGridFile.MatchesSignature(Encoding.ASCII.GetBytes(text)), Is.EqualTo(expected));
}
