using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;

namespace FileFormat.GodotTexture.Tests;

[TestFixture]
public sealed class GodotTextureTests {

  private static GodotTextureFile _Raw4(GodotImageFormat format, int width, int height, byte[] texels) => new() {
    EngineVersion = 4, Width = width, Height = height, StoredWidth = width, StoredHeight = height,
    DataFormat = GodotDataFormat.Image, ImageFormat = format, Payloads = [texels],
  };

  private static GodotTextureFile _Raw3(GodotImageFormat format, int width, int height, byte[] texels) => new() {
    EngineVersion = 3, Width = width, Height = height, StoredWidth = width, StoredHeight = height,
    DataFormat = GodotDataFormat.Image, ImageFormat = format, Payloads = [texels],
  };

  private static RawImage _Decode(GodotTextureFile file) => GodotTextureFile.ToRawImage(GodotTextureReader.FromBytes(GodotTextureWriter.ToBytes(file)));

  private static byte[] _PngPayload(RawImage image) => [.. "PNG "u8, .. PngWriter.ToBytes(PngFile.FromRawImage(image))];

  [Test]
  [Category("Unit")]
  public void Godot4Header_FieldsAndDetection() {
    var bytes = GodotTextureWriter.ToBytes(_Raw4(GodotImageFormat.RGBA8, 2, 1, [1, 2, 3, 4, 5, 6, 7, 8]));
    var file = GodotTextureReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo("GST2"u8.ToArray()));
      Assert.That(BitConverter.ToUInt32(bytes, 4), Is.EqualTo(1u));
      Assert.That((BitConverter.ToUInt32(bytes, 8), BitConverter.ToUInt32(bytes, 12)), Is.EqualTo((2u, 1u)));
      Assert.That(BitConverter.ToInt32(bytes, 20), Is.EqualTo(-1), "mipmap limit");
      Assert.That(BitConverter.ToUInt32(bytes, 36), Is.EqualTo(0u), "DATA_FORMAT_IMAGE");
      Assert.That((BitConverter.ToUInt16(bytes, 40), BitConverter.ToUInt16(bytes, 42)), Is.EqualTo(((ushort)2, (ushort)1)));
      Assert.That(BitConverter.ToUInt32(bytes, 48), Is.EqualTo(5u), "Image::FORMAT_RGBA8");
      Assert.That((file.EngineVersion, file.DataFormat, file.ImageFormat), Is.EqualTo((4, GodotDataFormat.Image, GodotImageFormat.RGBA8)));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.GodotTexture));
      Assert.That(GodotTextureFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(2));
      Assert.That(GodotTextureFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Godot3Header_FormatWordAndDetection() {
    var bytes = GodotTextureWriter.ToBytes(_Raw3(GodotImageFormat.Rgba5551, 1, 1, [0x01, 0xF8]) with { TextureFlags = 7 });
    var file = GodotTextureReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo("GDST"u8.ToArray()));
      Assert.That(BitConverter.ToUInt32(bytes, 12), Is.EqualTo(7u));
      Assert.That(BitConverter.ToUInt32(bytes, 16), Is.EqualTo(7u), "Godot 3 FORMAT_RGBA5551");
      Assert.That((file.EngineVersion, file.ImageFormat), Is.EqualTo((3, GodotImageFormat.Rgba5551)));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.GodotTexture));
      Assert.That(GodotTextureFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignAndLayeredFiles_AreRefused() {
    var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(new byte[200]).ToArray();
    var layered = "GSTL"u8.ToArray().Concat(new byte[60]).ToArray();
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(png), Is.EqualTo(ImageFormat.Png));
      Assert.That(() => GodotTextureReader.FromBytes(png), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => GodotTextureReader.FromBytes(layered), Throws.TypeOf<NotSupportedException>().With.Message.Contains("GSTL"));
    });
  }

  [TestCase(GodotImageFormat.L8, new byte[] { 0x40 }, new byte[] { 0x40, 0x40, 0x40, 255 })]
  [TestCase(GodotImageFormat.LA8, new byte[] { 0x40, 0x80 }, new byte[] { 0x40, 0x40, 0x40, 0x80 })]
  [TestCase(GodotImageFormat.R8, new byte[] { 0x40 }, new byte[] { 0x40, 0, 0, 255 })]
  [TestCase(GodotImageFormat.RG8, new byte[] { 0x40, 0x50 }, new byte[] { 0x40, 0x50, 0, 255 })]
  [TestCase(GodotImageFormat.RGB8, new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3, 255 })]
  [TestCase(GodotImageFormat.RGBA4444, new byte[] { 0x34, 0x12 }, new byte[] { 0x11, 0x22, 0x33, 0x44 })]
  [TestCase(GodotImageFormat.RGB565, new byte[] { 0x00, 0xF8 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GodotImageFormat.RGB565, new byte[] { 0x1F, 0x00 }, new byte[] { 0, 0, 255, 255 })]
  [TestCase(GodotImageFormat.R16, new byte[] { 0xFF, 0xFF }, new byte[] { 0xFF, 0, 0, 255 })]
  [TestCase(GodotImageFormat.RGBA16, new byte[] { 0xFF, 0xFF, 0, 0, 0, 0x80, 0xFF, 0xFF }, new byte[] { 0xFF, 0, 0x80, 0xFF })]
  [Category("Unit")]
  public void PlainFormats(GodotImageFormat format, byte[] texel, byte[] expected)
    => Assert.That(_Decode(_Raw4(format, 1, 1, texel)).ToRgba32(), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void Rgbe9995_SharesTheExponent() {
    // Exponent 16 → scale 2^(16-15-9) = 1/256; mantissas 256, 128, 0.
    var word = (16u << 27) | (0u << 18) | (128u << 9) | 256u;
    var image = _Decode(_Raw4(GodotImageFormat.RGBE9995, 1, 1, BitConverter.GetBytes(word)));
    Assert.Multiple(() => {
      Assert.That(image.Format, Is.EqualTo(PixelFormat.RgbF32));
      Assert.That(BitConverter.ToSingle(image.PixelData, 0), Is.EqualTo(1f));
      Assert.That(BitConverter.ToSingle(image.PixelData, 4), Is.EqualTo(0.5f));
      Assert.That(BitConverter.ToSingle(image.PixelData, 8), Is.EqualTo(0f));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dxt5RaAsRg_MovesAlphaToGreen() {
    // Alpha 0x80 everywhere, colour pure red.
    byte[] block = [0x80, 0x80, 0, 0, 0, 0, 0, 0, 0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0];
    var image = _Decode(_Raw4(GodotImageFormat.Dxt5RaAsRg, 4, 4, block));
    Assert.That(image.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 255, 0x80, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Godot3Pvrtc_MapsOntoItsOwnNumbers() {
    var bytes = GodotTextureWriter.ToBytes(_Raw3(GodotImageFormat.Pvrtc4, 8, 8, new byte[32]));
    Assert.Multiple(() => {
      Assert.That(BitConverter.ToUInt32(bytes, 16) & GodotTextureFile.Godot3FormatMask, Is.EqualTo(27u));
      Assert.That(GodotTextureReader.FromBytes(bytes).ImageFormat, Is.EqualTo(GodotImageFormat.Pvrtc4));
      Assert.That(GodotTextureFile.ToRawImage(GodotTextureReader.FromBytes(bytes)).Width, Is.EqualTo(8));
    });
  }

  [TestCase(GodotImageFormat.Etc2R11S)]
  [TestCase(GodotImageFormat.Astc4x4Hdr)]
  [TestCase(GodotImageFormat.RGBA16I)]
  [Category("Unit")]
  public void UnsupportedFormats_AreRefusedByName(GodotImageFormat format) {
    var file = GodotTextureReader.FromBytes(GodotTextureWriter.ToBytes(_Raw4(format, 4, 4, new byte[256])));
    Assert.That(() => GodotTextureFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains(format.ToString()));
  }

  [Test]
  [Category("Unit")]
  public void PngPayload_ConvertsToTheHeaderFormat() {
    var source = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Rgba32, PixelData = [255, 0, 0, 255, 0, 0, 255, 128] };
    var file = new GodotTextureFile {
      EngineVersion = 4, Width = 2, Height = 1, StoredWidth = 2, StoredHeight = 1,
      DataFormat = GodotDataFormat.Png, ImageFormat = GodotImageFormat.LA8, Payloads = [_PngPayload(source)],
    };
    var image = _Decode(file);

    // Rec. 709 integer weights: (13938·R + 46869·G + 4729·B + 32768) >> 16.
    Assert.That(image.ToRgba32(), Is.EqualTo(new byte[] { 54, 54, 54, 255, 18, 18, 18, 128 }));
  }

  [Test]
  [Category("Unit")]
  public void Godot3PngPayload_IsCounted() {
    var source = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 4] };
    var file = new GodotTextureFile {
      EngineVersion = 3, Width = 1, Height = 1, StoredWidth = 1, StoredHeight = 1,
      DataFormat = GodotDataFormat.Png, ImageFormat = GodotImageFormat.RGBA8, Payloads = [_PngPayload(source)],
    };
    var bytes = GodotTextureWriter.ToBytes(file);
    Assert.Multiple(() => {
      Assert.That(BitConverter.ToUInt32(bytes, 16), Is.EqualTo(GodotTextureFile.Godot3FlagPng | 5u));
      Assert.That(BitConverter.ToUInt32(bytes, 20), Is.EqualTo(1u), "picture count");
      Assert.That(GodotTextureFile.ToRawImage(GodotTextureReader.FromBytes(bytes)).ToRgba32(), Is.EqualTo(source.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void EmbeddedPngOfAnotherSize_IsRefused() {
    var source = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] };
    var file = new GodotTextureFile {
      EngineVersion = 4, Width = 1, Height = 1, StoredWidth = 1, StoredHeight = 1,
      DataFormat = GodotDataFormat.Png, ImageFormat = GodotImageFormat.RGBA8, Payloads = [_PngPayload(source)],
    };
    Assert.That(() => GodotTextureReader.FromBytes(GodotTextureWriter.ToBytes(file)), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromRawImage_IsLossless() {
    var image = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = Enumerable.Range(0, 24).Select(i => (byte)(i * 10)).ToArray() };
    var bytes = GodotTextureWriter.ToBytes(GodotTextureFile.FromRawImage(image));
    var read = GodotTextureReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(read.DataFormat, Is.EqualTo(GodotDataFormat.Png));
      Assert.That(GodotTextureFile.ToRawImage(read).ToRgba32(), Is.EqualTo(image.PixelData));
      Assert.That(GodotTextureWriter.ToBytes(read), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = GodotTextureWriter.ToBytes(GodotTextureFile.FromRawImage(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] }));
    for (var length = 0; length < bytes.Length; length += 3)
      Assert.That(() => GodotTextureFile.ToRawImage(GodotTextureReader.FromBytes(bytes[..length])), Throws.InstanceOf<InvalidDataException>(), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizes_AreRefusedBeforeAllocating() {
    var giant = GodotTextureWriter.ToBytes(_Raw4(GodotImageFormat.RGBAF, 1, 1, new byte[16]));
    BitConverter.GetBytes((ushort)65535).CopyTo(giant, 40);
    BitConverter.GetBytes((ushort)65535).CopyTo(giant, 42);
    var hugeOuter = (byte[])giant.Clone();
    BitConverter.GetBytes(uint.MaxValue).CopyTo(hugeOuter, 8);
    var sized = GodotTextureWriter.ToBytes(GodotTextureFile.FromRawImage(new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgba32, PixelData = new byte[4] }));
    BitConverter.GetBytes(int.MaxValue).CopyTo(sized, 52);
    Assert.Multiple(() => {
      Assert.That(() => GodotTextureReader.FromBytes(giant), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => GodotTextureReader.FromBytes(hugeOuter), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => GodotTextureReader.FromBytes(sized), Throws.InstanceOf<InvalidDataException>());
    });
  }
}
