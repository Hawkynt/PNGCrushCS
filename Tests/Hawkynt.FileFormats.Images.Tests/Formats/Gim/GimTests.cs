using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gim.Tests;

[TestFixture]
public sealed class GimTests {

  private static GimPicture _Picture(GimPixelFormat format, int width, int height, byte[] rows, int heightAlign = 1)
    => new() { PixelFormat = format, Width = width, Height = height, HeightAlignment = heightAlign, PixelData = rows };

  /// <summary>Stored rows padded to the 16-byte pitch alignment, the given bytes at the start of row 0.</summary>
  private static byte[] _Row(params byte[] first) {
    var data = new byte[16];
    first.CopyTo(data, 0);
    return data;
  }

  private static byte[] _Decode(GimPicture picture, bool bigEndian = false) {
    var bytes = GimWriter.ToBytes(new GimFile { BigEndian = bigEndian, Pictures = [picture] });
    return GimFile.ToRawImage(GimReader.FromBytes(bytes)).PixelData;
  }

  [Test]
  [Category("Unit")]
  public void Header_LittleAndBigEndianSignaturesAndFields() {
    var picture = _Picture(GimPixelFormat.Rgba8888, 3, 2, new byte[32]);
    var little = GimWriter.ToBytes(new GimFile { Pictures = [picture], OriginalName = "a.png", Program = "test" });
    var big = GimWriter.ToBytes(new GimFile { BigEndian = true, Pictures = [picture] });
    var readLittle = GimReader.FromBytes(little);
    var readBig = GimReader.FromBytes(big);
    Assert.Multiple(() => {
      Assert.That(little.AsSpan(0, 12).ToArray(), Is.EqualTo("MIG.00.1PSP\0"u8.ToArray()));
      Assert.That(big.AsSpan(0, 8).ToArray(), Is.EqualTo(".GIM1.00"u8.ToArray()));
      Assert.That(little[0x10], Is.EqualTo(0x02));
      Assert.That(big[0x11], Is.EqualTo(0x02));
      Assert.That(readLittle.BigEndian, Is.False);
      Assert.That(readBig.BigEndian, Is.True);
      Assert.That((readLittle.Width, readLittle.Height), Is.EqualTo((3, 2)));
      Assert.That((readBig.Width, readBig.Height), Is.EqualTo((3, 2)));
      Assert.That(readLittle.OriginalName, Is.EqualTo("a.png"));
      Assert.That(readLittle.Program, Is.EqualTo("test"));
      Assert.That(readLittle.Pictures[0].PixelFormat, Is.EqualTo(GimPixelFormat.Rgba8888));
      Assert.That(FormatRegistry.DetectFromBytes(little), Is.EqualTo(ImageFormat.Gim));
      Assert.That(FormatRegistry.DetectFromBytes(big), Is.EqualTo(ImageFormat.Gim));
      var info = GimFile.ReadImageInfo(little);
      Assert.That(info, Is.Not.Null);
      Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel), Is.EqualTo((3, 2, 32)));
    });
  }

  [TestCase(GimPixelFormat.Rgba5650, new byte[] { 0x1F, 0x00 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GimPixelFormat.Rgba5650, new byte[] { 0xE0, 0x07 }, new byte[] { 0, 255, 0, 255 })]
  [TestCase(GimPixelFormat.Rgba5650, new byte[] { 0x00, 0xF8 }, new byte[] { 0, 0, 255, 255 })]
  [TestCase(GimPixelFormat.Rgba5650, new byte[] { 0x10, 0x00 }, new byte[] { 131, 0, 0, 255 })]
  [TestCase(GimPixelFormat.Rgba5551, new byte[] { 0x1F, 0x80 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GimPixelFormat.Rgba5551, new byte[] { 0x00, 0x7C }, new byte[] { 0, 0, 255, 0 })]
  [TestCase(GimPixelFormat.Rgba4444, new byte[] { 0x0F, 0xF0 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GimPixelFormat.Rgba4444, new byte[] { 0x50, 0x0A }, new byte[] { 0, 85, 170, 0 })]
  [TestCase(GimPixelFormat.Rgba8888, new byte[] { 0x10, 0x20, 0x30, 0x40 }, new byte[] { 0x10, 0x20, 0x30, 0x40 })]
  [Category("Unit")]
  public void DirectColour_KnownVectors(GimPixelFormat format, byte[] stored, byte[] rgba) {
    var decoded = _Decode(_Picture(format, 1, 1, _Row(stored)));
    Assert.That(decoded, Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void Index4_LowNibbleIsTheLeftPixel() {
    var palette = new byte[16 * 4];
    for (var i = 0; i < 16; ++i)
      palette[i * 4] = (byte)(i * 16);
    var picture = _Picture(GimPixelFormat.Index4, 2, 1, _Row(0x21)) with { Palette = palette, PaletteFormat = GimPixelFormat.Rgba8888 };
    Assert.That(_Decode(picture), Is.EqualTo(new byte[] { 16, 0, 0, 0, 32, 0, 0, 0 }));
  }

  [TestCase(GimPixelFormat.Index8, new byte[] { 1 })]
  [TestCase(GimPixelFormat.Index16, new byte[] { 1, 0 })]
  [TestCase(GimPixelFormat.Index32, new byte[] { 1, 0, 0, 0 })]
  [Category("Unit")]
  public void WiderIndices_ReadLittleEndianIndexIntoA5650Palette(GimPixelFormat format, byte[] index) {
    var picture = _Picture(format, 1, 1, _Row(index)) with { Palette = [0x00, 0x00, 0x1F, 0x00], PaletteFormat = GimPixelFormat.Rgba5650 };
    Assert.That(_Decode(picture), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Dxt1_PspBlockStoresIndicesBeforeEndpoints() {
    // Indices 0 (colour 0) for the first texel, 1 (colour 1) for the second; colour 0 red, colour 1 blue.
    byte[] block = [0x04, 0x00, 0x00, 0x00, 0x00, 0xF8, 0x1F, 0x00];
    var stored = new byte[16 * 4];
    block.CopyTo(stored, 0);
    var decoded = _Decode(_Picture(GimPixelFormat.Dxt1, 4, 4, stored));
    Assert.Multiple(() => {
      Assert.That(decoded[..4], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(decoded[4..8], Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dxt3_PspBlockStoresColourBeforeAlpha() {
    var stored = new byte[16 * 8];
    byte[] block = [0, 0, 0, 0, 0xE0, 0x07, 0, 0, 0x0F, 0, 0, 0, 0, 0, 0, 0];
    block.CopyTo(stored, 0);
    var decoded = _Decode(_Picture(GimPixelFormat.Dxt3, 4, 4, stored));
    Assert.Multiple(() => {
      Assert.That(decoded[..4], Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
      Assert.That(decoded[4..8], Is.EqualTo(new byte[] { 0, 255, 0, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dxt5_PspBlockStoresAlphaEndpointsLast() {
    var stored = new byte[16 * 8];
    byte[] block = [0, 0, 0, 0, 0x1F, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x80, 0x10];
    block.CopyTo(stored, 0);
    var decoded = _Decode(_Picture(GimPixelFormat.Dxt5, 4, 4, stored));
    Assert.That(decoded[..4], Is.EqualTo(new byte[] { 0, 0, 255, 0x80 }));
  }

  [Test]
  [Category("Unit")]
  public void Swizzled_DecodesToTheSameRowsAsLinear() {
    const int width = 8, height = 8;
    var linear = Enumerable.Range(0, width * height * 4).Select(static i => (byte)(i * 13 + 1)).ToArray();
    var stored = new byte[linear.Length];
    TextureSwizzle.PspSwizzle(linear, stored, width * 4, height);
    var picture = _Picture(GimPixelFormat.Rgba8888, width, height, stored, 8) with { Swizzled = true };
    Assert.That(_Decode(picture), Is.EqualTo(linear));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void RoundTrip_ThroughRawImage(bool bigEndian) {
    var pixels = Enumerable.Range(0, 5 * 3 * 4).Select(static i => (byte)(i * 31)).ToArray();
    var image = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Rgba32, PixelData = pixels };
    var file = GimFile.FromRawImage(image) with { BigEndian = bigEndian };
    var back = GimFile.ToRawImage(GimReader.FromBytes(GimWriter.ToBytes(file)));
    Assert.Multiple(() => {
      Assert.That((back.Width, back.Height), Is.EqualTo((5, 3)));
      Assert.That(back.PixelData, Is.EqualTo(pixels));
    });
  }

  [Test]
  [Category("Unit")]
  public void MultiplePictures_AreSeparateImages() {
    var first = _Picture(GimPixelFormat.Rgba8888, 1, 1, _Row(1, 2, 3, 4));
    var second = _Picture(GimPixelFormat.Rgba8888, 2, 1, _Row(5, 6, 7, 8, 9, 10, 11, 12));
    var file = GimReader.FromBytes(GimWriter.ToBytes(new GimFile { Pictures = [first, second] }));
    Assert.Multiple(() => {
      Assert.That(GimFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(GimFile.ToRawImage(file, 1).PixelData, Is.EqualTo(new byte[] { 5, 6, 7, 8, 9, 10, 11, 12 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndForeignInput_IsRefused() {
    var bytes = GimWriter.ToBytes(GimFile.FromRawImage(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgba32, PixelData = new byte[64] }));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => GimReader.FromBytes(bytes[..(bytes.Length - 8)]));
      Assert.Throws<InvalidDataException>(() => GimReader.FromBytes(bytes[..20]));
      Assert.Throws<InvalidDataException>(() => GimReader.FromBytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[40]]));
      Assert.That(GimFile.ReadImageInfo(bytes[..20]), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdDimensions_AreRefusedBeforeAllocating() {
    var bytes = GimWriter.ToBytes(GimFile.FromRawImage(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgba32, PixelData = new byte[64] }));

    // Image block header: width and height at block payload + 8 and + 10 (chunk at 0x30, payload at +0x10).
    bytes[0x30 + 0x10 + 8] = 0xFF;
    bytes[0x30 + 0x10 + 9] = 0xFF;
    bytes[0x30 + 0x10 + 10] = 0xFF;
    bytes[0x30 + 0x10 + 11] = 0xFF;
    Assert.Throws<InvalidDataException>(() => GimReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void SwizzledDxt_IsRefusedByName() {
    var picture = _Picture(GimPixelFormat.Dxt1, 4, 8, new byte[16 * 8], 8) with { Swizzled = true };
    var file = GimReader.FromBytes(GimWriter.ToBytes(new GimFile { Pictures = [picture] }));
    Assert.That(() => GimFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains("Swizzled DXT"));
  }

  /// <summary>
  /// GIMs PuyoTools wrote from one synthetic 12×10 picture in every format it encodes, swizzled
  /// and not, little- and big-endian, each beside PuyoTools' own decode of the file.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void PuyoToolsOutput_DecodesLikePuyoTools(
    [Values("rgba8888", "rgba4444", "rgba5551", "rgb565", "index4_8888", "index8_5551", "index8_4444", "index8_565")] string format,
    [Values("", "_swz")] string swizzle,
    [Values("", "_be")] string endian) {
    var folder = Path.Combine(TestContext.CurrentContext.TestDirectory, "GimFixtures");
    var name = format + swizzle + endian;
    var file = GimReader.FromFile(new FileInfo(Path.Combine(folder, name + ".gim")));
    var image = GimFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.BigEndian, Is.EqualTo(endian.Length > 0));
      Assert.That(file.Pictures[0].Swizzled, Is.EqualTo(swizzle.Length > 0));
      Assert.That((image.Width, image.Height), Is.EqualTo((12, 10)));
      Assert.That(image.PixelData, Is.EqualTo(File.ReadAllBytes(Path.Combine(folder, name + ".rgba"))));
    });
  }
}
