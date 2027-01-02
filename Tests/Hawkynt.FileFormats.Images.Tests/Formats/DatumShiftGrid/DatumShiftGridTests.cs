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

[TestFixture]
[Category("Unit")]
public sealed class DatumShiftGridTests {

  private const string _Broken = "test_hgrid_ntv2_oversized_width.gsb";

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "DatumShiftGridFixtures", name));

  private static bool _IsNtv2(string name) => name.EndsWith(".gsb", StringComparison.Ordinal);

  private static byte[] _Again(string name, byte[] data) => _IsNtv2(name) ? Ntv2GridFile.ToBytes(Ntv2GridFile.FromBytes(data)) : VdatumGridFile.ToBytes(VdatumGridFile.FromBytes(data));

  private static RawImage _Draw(string name, byte[] data, int picture = 0) => _IsNtv2(name) ? Ntv2GridFile.ToRawImage(Ntv2GridFile.FromBytes(data), picture) : VdatumGridFile.ToRawImage(VdatumGridFile.FromBytes(data));

  private static ImageInfo? _Info(string name, ReadOnlySpan<byte> data) => _IsNtv2(name) ? Ntv2GridFile.ReadImageInfo(data) : VdatumGridFile.ReadImageInfo(data);

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  private static RawImage _Gray8 => _Picture(17, 5, PixelFormat.Gray8, 1, static i => (byte)(i * 3));
  private static RawImage _Gray16 => _Picture(9, 4, PixelFormat.Gray16, 2, static i => (byte)(i * 37));
  private static RawImage _Alpha => _Picture(4, 3, PixelFormat.GrayAlpha16, 2, static i => (byte)(i % 2 == 0 ? i * 9 : i % 3 == 0 ? 0 : 255));

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  private static Ntv2Grid _Grid(string name, string parent, double south, double west, double step, int width, int height) => new() {
    Name = name, Parent = parent, Created = "20270101", South = south, North = south + (height - 1) * step, West = west, East = west - (width - 1) * step, LatitudeStep = step, LongitudeStep = step,
    Bands = [.. Enumerable.Range(0, Ntv2Grid.BandCount).Select(band => Enumerable.Range(0, width * height).Select(i => (i - 7) * (band + 1) / 8f).ToArray())],
  };

  /// <summary>The grids whose written form is kept as a fixture for GDAL to have read.</summary>
  private static IEnumerable<(string Name, Func<byte[]> Make)> _Written() {
    yield return ("written-gray8.gsb", static () => Ntv2GridFile.ToBytes(Ntv2GridFile.FromRawImage(_Gray8)));
    yield return ("written-gray16.gsb", static () => Ntv2GridFile.ToBytes(Ntv2GridFile.FromRawImage(_Gray16)));
    yield return ("written-gray8.gtx", static () => VdatumGridFile.ToBytes(VdatumGridFile.FromRawImage(_Gray8)));
    yield return ("written-gray16.gtx", static () => VdatumGridFile.ToBytes(VdatumGridFile.FromRawImage(_Gray16)));
    yield return ("written-alpha.gtx", static () => VdatumGridFile.ToBytes(VdatumGridFile.FromRawImage(_Alpha)));
    foreach (var isDouble in new[] { false, true })
      yield return ($"written-{(isDouble ? "double" : "single")}.gtx", () => VdatumGridFile.ToBytes(new() {
        Width = 3, Height = 2, South = -12.5, West = 276.75, LatitudeStep = 0.05, LongitudeStep = 0.025, IsDoublePrecision = isDouble, Values = [double.NaN, 1, 2, 1e20, -3.0517578125e-5, 0.1],
      }));
    foreach (var isBigEndian in new[] { false, true })
      yield return ($"written-family-{(isBigEndian ? "big" : "little")}.gsb", () => Ntv2GridFile.ToBytes(new() {
        IsBigEndian = isBigEndian, SaysDatum = isBigEndian, Version = "TEST", SystemFrom = "ÉTOILE", SystemTo = "ETRS89", MajorAxisFrom = 6377397.155, MinorAxisFrom = 6356078.963,
        Grids = [_Grid("PARENT", "NONE", 180000, -3600, 300, 5, 4), _Grid("CHILD1", "PARENT", 180300, -3900, 60, 6, 6), _Grid("CHILD2", "CHILD1", 180360, -3960, 7.5, 9, 3)],
      }));
  }

  private static IEnumerable<string[]> _Expected() => Encoding.UTF8.GetString(_Fixture("expected.tsv")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static l => l.Split('\t'));

  private static IEnumerable<string> Names() => _Expected().Select(static e => e[0]).Distinct();

  private static IEnumerable<TestCaseData> Pictures() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]}, {e[2]})"));

  [TestCaseSource(nameof(Pictures))]
  public void EveryValueAndThePlace_AgreeWithGdal(string[] expected) {
    var data = _Fixture(expected[0]);
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    double[] values;
    (int, int) size;
    double[] place;
    if (expected[1] == "NTv2") {
      var picture = int.Parse(expected[2]);
      var grid = Ntv2GridFile.FromBytes(data).Grids[picture / 4];
      Assert.That(grid.Name, Is.EqualTo(expected[11]));
      values = Array.ConvertAll(grid.Bands[picture % 4], static v => (double)v);
      size = (grid.Width, grid.Height);
      place = [-grid.West / 3600, grid.LongitudeStep / 3600, grid.North / 3600, grid.LatitudeStep / 3600];
    } else {
      var grid = VdatumGridFile.FromBytes(data);
      Assert.That(grid.IsDoublePrecision, Is.EqualTo(expected[5] == "float64"));
      // GDAL hands out the number the file has for a node without data; so does the grid.
      values = grid.Values;
      Assert.That(values.Count(VdatumGridFile.IsNoData), Is.EqualTo((int)Number(10)));
      size = (grid.Width, grid.Height);
      place = [grid.West, grid.LongitudeStep, grid.South + (grid.Height - 1) * grid.LatitudeStep, grid.LatitudeStep];
    }

    Assert.That(size, Is.EqualTo(((int)Number(3), (int)Number(4))));
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(values))), Is.EqualTo(expected[12]).IgnoreCase);
    // GDAL gives the outer edge of the outermost cells, the files the nodes in their middle.
    Assert.That(place, Is.EqualTo(new[] { Number(6) + Number(7) / 2, Number(7), Number(8) - Number(9) / 2, Number(9) }).Within(1e-9));
  }

  [Test]
  public void TheWriters_StillWriteWhatGdalRead() {
    // Set to the fixture folder after a change to a writer; then run capture_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_SHIFT_GRID_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, make) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name), make());

    Assert.That(Names().Where(static n => n.StartsWith("written-", StringComparison.Ordinal)), Is.EquivalentTo(_Written().Select(static w => w.Name)));
    foreach (var (name, make) in _Written())
      Assert.That(make(), Is.EqualTo(_Fixture(name)), name);
  }

  [TestCaseSource(nameof(Names))]
  public void AFileWrittenAgain_IsTheSameFile(string name) => Assert.That(_Again(name, _Fixture(name)), Is.EqualTo(_Fixture(name)));

  // ------------------------------------------------------------------------------------------
  // What the files say
  // ------------------------------------------------------------------------------------------

  [Test]
  public void TheHeadersOfARealNtv2File_AreRead() {
    var file = Ntv2GridFile.FromBytes(_Fixture("pvhpgn.gsb"));
    var grid = file.Grids.Single();
    Assert.That((file.IsBigEndian, file.Unit, grid.Parent), Is.EqualTo((false, "SECONDS", "NONE")));
    Assert.That((grid.Width * grid.Height, Ntv2GridFile.ImageCount(file)), Is.EqualTo((375, 4)));
  }

  [Test]
  public void GridsWithinGrids_KeepTheirNamesAndOrder() {
    foreach (var name in new[] { "written-family-big.gsb", "written-family-little.gsb" }) {
      var file = Ntv2GridFile.FromBytes(_Fixture(name));
      Assert.That(file.Grids.Select(static g => (g.Name, g.Parent, g.Width, g.Height)), Is.EqualTo(new[] { ("PARENT", "NONE", 5, 4), ("CHILD1", "PARENT", 6, 6), ("CHILD2", "CHILD1", 9, 3) }));
      Assert.That((file.SystemFrom, file.IsBigEndian, file.SaysDatum), Is.EqualTo(("ÉTOILE", name.Contains("big"), name.Contains("big"))));
      Assert.That(Ntv2GridFile.ImageCount(file), Is.EqualTo(12));
      Assert.That((Ntv2GridFile.ToRawImage(file, 11).Width, Ntv2GridFile.ToRawImage(file, 11).Height), Is.EqualTo((9, 3)));
      Assert.That(() => Ntv2GridFile.ToRawImage(file, 12), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => Ntv2GridFile.ToRawImage(file, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    }
  }

  [Test]
  public void AnNtv2FileWithoutItsEndRecord_IsReadAndWrittenAsItWas() {
    var data = _Fixture("test_ntv2_le.gsb");
    var grid = Ntv2GridFile.FromBytes(data);
    var bare = data[..^grid.Trailer.Length];
    Assert.That(_Again(".gsb", bare), Is.EqualTo(bare));
  }

  // ------------------------------------------------------------------------------------------
  // Values as a picture
  // ------------------------------------------------------------------------------------------

  private static VdatumGridFile _Row(params double[] values) => new() { Width = values.Length, Height = 1, Values = values };

  [Test]
  public void TheFirstValueOfAFile_IsWhereTheFormatPutsIt() {
    // VDatum goes from the south-west, NTv2 from the south-east.
    var vdatum = VdatumGridFile.ToBytes(new() { Width = 2, Height = 2, Values = [3, 4, 1, 2] });
    Assert.That(Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadSingleBigEndian(vdatum.AsSpan(40 + i * 4))), Is.EqualTo(new[] { 1f, 2, 3, 4 }));

    var ntv2 = Ntv2GridFile.ToBytes(Ntv2GridFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Gray8, PixelData = [3, 4, 1, 2] }));
    Assert.That(Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadSingleLittleEndian(ntv2.AsSpan(352 + i * 16))), Is.EqualTo(new[] { 2f, 1, 4, 3 }));
  }

  [Test]
  public void NumbersThatAreNoSamples_AreSpreadFromSmallestToLargest() {
    foreach (var values in new double[][] { [-100, 0, 100], [0, 50000, 100000], [-0.5, -0.25, 0] }) {
      var image = VdatumGridFile.ToRawImage(_Row(values));
      Assert.That(image.Format, Is.EqualTo(PixelFormat.Gray16));
      Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0, 0, 0x80, 0, 255, 255 }));
    }

    Assert.That(VdatumGridFile.ToRawImage(_Row(-7.5, -7.5)).PixelData, Is.All.Zero);
  }

  [TestCase(-88.8888)]
  [TestCase((double)-88.8888f)]
  [TestCase(double.NaN)]
  public void NodesWithoutData_AreTransparent(double blank) {
    var image = VdatumGridFile.ToRawImage(_Row(5, blank, 9));
    Assert.That(image.Format, Is.EqualTo(PixelFormat.GrayAlpha16));
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 5, 255, 0, 0, 9, 255 }));
  }

  [Test]
  public void GreyPictures_ComeBackAsTheyWere() {
    foreach (var name in new[] { ".gsb", ".gtx" })
      foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 3), (64, 33) })
        foreach (var (format, bytes) in new[] { (PixelFormat.Gray8, 1), (PixelFormat.Gray16, 2) })
          foreach (var dark in new[] { false, true }) {
            var picture = _Picture(width, height, format, bytes, i => dark && bytes == 2 && i % 2 == 0 ? (byte)0 : (byte)(i * 73 + 5));
            var back = _Draw(name, _Write(name, picture));
            Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)), name);
            Assert.That(back.PixelData, Is.EqualTo(picture.PixelData), name);
          }
  }

  private static byte[] _Write(string name, RawImage picture) => _IsNtv2(name) ? Ntv2GridFile.ToBytes(Ntv2GridFile.FromRawImage(picture)) : VdatumGridFile.ToBytes(VdatumGridFile.FromRawImage(picture));

  [Test]
  public void EverySampleOfSixteenBits_ComesBack() {
    var picture = _Picture(256, 256, PixelFormat.Gray16, 2, static i => (byte)(i % 2 == 0 ? i >> 9 : i >> 1));
    foreach (var name in new[] { ".gsb", ".gtx" })
      Assert.That(_Draw(name, _Write(name, picture)).PixelData, Is.EqualTo(picture.PixelData), name);
  }

  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.GrayAlpha32, 4)]
  public void TransparentPixels_ComeBackFromVdatum_AndAreZeroInNtv2(PixelFormat format, int bytes) {
    var picture = _Picture(6, 5, format, bytes, i => i / bytes % 3 == 0 ? (byte)0 : i % bytes >= bytes / 2 ? (byte)255 : (byte)(i * 7 + 1));
    var back = _Draw(".gtx", _Write(".gtx", picture));
    Assert.That(back.Format, Is.EqualTo(format));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));

    var opaque = _Draw(".gsb", _Write(".gsb", picture));
    Assert.That(opaque.HasAlpha, Is.False);
    Assert.That(opaque.PixelData.Take(bytes / 2), Is.All.Zero);
  }

  [Test]
  public void ThePlaceOfAGrid_SurvivesBeingAPicture() {
    var vdatum = VdatumGridFile.FromBytes(_Fixture("hydroc1.gtx"));
    var again = VdatumGridFile.FromRawImage(VdatumGridFile.ToRawImage(vdatum));
    Assert.That((again.South, again.West, again.LatitudeStep, again.LongitudeStep), Is.EqualTo((vdatum.South, vdatum.West, vdatum.LatitudeStep, vdatum.LongitudeStep)));

    var file = Ntv2GridFile.FromBytes(_Fixture("written-family-little.gsb"));
    var other = Ntv2GridFile.FromRawImage(Ntv2GridFile.ToRawImage(file, 5));
    Assert.That((other.SystemFrom, other.SystemTo, other.Version, other.MajorAxisFrom), Is.EqualTo((file.SystemFrom, file.SystemTo, file.Version, file.MajorAxisFrom)));
    var (from, to) = (file.Grids[1], other.Grids.Single());
    Assert.That((to.Name, to.Parent, to.Created, to.South, to.North, to.East, to.West), Is.EqualTo((from.Name, "NONE", from.Created, from.South, from.North, from.East, from.West)));
  }

  [Test]
  public void APlaceThatDoesNotFitThePicture_IsReplaced() {
    var image = Ntv2GridFile.ToRawImage(Ntv2GridFile.FromBytes(_Fixture("written-family-little.gsb")));
    var wider = new RawImage { Width = image.Width * 2, Height = image.Height, Format = image.Format, PixelData = new byte[image.PixelData.Length * 2], Metadata = image.Metadata };
    var grid = Ntv2GridFile.FromRawImage(wider).Grids.Single();
    Assert.That((grid.Width, grid.Height, grid.South, grid.West), Is.EqualTo((image.Width * 2, image.Height, 0d, 0d)));
  }

  [TestCase(1, 1)]
  [TestCase(20000, 1)]
  [TestCase(1, 20001)]
  public void PicturesOfAnyShape_LieOnTheGlobe(int width, int height) {
    var picture = _Picture(width, height, PixelFormat.Gray8, 1, static i => (byte)i);
    Assert.That(VdatumGridFile.MatchesSignature(_Write(".gtx", picture)), Is.True);
    var back = _Draw(".gsb", _Write(".gsb", picture));
    Assert.That((back.Width, back.Height), Is.EqualTo((width, height)));
  }

  // ------------------------------------------------------------------------------------------
  // Broken files and headers
  // ------------------------------------------------------------------------------------------

  [Test]
  public void TheNtv2FileWithAWidthBeyondItsNodes_IsRefused() {
    Assert.That(() => Ntv2GridFile.FromBytes(_Fixture(_Broken)), Throws.TypeOf<InvalidDataException>());
    Assert.That(Ntv2GridFile.ReadImageInfo(_Fixture(_Broken)), Is.Null);
  }

  [TestCase("hydroc1.gtx")]
  [TestCase("written-double.gtx")]
  [TestCase("written-family-big.gsb")]
  public void FilesCutAnywhere_AreRefused(string name) {
    var data = _Fixture(name);
    var nodesEnd = _IsNtv2(name) ? data.Length - 16 : data.Length;
    for (var length = 0; length < nodesEnd; ++length)
      // Half of a file of doubles is a whole file of floats.
      if (name != "written-double.gtx" || length != 40 + 6 * 4)
        Assert.That(() => _Again(name, data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} bytes");
  }

  [TestCase("test_ntv2_le.gsb", 0, 0x58)]
  [TestCase("test_ntv2_le.gsb", 8, 12)]
  [TestCase("test_ntv2_le.gsb", 24, 10)]
  [TestCase("test_ntv2_le.gsb", 40, 0)]
  [TestCase("test_ntv2_le.gsb", 40, 2)]
  [TestCase("test_ntv2_le.gsb", 43, 0x7F)]
  [TestCase("test_ntv2_le.gsb", 64, 0x58)]
  [TestCase("test_ntv2_le.gsb", 176, 0x58)]
  [TestCase("test_ntv2_le.gsb", 176 + 10 * 16 + 8, 200)]
  [TestCase("test_ntv2_le.gsb", 176 + 8 * 16 + 15, 0xFF)]
  [TestCase("hydroc1.gtx", 16, 0xFF)]
  [TestCase("hydroc1.gtx", 0, 0x7F, 0xFF)]
  [TestCase("hydroc1.gtx", 32, 0xFF)]
  [TestCase("hydroc1.gtx", 32, 0x7F)]
  [TestCase("hydroc1.gtx", 39, 0)]
  public void WrongBytesInAHeader_AreRefused(string name, int at, params int[] values) {
    var data = _Fixture(name);
    for (var i = 0; i < values.Length; ++i)
      data[at + i] = (byte)values[i];

    Assert.That(() => _Again(name, data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
  }

  [Test]
  public void AVelocityGrid_IsRefusedByName() {
    var data = new byte[600];
    "NUM_OREC"u8.CopyTo(data);
    data[8] = 11;
    "NUM_SREC"u8.CopyTo(data.AsSpan(24));
    Assert.That(() => Ntv2GridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>().With.Message.Contains("velocity"));
  }

  [Test]
  public void GridsTheFilesCannotHold_AreRefused() {
    Assert.That(() => VdatumGridFile.ToBytes(new() { Width = 2, Height = 1, Values = [1] }), Throws.ArgumentException);
    Assert.That(() => VdatumGridFile.ToBytes(new() { Width = 1, Height = 1, Values = [1e300] }), Throws.ArgumentException);
    Assert.That(() => VdatumGridFile.ToBytes(new() { Width = 1, Height = 1, Values = [1], LatitudeStep = 0 }), Throws.ArgumentException);
    Assert.That(() => VdatumGridFile.ToBytes(new() { Width = 1, Height = 1, Values = [1], West = double.NaN }), Throws.ArgumentException);

    var whole = _Grid("A", "NONE", 0, 0, 1, 2, 2);
    Assert.That(() => Ntv2GridFile.ToBytes(new()), Throws.ArgumentException);
    Assert.That(() => Ntv2GridFile.ToBytes(new() { Grids = [new()] }), Throws.ArgumentException);
    Assert.That(() => Ntv2GridFile.ToBytes(new() { Grids = [whole], Version = "NINE-LONG" }), Throws.ArgumentException);
    Assert.That(() => Ntv2GridFile.ToBytes(new() { Grids = [whole], SystemTo = "日本" }), Throws.ArgumentException);
    Assert.That(() => Ntv2GridFile.ToBytes(new() { Grids = [new() { North = 1, West = 1, LatitudeStep = 1, LongitudeStep = 1, Bands = [.. whole.Bands.Take(3)] }] }), Throws.ArgumentException);
    Assert.That(() => Ntv2GridFile.ToBytes(new() { Grids = [new() { North = 2, West = 1, LatitudeStep = 1, LongitudeStep = 1, Bands = whole.Bands }] }), Throws.ArgumentException);
  }

  [TestCaseSource(nameof(Names))]
  public void TheHeaderReader_AgreesWithThePicture(string name) {
    var data = _Fixture(name);
    var image = _Draw(name, data);
    var info = _Info(name, data)!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((image.Width, image.Height)));
    Assert.That(info.FrameCount, Is.EqualTo(_IsNtv2(name) ? Ntv2GridFile.ImageCount(Ntv2GridFile.FromBytes(data)) : 1));
    Assert.That(info.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(image.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
  }

  [Test]
  public void TheHeaderReader_NeedsOnlyTheStartOfAFile() {
    foreach (var (name, header) in new[] { ("written-gray8.gtx", 40), ("written-gray8.gsb", 352) }) {
      var info = _Info(name, _Fixture(name).AsSpan(0, header + 50))!.Value;
      Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((17, 5, 8)), name);
      Assert.That(_Info(name, _Fixture(name).AsSpan(0, header - 1)), Is.Null, name);
    }
  }

  [Test]
  public void OnlyAHeaderOnTheGlobe_IsTakenForAVdatumGrid() {
    foreach (var name in Names())
      Assert.That(VdatumGridFile.MatchesSignature(_Fixture(name)), Is.EqualTo(!_IsNtv2(name)), name);

    Assert.That(VdatumGridFile.MatchesSignature(_Fixture("hydroc1.gtx").AsSpan(0, 39)), Is.Null);
    Assert.That(VdatumGridFile.MatchesSignature(new byte[64]), Is.False);
    Assert.That(VdatumGridFile.MatchesSignature([.. "Gfx2"u8, .. new byte[60]]), Is.False);
  }
}
