using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Png.Tests;

/// <summary>
/// A greyscale or truecolour PNG whose tRNS names one colour: every pixel of exactly that colour is
/// transparent, every other pixel opaque (PNG specification, 11.3.2.1).
/// </summary>
/// <remarks>
/// Each picture is four pixels wide and one high. The key is compared with the stored sample, at
/// the picture's own bit depth and before any widening, so a 16-bit key one step away from a pixel
/// does not match it, and a truecolour pixel that agrees in only two channels stays opaque.
/// </remarks>
[TestFixture]
public sealed class PngColourKeyTests {

  public sealed record Case(
    string Name,
    PngColorType ColorType,
    int BitDepth,
    byte[] Row,
    byte[] Key,
    PixelFormat ExpectedFormat,
    byte[] ExpectedPixels
  ) {
    public override string ToString() => this.Name;
  }

  private static IEnumerable<Case> _Cases() {
    // Given 1-bit grey 0,1,1,0 keyed on 1: the two white pixels are transparent.
    yield return new("grey1", PngColorType.Grayscale, 1, [0x60], [0, 1],
      PixelFormat.GrayAlpha16, [0, 255, 255, 0, 255, 0, 0, 255]);

    // Given 2-bit grey 0,1,2,3 keyed on 2: the third pixel (170 widened) is transparent.
    yield return new("grey2", PngColorType.Grayscale, 2, [0x1B], [0, 2],
      PixelFormat.GrayAlpha16, [0, 255, 85, 255, 170, 0, 255, 255]);

    // Given 4-bit grey 0,5,10,15 keyed on 5: the second pixel (85 widened) is transparent.
    yield return new("grey4", PngColorType.Grayscale, 4, [0x05, 0xAF], [0, 5],
      PixelFormat.GrayAlpha16, [0, 255, 85, 0, 170, 255, 255, 255]);

    // Given 8-bit grey 0,100,200,100 keyed on 100: both 100s are transparent.
    yield return new("grey8", PngColorType.Grayscale, 8, [0, 100, 200, 100], [0, 100],
      PixelFormat.GrayAlpha16, [0, 255, 100, 0, 200, 255, 100, 0]);

    // Given 16-bit grey 0000,1234,1235,FFFF keyed on 1234: only the exact match is transparent.
    yield return new("grey16", PngColorType.Grayscale, 16,
      [0x00, 0x00, 0x12, 0x34, 0x12, 0x35, 0xFF, 0xFF], [0x12, 0x34],
      PixelFormat.GrayAlpha32,
      [0x00, 0x00, 0xFF, 0xFF, 0x12, 0x34, 0x00, 0x00, 0x12, 0x35, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);

    // Given 8-bit RGB keyed on (10,20,30): the first and last pixels match, the two near misses do not.
    yield return new("rgb8", PngColorType.RGB, 8,
      [10, 20, 30, 10, 20, 31, 10, 21, 30, 10, 20, 30], [0, 10, 0, 20, 0, 30],
      PixelFormat.Rgba32,
      [10, 20, 30, 0, 10, 20, 31, 255, 10, 21, 30, 255, 10, 20, 30, 0]);

    // Given 16-bit RGB keyed on (0102,0304,0506): the near misses differ only in a low byte.
    yield return new("rgb16", PngColorType.RGB, 16,
      [
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06,
        0x01, 0x02, 0x03, 0x04, 0x05, 0x07,
        0x01, 0x03, 0x03, 0x04, 0x05, 0x06,
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06,
      ],
      [0x01, 0x02, 0x03, 0x04, 0x05, 0x06],
      PixelFormat.Rgba64,
      [
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x00, 0x00,
        0x01, 0x02, 0x03, 0x04, 0x05, 0x07, 0xFF, 0xFF,
        0x01, 0x03, 0x03, 0x04, 0x05, 0x06, 0xFF, 0xFF,
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x00, 0x00,
      ]);
  }

  private static byte[] _Encode(Case c, byte[]? key = null) => PngWriter.ToBytes(new PngFile {
    Width = 4,
    Height = 1,
    BitDepth = c.BitDepth,
    ColorType = c.ColorType,
    PixelData = [c.Row],
    Transparency = key ?? c.Key,
  });

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_Cases))]
  public void ColourKeyedPicture_DecodesTheKeyColourTransparent(Case c) {
    var raw = PngFile.ToRawImage(PngReader.FromBytes(_Encode(c)));

    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(c.ExpectedFormat));
      Assert.That(raw.PixelData, Is.EqualTo(c.ExpectedPixels));
    });
  }

  [Test]
  [Category("Unit")]
  public void ColourKey_OfTheWrongLength_IsIgnored() {
    // libpng drops a tRNS whose length does not suit the colour type ("invalid"), and decodes opaque.
    var rgb = new Case("rgb8", PngColorType.RGB, 8, [10, 20, 30, 1, 2, 3, 4, 5, 6, 7, 8, 9], [], PixelFormat.Rgb24, []);
    var raw = PngFile.ToRawImage(PngReader.FromBytes(_Encode(rgb, [0, 10])));

    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(raw.PixelData, Is.EqualTo(rgb.Row));
    });
  }

  [Test]
  [Category("Integration")]
  [TestCaseSource(nameof(_Cases))]
  public void ColourKeyedPicture_MatchesLibpngThroughImageMagick(Case c) {
    var path = Path.Combine(Path.GetTempPath(), $"png-colour-key-{Guid.NewGuid():N}.png");
    File.WriteAllBytes(path, _Encode(c));
    try {
      using var magick = ExternalTool.StartOrIgnore("magick", $"\"{path}\" -depth 8 rgba:-");
      using var expectedStream = new MemoryStream();
      magick.StandardOutput.BaseStream.CopyTo(expectedStream);
      magick.WaitForExit();
      Assert.That(magick.ExitCode, Is.Zero, magick.StandardError.ReadToEnd());

      var expected = expectedStream.ToArray();
      var actual = PngFile.ToRawImage(PngReader.FromBytes(_Encode(c))).ToRgba32();
      Assert.That(actual, Has.Length.EqualTo(expected.Length));

      // Alpha must agree exactly; 16-bit colour may round one step differently when narrowed to 8.
      for (var i = 0; i < expected.Length; ++i)
        if (Math.Abs(actual[i] - expected[i]) > (i % 4 == 3 ? 0 : 1))
          Assert.Fail($"byte {i} (pixel {i / 4}, channel {i % 4}): expected {expected[i]}, got {actual[i]}");
    } finally {
      File.Delete(path);
    }
  }
}
