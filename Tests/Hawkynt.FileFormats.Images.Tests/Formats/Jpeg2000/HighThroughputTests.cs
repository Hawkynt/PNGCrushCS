using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Jpeg2000.Tests;

/// <summary>High-Throughput JPEG 2000 (ITU-T T.814 | ISO/IEC 15444-15).</summary>
/// <remarks>
/// The fixtures were written by OpenJPH 0.33's <c>ojph_compress</c> from synthetic pictures
/// (<c>ht-src48.rgb</c>, a 48x32 gradient, and <c>ht-plasma.rgb</c>, a 61x37 plasma): reversible
/// 5/3 as a JPH file, a bare codestream with 16x16 code-blocks and a tiled RPCL file with 16x16
/// precincts, which <c>ojph_expand</c> decodes back to the source exactly, and an irreversible 9/7
/// file held to <c>ojph_expand</c>'s decode (<c>ht-irv97-plasma.ojph.rgb</c>).
/// </remarks>
[TestFixture]
public sealed class HighThroughputTests {

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Jpeg2000", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  [TestCase("ht-rev53.jph", "ht-src48.rgb")]
  [TestCase("ht-rev53-plasma.j2c", "ht-plasma.rgb")]
  [TestCase("ht-rev53-plasma-tiles.jph", "ht-plasma.rgb")]
  [Category("Conformance")]
  public void Reversible_DecodesToTheSource(string name, string source) {
    var file = Jpeg2000Reader.FromBytes(_Fixture(name));
    Assert.Multiple(() => {
      Assert.That(file.HighThroughput, Is.True);
      Assert.That(file.PixelData, Is.EqualTo(_Fixture(source)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void Irreversible_DecodesToWhatOpenJphDecodes() {
    var file = Jpeg2000Reader.FromBytes(_Fixture("ht-irv97-plasma.jph"));
    var expected = _Fixture("ht-irv97-plasma.ojph.rgb");
    Assert.That(file.PixelData.Length, Is.EqualTo(expected.Length));
    var worst = 0;
    for (var i = 0; i < expected.Length; ++i)
      worst = Math.Max(worst, Math.Abs(file.PixelData[i] - expected[i]));
    Assert.That(worst, Is.LessThanOrEqualTo(2));
  }

  [TestCase(1, 1, 3)]
  [TestCase(61, 37, 3)]
  [TestCase(130, 70, 3)]
  [TestCase(33, 65, 1)]
  public void Writer_RoundTripsLosslessly(int width, int height, int components) {
    var pixels = new byte[width * height * components];
    var random = new Random(width * 7 + height);
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)((i * 3 / components % 251 + random.Next(16)) & 0xFF);
    var file = new Jpeg2000File {
      Width = width, Height = height, ComponentCount = components, BitsPerComponent = 8,
      DecompositionLevels = 5, PixelData = pixels, HighThroughput = true,
    };

    var bytes = Jpeg2000Writer.ToBytes(file);
    Assert.That(bytes.AsSpan(20, 4).SequenceEqual("jph "u8), Is.True, "JPH brand");
    var back = Jpeg2000Reader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(back.HighThroughput, Is.True);
      Assert.That(back.PixelData, Is.EqualTo(pixels));
    });
  }

  [Test]
  public void Writer_RoundTripsNoiseLosslessly() {
    // Full-range noise drives every quad to large exponents and the UVLC extension codes.
    var pixels = new byte[40 * 40 * 3];
    new Random(5).NextBytes(pixels);
    var file = new Jpeg2000File {
      Width = 40, Height = 40, ComponentCount = 3, BitsPerComponent = 8, DecompositionLevels = 2,
      PixelData = pixels, HighThroughput = true,
    };
    Assert.That(Jpeg2000Reader.FromBytes(Jpeg2000Writer.ToCodestreamBytes(file)).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void Truncated_IsRefused() {
    var bytes = _Fixture("ht-rev53.jph");
    for (var cut = 40; cut < bytes.Length - 2; cut += 37)
      Assert.That(() => Jpeg2000Reader.FromBytes(bytes[..cut]), Throws.InstanceOf<Exception>(), $"cut at {cut}");
  }

  [Test]
  public void HtMixedCodeBlocks_AreRefusedByName() {
    var bytes = _Fixture("ht-rev53-plasma.j2c");
    var cod = bytes.AsSpan().IndexOf(new byte[] { 0xFF, 0x52 });
    // COD: marker(2) Lcod(2) Scod(1) SGcod(4) SPcod: levels, xcb, ycb, style.
    bytes[cod + 12] |= 0x80;
    var error = Assert.Throws<NotSupportedException>(() => Jpeg2000Reader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("0x").Or.Contain("HTMIXED").IgnoreCase);
  }
}
