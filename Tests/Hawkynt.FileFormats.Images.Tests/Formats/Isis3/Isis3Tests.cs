using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Isis3.Tests;

[TestFixture]
public sealed class Isis3Tests {

  private const string _MAP = """
    Group = Mapping
        ProjectionName   = Sinusoidal
        TargetName       = Mars
        UpperLeftCornerX = 1000.0 <meters>
        UpperLeftCornerY = 2000.0 <meters>
        PixelResolution  = 50.5 <meters/pixel>
      End_Group
    """;

  private DirectoryInfo _scratch = null!;

  [SetUp]
  public void SetUp() => this._scratch = Directory.CreateTempSubdirectory("isis3");

  [TearDown]
  public void TearDown() => this._scratch.Delete(true);

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Isis3Fixtures", name);

  private static Isis3File _Read(string name) => Isis3Reader.FromFile(new(_Fixture(name)));

  private FileInfo _File(string name) => new(Path.Combine(this._scratch.FullName, name));

  private FileInfo _Put(string name, byte[] data) {
    var file = this._File(name);
    File.WriteAllBytes(file.FullName, data);
    return file;
  }

  private FileInfo _Write(Isis3File cube, string name) {
    var file = this._Put(name, Isis3Writer.ToBytes(cube));
    Isis3Writer.WriteCompanions(cube, file);
    return file;
  }

