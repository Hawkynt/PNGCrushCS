using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Vista.Tests;

[TestFixture]
public sealed class VistaTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "VistaFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static VistaFile _Read(string name) => VistaReader.FromBytes(_Bytes(name));

  private static string _Digest(IEnumerable<double> values) => Convert.ToHexString(SHA256.HashData(values.SelectMany(BitConverter.GetBytes).ToArray())).ToLowerInvariant();

  private static RawImage _Picture(PixelFormat format, int bytesPerPixel, int width = 7, int height = 5) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(static i => (byte)(i * 37 + 11)).ToArray(),
  };

  // ------------------------------------------------------------------------------------------
  // Against what the files hold by construction
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> SpecRows()
    => File.ReadLines(_Fixture("spec-expected.tsv")).Select(static l => l.Split('\t'))
      .Select(static e => new TestCaseData(e[0], int.Parse(e[1]), e[2], int.Parse(e[3]), int.Parse(e[4]), int.Parse(e[5]), e[6]).SetName($"{{m}}({e[0]},{e[1]})"));

  [TestCaseSource(nameof(SpecRows))]
  [Category("Unit")]
  public void EverySample_IsWhatWasLaidOut(string name, int index, string repn, int bands, int rows, int columns, string digest) {
    var file = _Read(name);
    VistaImage image;
    if (index < 0) {
      // The image nested in Lipsia's geometry list.
      var geoinfo = (VistaList)file.Attributes.Single(static a => a.Name == "geoinfo").Value;
      image = VistaImage.Of((VistaObject)geoinfo.Attributes.Single(static a => a.Name == "sform").Value);
    } else
      image = file.Images[index];

    Assert.That((VistaRepresentations.Name(image.Representation), image.Bands, image.Rows, image.Columns), Is.EqualTo((repn, bands, rows, columns)));
    Assert.That(_Digest(image.Values()), Is.EqualTo(digest));
  }

  [TestCase("all.v")]
  [TestCase("rgb.v")]
  [TestCase("one.v")]
  [Category("Unit")]
  public void WhatVistaWrote_IsWrittenBackByteForByte(string name) => Assert.That(VistaWriter.ToBytes(_Read(name)), Is.EqualTo(_Bytes(name)));

  [Test]
  [Category("Unit")]
  public void TheTree_IsKeptWhole() {
    var file = _Read("all.v");
    Assert.That(file.Attributes.Select(static a => a.Name), Is.EqualTo(new[] { "history", "geoinfo", "ubyte", "mask", "sbyte", "short", "unsigned", "long", "float", "double", "edges" }));
    var history = (VistaList)file.Attributes[0].Value;
    Assert.That(((VistaText)history.Attributes[1].Value).Text, Is.EqualTo("two\nlines and a \"quote\""));
    var dim = (VistaObject)((VistaList)file.Attributes[1].Value).Attributes[0].Value;
    Assert.That((dim.Type, dim.Data.Length), Is.EqualTo(("bundle", 16)));
    var ubyte = (VistaObject)file.Attributes[2].Value;
    Assert.That(ubyte["voxel"], Is.EqualTo("0.2 0.2 0.2"));
    Assert.That(VistaImage.Of(ubyte).Frames, Is.EqualTo(2));
    Assert.That(((VistaObject)file.Attributes[10].Value).Type, Is.EqualTo("edges"));
  }

  [Test]
  [Category("Unit")]
  public void EveryBandOfEveryTopLevelImage_IsAPage() {
    var file = _Read("all.v");
    // 2 ubyte + 3 bit + one each of sbyte, short, unsigned short, long, float, double; the nested sform is no page.
    Assert.That(VistaFile.ImageCount(file), Is.EqualTo(11));
    var image = VistaFile.ToRawImage(file, 1);
    Assert.That((image.Format, image.PixelData), Is.EqualTo((PixelFormat.Gray8, ((VistaObject)file.Attributes[2].Value).Data[35..70])));
    Assert.That(VistaFile.ToRawImage(file, 2).PixelData.Distinct().Order(), Is.EqualTo(new byte[] { 0, 255 }));
    Assert.That(() => VistaFile.ToRawImage(file, 11), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  [Category("Unit")]
  public void NumbersBeyondEightBits_AreSpreadOrKept() {
    var file = _Read("all.v");
    var unsigned = VistaFile.ToRawImage(file, 7);
    Assert.That(unsigned.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That((unsigned.PixelData[0] << 8) | unsigned.PixelData[1], Is.EqualTo(3), "short in 0..65535 kept as it is");
    Assert.That(unsigned.Metadata?.TextEntries?.Any(static e => e.Keyword == "Vista.Lowest"), Is.False);

    var floats = VistaFile.ToRawImage(file, 9);
    Assert.That(floats.Metadata!.TextEntries!.Single(static e => e.Keyword == "Vista.Lowest").Text, Is.EqualTo("-3.5"));
    Assert.That((floats.PixelData[0], floats.PixelData[1], floats.PixelData[^2], floats.PixelData[^1]), Is.EqualTo(((byte)0, (byte)0, (byte)255, (byte)255)));
  }

  [Test]
  [Category("Unit")]
  public void ThreeColourBands_AreOneRgbPage() {
    var file = _Read("rgb.v");
    Assert.That(VistaFile.ImageCount(file), Is.EqualTo(1));
    var image = VistaFile.ToRawImage(file);
    var data = file.Images[0].Object.Data;
    Assert.That(image.Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(image.PixelData[..3], Is.EqualTo(new[] { data[0], data[35], data[70] }));
  }

  [Test]
  [Category("Unit")]
  public void PlainFiles_AreReadAsVReadPlainDoes() {
    var file = _Read("plain.vp");
    Assert.That(file.IsPlain, Is.True);
    var image = file.Images[0];
    // -40 clamped to 0; 13.5 * 3 - 40 = 0.5 rounds to 0, 13.5 * 5 - 40 = 27.5 to 28.
    Assert.That(new[] { image.Value(0, 0, 0), image.Value(0, 0, 3), image.Value(0, 0, 5) }, Is.EqualTo(new[] { 0.0, 0, 28 }));
    Assert.That(image.Value(1, 4, 6), Is.EqualTo(255));
  }

  [TestCase("plain.vp")]
  [TestCase("plain-float.vp")]
  [Category("Unit")]
  public void PlainFiles_AreWrittenBackAsTheSameNumbers(string name) {
    var file = _Read(name);
    var again = VistaReader.FromBytes(VistaWriter.ToBytes(file));
    Assert.That(again.IsPlain, Is.True);
    Assert.That(again.Images[0].Object.Data, Is.EqualTo(file.Images[0].Object.Data));
  }

  // ------------------------------------------------------------------------------------------
  // Real data
  // ------------------------------------------------------------------------------------------

  /// <summary>The Lipsia sample files (data/*.v of github.com/lipsia-fmri/lipsia), too large to commit.</summary>
  [Test]
  [Category("Integration")]
  public void LipsiaFiles_AreReadAndWrittenBackByteForByte() {
    var folder = Environment.GetEnvironmentVariable("VISTA_CORPUS");
    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
      Assert.Inconclusive("VISTA_CORPUS names no folder of Vista files.");

    var files = Directory.GetFiles(folder!, "*.v");
    if (files.Length == 0)
      Assert.Inconclusive("VISTA_CORPUS holds no .v file.");

    foreach (var path in files) {
      var data = File.ReadAllBytes(path);
      var file = VistaReader.FromBytes(data);
      Assert.That(VistaWriter.ToBytes(file), Is.EqualTo(data), Path.GetFileName(path));
      Assert.That(VistaFile.ImageCount(file), Is.EqualTo(VistaFile.ReadImageInfo(data)!.Value.FrameCount), Path.GetFileName(path));
      _ = VistaFile.ToRawImage(file, VistaFile.ImageCount(file) - 1);
      if (Path.GetFileName(path) == "mask_Ding.v")
        Assert.That((file.Images[0].Representation, file.Images[0].Bands, file.Images[0].Rows, file.Images[0].Columns), Is.EqualTo((VistaRepresentation.Bit, 107, 114, 130)));
    }
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Pictures() {
    yield return new TestCaseData(PixelFormat.Gray8, 1, "ubyte", 1).SetName("{m}(Gray8)");
    yield return new TestCaseData(PixelFormat.Gray16, 2, "long", 1).SetName("{m}(Gray16)");
    yield return new TestCaseData(PixelFormat.Rgb24, 3, "ubyte", 3).SetName("{m}(Rgb24)");
  }

  [TestCaseSource(nameof(Pictures))]
  [Category("Unit")]
  public void APicture_IsWrittenAndReadBack(PixelFormat format, int bytes, string repn, int bands) {
    var picture = _Picture(format, bytes);
    var written = VistaWriter.ToBytes(VistaFile.FromRawImage(picture));
    var file = VistaReader.FromBytes(written);
    Assert.That((VistaRepresentations.Name(file.Images[0].Representation), file.Images[0].Bands), Is.EqualTo((repn, bands)));
    Assert.That(VistaFile.ToRawImage(file).PixelData, Is.EqualTo(picture.PixelData));
    Assert.That(FormatRegistry.DetectFromBytes(written), Is.EqualTo(ImageFormat.Vista));
  }

  [Test]
  [Category("Unit")]
  public void BlackAndWhiteAndFloats_KeepTheirKind() {
    var bilevel = new RawImage {
      Width = 9, Height = 3, Format = PixelFormat.Indexed8, PixelData = Enumerable.Range(0, 27).Select(static i => (byte)(i % 3 == 0 ? 1 : 0)).ToArray(),
      Palette = [0, 0, 0, 255, 255, 255], PaletteCount = 2,
    };
    var file = VistaReader.FromBytes(VistaWriter.ToBytes(VistaFile.FromRawImage(bilevel)));
    Assert.That(file.Images[0].Representation, Is.EqualTo(VistaRepresentation.Bit));
    Assert.That(file.Images[0].Object.Data.Length, Is.EqualTo(4));
    Assert.That(VistaFile.ToRawImage(file).PixelData, Is.EqualTo(bilevel.PixelData.Select(static b => (byte)(b * 255)).ToArray()));

    var floats = new RawImage { Width = 3, Height = 2, Format = PixelFormat.GrayF32, PixelData = new float[] { 0, 0.5f, 1, -2, 3.25f, 100 }.SelectMany(BitConverter.GetBytes).ToArray() };
    var image = VistaReader.FromBytes(VistaWriter.ToBytes(VistaFile.FromRawImage(floats))).Images[0];
    Assert.That(image.Values(), Is.EqualTo(new double[] { 0, 0.5, 1, -2, 3.25, 100 }));
  }

  [Test]
  [Category("Unit")]
  public void UnderTheirOwnName_PicturesBecomePlainFiles() {
    var folder = Directory.CreateTempSubdirectory("vista");
    try {
      var target = new FileInfo(Path.Combine(folder.FullName, "grey.vp"));
      Assert.That(FormatRegistry.Write(_Picture(PixelFormat.Gray8, 1), ImageFormat.Vista, target), Is.True);
      var written = File.ReadAllBytes(target.FullName);
      Assert.That(written.AsSpan().StartsWith("ubyte 1 5 7\n"u8), Is.True);
      Assert.That(VistaFile.ToRawImage(VistaReader.FromBytes(written)).PixelData, Is.EqualTo(_Picture(PixelFormat.Gray8, 1).PixelData));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(VistaFile file) => Assert.That(() => VistaWriter.ToBytes(file), Throws.ArgumentException);

    var image = new VistaObject("image", VistaImage.Attributes(1, 1, 2, VistaRepresentation.UByte), [1, 2]);
    Refuses(new() { Attributes = [new("bad name", new VistaText("x"))] });
    Refuses(new() { Attributes = [new("image", image with { Data = [1] })] });
    Refuses(new() { Attributes = [new("image", image with { Attributes = [.. image.Attributes, new("data", new VistaText("0"))] })] });
    Refuses(new() { IsPlain = true, Attributes = [new("image", image), new("image", image)] });
    Refuses(new() { Attributes = [new("text", new VistaText("\u20AC"))] });
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Text(string text) => System.Text.Encoding.Latin1.GetBytes(text);

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, string text) => new TestCaseData(text).SetName($"{{m}}({name})");

    yield return Case("empty", "");
    yield return Case("neither", "hello world");
    yield return Case("version 1", "V-data 1 {\n}\n\f\n");
    yield return Case("no version", "V-data {\n}\n\f\n");
    yield return Case("no list", "V-data 2 x\n\f\n");
    yield return Case("no end of list", "V-data 2 {\n\ta: b\n");
    yield return Case("no colon", "V-data 2 {\n\ta b\n}\n\f\n");
    yield return Case("no delimiter", "V-data 2 {\n}\n");
    yield return Case("open quote", "V-data 2 {\n\ta: \"b\n}\n\f\n");
    yield return Case("data without length", "V-data 2 {\n\ti: image {\n\t\tdata: 0\n\t\tnrows: 1\n\t\tncolumns: 1\n\t\trepn: ubyte\n\t}\n}\n\f\n\x01");
    yield return Case("data past the end", "V-data 2 {\n\ti: image {\n\t\tdata: 0\n\t\tlength: 2\n\t\tnrows: 1\n\t\tncolumns: 2\n\t\trepn: ubyte\n\t}\n}\n\f\n\x01");
    yield return Case("length not the size", "V-data 2 {\n\ti: image {\n\t\tdata: 0\n\t\tlength: 1\n\t\tnrows: 1\n\t\tncolumns: 2\n\t\trepn: ubyte\n\t}\n}\n\f\n\x01");
    yield return Case("no repn", "V-data 2 {\n\ti: image {\n\t\tnrows: 1\n\t\tncolumns: 1\n\t}\n}\n\f\n");
    yield return Case("unknown repn", "V-data 2 {\n\ti: image {\n\t\tnrows: 1\n\t\tncolumns: 1\n\t\trepn: complex\n\t}\n}\n\f\n");
    yield return Case("no rows", "V-data 2 {\n\ti: image {\n\t\tnrows: 0\n\t\tncolumns: 1\n\t\trepn: ubyte\n\t}\n}\n\f\n");
    yield return Case("inconsistent nbands", "V-data 2 {\n\ti: image {\n\t\tnbands: 3\n\t\tnframes: 2\n\t\tnrows: 1\n\t\tncolumns: 1\n\t\trepn: ubyte\n\t}\n}\n\f\n");
    yield return Case("too large", "V-data 2 {\n\ti: image {\n\t\tnbands: 65536\n\t\tnrows: 65536\n\t\tncolumns: 65536\n\t\trepn: double\n\t}\n}\n\f\n");
    yield return Case("blocks out of order", "V-data 2 {\n\ta: bundle {\n\t\tdata: 1\n\t\tlength: 1\n\t}\n\tb: bundle {\n\t\tdata: 0\n\t\tlength: 1\n\t}\n}\n\f\n\x01\x02");
    yield return Case("nested too deep", "V-data 2 " + string.Concat(Enumerable.Repeat("{\na: ", 100)) + "b");
    yield return Case("plain with a bad size", "ubyte 1 x 1\n0");
    yield return Case("plain cut short", "ubyte 1 2 2\n0 1 2");
    yield return Case("plain too long", "ubyte 1 1 1\n0 1");
    yield return Case("plain with a bad number", "short 1 1 1\nmany");
    yield return Case("plain far too large", "ubyte 1 65536 65536\n0");
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(string text)
    => Assert.That(() => VistaReader.FromBytes(_Text(text)), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [TestCase("all.v", 7, 5, 8, "Grayscale", 11)]
  [TestCase("rgb.v", 7, 5, 24, "RGB", 1)]
  [TestCase("plain-float.vp", 7, 5, 16, "Grayscale", 1)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int width, int height, int bits, string mode, int pages) {
    var data = _Bytes(name);
    Assert.That(VistaFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(width, height, bits, mode, "None", pages)));
    Assert.That(VistaFile.ImageCount(VistaReader.FromBytes(data)), Is.EqualTo(pages));
    Assert.That(VistaFile.ReadImageInfo(data.AsSpan(0, 12)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void VistaAndVips_ShareDotVWithoutMixingUp() {
    var folder = Directory.CreateTempSubdirectory("vista");
    try {
      var vista = new FileInfo(Path.Combine(folder.FullName, "all.v"));
      File.WriteAllBytes(vista.FullName, _Bytes("all.v"));
      Assert.That(FormatRegistry.DetectFromFile(vista), Is.EqualTo(ImageFormat.Vista));

      var vips = new FileInfo(Path.Combine(folder.FullName, "vips.v"));
      File.WriteAllBytes(vips.FullName, FormatRegistry.Write(_Picture(PixelFormat.Rgb24, 3), ImageFormat.Vips)!);
      Assert.That(FormatRegistry.DetectFromFile(vips), Is.EqualTo(ImageFormat.Vips));
      Assert.That(() => VistaReader.FromFile(vips), Throws.TypeOf<InvalidDataException>());

      var plain = new FileInfo(Path.Combine(folder.FullName, "plain.vp"));
      File.WriteAllBytes(plain.FullName, _Bytes("plain.vp"));
      Assert.That(FormatRegistry.DetectFromFile(plain), Is.EqualTo(ImageFormat.Vista));
    } finally {
      folder.Delete(true);
    }
  }
}
