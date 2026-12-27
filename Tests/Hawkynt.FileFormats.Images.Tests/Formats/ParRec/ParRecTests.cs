using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ParRec.Tests;

[TestFixture]
public sealed class ParRecTests {

  private const string _REC = "phantom_EPI_asc_CLEAR_2_1.REC";

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "ParRecFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  /// <summary>The fixtures that describe the voxels of the one REC file committed.</summary>
  private static readonly string[] _withRec = ["phantom_EPI_asc_CLEAR_2_1.PAR", "phantom_varscale.PAR", "phantom_truncated.PAR"];

  private static ParRecFile _Read(string name) => ParRecReader.FromBytes(_Bytes(name), _Bytes(_REC));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  // ------------------------------------------------------------------------------------------
  // Against nibabel
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what nibabel 5.5 reads.</summary>
  public sealed record Expected(string Name, string Version, int[] Shape, int[] Sorted, double[] DvSlope, double[] DvIntercept, double[] FpSlope, double[] FpIntercept, double[] Zooms, string Voxels) {

    public override string ToString() => this.Name;
  }

  private static double[] _Numbers(string text) => text.Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

  private static IEnumerable<Expected> _Expected(string path) => File.ReadLines(path).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1], e[2].Split(' ').Select(int.Parse).ToArray(), e[3].Split(' ').Select(int.Parse).ToArray(),
      _Numbers(e[4]), _Numbers(e[5]), _Numbers(e[6]), _Numbers(e[7]), _Numbers(e[8]), e[9]);
  });

  private static IEnumerable<Expected> _Expected() => _Expected(_Fixture("expected.tsv"));

  /// <summary>Files this package writes; nibabel has read each.</summary>
  private static readonly Dictionary<string, Func<ParRecFile>> _written = new() {
    ["written-gray8.PAR"] = static () => ParRecFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.PAR"] = static () => ParRecFile.FromRawImage(_Picture(5, 3, PixelFormat.Gray16, 2, static i => (byte)(i * 11))),
    ["written-floats.PAR"] = static () => ParRecFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
  };

  private static IEnumerable<TestCaseData> Headers() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenFiles() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _CompareHeader(ParRecFile file, Expected expected) {
    Assert.That(file.Version, Is.EqualTo(expected.Version), expected.Name);
    var sorted = file.SortedSliceIndices;
    Assert.That(sorted, Is.EqualTo(expected.Sorted), expected.Name);
    var slices = file.Slices.Select(static s => s.SliceNumber).Distinct().Count();
    var volumes = sorted.Count / slices;
    int[] shape = volumes > 1 ? [file.Slices[0].Width, file.Slices[0].Height, slices, volumes] : [file.Slices[0].Width, file.Slices[0].Height, slices];
    Assert.That(shape, Is.EqualTo(expected.Shape), expected.Name);
    Assert.That(sorted.Select(i => file.Slices[i].RescaleSlope), Is.EqualTo(expected.DvSlope), expected.Name);
    Assert.That(sorted.Select(i => file.Slices[i].RescaleIntercept), Is.EqualTo(expected.DvIntercept), expected.Name);
    Assert.That(sorted.Select(i => 1 / file.Slices[i].ScaleSlope), Is.EqualTo(expected.FpSlope), expected.Name);
    Assert.That(sorted.Select(i => file.Slices[i].RescaleIntercept / (file.Slices[i].RescaleSlope * file.Slices[i].ScaleSlope)), Is.EqualTo(expected.FpIntercept), expected.Name);
    Assert.That(new[] { file.Slices[0].PixelSpacing.X, file.Slices[0].PixelSpacing.Y }, Is.EqualTo(expected.Zooms.Take(2)), expected.Name);
  }

  private static void _CompareVoxels(ParRecFile file, Expected expected) {
    var bytes = new MemoryStream();
    var number = new byte[8];
    foreach (var slice in file.SortedSliceIndices) {
      var s = file.Slices[slice];
      for (var y = 0; y < s.Height; ++y)
        for (var x = 0; x < s.Width; ++x) {
          BinaryPrimitives.WriteDoubleLittleEndian(number, file[slice, x, y]);
          bytes.Write(number);
        }
    }

    Assert.That(Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant(), Is.EqualTo(expected.Voxels), expected.Name);
  }

  [TestCaseSource(nameof(Headers))]
  [Category("Unit")]
  public void EveryHeader_AgreesWithNibabel(Expected expected) {
    var par = _Bytes(expected.Name);
    var file = _withRec.Contains(expected.Name) ? _Read(expected.Name) : ParRecReader.FromBytes(par, new byte[1 << 22]);
    _CompareHeader(file, expected);
    if (expected.Voxels != "-")
      _CompareVoxels(file, expected);

    // Written again, the PAR file is the same bytes.
    Assert.That(ParRecWriter.ToBytes(file), Is.EqualTo(par), expected.Name);
  }

  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatNibabelRead(string name) {
    var file = _written[name]();
    var update = Environment.GetEnvironmentVariable("UPDATE_PARREC_FILES");
    var folder = update is { Length: > 0 } ? new DirectoryInfo(update) : Directory.CreateTempSubdirectory("parrec");
    try {
      var target = new FileInfo(Path.Combine(folder.FullName, name));
      File.WriteAllBytes(target.FullName, ParRecWriter.ToBytes(file));
      ParRecWriter.WriteCompanions(file, target);
      if (update is { Length: > 0 })
        Assert.Ignore($"Wrote {name} for capture_oracle.py.");

      var back = ParRecReader.FromFile(target);
      var expected = _Expected().Single(e => e.Name == name);
      _CompareHeader(back, expected);
      _CompareVoxels(back, expected);
    } finally {
      if (update is not { Length: > 0 })
        folder.Delete(true);
    }
  }

  // ------------------------------------------------------------------------------------------
  // What the files say
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheGeneralInformation_IsKept() {
    var file = _Read("phantom_EPI_asc_CLEAR_2_1.PAR");
    Assert.That(file.General("Protocol name"), Is.EqualTo("EPI_asc CLEAR"));
    Assert.That(file.General("max. NUMBER of dynamics"), Is.EqualTo("3"));
    Assert.That(file.GeneralInformation, Has.Count.EqualTo(35));
    Assert.That(file.Slices[0].PixelSpacing, Is.EqualTo((3.75, 3.75)));
    Assert.That((file.Slices[0].SliceThickness, file.Slices[0].SliceGap, file.Slices[0].SliceOrientation), Is.EqualTo((6.0, 2.0, 1)));
  }

  [Test]
  [Category("Unit")]
  public void TheThreeScalings_FollowThePixelValuesNote() {
    var file = _Read("phantom_varscale.PAR");
    var s = file.Slices[4];
    var pv = file[4, 10, 20];
    Assert.That(file.ValueAt(4, 10, 20, ParRecScaling.None), Is.EqualTo(pv));
    Assert.That(file.ValueAt(4, 10, 20), Is.EqualTo(pv * s.RescaleSlope + s.RescaleIntercept));
    Assert.That(file.ValueAt(4, 10, 20, ParRecScaling.FloatingPoint), Is.EqualTo((pv * s.RescaleSlope + s.RescaleIntercept) / (s.RescaleSlope * s.ScaleSlope)).Within(1e-9));
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedFile_LosesItsIncompleteVolume() {
    var file = _Read("phantom_truncated.PAR");
    Assert.That(file.Slices.Count, Is.GreaterThan(file.SortedSliceIndices.Count).Or.EqualTo(file.SortedSliceIndices.Count));
    Assert.That(ParRecFile.ImageCount(file), Is.EqualTo(file.SortedSliceIndices.Count));
  }

  [Test]
  [Category("Unit")]
  public void TheRecFile_IsFoundBesideThePar_InEitherCase() {
    var folder = Directory.CreateTempSubdirectory("parrec");
    try {
      File.WriteAllBytes(Path.Combine(folder.FullName, "scan.par"), _Bytes("phantom_EPI_asc_CLEAR_2_1.PAR"));
      File.WriteAllBytes(Path.Combine(folder.FullName, "scan.REC"), _Bytes(_REC));
      var file = ParRecReader.FromFile(new(Path.Combine(folder.FullName, "scan.par")));
      Assert.That(file.Data.Length, Is.EqualTo(_Bytes(_REC).Length));
      Assert.That(FormatRegistry.DetectFromFile(new(Path.Combine(folder.FullName, "scan.par"))), Is.EqualTo(ImageFormat.ParRec));

      File.Delete(Path.Combine(folder.FullName, "scan.REC"));
      Assert.That(() => ParRecReader.FromFile(new(Path.Combine(folder.FullName, "scan.par"))), Throws.TypeOf<InvalidDataException>().With.Message.Contains("scan.rec"));
      Assert.That(() => ParRecReader.FromSpan(_Bytes("phantom_varscale.PAR")), Throws.TypeOf<InvalidDataException>().With.Message.Contains("REC"));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void TheRecIndex_PlacesTheSlices() {
    // Two slices whose lines name the REC slices the other way round.
    var file = ParRecFile.FromRawImage(_Picture(2, 1, PixelFormat.Gray8, 1, static i => (byte)(i + 1)));
    var second = (string[])file.Slices[0].Values.Clone();
    var first = (string[])file.Slices[0].Values.Clone();
    first[6] = "1";
    second[0] = "1";
    second[2] = "2";
    second[6] = "0";
    var swapped = new ParRecFile { Version = file.Version, HeaderLines = file.HeaderLines, TrailerLines = file.TrailerLines, Slices = [new(first), new(second)], Data = [10, 11, 20, 21] };
    Assert.That((swapped[0, 0, 0], swapped[1, 1, 0]), Is.EqualTo((20.0, 11.0)));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void EverySlice_IsAPicture_ShowingDisplayValues() {
    var file = _Read("phantom_EPI_asc_CLEAR_2_1.PAR");
    Assert.That(ParRecFile.ImageCount(file), Is.EqualTo(27));
    var picture = ParRecFile.ToRawImage(file, 26);
    Assert.That((picture.Width, picture.Height, picture.Format), Is.EqualTo((64, 64, PixelFormat.Gray16)));
    Assert.That(picture.Metadata!.TextEntries.Select(static e => e.Keyword), Does.Contain("PARREC.Lowest"));
  }

  [Test]
  [Category("Unit")]
  public void ASlice_SurvivesBeingAPng() {
    var file = _Read("phantom_varscale.PAR");
    var slice = file.SortedSliceIndices[3];
    var picture = ParRecFile.ToRawImage(file, 3);
    var again = ParRecFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(picture, ImageFormat.Png)!)!);
    var all = file.SortedSliceIndices.SelectMany(i => Enumerable.Range(0, 64 * 64).Select(p => file.ValueAt(i, p % 64, p / 64))).ToArray();
    var step = (all.Max() - all.Min()) / 65535;
    for (var p = 0; p < 64 * 64; ++p)
      Assert.That(again.ValueAt(0, p % 64, p / 64), Is.EqualTo(file.ValueAt(slice, p % 64, p / 64)).Within(step));
  }

  [TestCase(1, PixelFormat.Gray8, 1)]
  [TestCase(7, PixelFormat.Gray8, 1)]
  [TestCase(3, PixelFormat.Gray16, 2)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWent(int size, PixelFormat format, int bytes) {
    var picture = _Picture(size, size + 1, format, bytes, static i => (byte)(i * 37 + 1));
    var file = ParRecFile.FromRawImage(picture);
    var back = ParRecReader.FromBytes(ParRecWriter.ToBytes(file), file.Data);
    Assert.That(ParRecFile.ToRawImage(back).PixelData, Is.EqualTo(picture.PixelData));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Edited(Func<string, string> edit) => Encoding.Latin1.GetBytes(edit(Encoding.Latin1.GetString(_Bytes("phantom_EPI_asc_CLEAR_2_1.PAR"))));

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> par, int rec = 221184) => new TestCaseData(par, rec).SetName($"{{m}}({name})");

    yield return Case("empty", static () => []);
    yield return Case("no description line", static () => _Edited(static t => t[10..]));
    yield return Case("no version", static () => _Edited(static t => t.Replace("image export tool", "image tool")));
    yield return Case("version 3", static () => _Edited(static t => t.Replace("V4.2", "V3")));
    yield return Case("a broken general line", static () => _Edited(static t => t.Replace(".    Patient name                       :   phantom", ".    Patient name")));
    yield return Case("no image lines", static () => _Edited(static t => t[..t.IndexOf("  1   1    1  1 0 2", StringComparison.Ordinal)]));
    yield return Case("a short image line", static () => _Edited(static t => {
      var start = t.IndexOf("  1   1    1  1 0 2", StringComparison.Ordinal);
      var end = t.IndexOf("\r\n", start, StringComparison.Ordinal);
      return t[..(start + 60)] + t[end..];
    }));
    yield return Case("letters in an image line", static () => _Edited(static t => t.Replace("  1   1    1  1 0 2     0  16", "  x   1    1  1 0 2     0  16")));
    yield return Case("bits of 12", static () => _Edited(static t => t.Replace("  1   1    1  1 0 2     0  16", "  1   1    1  1 0 2     0  12")));
    yield return Case("a slice number above the most", static () => _Edited(static t => t.Replace("  1   1    1  1 0 2     0  16", " 10   1    1  1 0 2     0  16")));
    yield return Case("no most slices", static () => _Edited(static t => t.Replace(".    Max. number of slices/locations    :   9\r\n", "")));
    yield return Case("a REC too short", static () => _Bytes("phantom_EPI_asc_CLEAR_2_1.PAR"), 1000);
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> par, int rec)
    => Assert.That(() => ParRecReader.FromBytes(par(), new byte[rec]), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    var good = ParRecFile.FromRawImage(_Picture(2, 2, PixelFormat.Gray8, 1, static i => (byte)i));
    static void Refuses(ParRecFile file) => Assert.That(() => ParRecWriter.ToBytes(file), Throws.ArgumentException);
    ParRecFile With(Action<string[]>? edit = null, string? version = null, byte[]? data = null, IReadOnlyList<string>? header = null) {
      var values = (string[])good.Slices[0].Values.Clone();
      edit?.Invoke(values);
      return new() { Version = version ?? good.Version, HeaderLines = header ?? good.HeaderLines, TrailerLines = good.TrailerLines, Slices = [new(values)], Data = data ?? good.Data };
    }

    Assert.That(() => ParRecWriter.ToBytes(With()), Throws.Nothing);
    Refuses(With(version: "V3"));
    Refuses(With(data: [1, 2]));
    Refuses(With(static v => v[7] = "12"));
    Refuses(With(static v => v[3] = "two words"));
    Refuses(With(header: ["# nothing"]));
    Refuses(new() { HeaderLines = good.HeaderLines });
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderReader_ReadsThePar() {
    var info = ParRecFile.ReadImageInfo(_Bytes("phantom_EPI_asc_CLEAR_2_1.PAR"));
    Assert.That(info, Is.EqualTo(new ImageInfo(64, 64, 16, "Grayscale", "None", 27)));
    Assert.That(ParRecFile.ReadImageInfo(_Bytes("phantom_EPI_asc_CLEAR_2_1.PAR").AsSpan(0, 200)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderThisName_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("parrec");
    try {
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var file = new FileInfo(Path.Combine(folder.FullName, format + ".par"));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(_Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5)), format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        Assert.That(() => ParRecReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
      }
    } finally {
      folder.Delete(true);
    }
  }
}
