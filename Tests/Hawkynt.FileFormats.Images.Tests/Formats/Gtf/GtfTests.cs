using System;
using System.IO;
using System.Linq;
using FileFormat.Dds;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gtf.Tests;

[TestFixture]
public sealed class GtfTests {

  private static byte[] _Bytes(params GtfTexture[] textures) => GtfWriter.ToBytes(new GtfFile { Version = GtfFile.DefaultVersion, Textures = textures });

  private static byte[] _Decode(GtfTexture texture) => GtfFile.ToRawImage(GtfReader.FromBytes(_Bytes(texture))).PixelData;

  private static GtfTexture _Linear(byte format, int width, int height, int pitch, byte[] data, uint remap = GtfTexture.IdentityRemap)
    => new() { Format = (byte)(format | GtfTexture.LinearFlag), Width = width, Height = height, Pitch = (uint)pitch, Remap = remap, Data = data };

  [Test]
  [Category("Unit")]
  public void Header_BigEndianFieldsAndConsistencyDetection() {
    var bytes = _Bytes(_Linear(GtfFile.FormatA8R8G8B8, 4, 2, 16, new byte[32]));
    var file = GtfReader.FromBytes(bytes);
    var texture = file.Textures[0];
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0x02, 0x02, 0x00, 0x00 }));
      Assert.That(bytes.AsSpan(8, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 1 }));
      Assert.That(bytes.AsSpan(16, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 128 }));
      Assert.That(bytes[24], Is.EqualTo(0xA5));
      Assert.That((texture.Width, texture.Height, texture.Pitch, texture.Remap), Is.EqualTo((4, 2, 16u, GtfTexture.IdentityRemap)));
      Assert.That(texture.IsLinear, Is.True);
      Assert.That(GtfFile.MatchesSignature(bytes), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Gtf));
      Assert.That(GtfFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(4));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignFiles_AreNotTakenForGtf() {
    var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(new byte[200]).ToArray();
    var zeros = new byte[256];
    var gtf = _Bytes(_Linear(GtfFile.FormatA8R8G8B8, 4, 2, 16, new byte[32]));
    var badFormat = (byte[])gtf.Clone();
    badFormat[24] = 0x05;
    Assert.Multiple(() => {
      Assert.That(GtfFile.MatchesSignature(png), Is.False);
      Assert.That(GtfFile.MatchesSignature(zeros), Is.False);
      Assert.That(GtfFile.MatchesSignature(badFormat), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(png), Is.EqualTo(ImageFormat.Png));
    });
  }

  [TestCase(GtfFile.FormatA8R8G8B8, new byte[] { 0x40, 0x10, 0x20, 0x30 }, new byte[] { 0x10, 0x20, 0x30, 0x40 })]
  [TestCase(GtfFile.FormatD8R8G8B8, new byte[] { 0x40, 0x10, 0x20, 0x30 }, new byte[] { 0x10, 0x20, 0x30, 255 })]
  [TestCase(GtfFile.FormatR5G6B5, new byte[] { 0xF8, 0x00 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GtfFile.FormatR5G6B5, new byte[] { 0x00, 0x1F }, new byte[] { 0, 0, 255, 255 })]
  [TestCase(GtfFile.FormatA1R5G5B5, new byte[] { 0xFC, 0x00 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GtfFile.FormatA1R5G5B5, new byte[] { 0x03, 0xE0 }, new byte[] { 0, 255, 0, 0 })]
  [TestCase(GtfFile.FormatD1R5G5B5, new byte[] { 0x00, 0x1F }, new byte[] { 0, 0, 255, 255 })]
  [TestCase(GtfFile.FormatR5G5B5A1, new byte[] { 0xF8, 0x01 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GtfFile.FormatA4R4G4B4, new byte[] { 0x8F, 0x00 }, new byte[] { 255, 0, 0, 136 })]
  [TestCase(GtfFile.FormatB8, new byte[] { 0x55 }, new byte[] { 0x55, 0x55, 0x55, 0x55 })]
  [Category("Unit")]
  public void Texels_AreBigEndian(byte format, byte[] texel, byte[] rgba)
    => Assert.That(_Decode(_Linear(format, 1, 1, texel.Length, texel)), Is.EqualTo(rgba));

  /// <summary>Remap words as GtfDdsSharp writes them for L8 (1BBB) and R8 (B000) sources.</summary>
  [TestCase(0x40FFu, new byte[] { 0x55, 0x55, 0x55, 255 })]  // A one, R/G/B from B
  [TestCase(0x02FFu, new byte[] { 0, 0, 0, 0x55 })]          // A from B, R/G/B zero
  [Category("Unit")]
  public void Remap_RoutesChannels(uint remap, byte[] rgba) {
    // Selectors: every output reads B (3); kinds: A as given in bits 8–9, the rest from bits 10–15.
    var word = remap == 0x40FFu
      ? 0xFFu | 1u << 8 | 2u << 10 | 2u << 12 | 2u << 14
      : 0xFFu | 2u << 8;
    Assert.That(_Decode(_Linear(GtfFile.FormatB8, 1, 1, 1, [0x55], word)), Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void Swizzled_UsesRsxMortonOrder() {
    const int width = 8, height = 4;
    var rows = Enumerable.Range(0, width * height * 4).Select(static i => (byte)(i * 9 + 2)).ToArray();
    var stored = new byte[rows.Length];
    TextureSwizzle.FromRows(rows, stored, width, height, 4, static (x, y) => TextureSwizzle.RsxSwizzledIndex(x, y, width, height));
    var argb = new byte[stored.Length];
    for (var i = 0; i < argb.Length; i += 4) {
      argb[i] = stored[i + 3];
      argb[i + 1] = stored[i];
      argb[i + 2] = stored[i + 1];
      argb[i + 3] = stored[i + 2];
    }
    var texture = new GtfTexture { Format = GtfFile.FormatA8R8G8B8, Width = width, Height = height, Data = argb };
    Assert.That(_Decode(texture), Is.EqualTo(rows));
  }

  [Test]
  [Category("Unit")]
  public void LinearPitch_SkipsRowPadding() {
    var data = new byte[3 * 8];
    data[8] = 0x80; // row 1, texel 0: A
    data[9] = 0x11;
    Assert.That(_Decode(_Linear(GtfFile.FormatA8R8G8B8, 1, 3, 8, data))[4..8], Is.EqualTo(new byte[] { 0x11, 0, 0, 0x80 }));
  }

  [Test]
  [Category("Unit")]
  public void Dxt_BlocksAreNeverSwizzled() {
    // 8×8 texels: blocks in row order even without the linear bit.
    var data = new byte[4 * 8];
    byte[] red = [0x00, 0xF8, 0x00, 0x00, 0, 0, 0, 0];
    red.CopyTo(data, 2 * 8); // block (0, 1)
    var texture = new GtfTexture { Format = GtfFile.FormatDxt1, Width = 8, Height = 8, Data = data };
    var decoded = _Decode(texture);
    Assert.Multiple(() => {
      Assert.That(decoded[(4 * 8) * 4], Is.EqualTo(255));
      Assert.That(decoded[4 * 4], Is.EqualTo(0));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughRawImage() {
    var pixels = Enumerable.Range(0, 5 * 3 * 4).Select(static i => (byte)(i * 23)).ToArray();
    var image = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Rgba32, PixelData = pixels };
    var back = GtfFile.ToRawImage(GtfReader.FromBytes(GtfWriter.ToBytes(GtfFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndAbsurdInput_IsRefused() {
    var bytes = _Bytes(_Linear(GtfFile.FormatA8R8G8B8, 4, 4, 16, new byte[64]));
    var tooMany = (byte[])bytes.Clone();
    tooMany[10] = 1;
    var tooWide = (byte[])bytes.Clone();
    tooWide[32] = 0x40;
    tooWide[33] = 0x01;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => GtfReader.FromBytes(bytes[..100]));
      Assert.Throws<InvalidDataException>(() => GtfReader.FromBytes(bytes[..20]));
      Assert.Throws<InvalidDataException>(() => GtfReader.FromBytes(tooMany));
      Assert.Throws<InvalidDataException>(() => GtfReader.FromBytes(tooWide));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedFormats_AreRefusedByName() {
    var texture = _Linear(0x9A, 1, 1, 8, new byte[8]);
    Assert.That(() => _Decode(texture), Throws.TypeOf<NotSupportedException>().With.Message.Contains("not decoded"));
  }

  private static string _Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "GtfFixtures", name);

  /// <summary>
  /// GTFs GtfDdsSharp wrote from synthetic DDS files (16×8 and 8×16 swizzled where the format allows,
  /// 16×8 linear, 12×10 which it always writes linear). Uncompressed sources are held to RGBA
  /// computed from the source texels; DXT sources to this repository's DDS decode of the source.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void GtfDdsSharpOutput_DecodesToTheSourcePixels(
    [Values("a8r8g8b8", "x8r8g8b8", "r5g6b5", "a1r5g5b5", "a4r4g4b4", "l8", "dxt1", "dxt3", "dxt5")] string format,
    [Values("16x8", "16x8_lin", "8x16", "12x10")] string variant) {
    var size = variant.Replace("_lin", string.Empty);
    var image = GtfFile.ToRawImage(GtfReader.FromFile(new FileInfo(_Fixture($"{format}_{variant}.gtf"))));
    byte[] expected;
    if (format.StartsWith("dxt")) {
      var dds = DdsFile.ToRawImage(DdsReader.FromFile(new FileInfo(_Fixture($"{format}_{size}.dds"))));
      expected = PixelConverter.Convert(dds, PixelFormat.Rgba32).PixelData;
    } else
      expected = File.ReadAllBytes(_Fixture($"{format}_{size}.rgba"));

    var parts = size.Split('x');
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((int.Parse(parts[0]), int.Parse(parts[1]))));
      Assert.That(image.PixelData, Is.EqualTo(expected));
    });
  }
}
