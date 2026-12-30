using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.OpenDocumentDrawing.Tests;

/// <summary>Pages are drawn: as LibreOffice does it, or as the numbers in the file say.</summary>
[TestFixture]
public sealed class OpenDocumentDrawingRenderingTests {

  private static OpenDocumentDrawingFile _Open(string name) => OpenDocumentDrawingReader.FromBytes(OdgFixtures.Bytes(name));

  // The last number is how far the two may lie apart: edges differ by a little, lines as thin as a pixel by more.
  // LibreOffice draws the borders of tables twice as wide as the file says, which is what sets the table apart.
  [TestCase("CustomShapes.fodg", 2.5)]
  [TestCase("Fills.fodg", 10.5)]
  [TestCase("Gradients.fodg", 5.5)]
  [TestCase("Lines.fodg", 6.5)]
  [TestCase("Lists.fodg", 3)]
  [TestCase("Measures.fodg", 4.5)]
  [TestCase("Pictures.fodg", 10.5)]
  [TestCase("StarOffice.sxd", 3.5)]
  [TestCase("Table.fodg", 16.5)]
  [TestCase("Text.fodg", 9.5)]
  [TestCase("Tiles.fodg", 8.5)]
  [TestCase("TwoPages.fodg", 3.5)]
  [TestCase("TwoPages.odg", 3.5)]
  [TestCase("FitToFrameText.odg", 5)]
  [TestCase("fill-image-base64.fodg", 2.5)]
  [TestCase("gradient-angle.fodg", 1)]
  [TestCase("semi-transparent-fill.odg", 1)]
  [TestCase("tb-rl-textbox.odg", 6)]
  [TestCase("tdf121845_Two_commands_U.odg", 2)]
  [TestCase("tdf125782_QuadraticCurveTo.odg", 1)]
  [TestCase("tdf126319.odg", 2)]
  [TestCase("tdf129532_MatrixFlipV.odg", 1)]
  [TestCase("tdf136176_rot30_flip.odg", 1)]
  [TestCase("tdf98839_ShearVFlipH.odg", 1)]
  [Category("Integration")]
  public void Read_LooksAsLibreOfficeDrawsIt(string name, double most) => _Compare(name, 0, Path.GetFileNameWithoutExtension(name), most);

  [Test]
  [Category("Integration")]
  public void Read_TheSecondPage_LooksAsLibreOfficeDrawsIt() => _Compare("TwoPages.odg", 1, "TwoPages-2", 2);

  private static void _Compare(string name, int page, string reference, double most) {
    var image = OpenDocumentDrawingFile.ToRawImage(_Open(name), page);
    var error = OdgFixtures.Distance(image, OdgFixtures.Bytes(reference + ".LibreOffice.png"));
    TestContext.Out.WriteLine($"{name}: {error:0.00}");
    Assert.That(error, Is.LessThanOrEqualTo(most));
  }

  // Each place, in millimetres, follows from the numbers in make_fixtures.py; 0 is a place left clear.
  [TestCase("CustomShapes.fodg", 30, 180, 0u, TestName = "The hole a formula makes in a ring")]
  [TestCase("CustomShapes.fodg", 12, 180, 0xFF99DDFF, TestName = "The ring about it")]
  [TestCase("TwoPages.fodg", 100, 50, 0xFFCC0000, TestName = "A plain area")]
  [TestCase("TwoPages.fodg", 10, 50, 0u, TestName = "A place beside it")]
  [TestCase("Table.fodg", 100, 60, 0xFFFFEECC, TestName = "A cell that takes in its neighbour")]
  [TestCase("Table.fodg", 100, 25, 0u, TestName = "A cell without a ground")]
  [TestCase("Fills.fodg", 27, 57, 0xFF8585D6, TestName = "An area two fifths of which are seen")]
  public void Read_PutsThingsWhereTheFileSays(string name, int x, int y, uint expected) {
    var image = OpenDocumentDrawingFile.ToRawImage(_Open(name));
    var pixels = PixelConverter.Convert(image, PixelFormat.Rgba32).PixelData;
    var at = ((int)(y * 96 / 25.4) * image.Width + (int)(x * 96 / 25.4)) * 4;
    if (expected == 0)
      Assert.That(pixels[at + 3], Is.Zero);
    else
      Assert.Multiple(() => {
        Assert.That(pixels[at + 3], Is.EqualTo(255));
        for (var i = 0; i < 3; ++i)
          Assert.That(pixels[at + i], Is.EqualTo((byte)(expected >> 16 - 8 * i)).Within(1));
      });
  }