  private static string _Hash(Isis3File cube)
    => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(Enumerable.Range(0, cube.Bands).SelectMany(cube.ReadBand).ToArray())));

  private static string _MaskHash(Isis3File cube)
    => Convert.ToHexString(SHA256.HashData([.. Enumerable.Range(0, cube.Bands).SelectMany(cube.ReadBand).Select(s => cube.KindOf(s) == Isis3SpecialPixel.None ? (byte)1 : (byte)0)]));

  private static RawImage _Pattern(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, int> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = [.. Enumerable.Range(0, width * height * bytesPerPixel).Select(i => (byte)sample(i))] };

  /// <summary>A label with nothing but what a cube needs, and changes to it.</summary>
  private static byte[] _Cube(int size, params (string From, string To)[] changes) {
    var text = """
      Object = IsisCube
        Object = Core
          StartByte = 1025
          Format = BandSequential
          TileSamples = 2
          TileLines = 2
          Group = Dimensions
            Samples = 2
            Lines = 2
            Bands = 1
          End_Group
          Group = Pixels
            Type = UnsignedByte
            ByteOrder = Lsb
            Base = 0.0
            Multiplier = 1.0
          End_Group
        End_Object
      End_Object
      End

      """.ReplaceLineEndings("\n");
    foreach (var (from, to) in changes) {
      Assert.That(text, Does.Contain(from));
      text = text.Replace(from, to);
    }

    var result = new byte[1024 + size];
    Encoding.Latin1.GetBytes(text).CopyTo(result, 0);
    for (var i = 0; i < size; ++i)
      result[1024 + i] = (byte)(i + 1);

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>The cubes whose written form is kept as a fixture for GDAL to have read.</summary>
  private static readonly Dictionary<string, Func<FileInfo, Isis3File>> _Written = new() {
    ["written-gray8.cub"] = static f => Isis3File.FromRawImage(_Pattern(17, 5, PixelFormat.Gray8, 1, static i => i * 3 % 254 + 1), f),
    ["written-black-white.lbl"] = static f => Isis3File.FromRawImage(_Pattern(4, 3, PixelFormat.Gray8, 1, static i => i * 51), f),
    ["written-gray16.lbl"] = static f => Isis3File.FromRawImage(_Pattern(9, 4, PixelFormat.Gray16, 2, static i => i % 2 == 0 ? i : i * 37), f),
    ["written-rgb.lbl"] = static f => Isis3File.FromRawImage(_Pattern(7, 5, PixelFormat.Rgb24, 3, static i => i * 11), f),
    ["written-rgb48.lbl"] = static f => Isis3File.FromRawImage(_Pattern(5, 3, PixelFormat.Rgb48, 6, static i => 255 - i * 13), f),
    ["written-alpha.lbl"] = static f => Isis3File.FromRawImage(_Pattern(4, 3, PixelFormat.Rgba32, 4, static i => i % 4 == 3 ? i % 3 * 127 : i * 5), f),
    ["written-map.lbl"] = static _ => Isis3File.Create(3, 2, [[-3000, 0, 12, 8848, double.NaN, 32767]], Isis3PixelType.SignedWord, 3396000, 0.5, dataFileName: "written-map.cub", groups: _MAP.ReplaceLineEndings("\n")),
    ["written-tiles.lbl"] = static _ => Isis3File.Create(5, 3, [[.. Enumerable.Range(1, 15).Select(static i => i / 8d)], [.. Enumerable.Range(1, 15).Select(static i => i % 4 == 0 ? double.NaN : -i)]], Isis3PixelType.Real, tileSamples: 2, tileLines: 2, dataFileName: "written-tiles.cub"),
  };

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> GdalCubes() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  private static IEnumerable<string> EveryCube() => _Expected().Select(static e => e[0]);

  private static void _AssertLikeGdal(Isis3File cube, string[] expected) {
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    Assert.That((cube.Width, cube.Height, cube.Bands), Is.EqualTo((int.Parse(expected[1]), int.Parse(expected[2]), int.Parse(expected[3]))), expected[0]);
    var type = cube.PixelType switch { Isis3PixelType.UnsignedByte => "uint8", Isis3PixelType.UnsignedWord => "uint16", Isis3PixelType.SignedWord => "int16", _ => "float32" };
    Assert.That(type, Is.EqualTo(expected[4]), expected[0]);
    Assert.That((cube.Base, cube.Multiplier), Is.EqualTo((Number(5), Number(6))), expected[0]);

    // GDAL gives the identity where the cube is no map.
    Assert.That(cube.GeoTransform ?? [0, 1, 0, 0, 0, 1], Is.EqualTo(Enumerable.Range(7, 6).Select(Number)), expected[0]);
    Assert.That(_Hash(cube), Is.EqualTo(expected[13]).IgnoreCase, expected[0]);
    if (expected[14] != "-")
      Assert.That(_MaskHash(cube), Is.EqualTo(expected[14]).IgnoreCase, expected[0]);
  }

  [TestCaseSource(nameof(GdalCubes))]
  [Category("Unit")]
  public void EverySampleAndTheLabelAgreeWithGdal(string[] expected) => _AssertLikeGdal(_Read(expected[0]), expected);

  /// <summary>The cubes of ISIS's own tests, which are not committed: set <c>ISIS_CUBES</c> to a folder with them and what <c>capture_oracle.py --read</c> makes of it.</summary>
  [Test]
  [Category("Conformance")]
  public void WholeCubes_AgreeWithGdal() {
    if (Environment.GetEnvironmentVariable("ISIS_CUBES") is not { Length: > 0 } folder)
      Assert.Inconclusive("Set ISIS_CUBES to a folder of cubes with an expected.tsv.");
    else
      foreach (var expected in File.ReadLines(Path.Combine(folder, "expected.tsv")).Select(static l => l.Split('\t'))) {
        var file = new FileInfo(Path.Combine(folder, expected[0]));
        var cube = Isis3Reader.FromFile(file);
        _AssertLikeGdal(cube, expected);
        for (var i = 0; i < Math.Min(3, Isis3File.ImageCount(cube)); ++i)
          Assert.That(Isis3File.ToRawImage(cube, i).HasEnoughPixelData, expected[0]);

        // A picture of a whole cube of words gives back every one of its samples.
        if (cube is { Bands: 1, PixelType: not Isis3PixelType.Real } && !cube.ReadBand(0).Any(s => cube.KindOf(s) is not (Isis3SpecialPixel.None or Isis3SpecialPixel.Null)))
          Assert.That(_Hash(Isis3File.FromRawImage(Isis3File.ToRawImage(cube))), Is.EqualTo(expected[13]).IgnoreCase, expected[0]);
      }
  }

  [Test]
  [Category("Unit")]
  public void TheWriterStillWritesWhatGdalRead() {
    // Set to the fixture folder after a change to the writer; then run capture_oracle.py over it again.
    var update = Environment.GetEnvironmentVariable("UPDATE_ISIS3_FIXTURES");
    foreach (var (name, make) in _Written) {
      this._Write(make(new(name)), name);
      foreach (var file in this._scratch.GetFiles(Path.GetFileNameWithoutExtension(name) + ".*")) {
        if (!string.IsNullOrEmpty(update))
          file.CopyTo(Path.Combine(update, file.Name), true);
        else
          Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(File.ReadAllBytes(_Fixture(file.Name))), file.Name);
      }
    }

    if (string.IsNullOrEmpty(update))
      Assert.That(EveryCube().Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written.Keys));
  }

  [TestCaseSource(nameof(EveryCube))]
  [Category("Unit")]
  public void ReadAndWrittenAgain_TheFilesAreTheSame(string name) {
    var cube = _Read(name);
    this._Write(cube, name);
    foreach (var file in new[] { name, cube.DataFileName }.OfType<string>())
      Assert.That(File.ReadAllBytes(this._File(file).FullName), Is.EqualTo(File.ReadAllBytes(_Fixture(file))), file);

    Assert.That(this._scratch.GetFiles(), Has.Length.EqualTo(cube.DataFileName == null ? 1 : 2));
  }

  // ------------------------------------------------------------------------------------------
  // The label
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheLabelOfARealCube_CanBeAsked() {
    var cube = _Read("isis3_unit_test.cub").Label.Section("isiscube")!;
    var center = cube.Section("BandBin")!.Keyword("Center")!;
    Assert.That((center.Value, center.Number, center.Unit), Is.EqualTo(("700", 700d, "NANOMETERS")));
    Assert.That(cube.Section("Mapping")!.Keyword("ProjectionName")!.Value, Is.EqualTo("Equirectangular"));
    Assert.That(cube.Section("Mapping")!.Text, Does.StartWith("Group = Mapping").And.EndWith("End_Group"));
  }

  [Test]
  [Category("Unit")]
  public void ListsQuotesUnitsCommentsAndBrokenWords_AreRead() {
    var label = Isis3LabelParser.Parse("""
      # a comment
      Object = IsisCube /* another */
        Names = (Red, "near infrared, really", 'x')  # and a third
        Nested = ({1, 2}, {3}) <meters>
        Widths = (1.5 <nm>, 2.5 <nm>)
        Empty = ()
        Long = 2015-142T23:-
               28:18.858
        Range = -5 <degrees>
        Text = "two
      lines"
        Group = Inner
        END_GROUP = Inner
      End_Object = IsisCube
      End
      """u8.ToArray().Concat(new byte[] { 0, 0, 255 }).ToArray());
    var cube = label.Section("IsisCube")!;
    Assert.That(cube.Keyword("Names")!.Values, Is.EqualTo(new[] { "Red", "near infrared, really", "x" }));
    Assert.That((cube.Keyword("Nested")!.Values.Count, cube.Keyword("Nested")!.Unit), Is.EqualTo((3, "meters")));
    Assert.That(cube.Keyword("Widths")!.Values, Is.EqualTo(new[] { "1.5", "2.5" }));
    Assert.That((cube.Keyword("Empty")!.Values.Count, cube.Keyword("Empty")!.Value), Is.EqualTo((0, "")));
    Assert.That(cube.Keyword("Long")!.Value, Is.EqualTo("2015-142T23:28:18.858"));
    Assert.That((cube.Keyword("Range")!.Number, cube.Keyword("Range")!.Unit), Is.EqualTo((-5d, "degrees")));
    Assert.That(cube.Keyword("Text")!.Value.ReplaceLineEndings("|"), Is.EqualTo("two|lines"));
    Assert.That(cube.Section("Inner")!.IsGroup);
  }

  [TestCase("  Object = Core", "  Object = Kern", "no Core")]
  [TestCase("Group = Dimensions", "Group = Extents", "no Dimensions")]
  [TestCase("  Samples = 2\n", "\n", "does not state Samples")]
  [TestCase("Samples = 2\n      Lines", "Samples = 0\n      Lines", "Samples = 0")]
  [TestCase("Lines = 2\n      Bands", "Lines = -3\n      Bands", "Lines = -3")]
  [TestCase("Bands = 1", "Bands = 1.5", "Bands = 1.5")]
  [TestCase("Bands = 1", "Bands = 2147483647", "cut off")]
  [TestCase("Bands = 1", "Bands = many", "Bands = many")]
  [TestCase("Samples = 2\n      Lines = 2", "Samples = 2147483647\n      Lines = 2147483647", "more than a picture can have")]
  [TestCase("Samples = 2\n      Lines = 2", "Samples = 3\n      Lines = 2", "cut off")]
  [TestCase("UnsignedByte", "SignedInteger", "SignedInteger")]
  [TestCase("UnsignedByte", "1", "no ISIS cubes of 1 samples")]
  [TestCase("BandSequential", "SampleInterleaved", "SampleInterleaved")]
  [TestCase("BandSequential", "GeoTIFF", "not in which")]
  [TestCase("BandSequential\n    TileSamples = 2", "Tile\n    TileSamples = 0", "TileSamples = 0")]
  [TestCase("BandSequential\n    TileSamples = 2", "Tile\n    TileSamples = 2147483647", "cut off")]
  [TestCase("StartByte = 1025", "StartByte = -7", "byte -7")]
  [TestCase("StartByte = 1025", "StartByte = 9e18", "9e18")]
  [TestCase("Multiplier = 1.0", "Multiplier = much", "Multiplier = much")]
  [TestCase("Base = 0.0", "Base = nan", "Base = nan")]
  [TestCase("End_Object\nEnd\n", "End\n", "ends inside IsisCube")]
  [TestCase("\nEnd\n", "\n", "breaks off")]
  [TestCase("\nEnd\n", "\nEnd_Group\nEnd\n", "never opened")]
  [TestCase("ByteOrder = Lsb", "ByteOrder = \"Lsb", "without an end")]
  [TestCase("ByteOrder = Lsb", "ByteOrder", "sets ByteOrder to nothing")]
  [Category("Unit")]
  public void WhatNoCubeCanHave_IsRefusedByName(string from, string to, string named)
    => Assert.That(() => Isis3Reader.FromSpan(_Cube(4, (from, to))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains(named));

  [Test]
  [Category("Unit")]
  public void ALabelThatNestsWithoutEnd_IsRefused() {
    var text = string.Concat(Enumerable.Repeat("Object = IsisCube\n", 100_000));
    Assert.That(() => Isis3Reader.FromSpan(Encoding.ASCII.GetBytes(text)), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("deeper"));
  }

  [Test]
  [Category("Unit")]
  public void OtherFiles_AreRefusedWithWhatTheyAre() {
    Assert.That(() => Isis3Reader.FromSpan("CCSD3ZF0000100000001NJPL3IF0PDS200000001 = SFDU_LABEL"u8), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("ISIS2"));
    Assert.That(() => _Read("isis3_detached.cub"), Throws.InstanceOf<InvalidDataException>().With.Message.Contains(".lbl"));
    Assert.That(() => _Read("isis3_pointperspective.cub"), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("cut off"));
    Assert.That(() => Isis3Reader.FromSpan(_Cube(4, ("Format =", "^DnFile = other.cub\n Format ="))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("other.cub"));
    Assert.That(() => Isis3Reader.FromSpan([]), Throws.InstanceOf<InvalidDataException>());
  }

  // ------------------------------------------------------------------------------------------
  // Samples in a file of their own
  // ------------------------------------------------------------------------------------------

  [TestCase("../secret.cub")]
  [TestCase("/etc/hostname")]
  [TestCase("..\\\\secret.cub")]
  [TestCase("C:secret.cub")]
  [TestCase("..")]
  [Category("Unit")]
  public void ALabelThatLeadsElsewhere_IsRefused(string name) {
    var file = this._Put("label.lbl", _Cube(4, ("Format =", $"^Core = \"{name}\"\n Format =")));
    Assert.That(() => Isis3Reader.FromFile(file), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("beside the label"));
  }

  [Test]
  [Category("Unit")]
  public void ALabelWithoutItsSamples_SaysWhichFileIsMissing() {
    var label = File.ReadAllBytes(_Fixture("isis3_detached.lbl"));
    Assert.That(() => Isis3Reader.FromSpan(label), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("isis3_detached.cub"));
    Assert.That(() => Isis3Reader.FromFile(this._Put("alone.lbl", label)), Throws.InstanceOf<FileNotFoundException>().With.Message.Contains("isis3_detached.cub"));
  }

  [Test]
  [Category("Unit")]
  public void AGeoTiffThatIsNotWhatTheLabelStates_IsRefused() {
    var label = Encoding.Latin1.GetString(File.ReadAllBytes(_Fixture("isis3_geotiff.lbl"))).Replace("UnsignedByte", "UnsignedWord");
    Assert.That(() => Isis3Reader.FromParts(Encoding.Latin1.GetBytes(label), File.ReadAllBytes(_Fixture("isis3_geotiff.tif"))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("GeoTIFF"));
  }

  [Test]
  [Category("Unit")]
  public void NamesOutsideOfAscii_LeadToTheSamples() {
    var picture = _Pattern(3, 2, PixelFormat.Gray8, 1, static i => i + 1);
    var file = this._File("Mars – Übersicht.lbl");
    this._Write(Isis3File.FromRawImage(picture, file), file.Name);
    Assert.That(this._File("Mars – Übersicht.cub").Exists);
    Assert.That(Isis3File.ToRawImage(Isis3Reader.FromFile(file)).PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void SamplesAreNeverWrittenOverTheirLabel() {
    var cube = Isis3File.FromRawImage(_Pattern(2, 2, PixelFormat.Gray8, 1, static _ => 9), new FileInfo("a.lbl"));
    Assert.That(() => this._Write(cube, "a.cub"), Throws.InstanceOf<InvalidDataException>());
  }

  // ------------------------------------------------------------------------------------------
  // Samples
  // ------------------------------------------------------------------------------------------

  [TestCase(Isis3PixelType.UnsignedByte, new double[] { 0, 255 }, new[] { 1, 5 }, new double[] { 1, 254 })]
  [TestCase(Isis3PixelType.UnsignedWord, new double[] { 0, 1, 2, 65534, 65535 }, new[] { 1, 2, 3, 4, 5 }, new double[] { 3, 65522, 65533 })]
  [TestCase(Isis3PixelType.UnsignedInteger, new double[] { 0, 1, 2, 4294967294, 4294967295 }, new[] { 1, 2, 3, 4, 5 }, new double[] { 3, 4294967282 })]
  [TestCase(Isis3PixelType.SignedWord, new double[] { -32768, -32767, -32766, -32765, -32764, -32763 }, new[] { 1, 2, 3, 4, 5, 2 }, new double[] { -32752, 0, 32767 })]
  [Category("Unit")]
  public void SamplesThatAreNoMeasurements_AreToldApart(Isis3PixelType type, double[] special, int[] kinds, double[] others) {
    double[] all = [.. special, .. others];
    var cube = Isis3File.Create(all.Length, 1, [all], type);
    Assert.That(cube.ReadBand(0), Is.EqualTo(all));
    Assert.That(special.Select(s => (int)cube.KindOf(s)), Is.EqualTo(kinds));
    Assert.That(others.Select(cube.KindOf), Is.All.EqualTo(Isis3SpecialPixel.None));
  }

  [Test]
  [Category("Unit")]
  public void FractionsThatAreNoMeasurements_AreToldApart() {
    double[] real = [.. Enumerable.Range(0, 6).Select(static i => (double)BitConverter.UInt32BitsToSingle(0xFF7FFFFA + (uint)i))];
    var cube = Isis3File.Create(6, 1, [real], Isis3PixelType.Real);
    Assert.That(cube.ReadBand(0).Select(s => (int)cube.KindOf(s)), Is.EqualTo(Enumerable.Range(0, 6)));
    double[] twice = [.. Enumerable.Range(0, 6).Select(static i => BitConverter.UInt64BitsToDouble(0xFFEFFFFFFFFFFFFA + (ulong)i))];
    cube = Isis3File.Create(6, 1, [twice], Isis3PixelType.Double);
    Assert.That(cube.ReadBand(0).Select(s => (int)cube.KindOf(s)), Is.EqualTo(Enumerable.Range(0, 6)));
  }

  [Test]
  [Category("Unit")]
  public void TilesOfEveryShape_KeepTheSamples([Values(1, 2, 3, 7, 9)] int tileSamples, [Values(1, 2, 5, 8)] int tileLines, [Values] Isis3PixelType type) {
    double[][] bands = [[.. Enumerable.Range(3, 35).Select(static i => (double)i)], [.. Enumerable.Range(60, 35).Select(static i => (double)i)]];
    var cube = Isis3File.Create(7, 5, bands, type, tileSamples: tileSamples, tileLines: tileLines);
    Assert.That(cube.ReadBand(0), Is.EqualTo(bands[0]));
    Assert.That(cube.ReadBand(1), Is.EqualTo(bands[1]));
  }

  [Test]
  [Category("Unit")]
  public void ALabelTooLongForTheUsualRoom_GetsMore() {
    var group = "Group = Notes\n  Text = \"" + new string('x', 70_000) + "\"\nEnd_Group";
    var cube = Isis3File.Create(2, 1, [[5, 6]], Isis3PixelType.UnsignedByte, groups: group);
    Assert.That(cube.Content, Has.Length.EqualTo(131_074));
    Assert.That(cube.ReadBand(0), Is.EqualTo(new double[] { 5, 6 }));
    Assert.That(cube.Label.Section("IsisCube")!.Section("Notes")!.Text, Is.EqualTo(group));
  }

  // ------------------------------------------------------------------------------------------
  // As pictures and back
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void ByteCube_IsShownAsItIs() {
    var picture = Isis3File.ToRawImage(Isis3File.Create(4, 1, [[0, 1, 200, 255]], Isis3PixelType.UnsignedByte));
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.GrayAlpha16));
    Assert.That(picture.PixelData, Is.EqualTo(new byte[] { 0, 0, 1, 255, 200, 255, 255, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Fractions_AreSpreadAndSaturationIsBlackAndWhite() {
    double low = BitConverter.UInt32BitsToSingle(0xFF7FFFFD), high = BitConverter.UInt32BitsToSingle(0xFF7FFFFE);
    var picture = Isis3File.ToRawImage(Isis3File.Create(5, 1, [[-1.5, 0, 1.5, low, high]], Isis3PixelType.Real, -10, 2));
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(picture.PixelData, Is.EqualTo(new byte[] { 0, 0, 128, 0, 255, 255, 0, 0, 255, 255 }));
    var text = picture.Metadata!.TextEntries.ToDictionary(static e => e.Keyword, static e => e.Text);
    Assert.That((text["ISIS.LowestValue"], text["ISIS.HighestValue"]), Is.EqualTo(("-13", "-7")));
  }

  [Test]
  [Category("Unit")]
  public void ThreeBandsAreColours_AndAnyOtherNumberIsAPictureEach() {
    double[][] bands = [[10], [20], [30], [40]];
    Assert.That(Isis3File.ToRawImage(Isis3File.Create(1, 1, bands[..3], Isis3PixelType.UnsignedByte)).PixelData, Is.EqualTo(new byte[] { 10, 20, 30 }));
    foreach (var count in new[] { 1, 2, 4 }) {
      var cube = Isis3File.Create(1, 1, bands[..count], Isis3PixelType.UnsignedByte);
      Assert.That(Isis3File.ImageCount(cube), Is.EqualTo(count));
      Assert.That(Isis3File.ToRawImage(cube, count - 1).PixelData, Is.EqualTo(new[] { (byte)(count * 10) }));
    }
  }

  private static IEnumerable<TestCaseData> Pictures() {
    TestCaseData Case(PixelFormat format, int size, Func<int, int> sample, string name) => new TestCaseData(_Pattern(6, 5, format, size, sample)).SetName($"{{m}}({name})");
    yield return Case(PixelFormat.Gray8, 1, static i => i + 1, "gray");
    yield return Case(PixelFormat.Gray8, 1, static i => i * 9, "gray with black");
    yield return Case(PixelFormat.Gray8, 1, static _ => 255, "white");
    yield return Case(PixelFormat.Gray8, 1, static _ => 0, "black");
    yield return Case(PixelFormat.GrayAlpha16, 2, static i => i % 2 == 0 ? i % 8 == 0 ? 0 : i : i % 8 == 1 ? 0 : 255, "gray with gaps");
    yield return Case(PixelFormat.GrayAlpha16, 2, static _ => 0, "nothing but gaps");
    yield return Case(PixelFormat.Gray16, 2, static i => i % 2 == 0 ? i * 4 : i, "deep gray");
    yield return Case(PixelFormat.Gray16, 2, static i => i % 2 == 0 ? 0 : i, "deep gray that is all dark");
    yield return Case(PixelFormat.Gray16, 2, static i => i < 2 ? 0 : 255, "deep black and white");
    yield return Case(PixelFormat.GrayAlpha32, 4, static i => i % 12 < 4 ? 0 : i % 4 < 2 ? i : 255, "deep gray with gaps");
    yield return Case(PixelFormat.GrayAlpha32, 4, static _ => 0, "nothing but deep gaps");
    yield return Case(PixelFormat.Rgb24, 3, static i => i * 5, "colour");
    yield return Case(PixelFormat.Rgba32, 4, static i => i % 12 < 4 ? 0 : i % 4 == 3 ? 255 : i, "colour with gaps");
    yield return Case(PixelFormat.Rgb48, 6, static i => i * 7, "deep colour");
    yield return Case(PixelFormat.Rgba64, 8, static i => i % 24 < 8 ? 0 : i % 8 > 5 ? 255 : i, "deep colour with gaps");
  }

  [TestCaseSource(nameof(Pictures))]
  [Category("Unit")]
  public void APicture_ComesBackTheSame(RawImage picture) {
    var cube = Isis3Reader.FromSpan(Isis3Writer.ToBytes(Isis3File.FromRawImage(picture)));
    var back = Isis3File.ToRawImage(cube);
    Assert.That((back.Format, back.Width, back.Height), Is.EqualTo((picture.Format, 6, 5)));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));

    // And no pixel that shows something means anything else to ISIS.
    var kinds = Enumerable.Range(0, cube.Bands).SelectMany(cube.ReadBand).Select(cube.KindOf).ToHashSet();
    Assert.That(kinds, Is.SubsetOf(new[] { Isis3SpecialPixel.None, Isis3SpecialPixel.Null }));

    // And a second time with what the picture now says about the cube, the same samples are written.
    Assert.That(Isis3File.FromRawImage(back).Content, Is.EqualTo(cube.Content));
  }

  [Test]
  [Category("Unit")]
  public void FloatingPointPictures_KeepTheirNumbers() {
    float[] numbers = [0.25f, -3e30f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.MinValue];
    var picture = new RawImage { Width = 6, Height = 1, Format = PixelFormat.GrayF32, PixelData = MemoryMarshal.AsBytes<float>(numbers).ToArray() };
    var cube = Isis3File.FromRawImage(picture);
    var samples = cube.ReadBand(0);
    Assert.That(samples[..2], Is.EqualTo(new double[] { 0.25f, -3e30f }));
    Assert.That(samples.Select(cube.KindOf).Skip(2), Is.EqualTo(new[] {
      Isis3SpecialPixel.Null, Isis3SpecialPixel.HighRepresentationSaturation, Isis3SpecialPixel.LowRepresentationSaturation, Isis3SpecialPixel.LowRepresentationSaturation,
    }));
  }

  [Test]
  [Category("Unit")]
  public void ByWayOfAPicture_ACubeKeepsItsSamplesAndItsMap() {
    var cube = _Read("written-map.lbl");
    var back = Isis3File.FromRawImage(Isis3File.ToRawImage(cube));
    Assert.That((back.PixelType, back.Base, back.Multiplier), Is.EqualTo((Isis3PixelType.SignedWord, 3396000d, 0.5)));
    Assert.That(back.ReadBand(0), Is.EqualTo(cube.ReadBand(0)));
    Assert.That(back.GeoTransform, Is.EqualTo(new[] { 1000, 50.5, 0, 2000, 0, -50.5 }));

    // But a picture of another size is no longer the map.
    var picture = Isis3File.ToRawImage(cube);
    var cut = new RawImage { Width = 3, Height = 1, Format = picture.Format, PixelData = picture.PixelData[..(picture.PixelData.Length / 2)], Metadata = picture.Metadata };
    Assert.That(Isis3File.FromRawImage(cut).GeoTransform, Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void SaturatedBytes_StaySaturated() {
    var cube = Isis3File.Create(4, 1, [[0, 7, 254, 255]], Isis3PixelType.UnsignedByte);
    Assert.That(Isis3File.FromRawImage(Isis3File.ToRawImage(cube)).ReadBand(0), Is.EqualTo(cube.ReadBand(0)));
  }

  [Test]
  [Category("Unit")]
  public void DescriptionsOfBands_AreKeptWhereEveryBandIsStillThere() {
    const string group = "Group = BandBin\n  Name = (Red, Green, Blue)\nEnd_Group";
    var picture = Isis3File.ToRawImage(Isis3File.Create(1, 1, [[10], [20], [30]], Isis3PixelType.UnsignedByte, groups: group));
    Assert.That(Isis3File.FromRawImage(picture).Label.Section("IsisCube")!.Section("BandBin")!.Text, Is.EqualTo(group));
    var gray = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Gray8, PixelData = [9], Metadata = picture.Metadata };
    Assert.That(Isis3File.FromRawImage(gray).Label.Section("IsisCube")!.Section("BandBin"), Is.Null);
  }

  [TestCase("Group = Mapping\n  A = 1\nEnd_Group\nEnd\nObject = IsisCube")]
  [TestCase("Group = Mapping\nEnd_Group\nObject = Core\nEnd_Object")]
  [TestCase("Object = Mapping\nEnd_Object")]
  [TestCase("Group = Core\nEnd_Group")]
  [TestCase("Group = Mapping")]
  [TestCase("Group = Mapping\n  A = \u20ac\nEnd_Group")]
  [TestCase("")]
  [Category("Unit")]
  public void TextThatIsNoMap_DoesNotGetIntoTheLabel(string text) {
    var picture = new RawImage {
      Width = 1, Height = 1, Format = PixelFormat.Gray8, PixelData = [9],
      Metadata = new() { TextEntries = [new("ISIS.Size", "1x1"), new("ISIS.Mapping", text)] },
    };
    var cube = Isis3File.FromRawImage(picture).Label;
    Assert.That(cube.Section("IsisCube")!.Sections.Select(static s => s.Name), Is.EqualTo(new[] { "Core" }));
    Assert.That(cube.Sections, Has.Count.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void WhatNoCubeCanHold_IsRefusedWhenMade() {
    Assert.That(() => Isis3File.Create(1, 1, [[256]], Isis3PixelType.UnsignedByte), Throws.ArgumentException);
    Assert.That(() => Isis3File.Create(1, 1, [[1.5]], Isis3PixelType.SignedWord), Throws.ArgumentException);
    Assert.That(() => Isis3File.Create(2, 1, [[1]], Isis3PixelType.SignedWord), Throws.ArgumentException);
    Assert.That(() => Isis3File.Create(1, 1, [[1]], Isis3PixelType.Real, double.NaN), Throws.ArgumentException);
    Assert.That(() => Isis3File.Create(1, 1, [[1]], Isis3PixelType.Real, tileSamples: 4), Throws.ArgumentException);
    Assert.That(() => Isis3File.Create(1, 1, [[1]], Isis3PixelType.Real, dataFileName: "../x.cub"), Throws.ArgumentException);
    Assert.That(() => Isis3File.Create(1, 1, [[1]], Isis3PixelType.Real, groups: "Object = Core\nEnd_Object"), Throws.ArgumentException);
  }
}
