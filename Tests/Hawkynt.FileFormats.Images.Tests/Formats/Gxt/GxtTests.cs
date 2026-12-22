using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gxt.Tests;

[TestFixture]
public sealed class GxtTests {

  private static GxtFile _File(params GxtTexture[] textures) => new() {
    Version = GxtFile.Version301, Textures = textures, P4Palettes = [], P8Palettes = [], Extra = [],
  };

  private static byte[] _Decode(GxtTexture texture) => GxtFile.ToRawImage(GxtReader.FromBytes(GxtWriter.ToBytes(_File(texture)))).PixelData;

  private static GxtTexture _Linear(uint format, int width, byte[] data) => new() {
    Type = GxtTexture.TypeLinear, Format = format, Width = width, Height = 1, Data = data,
  };

  [Test]
  [Category("Unit")]
  public void Header_FieldsSurviveAndDetectBySignature() {
    var bytes = GxtWriter.ToBytes(_File(new GxtTexture {
      Type = GxtTexture.TypeSwizzled, Format = 0x0C001000, Width = 4, Height = 2, MipCount = 1, Data = new byte[4 * 2 * 4],
    }));
    var file = GxtReader.FromBytes(bytes);
    var texture = file.Textures[0];
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 8).ToArray(), Is.EqualTo(new byte[] { (byte)'G', (byte)'X', (byte)'T', 0, 3, 0, 0, 0x10 }));
      Assert.That(file.Version, Is.EqualTo(GxtFile.Version301));
      Assert.That((texture.Type, texture.Format, texture.Width, texture.Height), Is.EqualTo((0u, 0x0C001000u, 4, 2)));
      Assert.That(texture.BaseFormat, Is.EqualTo(0x0C000000u));
      Assert.That(texture.Swizzle, Is.EqualTo(1));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Gxt));
      Assert.That(GxtFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(4));
    });
  }

  /// <summary>Component orders: the swizzle names the fields from the most significant end.</summary>
  [TestCase(0x0C000000u, new byte[] { 1, 2, 3, 4 }, new byte[] { 1, 2, 3, 4 })]           // U8U8U8U8_ABGR
  [TestCase(0x0C001000u, new byte[] { 1, 2, 3, 4 }, new byte[] { 3, 2, 1, 4 })]           // U8U8U8U8_ARGB
  [TestCase(0x0C002000u, new byte[] { 1, 2, 3, 4 }, new byte[] { 4, 3, 2, 1 })]           // U8U8U8U8_RGBA
  [TestCase(0x0C003000u, new byte[] { 1, 2, 3, 4 }, new byte[] { 2, 3, 4, 1 })]           // U8U8U8U8_BGRA
  [TestCase(0x0C004000u, new byte[] { 1, 2, 3, 4 }, new byte[] { 1, 2, 3, 255 })]         // X8U8U8U8_1BGR
  [TestCase(0x0C006000u, new byte[] { 1, 2, 3, 4 }, new byte[] { 4, 3, 2, 255 })]         // U8U8U8X8_RGB1
  [TestCase(0x05001000u, new byte[] { 0x00, 0xF8, 0, 0 }, new byte[] { 255, 0, 0, 255 })] // U5U6U5_RGB
  [TestCase(0x05000000u, new byte[] { 0x00, 0xF8, 0, 0 }, new byte[] { 0, 0, 255, 255 })] // U5U6U5_BGR
  [TestCase(0x04001000u, new byte[] { 0x00, 0xFC, 0, 0 }, new byte[] { 255, 0, 0, 255 })] // U1U5U5U5_ARGB
  [TestCase(0x04002000u, new byte[] { 0x01, 0xF8, 0, 0 }, new byte[] { 255, 0, 0, 255 })] // U5U5U5U1_RGBA
  [TestCase(0x02001000u, new byte[] { 0x0F, 0x80, 0, 0 }, new byte[] { 0, 0, 255, 136 })] // U4U4U4U4_ARGB
  [TestCase(0x00005000u, new byte[] { 9, 0, 0, 0 }, new byte[] { 9, 9, 9, 255 })]          // U8_1RRR (L8)
  [TestCase(0x00006000u, new byte[] { 9, 0, 0, 0 }, new byte[] { 0, 0, 0, 9 })]            // U8_R000 (A8)
  [TestCase(0x07002000u, new byte[] { 7, 8, 0, 0 }, new byte[] { 7, 7, 7, 8 })]            // U8U8_GRRR
  [TestCase(0x98001000u, new byte[] { 1, 2, 3, 0 }, new byte[] { 3, 2, 1, 255 })]          // U8U8U8_RGB
  [Category("Unit")]
  public void PlainFormats_KnownVectors(uint format, byte[] texel, byte[] rgba) {
    var bits = (format >> 24) switch { 0x00 => 8, 0x0C => 32, 0x98 => 24, _ => 16 };
    var data = new byte[8 * bits / 8];
    texel.AsSpan(0, bits / 8).CopyTo(data);
    Assert.That(_Decode(_Linear(format, 1, data)), Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void P4_IndexesTheSharedPaletteLowNibbleFirst() {
    var palette = new byte[GxtReader.P4PaletteSize];
    palette[1 * 4] = 10; // entry 1: R=10 in ABGR order
    palette[2 * 4 + 1] = 20; // entry 2: G=20
    var file = new GxtFile {
      Version = GxtFile.Version301, P4Palettes = [palette], P8Palettes = [], Extra = [],
      Textures = [new GxtTexture { Type = GxtTexture.TypeLinear, Format = 0x94000000, Width = 2, Height = 1, PaletteIndex = 0, Data = [0x21, 0, 0, 0] }],
    };
    var decoded = GxtFile.ToRawImage(GxtReader.FromBytes(GxtWriter.ToBytes(file))).PixelData;
    Assert.That(decoded, Is.EqualTo(new byte[] { 10, 0, 0, 0, 0, 20, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void Swizzled_ReordersTexelsInVitaMortonOrder() {
    const int width = 8, height = 4;
    var rows = Enumerable.Range(0, width * height * 4).Select(static i => (byte)(i * 3 + 1)).ToArray();
    var stored = new byte[rows.Length];
    TextureSwizzle.FromRows(rows, stored, width, height, 4, static (x, y) => TextureSwizzle.VitaSwizzledIndex(x, y, width, height));
    var texture = new GxtTexture { Type = GxtTexture.TypeSwizzled, Format = 0x0C000000, Width = width, Height = height, Data = stored };
    Assert.Multiple(() => {
      Assert.That(_Decode(texture), Is.EqualTo(rows));
      Assert.That(_Decode(texture with { Type = GxtTexture.TypeSwizzledArbitrary }), Is.EqualTo(rows));
    });
  }

  [Test]
  [Category("Unit")]
  public void SwizzledArbitrary_PadsToPowersOfTwo() {
    // 3×3 is stored as a 4×4 Morton square; texel (2, 1) sits at index 6 of it.
    var stored = new byte[16 * 4];
    stored[TextureSwizzle.VitaSwizzledIndex(2, 1, 4, 4) * 4] = 99;
    var texture = new GxtTexture { Type = GxtTexture.TypeSwizzledArbitrary, Format = 0x0C000000, Width = 3, Height = 3, Data = stored };
    Assert.That(_Decode(texture)[(1 * 3 + 2) * 4], Is.EqualTo(99));
  }

  [Test]
  [Category("Unit")]
  public void Tiled_ReadsThirtyTwoSquareTiles() {
    const int width = 40, height = 2;
    var stored = new byte[2 * 32 * 32];
    stored[TextureSwizzle.VitaTiledIndex(33, 1, width)] = 77;
    var texture = new GxtTexture { Type = GxtTexture.TypeTiled, Format = 0x00003000, Width = width, Height = height, Data = stored };
    Assert.That(_Decode(texture)[(1 * width + 33) * 4], Is.EqualTo(77));
  }

  [Test]
  [Category("Unit")]
  public void Ubc1_SwizzledBlocks() {
    // 8×8 texels = 2×2 blocks; block (1, 0) is red, every other block black.
    var stored = new byte[4 * 8];
    byte[] red = [0x00, 0xF8, 0x00, 0x00, 0, 0, 0, 0];
    red.CopyTo(stored, TextureSwizzle.VitaSwizzledIndex(1, 0, 2, 2) * 8);
    var texture = new GxtTexture { Type = GxtTexture.TypeSwizzled, Format = 0x85000000, Width = 8, Height = 8, Data = stored };
    var decoded = _Decode(texture);
    Assert.Multiple(() => {
      Assert.That(decoded[(0 * 8 + 4) * 4], Is.EqualTo(255));
      Assert.That(decoded[0], Is.EqualTo(0));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughRawImage() {
    var pixels = Enumerable.Range(0, 5 * 3 * 4).Select(static i => (byte)(i * 17)).ToArray();
    var image = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Rgba32, PixelData = pixels };
    var file = GxtReader.FromBytes(GxtWriter.ToBytes(GxtFile.FromRawImage(image)));
    var back = GxtFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.Textures[0].Type, Is.EqualTo(GxtTexture.TypeLinear));
      Assert.That(back.PixelData, Is.EqualTo(pixels));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedForeignAndAbsurdInput_IsRefused() {
    var bytes = GxtWriter.ToBytes(GxtFile.FromRawImage(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgba32, PixelData = new byte[256] }));
    var huge = (byte[])bytes.Clone();
    huge[0x38] = 0xFF;
    huge[0x39] = 0xFF;
    huge[0x3A] = 0xFF;
    huge[0x3B] = 0xFF;
    var manyTextures = (byte[])bytes.Clone();
    manyTextures[8] = 0xFF;
    manyTextures[11] = 0x7F;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => GxtReader.FromBytes(bytes[..(bytes.Length - 1)]));
      Assert.Throws<InvalidDataException>(() => GxtReader.FromBytes(bytes[..16]));
      Assert.Throws<InvalidDataException>(() => GxtReader.FromBytes("DDS \0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0"u8.ToArray()));
      Assert.Throws<InvalidDataException>(() => GxtReader.FromBytes(manyTextures));
      Assert.Throws<InvalidDataException>(() => GxtFile.ToRawImage(GxtReader.FromBytes(huge)));
    });
  }

  [TestCase(0x82000000u, "PVRTC-II")]
  [TestCase(0x92000000u, "YUV")]
  [TestCase(0x0B000000u, "not decoded")]
  [Category("Unit")]
  public void UnsupportedFormats_AreRefusedByName(uint format, string message) {
    var texture = new GxtTexture { Type = GxtTexture.TypeLinear, Format = format, Width = 8, Height = 8, Data = new byte[512] };
    Assert.That(() => _Decode(texture), Throws.TypeOf<NotSupportedException>().With.Message.Contains(message));
  }

  /// <summary>
  /// Real files from netwarm007/GameEngineFromScratch (MIT), Asset/Textures; set
  /// <c>SONY_TEXTURE_SAMPLES</c> to a folder holding them. Expected hashes are of this decoder's
  /// RGBA output, captured after the colour file was checked against the repository's own
  /// <c>icelogo-color.bmp</c> box-filtered to 256×256 (mean absolute error 2.8 of 255; the
  /// transposed Morton order gives 42) and the normal map against <c>icelogo-normal.bmp</c> (1.4).
  /// </summary>
  [TestCase("icelogo-color.gxt", 256, 256, "51CBCDCE0DE23BAAD595DFE462E9F5F4B170936C28696A5C82AB28BD0D7B7932")]
  [TestCase("icelogo-normal.gxt", 256, 256, "8D8C3736396CE9C84F8E7BE88D523BB94DCF1674B6CD3A39A0AF15E8279DC80A")]
  [TestCase("cubemap.gxt", 256, 256, "079D1B5B4A8E1631FC3064F679B28B8017540FD14D43AD01C9897E6A47805350")]
  [Category("Unit")]
  public void RealSamples_DecodeToCapturedHashes(string name, int width, int height, string sha256) {
    var folder = Environment.GetEnvironmentVariable("SONY_TEXTURE_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, name);
    if (path == null || !File.Exists(path))
      Assert.Ignore("SONY_TEXTURE_SAMPLES does not point at the GameEngineFromScratch textures.");

    var image = GxtFile.ToRawImage(GxtReader.FromFile(new FileInfo(path)));
    var hash = Convert.ToHexString(SHA256.HashData(image.PixelData));
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((width, height)));
      Assert.That(hash, Is.EqualTo(sha256));
    });
  }
}