  [Test]
  public void Read_AFlatDrawing_ShowsWhatThePackageDoes() {
    var (flat, package) = (_Open("TwoPages.fodg"), _Open("TwoPages.odg"));
    Assert.That((flat.Kind, package.Kind), Is.EqualTo((OpenDocumentDrawingKind.Flat, OpenDocumentDrawingKind.Drawing)));
    Assert.That((OpenDocumentDrawingFile.ImageCount(flat), OpenDocumentDrawingFile.ImageCount(package)), Is.EqualTo((2, 2)));
    for (var page = 0; page < 2; ++page)
      Assert.That(OpenDocumentDrawingFile.ToRawImage(flat, page).PixelData, Is.EqualTo(OpenDocumentDrawingFile.ToRawImage(package, page).PixelData));
  }

  [Test]
  public void Read_APictureOnAPage_IsDrawnInItsColours() {
    // The checks lie at 4 cm, 10 cm and are 6 by 4 cm large; this is the middle of the pixel at 20, 12.
    var image = OpenDocumentDrawingFile.ToRawImage(_Open("TwoPages.odg"));
    var pixels = PixelConverter.Convert(image, PixelFormat.Rgba32).PixelData;
    var at = ((int)((10 + 4 * 12.5 / 32) * 96 / 2.54) * image.Width + (int)((4 + 6 * 20.5 / 48) * 96 / 2.54)) * 4;
    Assert.That(pixels[at..(at + 4)].Select((value, i) => Math.Abs(value - new[] { 100, 96, 255, 255 }[i])).Max(), Is.LessThanOrEqualTo(4));
  }

  [Test]
  public void NotDrawn_NamesWhatThePictureLacks() {
    Assert.That(_Open("TwoPages.odg").NotDrawn(), Is.Empty);
    Assert.That(_Open("Preview.odg").NotDrawn(), Has.Some.Contains("three-dimensional").And.Some.Contains("preview"));
  }

  [Test]
  public void Read_APageThatCannotBeDrawn_ShowsItsPreview() {
    // The preview is green on the left and blue on the right.
    var file = _Open("Preview.odg");
    var image = OpenDocumentDrawingFile.ToRawImage(file);
    Assert.That((image.Width, image.Height), Is.EqualTo((file.Width, file.Height)));
    var pixels = PixelConverter.Convert(image, PixelFormat.Rgba32).PixelData;
    var row = image.Height / 2 * image.Width * 4;
    Assert.That(pixels[(row + 40)..(row + 44)], Is.EqualTo(new byte[] { 0, 160, 0, 255 }));
    Assert.That(pixels[(row + image.Width * 4 - 40)..(row + image.Width * 4 - 36)], Is.EqualTo(new byte[] { 0, 0, 160, 255 }));
  }

  [TestCaseSource(typeof(OdgFixtures), nameof(OdgFixtures.Readable))]
  public void ReadImageInfo_SaysWhatReadingGives(string name) {
    var data = OdgFixtures.Bytes(name);
    var file = OpenDocumentDrawingReader.FromBytes(data);
    var image = OpenDocumentDrawingFile.ToRawImage(file);
    var info = OpenDocumentDrawingFile.ReadImageInfo(data);
    Assert.That((info?.Width, info?.Height, info?.BitsPerPixel, info?.FrameCount), Is.EqualTo((image.Width, image.Height, RawImage.BitsPerPixel(image.Format), OpenDocumentDrawingFile.ImageCount(file))));
  }

