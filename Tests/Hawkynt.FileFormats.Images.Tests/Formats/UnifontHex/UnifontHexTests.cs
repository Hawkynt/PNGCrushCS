using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.UnifontHex.Tests;

[TestFixture]
public sealed class UnifontHexTests {

  private static readonly string _Path = Path.Combine(AppContext.BaseDirectory, "BootFontFixtures", "excerpt.hex");
  private static byte[] Real => File.ReadAllBytes(_Path);

  private const string _Narrow = "0041:0000000018242442427E424242420000";
  private const string _Wide = "4E00:000000000000000000000000000000007FFC0000000000000000000000000000";

  private static UnifontHexFile _Read(string text) => UnifontHexReader.FromBytes(Encoding.UTF8.GetBytes(text));
  private static string _Write(UnifontHexFile file) => Encoding.UTF8.GetString(UnifontHexWriter.ToBytes(file));

  internal static byte[] Lit(RawImage image) {
    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24).PixelData;
    return [.. Enumerable.Range(0, image.Width * image.Height).Select(i => (byte)(rgb[i * 3] == 0 ? 0 : 1))];
  }

  internal static RawImage Picture(int width, int height, Func<int, int, bool> isLit) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      pixels.AsSpan(i * 3, 3).Fill((byte)(isLit(i % width, i / width) ? 255 : 0));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [Test]
  [Category("Unit")]
  public void RealFont_IsTheSheetMonobitReads_AndIsWrittenAsItWas() {
    var font = UnifontHexReader.FromBytes(Real);
    var sheet = UnifontHexFile.ToRawImage(font);

    Assert.That((font.Glyphs.Count, sheet.Width, sheet.Height), Is.EqualTo((251, 256, 256)));
    Assert.That(Convert.ToHexString(SHA256.HashData(Lit(sheet))), Is.EqualTo("fb77a19873ae4db06157d3341e9d9b757400b273416550d32dd437e69aa3efa5").IgnoreCase);
    Assert.That(UnifontHexWriter.ToBytes(font), Is.EqualTo(Real));
    Assert.That(UnifontHexFile.ReadImageInfo(Real), Is.EqualTo(new ImageInfo(256, 256, 1, "Indexed", "None")));
  }

  [TestCase(32, 8)]
  [TestCase(64, 16)]
  [TestCase(96, 24)]
  [TestCase(128, 32)]
  [Category("Unit")]
  public void GlyphOfSixteenRows_IsAsWideAsItsDigitsSay(int digits, int width) {
    var glyph = _Read("10FFFF:" + new string('8', digits)).Glyphs.Single();
    Assert.That((glyph.CodePoint, glyph.Width, glyph.Height), Is.EqualTo((0x10FFFF, width, 16)));
  }

  [TestCase(16, 8)]
  [TestCase(28, 14)]
  [TestCase(34, 17)]
  [TestCase(62, 31)]
  [Category("Unit")]
  public void GlyphOfOtherDigits_IsEightPixelsWide(int digits, int rows) {
    var text = "0041:" + new string('A', digits) + "\n";
    var font = _Read(text);
    Assert.That((font.Glyphs[0].Width, font.Glyphs[0].Height), Is.EqualTo((8, rows)));
    Assert.That(_Write(font), Is.EqualTo(text));
  }

  [Test]
  [Category("Unit")]
  public void CommentsEmptyLinesAndLongCodes_ComeBackWhereTheyWere() {
    var text = $"# Ünifont\n\n{_Narrow}\n# wide\n00{_Wide}\n\n# end\n";
    var font = _Read(text);
    Assert.That(font.Glyphs[0].Notes, Is.EqualTo(new[] { "# Ünifont", "" }));
    Assert.That(font.Notes, Is.EqualTo(new[] { "", "# end" }));
    Assert.That(_Write(font), Is.EqualTo(text));
  }

  [Test]
  [Category("Unit")]
  public void SmallDigitsAndOtherLineEnds_AreReadAlike()
    => Assert.That(_Write(_Read($"{_Narrow.ToLowerInvariant()}\r\n{_Wide} \t\r\n")), Is.EqualTo($"{_Narrow}\n{_Wide}\n"));

  [Test]
  [Category("Unit")]
  public void NarrowGlyph_StandsAtTheLeftOfAWideCell() {
    var sheet = UnifontHexFile.ToRawImage(_Read($"0001:{new string('F', 32)}\n0002:{new string('F', 64)}\n"));
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((32, 16)));
    Assert.That(Lit(sheet)[..32], Is.EqualTo(Enumerable.Range(0, 32).Select(x => (byte)(x is >= 8 and < 16 ? 0 : 1))));
  }

  [TestCase("")]
  [TestCase("# only a comment\n")]
  [TestCase("0041:\n")]
  [TestCase("0041:00000000182424424\n")]
  [TestCase("0041:00000000182424\n")]
  [TestCase("041:0000000018242442427E424242420000\n")]
  [TestCase("0000041:0000000018242442427E424242420000\n")]
  [TestCase("110000:0000000018242442427E424242420000\n")]
  [TestCase("0041:0000000018242442427E42424242000G\n")]
  [TestCase("0041,0301:0000000018242442427E424242420000\n")]
  [TestCase(":10010000214601360121470136007EFE09D2190140\n")]
  [TestCase(_Narrow + "\ntext\n")]
  [TestCase(_Narrow + "\n0042:0000000018242442427E4242424200\n")]
  [TestCase(_Wide + "\n4E01:0000000000000000000000000000000000000000\n")]
  [Category("Unit")]
  public void OtherLines_AreRefused(string text) {
    Assert.Throws<InvalidDataException>(() => _Read(text));
    Assert.That(UnifontHexFile.ReadImageInfo(Encoding.UTF8.GetBytes(text)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Signature_IsTheFirstGlyph() {
    static bool? Of(string text) => UnifontHexFile.MatchesSignature(Encoding.ASCII.GetBytes(text));
    foreach (var text in new[] { _Narrow, _Wide[..64], "# a font\r\n\r\n" + _Wide, _Wide[..21] })
      Assert.That(Of(text), Is.True, text);
    foreach (var text in new[] { "", "# a font\n", "00", "0041:", "0041:0000" })
      Assert.That(Of(text), Is.Null, text);
    foreach (var text in new[] { "0041", "0041:0000" }.Select(line => line + "\n").Concat([":10010000214601360121470136007EFE09D2190140", "0041: 00000000182424", "00000041:0000", "BM:0", "<svg>"]))
      Assert.That(Of(text), Is.False, text);
  }

  [TestCase(128, 16)]
  [TestCase(256, 256)]
  [TestCase(384, 32)]
  [TestCase(512, 48)]
  [TestCase(8, 16)]
  [TestCase(48, 16)]
  [TestCase(256, 16)]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain(int width, int height) {
    Func<int, int, bool>[] patterns = [
      (x, y) => ((y * width + x) * 7919 + y * 31) % 5 < 2,
      (x, y) => x == width / 2 && y == height / 2,
      (x, _) => x % 16 == 2,
      (_, _) => false,
    ];
    foreach (var picture in patterns.Select(pattern => Picture(width, height, pattern))) {
      var sheet = UnifontHexFile.ToRawImage(UnifontHexReader.FromBytes(UnifontHexWriter.ToBytes(UnifontHexFile.FromRawImage(picture))));
      Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
      Assert.That(Lit(sheet), Is.EqualTo(Lit(picture)));
    }
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_WritesEachGlyphInTheWidthItNeeds_AndNoSurrogates() {
    var font = UnifontHexFile.FromRawImage(Picture(256, 16 * 0xD90, (x, y) => x % 16 == (y < 16 ? 3 : 12)));
    Assert.That(font.Glyphs.Take(16).Select(glyph => glyph.Width), Is.All.EqualTo(8));
    Assert.That(font.Glyphs.Skip(16).Select(glyph => glyph.Width), Is.All.EqualTo(16));
    Assert.That((font.Glyphs[0xD7FF].CodePoint, font.Glyphs[0xD800].CodePoint), Is.EqualTo((0xD7FF, 0xE000)));
  }

  [TestCase(1, 1)]
  [TestCase(128, 17)]
  [TestCase(136, 16)]
  [TestCase(48, 32)]
  [TestCase(1024, 16)]
  [Category("Unit")]
  public void FromRawImage_RefusesPicturesThatAreNoSheet(int width, int height)
    => Assert.Throws<ArgumentException>(() => UnifontHexFile.FromRawImage(Picture(width, height, (_, _) => true)));

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatCannotHold() {
    var glyph = new UnifontHexGlyph { Width = 8, Bitmap = new byte[16] };
    foreach (var glyphs in new UnifontHexGlyph[][] {
      [],
      [glyph with { CodePoint = -1 }],
      [glyph with { CodePoint = 0x110000 }],
      [glyph with { CodeDigits = 3 }],
      [glyph with { Width = 0 }],
      [glyph with { Width = 12, Bitmap = new byte[24] }],
      [glyph with { Width = 16 }],
      [glyph with { Bitmap = new byte[32] }],
      [glyph with { Width = 16, Bitmap = new byte[33] }],
      [glyph, glyph with { Bitmap = new byte[14] }],
      [glyph with { Notes = ["no sign"] }],
      [glyph with { Notes = ["# two\nlines"] }],
    })
      Assert.Throws<ArgumentException>(() => UnifontHexWriter.ToBytes(new() { Glyphs = glyphs }));
  }

  /// <summary>Deark takes the fonts written here; its chart is ordered by code point, so only that it reads them is checked.</summary>
  [TestCase(256, 256)]
  [TestCase(512, 32)]
  [Category("Conformance")]
  public void WrittenFont_IsReadByDeark(int width, int height)
    => AssertDearkReads("unifont_hex", UnifontHexWriter.ToBytes(UnifontHexFile.FromRawImage(Picture(width, height, (x, y) => (x * y + x) % 3 == 0))));

  internal static void AssertDearkReads(string module, byte[] font) {
    var folder = Directory.CreateTempSubdirectory("font");
    try {
      var input = Path.Combine(folder.FullName, "font");
      File.WriteAllBytes(input, font);
      using var process = ExternalTool.StartOrIgnore("deark", $"-q -m {module} -od \"{folder.FullName}\" \"{input}\"");
      var errors = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, errors);
      Assert.That(folder.GetFiles("*.png"), Has.Length.EqualTo(1), errors);
    } finally {
      folder.Delete(true);
    }
  }
}
