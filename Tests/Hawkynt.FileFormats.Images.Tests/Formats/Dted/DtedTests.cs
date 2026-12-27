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
using Hawkynt.FileFormats.Images;

namespace FileFormat.Dted.Tests;

[TestFixture]
public sealed class DtedTests {

  private const int _HEADER = 80 + 648 + 2700;

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "DtedFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static DtedFile _Again(DtedFile file) => DtedReader.FromBytes(DtedWriter.ToBytes(file));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>The cells whose written form is kept as a fixture for GDAL to have read.</summary>
  private static readonly Dictionary<string, Func<DtedFile>> _Written = new() {
    ["written-gray8.dt0"] = () => DtedFile.FromRawImage(_Picture(17, 5, PixelFormat.Gray8, 1, i => (byte)(i * 3))),
    ["written-gray16.dt0"] = () => DtedFile.FromRawImage(_Picture(9, 5, PixelFormat.Gray16, 2, i => (byte)(i % 2 == 0 ? i : i * 37))),
    ["written-alpha.dt0"] = () => DtedFile.FromRawImage(_Picture(4, 3, PixelFormat.GrayAlpha16, 2, i => (byte)(i % 2 == 0 ? i * 9 : i % 3 == 0 ? 0 : 255))),
    ["written-1x1.dt0"] = () => DtedFile.FromRawImage(_Picture(1, 1, PixelFormat.Gray8, 1, _ => 7)),
    ["written-placed.dt0"] = () => DtedFile.Create(3, 5, [-16000, -1, 0, 1, 255, 256, 9000, 32767, DtedFile.Void, -12000, 5, 6, 7, 8, 9], -122.5, 47.2625),
    ["written-from-picture.dt0"] = () => DtedFile.FromRawImage(DtedFile.ToRawImage(DtedReader.FromBytes(_Bytes("gdal-s73w069.dt0")))),
  };

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> Cells() => _Expected().Where(static e => e[7] != "").Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  private static IEnumerable<TestCaseData> HeadersOnly() => _Expected().Where(static e => e[7] == "").Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  private static double[] _GeoTransform(string[] expected) => expected[3..7].Select(static v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();

  /// <summary>GDAL's corner of the picture is that of a pixel around the post, half a post further out.</summary>
  private static double[] _GeoTransform(DtedFile file) => [
    file.West - file.LongitudeInterval / 2, file.LongitudeInterval,
    file.South + (file.Height - 0.5) * file.LatitudeInterval, file.LatitudeInterval,
  ];

  [TestCaseSource(nameof(Cells))]
  [Category("Unit")]
  public void EveryHeightAndTheHeaderAgreeWithGdal(string[] expected) {
    var file = DtedReader.FromFile(new(_Fixture(expected[0])));
    Assert.That((file.Width, file.Height), Is.EqualTo((int.Parse(expected[1]), int.Parse(expected[2]))));
    Assert.That(_GeoTransform(file), Is.EqualTo(_GeoTransform(expected)).Within(1e-9));
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<short>(file.Elevations))), Is.EqualTo(expected[7]).IgnoreCase);
    Assert.That((file.HorizontalDatum, file.VerticalDatum, file.SeriesDesignator), Is.EqualTo((expected[8], expected[9], expected[10])));
    Assert.That(file.HasMatchingChecksums, Is.True);

    var producer = DtedFile.ToRawImage(file).Metadata!.TextEntries!.Where(static t => t.Keyword == "DTED.Producer").Select(static t => t.Text).SingleOrDefault("");
    Assert.That(producer, Is.EqualTo(expected[11]));
  }

  [TestCaseSource(nameof(HeadersOnly))]
  [Category("Unit")]
  public void CellsCutOffAfterTheHeader_GiveTheirSizeAndAreRefused(string[] expected) {
    var data = _Bytes(expected[0]);
    var info = DtedFile.ReadImageInfo(expected[0].StartsWith("w118") ? [.. data, .. new byte[80]] : data)!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((int.Parse(expected[1]), int.Parse(expected[2]))));
    Assert.That(() => DtedReader.FromBytes(data), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AnOriginWithLongitudeAndLatitudeSwapped_IsPutRight() {
    var expected = _Expected().Single(static e => e[0] == "n43_coord_inverted.dt0");
    byte[] data = [.. _Bytes("n43_coord_inverted.dt0"), .. _Bytes("n43.dt0").AsSpan(_HEADER)];
    var file = DtedReader.FromBytes(data);
    Assert.That((file.West, file.South), Is.EqualTo((-80d, 43d)));
    Assert.That(_GeoTransform(file), Is.EqualTo(_GeoTransform(expected)).Within(1e-9));
  }

  [Test]
  [Category("Unit")]
  public void TheWriterStillWritesWhatGdalRead() {
    // Set to the fixture folder after a change to the writer; then run capture_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_DTED_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, make) in _Written)
        File.WriteAllBytes(Path.Combine(folder, name), DtedWriter.ToBytes(make()));

    Assert.That(_Expected().Select(static e => e[0]).Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written.Keys));
    foreach (var (name, make) in _Written)
      Assert.That(DtedWriter.ToBytes(make()), Is.EqualTo(_Bytes(name)), name);
  }

  [TestCase("n43.dt0")]
  [TestCase("gdal-s73w069.dt0")]
  [TestCase("falconview.dt0")]
  [Category("Unit")]
  public void ReadingAndWriting_GivesTheSameFile(string name)
    => Assert.That(DtedWriter.ToBytes(DtedReader.FromBytes(_Bytes(name))), Is.EqualTo(_Bytes(name)));

  /// <summary>Whole tiles of a few megabytes; https://download.osgeo.org/gdal/data/dted has n48.dt1 and w118n033.dt1.</summary>
  [TestCase("n48.dt1", "50eb917b36a4cc9ee1926b18d34a06cef39588f05f1039272af553ea4e788210", true)]
  [TestCase("w118n033.dt1", "96c21febd355a896e6e9002c1bbaa9239b06ef937bc74077c1a345b4c0fcb7d3", false)]
  [Category("Unit")]
  public void WholeTiles_AgreeWithGdal(string name, string sha, bool checksums) {
    var path = Path.Combine(Environment.GetEnvironmentVariable("DTED_CORPUS") ?? "", name);
    if (!File.Exists(path))
      Assert.Ignore($"DTED_CORPUS does not point at a folder with {name}.");

    var file = DtedReader.FromFile(new(path));
    Assert.That((file.Width, file.Height, file.HasMatchingChecksums), Is.EqualTo((1201, 1201, checksums)));
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<short>(file.Elevations))), Is.EqualTo(sha).IgnoreCase);
    Assert.That(_Again(file).Elevations, Is.EqualTo(file.Elevations));
    if (checksums)
      Assert.That(DtedWriter.ToBytes(file), Is.EqualTo(File.ReadAllBytes(path)));
  }

  // ------------------------------------------------------------------------------------------
  // Reading
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Heights_AreShownAsTheyAreOrSpread() {
    static RawImage Draw(params short[] heights) => DtedFile.ToRawImage(DtedFile.Create(3, 1, heights));

    var low = Draw(0, 1, 255);
    Assert.That((low.Format, low.PixelData), Is.EqualTo((PixelFormat.Gray8, new byte[] { 0, 1, 255 })));
    var high = Draw(0, 256, 32767);
    Assert.That((high.Format, high.PixelData), Is.EqualTo((PixelFormat.Gray16, new byte[] { 0, 0, 1, 0, 127, 255 })));
    var below = Draw(-100, 0, 100);
    Assert.That((below.Format, below.PixelData), Is.EqualTo((PixelFormat.Gray16, new byte[] { 0, 0, 128, 0, 255, 255 })));
    var gap = Draw(3, DtedFile.Void, 5);
    Assert.That((gap.Format, gap.PixelData), Is.EqualTo((PixelFormat.GrayAlpha16, new byte[] { 3, 255, 0, 0, 5, 255 })));
    var nothing = Draw(DtedFile.Void, DtedFile.Void, DtedFile.Void);
    Assert.That((nothing.Format, nothing.PixelData), Is.EqualTo((PixelFormat.GrayAlpha16, new byte[6])));
  }

  [Test]
  [Category("Unit")]
  public void ColumnsLeftOut_HoldNoData() {
    var file = DtedReader.FromBytes(_Bytes("n43_sparse_cols.dt0"));
    var known = Enumerable.Range(0, file.Width).Where(x => file.Elevations[x] != DtedFile.Void);
    Assert.That(known, Is.EqualTo(new[] { 2, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void TapeLabels_AreSkippedAndKept() {
    static byte[] Label(string text) => Encoding.ASCII.GetBytes(text.PadRight(80));
    byte[] data = [.. Label("VOL1A00001"), .. Label("HDR1TERRAIN"), .. _Bytes("n43.dt0"), .. Label("EOF1TERRAIN"), .. Label("UTL1")];

    var file = DtedReader.FromBytes(data);
    Assert.That((file.TapeLabels.Length, file.TapeTrailer.Length), Is.EqualTo((160, 160)));
    Assert.That(file.Elevations, Is.EqualTo(DtedReader.FromBytes(_Bytes("n43.dt0")).Elevations));
    Assert.That(DtedWriter.ToBytes(file), Is.EqualTo(data));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Dted));
  }

  private static byte[] _Changed(Action<byte[]> change) {
    var data = _Bytes("n43.dt0");
    change(data);
    return data;
  }

  private static void _Text(byte[] data, int offset, string text) => Encoding.ASCII.GetBytes(text).CopyTo(data, offset);

  private static IEnumerable<TestCaseData> Broken() {
    const int column = 12 + 121 * 2;
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");

    yield return Case("empty", () => []);
    yield return Case("a wrong byte in one column", () => _Changed(static d => d[_HEADER + 5 * column + 40] ^= 1));
    yield return Case("no checksum in one column", () => _Changed(static d => d.AsSpan(_HEADER + column - 4, 4).Clear()));
    yield return Case("no sentinel", () => _Changed(static d => d[_HEADER + 7 * column] = 0));
    yield return Case("a shortened column", () => _Changed(static d => d[_HEADER + 7 * column + 7] = 3));
    yield return Case("two columns at one place", () => _Changed(static d => d[_HEADER + 5] = 1));
    yield return Case("a column outside", () => _Changed(static d => d[_HEADER + 120 * column + 5] = 121));
    yield return Case("no DSI", () => _Changed(static d => d[80] = 0));
    yield return Case("no ACC", () => _Changed(static d => d[728] = 0));
    yield return Case("no width", () => _Changed(static d => _Text(d, 47, "0000")));
    yield return Case("no number for a height", () => _Changed(static d => _Text(d, 51, "12x1")));
    yield return Case("no hemisphere", () => _Changed(static d => d[11] = (byte)'?'));
    yield return Case("cut off in a column", () => _Bytes("n43.dt0")[..^100]);
    yield return Case("cut off in the header", () => _Bytes("n43.dt0")[..3000]);
    yield return Case("far more columns than there are", () => _Changed(static d => { _Text(d, 47, "99990001"); }));
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenCells_AreRefused(Func<byte[]> data)
    => Assert.That(() => DtedReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void ChecksumsThatNeverMatch_AreTheProducersOwn() {
    var file = DtedReader.FromBytes(_Changed(static d => {
      for (var at = _HEADER + 254 - 4; at < d.Length; at += 254)
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(at), BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at)) + 6968);
    }));
    Assert.That(file.HasMatchingChecksums, Is.False);
    Assert.That(file.Elevations, Is.EqualTo(DtedReader.FromBytes(_Bytes("n43.dt0")).Elevations));
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.GrayAlpha32, 4)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int bytes) {
    var half = bytes / 2;
    var alpha = format is PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32;
    var deep = format is PixelFormat.Gray16 or PixelFormat.GrayAlpha32;
    foreach (var (width, height) in new[] { (2, 1), (7, 3), (64, 33) }) {
      var picture = _Picture(width, height, format, bytes, i => {
        var isGap = alpha && i / bytes % 3 == 1;
        return isGap ? (byte)0 : alpha && i % bytes >= half ? (byte)255 : deep && i % 2 == 0 ? (byte)(i * 73 % 127 + 1) : (byte)(i * 73 + 5);
      });
      var back = DtedFile.ToRawImage(_Again(DtedFile.FromRawImage(picture)));
      Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
    }
  }

  [Test]
  [Category("Unit")]
  public void SamplesBeyondFifteenBits_AreWrittenWithEight() {
    var file = DtedFile.FromRawImage(_Picture(3, 1, PixelFormat.Gray16, 2, static i => (byte)(i / 2 * 127)));
    Assert.That(file.Elevations, Is.EqualTo(new short[] { 0, 127, 254 }));
  }

  [TestCase("n43.dt0")]
  [TestCase("gdal-s73w069.dt0")]
  [TestCase("written-placed.dt0")]
  [Category("Unit")]
  public void ACell_SurvivesBeingAPicture(string name) {
    var file = DtedReader.FromBytes(_Bytes(name));
    var png = FormatRegistry.Write(DtedFile.ToRawImage(file), ImageFormat.Png)!;
    var again = _Again(DtedFile.FromRawImage(FormatRegistry.Read(png)!));
    Assert.That(again.Elevations, Is.EqualTo(file.Elevations));

    // Every field but the reserved ones and the share of posts with data, which some producers leave at nought.
    static string[] Fields(DtedFile f) => DtedFile.ToRawImage(f).Metadata!.TextEntries!.Where(static t => t.Keyword != "DTED.PartialCellIndicator").Select(static t => $"{t.Keyword}={t.Text}").ToArray();
    Assert.That(Fields(file), Has.Length.GreaterThan(20));
    Assert.That(Fields(again), Is.EqualTo(Fields(file)));
  }

  [Test]
  [Category("Unit")]
  public void WhatTheFormatCannotHold_IsRefused() {
    Assert.That(() => DtedFile.Create(1, 1, [-16001]), Throws.ArgumentException);
    Assert.That(() => DtedFile.Create(2, 1, [1]), Throws.ArgumentException);
    Assert.That(() => DtedFile.Create(1, 1, [1], 181), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => DtedFile.Create(1, 1, [1], double.NaN), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => DtedFile.FromRawImage(_Picture(10000, 1, PixelFormat.Gray8, 1, static _ => 0)), Throws.ArgumentException);
    Assert.That(_Again(DtedFile.FromRawImage(_Picture(9999, 1, PixelFormat.Gray8, 1, static i => (byte)i))).Elevations[9998], Is.EqualTo(9998 % 256));
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(Cells))]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string[] expected) {
    var data = _Bytes(expected[0]);
    var image = DtedFile.ToRawImage(DtedReader.FromBytes(data));
    var info = DtedFile.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((image.Width, image.Height, 1)));
    Assert.That(info.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(image.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
    Assert.That(FormatRegistry.DetectFromFile(new(_Fixture(expected[0]))), Is.EqualTo(ImageFormat.Dted));
    Assert.That(FormatRegistry.DetectFromBytes(data.AsSpan(0, 32)), Is.EqualTo(ImageFormat.Dted));
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderReader_GivesTheSizeOfAFileItSeesOnlyTheStartOf() {
    var info = DtedFile.ReadImageInfo(_Bytes("n43.dt0").AsSpan(0, 5000))!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((121, 121)));
    Assert.That(DtedFile.ReadImageInfo(_Bytes("n43.dt0").AsSpan(0, 700)), Is.Null);
    Assert.That(DtedFile.ReadImageInfo("%PDF-1.7 nothing of the kind"u8), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void TheSignature_NeedsAUserHeaderLabel() {
    static bool? Ask(string text) => DtedFile.MatchesSignature(Encoding.ASCII.GetBytes(text));
    Assert.That(Ask("UHL10800000W"), Is.True);
    Assert.That(Ask("HDR1".PadRight(80) + "UHL1"), Is.True);
    Assert.That(Ask("HDR1TERRAIN"), Is.Null);
    Assert.That(Ask("HDR1".PadRight(80)), Is.Null);
    Assert.That(Ask("HDR1".PadRight(80) + "DATA"), Is.False);
    Assert.That(Ask("UHL"), Is.False);
    Assert.That(Ask(""), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("dted");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, i => (byte)(i * 5));
      foreach (var extension in new[] { ".dt0", ".dt1", ".dt2" })
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(directory.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => DtedReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      directory.Delete(true);
    }
  }
}