  [Test]
  public void Read_LettersThatLeanIntoOneAnother_StandCloser() {
    // Given a word whose letters have a pair distance in the font, and the same letters without use of it.
    int Right(string kerning) {
      var image = OpenDocumentDrawingFile.ToRawImage(OpenDocumentDrawingReader.FromBytes(OdgFixtures.Page(
        $"<draw:rect draw:style-name=\"a\" svg:x=\"1cm\" svg:y=\"1cm\" svg:width=\"15cm\" svg:height=\"3cm\"><text:p>AVAVAVAV</text:p></draw:rect>",
        $"<style:style style:name=\"a\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/><style:text-properties fo:font-size=\"40pt\" fo:font-family=\"Liberation Sans\" style:letter-kerning=\"{kerning}\"/></style:style>")));
      return Enumerable.Range(0, image.Width).Last(x => Enumerable.Range(0, image.Height).Any(y => image.PixelData[(y * image.Width + x) * 4 + 3] > 128));
    }

    // Seven pairs of 0.074 em each at 53.3 pixels an em.
    Assert.That(Right("false") - Right("true"), Is.EqualTo(7 * 152 / 2048.0 * 40 * 96 / 72).Within(2));
  }
}

/// <summary>The drawings the tests share.</summary>
internal static class OdgFixtures {

  public static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "OpenDocumentDrawingFixtures");

  public static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

  public static IEnumerable<string> Readable => Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)!).Where(name => Path.GetExtension(name) is not (".png" or ".txt") && name != "Encrypted.odg").Order(StringComparer.Ordinal);

  /// <summary>A flat drawing with one page of 20 by 5 cm.</summary>
  public static byte[] Page(string body, string styles = "", string more = "") => System.Text.Encoding.UTF8.GetBytes($"""
    <?xml version="1.0" encoding="UTF-8"?>
    <office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" xmlns:xlink="http://www.w3.org/1999/xlink" office:version="1.3" {more}>
    <office:automatic-styles><style:page-layout style:name="P"><style:page-layout-properties fo:margin="0cm" fo:page-width="20cm" fo:page-height="5cm"/></style:page-layout>{styles}</office:automatic-styles>
    <office:master-styles><style:master-page style:name="M" style:page-layout-name="P"/></office:master-styles>
    <office:body><office:drawing><draw:page draw:master-page-name="M">{body}</draw:page></office:drawing></office:body></office:document>
    """);

  /// <summary>How far a picture is, on white, from what LibreOffice drew, a file in which each pixel is a block of them.</summary>
  public static double Distance(RawImage image, byte[] reference) {
    var pixels = OnWhite(image);
    var expected = PixelConverter.Convert(PngFile.ToRawImage(PngReader.FromBytes(reference)), PixelFormat.Rgb24);

    // A side may round to one pixel more or less, which the last row of blocks takes up.
    var block = (Math.Max(image.Width, image.Height) + 159) / 160;
    Assert.That(image.Width / block, Is.EqualTo(expected.Width).Within(1));
    Assert.That(image.Height / block, Is.EqualTo(expected.Height).Within(1));
    var (across, down) = (Math.Min(image.Width / block, expected.Width), Math.Min(image.Height / block, expected.Height));
    double error = 0, ink = 0;
    for (var y = 0; y < down; ++y)
    for (var x = 0; x < across; ++x)
    for (var i = 0; i < 3; ++i) {
      var sum = 0;
      for (var v = 0; v < block; ++v)
      for (var h = 0; h < block; ++h)
        sum += pixels[((y * block + v) * image.Width + x * block + h) * 3 + i];

      var want = expected.PixelData[(y * expected.Width + x) * 3 + i];
      error += Math.Pow((double)sum / (block * block) - want, 2);
      ink += Math.Pow(255 - want, 2);
    }

    Assert.That(ink, Is.GreaterThan(0), "LibreOffice drew something");
    return Math.Sqrt(error / (3.0 * across * down));
  }

  /// <summary>The colours of a picture as it looks on white.</summary>
  public static byte[] OnWhite(RawImage image) {
    var pixels = PixelConverter.Convert(image, PixelFormat.Rgba32).PixelData;
    var result = new byte[pixels.Length / 4 * 3];
    for (int from = 0, to = 0; from < pixels.Length; from += 4, to += 3)
      for (var i = 0; i < 3; ++i)
        result[to + i] = (byte)((pixels[from + i] * pixels[from + 3] + 255 * (255 - pixels[from + 3]) + 127) / 255);

    return result;
  }
}
