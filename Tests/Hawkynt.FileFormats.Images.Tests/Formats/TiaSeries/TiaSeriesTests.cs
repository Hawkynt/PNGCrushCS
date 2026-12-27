using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TiaSeries.Tests;

[TestFixture]
public sealed class TiaSeriesTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TiaSeriesFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static TiaSeriesFile _Read(string name) => TiaSeriesReader.FromFile(new(_Fixture(name)));

  /// <summary>One line of expected.tsv.</summary>
  public sealed record Expected(string Name, int Version, string Kind, int Valid, int Total, int Width, int Height, int DataType, string Samples, string Readers) {
    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], Convert.ToInt32(e[1], 16), e[2], int.Parse(e[3]), int.Parse(e[4]), int.Parse(e[5]), int.Parse(e[6]), int.Parse(e[7]), e[8], e[9]);
  });

  private static IEnumerable<TestCaseData> Files() => _Expected().Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static string? _PathOf(string name)
    => new[] { _Fixture(name), Path.Combine(Environment.GetEnvironmentVariable("MEDICAL_CORPUS") ?? "", name) }.FirstOrDefault(File.Exists);

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EveryElement_AgreesWithNcempyAndRosettaSciIO(Expected expected) {
    if (_PathOf(expected.Name) is not { } path) {
      Assert.Ignore($"MEDICAL_CORPUS does not point at a folder with {expected.Name}.");
      return;
    }

    var file = TiaSeriesReader.FromFile(new(path));
    Assert.That(expected.Readers.Split(',').Count(static r => r != "generator"), Is.GreaterThan(0));
    var first = file.Elements[0];
    Assert.That((file.Version, file.Kind == TiaElementKind.Image ? "2d" : "1d", file.Elements.Count, file.TotalElements, first.Width, first.Height, (int)first.DataType),
      Is.EqualTo((expected.Version, expected.Kind, expected.Valid, expected.Total, expected.Width, expected.Height, expected.DataType)));
    Assert.That(Convert.ToHexString(SHA256.HashData(file.Elements.SelectMany(static e => e.Samples).ToArray())).ToLowerInvariant(), Is.EqualTo(expected.Samples));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.TiaSeries));
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.TiaSeries));
    Assert.That(TiaSeriesFile.ImageCount(file), Is.EqualTo(expected.Valid));
  }

  [Test]
  [Category("Unit")]
  public void TheScanAndTheTags_AreRead() {
    var line = _Read("spectra-line_1.ser");
    Assert.That(line.Dimensions.Single(), Is.EqualTo(new TiaDimension(5, new(0.5, 2.5e-9, 0), "Position", "m")));
    Assert.That(line.TagKind, Is.EqualTo(TiaTagKind.TimeAndPosition));
    Assert.That(line.Elements[3].Tag, Is.EqualTo(new TiaTag(1766800003, 3 * 1e-9, -3 * 2e-9)));
    Assert.That(line.Elements[0].CalibrationX, Is.EqualTo(new TiaCalibration(100, 10, 0)));
    Assert.That(line.Elements[0].CalibrationY, Is.Null);

    var cube = _Read("spectrum-image_1.ser");
    Assert.That(cube.Dimensions.Select(static d => (d.Size, d.Description)), Is.EqualTo(new[] { (3, "Y"), (2, "X") }));

    var images = _Read("images-210_1.ser");
    Assert.That(images.Elements[2].Tag, Is.EqualTo(new TiaTag(1766800002, null, null)));
    Assert.That(images.Elements[0].CalibrationY, Is.EqualTo(new TiaCalibration(2, 0.5, 0)));
  }

  [Test]
  [Category("Unit")]
  public void TheEmiBesideTheSeries_IsKeptAsText() {
    Assert.That(_Read("images-210_1.ser").EmiObjectInfo, Does.StartWith("<ObjectInfo>").And.Contain("<AcceleratingVoltage>300000<").And.EndWith("</ObjectInfo>"));
    Assert.That(_Read("images-220_1.ser").EmiObjectInfo, Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void AnImage_IsDrawnTopRowFirst_TheFileStoresItBottomFirst() {
    var file = _Read("uint8-image_1.ser");
    var page = TiaSeriesFile.ToRawImage(file);
    var element = file.Elements[0];
    Assert.That((page.Width, page.Height, page.Format), Is.EqualTo((5, 4, PixelFormat.Gray8)));
    Assert.That(page.PixelData[..5], Is.EqualTo(element.Samples[15..]));
    Assert.That(page.PixelData[15..], Is.EqualTo(element.Samples[..5]));
  }

  [Test]
  [Category("Unit")]
  public void ASpectrum_IsOneRowHigh() {
    var page = TiaSeriesFile.ToRawImage(_Read("spectra-line_1.ser"), 4);
    Assert.That((page.Width, page.Height), Is.EqualTo((64, 1)));
  }

  [TestCase("uint16-image_1.ser", PixelFormat.Gray16, false)]
  [TestCase("images-210_1.ser", PixelFormat.Gray16, true)]
  [TestCase("int8-image_1.ser", PixelFormat.Gray16, true)]
  [TestCase("complex-image_1.ser", PixelFormat.Gray16, true)]
  [Category("Unit")]
  public void CountsAreShownAsTheyAre_OtherNumbersSpread(string name, PixelFormat format, bool spread) {
    var page = TiaSeriesFile.ToRawImage(_Read(name));
    Assert.That(page.Format, Is.EqualTo(format));
    Assert.That(page.Metadata?.TextEntries?.Any(static e => e.Keyword == "TIA.Lowest") ?? false, Is.EqualTo(spread));
  }

  [Test]
  [Category("Unit")]
  public void AnAbortedSeries_HasTheElementsWritten() {
    var file = _Read("aborted_1.ser");
    Assert.That((file.TotalElements, file.Elements.Count), Is.EqualTo((4, 2)));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals, header and detection
  // ------------------------------------------------------------------------------------------

  private static byte[] _Changed(string name, Action<byte[]> change) {
    var data = _Bytes(name);
    change(data);
    return data;
  }

  private static IEnumerable<TestCaseData> Broken() {
    TestCaseData Case(string label, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({label})");
    yield return Case("cut in the header", static () => _Bytes("images-210_1.ser")[..20]);
    yield return Case("cut in the dimensions", static () => _Bytes("images-210_1.ser")[..40]);
    yield return Case("cut in the samples", static () => _Bytes("images-220_1.ser")[..^200]);
    yield return Case("version 0x0230", static () => _Changed("images-210_1.ser", static d => d[4] = 0x30));
    yield return Case("unknown element kind", static () => _Changed("images-210_1.ser", static d => d[6] = 0x21));
    yield return Case("unknown tag kind", static () => _Changed("images-210_1.ser", static d => d[10] = 0x53));
    yield return Case("more valid than total", static () => _Changed("images-210_1.ser", static d => d[18] = 9));
    yield return Case("a billion elements", static () => _Changed("images-210_1.ser", static d => { BitConverter.GetBytes(1 << 30).CopyTo(d, 14); BitConverter.GetBytes(1 << 30).CopyTo(d, 18); }));
    yield return Case("offset array past the end", static () => _Changed("images-210_1.ser", static d => BitConverter.GetBytes(1 << 28).CopyTo(d, 22)));
    yield return Case("a dimension name longer than the file", static () => _Changed("images-210_1.ser", static d => BitConverter.GetBytes(1 << 28).CopyTo(d, 54)));
    yield return Case("big-endian", static () => _Changed("images-210_1.ser", static d => d[0] = d[1] = 0x4D));
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => TiaSeriesReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void AnElementOffsetOutsideTheFile_IsRefused() {
    var data = _Bytes("images-210_1.ser");
    var offsetArray = BitConverter.ToInt32(data, 22);
    BitConverter.GetBytes(data.Length - 10).CopyTo(data, offsetArray + 4);
    Assert.That(() => TiaSeriesReader.FromBytes(data), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode() {
    var data = _Bytes("images-210_1.ser");
    Assert.That(TiaSeriesFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(9, 6, 16, "Grayscale", "None", 3)));
    Assert.That(TiaSeriesFile.ReadImageInfo(_Bytes("uint8-image_1.ser")), Is.EqualTo(new ImageInfo(5, 4, 8, "Grayscale", "None", 1)));
    Assert.That(TiaSeriesFile.ReadImageInfo(data.AsSpan(0, 10)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderThisName_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("ser");
    try {
      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)i).ToArray() };
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var file = new FileInfo(Path.Combine(folder.FullName, format + "_1.ser"));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        Assert.That(() => TiaSeriesReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
      }
    } finally {
      folder.Delete(true);
    }
  }
}
