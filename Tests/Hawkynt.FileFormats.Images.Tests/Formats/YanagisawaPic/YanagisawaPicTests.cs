using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.YanagisawaPic.Tests;

[TestFixture]
public sealed class YanagisawaPicTests {

  internal static string Folder => Path.Combine(AppContext.BaseDirectory, "YanagisawaPicFixtures");

  internal static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

  internal static IEnumerable<string> FixtureNames() => Directory.GetFiles(Folder, "*.pic").Select(static f => Path.GetFileName(f)).Order(StringComparer.Ordinal);

  /// <summary>What another tool makes of a file; see Fixtures/README.txt.</summary>
  public sealed record Expected(string Name, int Width, int Height, string Kind, string Hash) {
    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Table(string name) => File.ReadLines(Path.Combine(Folder, name))
    .Select(static line => line.Split('\t'))
    .Select(static f => new Expected(f[0], int.Parse(f[2]), int.Parse(f[3]), f[4], f[5]));

  private static IEnumerable<Expected> _Oracles() => _Table("oracles.tsv");
  private static IEnumerable<Expected> _Samples() => _Table("samples.tsv");

  private static void _AssertShows(YanagisawaPicFile file, Expected expected) {
    var picture = YanagisawaPicFile.ToRawImage(file);
    Assert.That((picture.Width, picture.Height), Is.EqualTo((expected.Width, expected.Height)));
    var shown = expected.Kind == "rgb" ? picture.ToRgb24() : [.. file.ColorCodes.SelectMany(static code => new[] { (byte)(code >> 8), (byte)code })];
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(shown)), Is.EqualTo(expected.Hash));
  }

  /// <summary>Everything a file says, as text.</summary>
  private static string _Describe(YanagisawaPicFile file) => string.Join('\n',
    $"{file.Model} {file.Mode} {file.Depth} {file.Width}x{file.Height} {file.X},{file.Y} {file.HorizontalAspect}:{file.VerticalAspect} {file.PaletteBits}",
    Convert.ToHexString(file.Comment), Convert.ToHexString(file.Dummy), string.Join(' ', file.Palette), string.Join(' ', file.ColorCodes));

  // ------------------------------------------------------------------------------------------
  // Against RECOIL, xv and wuimg
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(_Oracles))]
  [Category("Unit")]
  public void EveryKind_ShowsWhatTheOracleSays(Expected expected) => _AssertShows(YanagisawaPicReader.FromBytes(Bytes(expected.Name)), expected);

  [Test]
  [Category("Unit")]
  public void EveryFixture_HasAnAnswerOfAnOracle()
    => Assert.That(_Oracles().Select(static e => e.Name).Order(StringComparer.Ordinal), Is.EqualTo(FixtureNames()));

  [TestCaseSource(nameof(_Samples))]
  [Category("Integration")]
  public void ARealFile_ShowsWhatRecoilDoes_AlsoWhenWrittenAgain(Expected expected) {
    var folder = Environment.GetEnvironmentVariable("PIC_SAMPLES");
    if (string.IsNullOrEmpty(folder))
      Assert.Ignore("PIC_SAMPLES does not name the folder with the real files; see Fixtures/README.txt.");

    var file = YanagisawaPicReader.FromFile(new(Path.Combine(folder, expected.Name)));
    _AssertShows(file, expected);
    var again = YanagisawaPicReader.FromBytes(YanagisawaPicWriter.ToBytes(file));
    Assert.That(_Describe(again), Is.EqualTo(_Describe(file)));
  }

  // ------------------------------------------------------------------------------------------
  // The header
  // ------------------------------------------------------------------------------------------

  [TestCase("x68000-4.pic", YanagisawaPicModel.X68000, 0, 4, 1)]
  [TestCase("x68000-15.pic", YanagisawaPicModel.X68000, 0, 15, 4 / 3d)]
  [TestCase("pc88va-8.pic", YanagisawaPicModel.Pc88Va, 0, 8, 1)]
  [TestCase("pc88va-16.pic", YanagisawaPicModel.Pc88Va, 1, 16, 0.5)]
  [TestCase("fmtowns-0.pic", YanagisawaPicModel.FmTowns, 0, 15, 1)]
  [TestCase("macintosh-15.pic", YanagisawaPicModel.Macintosh, 0, 15, 1)]
  [TestCase("generic-1-15.pic", YanagisawaPicModel.Generic, 1, 15, 4 / 3d)]
  [TestCase("generic-8.pic", YanagisawaPicModel.Generic, 15, 8, 13 / 9d)]
  [Category("Unit")]
  public void TheHeader_NamesComputerAndShapeOfThePixels(string name, YanagisawaPicModel model, int mode, int depth, double aspect) {
    var file = YanagisawaPicReader.FromBytes(Bytes(name));
    Assert.That((file.Model, file.Mode, file.Depth), Is.EqualTo((model, mode, depth)));
    Assert.That(file.PixelAspectRatio, Is.EqualTo(aspect).Within(1e-9));
  }

  [Test]
  [Category("Unit")]
  public void PositionCommentAndDummy_AreRead() {
    var generic = YanagisawaPicReader.FromBytes(Bytes("generic-8.pic"));
    var x68000 = YanagisawaPicReader.FromBytes(Bytes("x68000-15.pic"));
    Assert.Multiple(() => {
      Assert.That((generic.X, generic.Y), Is.EqualTo(((short)16, (short)32)));
      Assert.That(x68000.Dummy, Is.EqualTo("+0001"u8.ToArray()));
      Assert.That(YanagisawaPicFile.ToRawImage(x68000).Metadata!.TextEntries.Single(), Is.EqualTo(new TextMetadataEntry("Comment", "絵")));
      Assert.That(YanagisawaPicFile.ToRawImage(generic).Metadata, Is.Null);
    });
  }

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void TheHeaderAlone_TellsWhatTheWholeFileHolds(string name) {
    var data = Bytes(name);
    var file = YanagisawaPicReader.FromBytes(data);
    var picture = YanagisawaPicFile.ToRawImage(file);
    var info = YanagisawaPicFile.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height, info.BitsPerPixel, info.ColorMode, info.FrameCount),
      Is.EqualTo((picture.Width, picture.Height, file.IsPaired ? 8 : file.Depth, file.HasPalette ? "Indexed" : "RGB", 1)));

    for (var length = 0; length < Math.Min(data.Length, 64); ++length)
      Assert.That(YanagisawaPicFile.ReadImageInfo(data.AsSpan(0, length)), Is.Null.Or.EqualTo(info), $"{length} bytes");
  }

  // ------------------------------------------------------------------------------------------
  // Written again
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void AFileWrittenAgain_IsTheSame_ButForTheBytesBehindIt(string name) {
    var data = Bytes(name);
    var file = YanagisawaPicReader.FromBytes(data);
    var written = YanagisawaPicWriter.ToBytes(file);
    Assert.That(_Describe(YanagisawaPicReader.FromBytes(written)), Is.EqualTo(_Describe(file)));

    // xv ends with one or two bytes more or less than the others.
    Assert.That(written[..(data.Length - 1)], Is.EqualTo(data[..^1]));
  }

  private static RawImage _Picture(int width, int height, Func<int, int, int> color) {
    var pixels = new byte[3 * width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var (rgb, at) = (color(x, y), 3 * (y * width + x));
        (pixels[at], pixels[at + 1], pixels[at + 2]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static RawImage _Noise(int width, int height) {
    var random = new Random(width * 65537 + height);
    return _Picture(width, height, (_, _) => random.Next(1 << 24));
  }

  private static void _AssertLooksLike(RawImage actual, RawImage expected, string message = "")
    => Assert.That(actual.ToRgb24().AsSpan().SequenceEqual(expected.ToRgb24()), message);

  private static RawImage _WriteAndRead(YanagisawaPicFile file) => YanagisawaPicFile.ToRawImage(YanagisawaPicReader.FromBytes(YanagisawaPicWriter.ToBytes(file)));

  [TestCase(YanagisawaPicModel.X68000, 8, 0)]
  [TestCase(YanagisawaPicModel.X68000, 15, 0)]
  [TestCase(YanagisawaPicModel.X68000, 16, 0)]
  [TestCase(YanagisawaPicModel.Pc88Va, 8, 0)]
  [TestCase(YanagisawaPicModel.Pc88Va, 12, 1)]
  [TestCase(YanagisawaPicModel.Pc88Va, 16, 1)]
  [TestCase(YanagisawaPicModel.Pc88Va, 16, 2)]
  [TestCase(YanagisawaPicModel.FmTowns, 15, 0)]
  [TestCase(YanagisawaPicModel.FmTowns, 15, 5)]
  [TestCase(YanagisawaPicModel.FmTowns, 15, 12)]
  [TestCase(YanagisawaPicModel.Macintosh, 15, 0)]
  [TestCase(YanagisawaPicModel.Generic, 4, 0)]
  [TestCase(YanagisawaPicModel.Generic, 8, 15)]
  [TestCase(YanagisawaPicModel.Generic, 12, 0)]
  [TestCase(YanagisawaPicModel.Generic, 15, 1)]
  [TestCase(YanagisawaPicModel.Generic, 15, 0)]
  [TestCase(YanagisawaPicModel.Generic, 16, 0)]
  [TestCase(YanagisawaPicModel.Generic, 24, 0)]
  [Category("Unit")]
  public void ColoursTheComputerHas_ComeBackAsTheyWere(YanagisawaPicModel model, int depth, int mode) {
    foreach (var (width, height) in new[] { (1, 2), (3, 8), (2, 600), (97, 62) }) {
      // Given a picture in colours of that computer.
      var once = _WriteAndRead(YanagisawaPicFile.FromRawImage(_Noise(width, height), model, depth, mode));
      Assert.That((once.Width, once.Height), Is.EqualTo((width, height)));

      // When it is written, then nothing changes.
      var twice = _WriteAndRead(YanagisawaPicFile.FromRawImage(once, model, depth, mode));
      _AssertLooksLike(twice, once, $"{width}x{height}");
    }
  }

  [Test]
  [Category("Unit")]
  public void TwentyFourBits_LoseNothing() {
    var picture = _Noise(131, 77);
    Assert.That(_WriteAndRead(YanagisawaPicFile.FromRawImage(picture, YanagisawaPicModel.Generic, 24)).PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase(1, 1)]
  [TestCase(YanagisawaPicFile.MaximumExtent, 1)]
  [TestCase(1, YanagisawaPicFile.MaximumExtent)]
  [Category("Unit")]
  public void TheSmallestAndTheLongestPictures_AreWritten(int width, int height) {
    var picture = _Picture(width, height, static (x, y) => (x + y) / 100 % 2 * 0xFFFFFF);
    _AssertLooksLike(_WriteAndRead(YanagisawaPicFile.FromRawImage(picture)), picture);
  }

  [TestCase(2, 4)]
  [TestCase(16, 4)]
  [TestCase(17, 8)]
  [TestCase(256, 8)]
  [TestCase(257, 15)]
  [Category("Unit")]
  public void APicture_GetsTheSmallestDepthThatHoldsItsColours(int colors, int depth) {
    var source = _Picture(40, 40, (x, y) => {
      var number = (y * 40 + x) % colors;
      return Five(number) << 16 | Five(number >> 5) << 8;
      static int Five(int value) => (value & 31) << 3 | (value & 31) >> 3;
    });
    var file = YanagisawaPicFile.FromRawImage(source);
    Assert.That((file.Model, file.Depth), Is.EqualTo((YanagisawaPicModel.X68000, depth)));
    _AssertLooksLike(_WriteAndRead(file), source);
  }

  [Test]
  [Category("Unit")]
  public void ManyColours_GetSixteenBits_AndStayClose() {
    var source = _Noise(64, 64);
    var file = YanagisawaPicFile.FromRawImage(source);
    var shown = _WriteAndRead(file).ToRgb24();
    Assert.That(file.Depth, Is.EqualTo(16));
    Assert.That(Enumerable.Range(0, shown.Length).Max(i => Math.Abs(shown[i] - source.PixelData[i])), Is.LessThanOrEqualTo(6));
  }

  [TestCase("Comment", "絵 by somebody", "絵 by somebody")]
  [TestCase("", "of a JPEG\u001A", "of a JPEG ")]
  [TestCase("Author", "somebody", null)]
  [Category("Unit")]
  public void AComment_ComesAlong(string keyword, string text, string? expected) {
    var picture = _Noise(4, 4);
    var file = YanagisawaPicFile.FromRawImage(new() { Width = 4, Height = 4, Format = picture.Format, PixelData = picture.PixelData, Metadata = new() { TextEntries = [new(keyword, text)] } });
    Assert.That(_WriteAndRead(file).Metadata?.TextEntries.Single().Text, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void ChainsOfSixteenColours_DoNotCrossRow512() {
    // Of one vertical line only the top is written, and the chains; the palettes take 32 bytes and, after 7 more fields, 48.
    var line = _Picture(100, 1024, static (x, _) => x == 50 ? 0xFFFFFF : 0);
    var sixteen = YanagisawaPicWriter.ToBytes(YanagisawaPicFile.FromRawImage(line, YanagisawaPicModel.X68000, 4));
    var generic = YanagisawaPicWriter.ToBytes(YanagisawaPicFile.FromRawImage(line, YanagisawaPicModel.Generic, 4));
    Assert.That(sixteen.Length - 32, Is.GreaterThan(generic.Length - 7 - 48));
    _AssertLooksLike(_WriteAndRead(YanagisawaPicFile.FromRawImage(line, YanagisawaPicModel.X68000, 4)), line);
  }

  // ------------------------------------------------------------------------------------------
  // What is not a PIC, or a broken one
  // ------------------------------------------------------------------------------------------

  /// <summary>The bits of an uncommented X68000 file of 15 bits, as text.</summary>
  private static byte[] _Pic(int width, int height, string bits, int model = 0, int depth = 15) {
    bits = bits.Replace(" ", "");
    bits += new string('0', -bits.Length & 7);
    return [
      .. "PIC\u001A\0\0"u8, (byte)model, (byte)(depth >> 8), (byte)depth, (byte)(width >> 8), (byte)width, (byte)(height >> 8), (byte)height,
      .. Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(8 * i, 8), 2)),
    ];
  }

  [Test]
  [Category("Unit")]
  public void AChain_MayGoOnAtTheOtherSide() {
    // Blue at the end of the first of three lines and, by a chain to the right, at the start of the third; black between. xv writes such.
    var file = YanagisawaPicReader.FromBytes(_Pic(3, 3, "1000  0 000000000011111  1 11 000   00  0 000000000000000  0   1011"));
    Assert.That(file.ColorCodes, Is.EqualTo(new[] { 0, 0, 31, 0, 0, 0, 31, 31, 31 }));
  }

  [TestCase("00 0 000000000011111 1 10 10 10 000", TestName = "{m}(a chain below the last line)")]
  [TestCase("00 0 000000000011111 1 01 01 01 01 01", TestName = "{m}(a chain that slides out)")]
  [TestCase("00 0 000000000011111 0", TestName = "{m}(no more data)")]
  [TestCase("1111111111111111111111111111111111111111", TestName = "{m}(an endless length)")]
  [Category("Unit")]
  public void BrokenData_IsRefused(string bits)
    => Assert.That(() => YanagisawaPicReader.FromBytes(_Pic(3, 3, bits)), Throws.InstanceOf<InvalidDataException>());

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void AFileThatEndsEarly_IsRefused(string name) {
    var data = Bytes(name);
    for (var length = 0; length < data.Length - 3; length += 1 + length / 60)
      Assert.That(() => YanagisawaPicReader.FromBytes(data[..length]), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void ADamagedFile_IsReadOrRefused_AndNothingElse(string name) {
    var data = Bytes(name);
    var random = new Random(784);
    for (var i = 0; i < 100; ++i) {
      var broken = data.ToArray();
      for (var k = 0; k <= i % 3; ++k)
        broken[random.Next(broken.Length)] ^= (byte)(1 << random.Next(8));

      try {
        YanagisawaPicFile.ToRawImage(YanagisawaPicReader.FromBytes(broken));
      } catch (InvalidDataException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void AHugePictureOfNothing_TakesNoMemory() {
    var data = _Pic(8000, 8000, "00 0 000000000011111 0 00 1 0000000 0");
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => YanagisawaPicReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => YanagisawaPicReader.FromBytes(_Pic(65535, 65535, new string('0', 80))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("65535x65535"));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [TestCase(0, 24, "24 bits")]
  [TestCase(0x10, 15, "mode 1")]
  [TestCase(1, 15, "15 bits")]
  [TestCase(0x21, 8, "8 bits")]
  [TestCase(0x12, 15, "mode 1")]
  [TestCase(3, 16, "16 bits")]
  [TestCase(4, 15, "model 4")]
  [TestCase(15, 32, "never decided")]
  [TestCase(0xFF, 15, "does not")]
  [Category("Unit")]
  public void AKindThatDoesNotExist_IsRefusedByName(int model, int depth, string reason)
    => Assert.That(() => YanagisawaPicReader.FromBytes(_Pic(3, 3, new string('0', 400), model, depth)), Throws.InstanceOf<InvalidDataException>().With.Message.Contains(reason));

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    var file = YanagisawaPicFile.FromRawImage(_Noise(4, 3));
    Assert.Multiple(() => {
      Assert.That(() => YanagisawaPicWriter.ToBytes(file with { Comment = [0x1A] }), Throws.ArgumentException);
      Assert.That(() => YanagisawaPicWriter.ToBytes(file with { Dummy = [0] }), Throws.ArgumentException);
      Assert.That(() => YanagisawaPicWriter.ToBytes(file with { ColorCodes = [1] }), Throws.ArgumentException);
      Assert.That(() => YanagisawaPicWriter.ToBytes(file with { Palette = [] }), Throws.ArgumentException);
      Assert.That(() => YanagisawaPicWriter.ToBytes(file with { Mode = 1 }), Throws.ArgumentException);
      Assert.That(() => YanagisawaPicFile.FromRawImage(_Noise(4, 3), YanagisawaPicModel.Pc88Va, 16, 2) is var odd ? YanagisawaPicWriter.ToBytes(odd) : [], Throws.ArgumentException);
      Assert.That(() => YanagisawaPicFile.FromRawImage(_Noise(4, 3), YanagisawaPicModel.Macintosh, 8), Throws.ArgumentException);
      Assert.That(() => YanagisawaPicFile.FromRawImage(_Noise(65536, 1)), Throws.ArgumentException);
      Assert.That(() => YanagisawaPicFile.FromRawImage(null!), Throws.ArgumentNullException);
    });
  }
}
