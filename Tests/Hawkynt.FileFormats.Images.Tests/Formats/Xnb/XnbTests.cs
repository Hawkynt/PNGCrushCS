using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Xnb.Tests;

[TestFixture]
public sealed class XnbTests {

  private static XnbFile _Texture(XnbSurfaceFormat format, int width, int height, params byte[][] levels) => new() {
    TypeReaders = [new(XnbFile.Texture2DReaderName, 0)], Kind = XnbTextureKind.Texture2D, SurfaceFormat = format,
    Width = width, Height = height, MipCount = levels.Length, Levels = levels,
  };

  private static RawImage _Decode(XnbFile file, int index = 0) => XnbFile.ToRawImage(XnbReader.FromBytes(XnbWriter.ToBytes(file)), index);

  /// <summary>Re-packs an uncompressed file's content as one literal-only LZ4 block under the MonoGame flag.</summary>
  private static byte[] _Lz4(byte[] plain) {
    var content = plain.AsSpan(10);
    var packed = Lz4Block.PackLiteralOnly(content);
    var bytes = new byte[14 + packed.Length];
    plain.AsSpan(0, 10).CopyTo(bytes);
    bytes[5] |= XnbFile.FlagLz4;
    BitConverter.GetBytes(bytes.Length).CopyTo(bytes, 6);
    BitConverter.GetBytes(content.Length).CopyTo(bytes, 10);
    packed.CopyTo(bytes, 14);
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void Header_TypeReadersAndDetection() {
    var bytes = XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.Color, 2, 1, [1, 2, 3, 4, 5, 6, 7, 8]));
    var file = XnbReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 6).ToArray(), Is.EqualTo(new byte[] { (byte)'X', (byte)'N', (byte)'B', (byte)'w', 5, 0 }));
      Assert.That(BitConverter.ToInt32(bytes, 6), Is.EqualTo(bytes.Length));
      Assert.That(bytes[10], Is.EqualTo(1), "one type reader");
      Assert.That(file.TypeReaders.Single().Name, Does.StartWith("Microsoft.Xna.Framework.Content.Texture2DReader"));
      Assert.That((file.Kind, file.SurfaceFormat, file.Width, file.Height, file.MipCount), Is.EqualTo((XnbTextureKind.Texture2D, XnbSurfaceFormat.Color, 2, 1, 1)));
      Assert.That(XnbFile.MatchesSignature(bytes), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Xnb));
      Assert.That(XnbFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignFiles_AreNotTakenForXnb() {
    var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(new byte[200]).ToArray();
    var version3 = XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.Color, 1, 1, new byte[4]));
    version3[4] = 3;
    Assert.Multiple(() => {
      Assert.That(XnbFile.MatchesSignature(png), Is.False);
      Assert.That(XnbFile.MatchesSignature(version3), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(png), Is.EqualTo(ImageFormat.Png));
    });
  }

  [Test]
  [Category("Unit")]
  public void NonTextureAssets_AreRefusedByReaderName() {
    var sound = _Texture(XnbSurfaceFormat.Color, 1, 1, new byte[4]) with {
      TypeReaders = [new("Microsoft.Xna.Framework.Content.SoundEffectReader, Microsoft.Xna.Framework, Version=4.0.0.0", 0)],
    };
    var version4 = XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.Color, 1, 1, new byte[4]));
    version4[4] = 4;
    Assert.Multiple(() => {
      Assert.That(() => XnbReader.FromBytes(XnbWriter.ToBytes(sound)), Throws.TypeOf<NotSupportedException>().With.Message.Contains("SoundEffectReader"));
      Assert.That(() => XnbReader.FromBytes(version4), Throws.TypeOf<NotSupportedException>().With.Message.Contains("version 4"));
    });
  }

  [TestCase(XnbSurfaceFormat.Color, new byte[] { 1, 2, 3, 4 }, new byte[] { 1, 2, 3, 4 })]
  [TestCase(XnbSurfaceFormat.Bgra32, new byte[] { 3, 2, 1, 4 }, new byte[] { 1, 2, 3, 4 })]
  [TestCase(XnbSurfaceFormat.Bgr32, new byte[] { 3, 2, 1, 0 }, new byte[] { 1, 2, 3, 255 })]
  [TestCase(XnbSurfaceFormat.Alpha8, new byte[] { 0x80 }, new byte[] { 0, 0, 0, 0x80 })]
  [TestCase(XnbSurfaceFormat.Bgr565, new byte[] { 0x00, 0xF8 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(XnbSurfaceFormat.Bgra5551, new byte[] { 0x1F, 0x80 }, new byte[] { 0, 0, 255, 255 })]
  [TestCase(XnbSurfaceFormat.Bgra5551, new byte[] { 0x1F, 0x00 }, new byte[] { 0, 0, 255, 0 })]
  [TestCase(XnbSurfaceFormat.Bgra4444, new byte[] { 0x21, 0x43 }, new byte[] { 0x33, 0x22, 0x11, 0x44 })]
  [TestCase(XnbSurfaceFormat.Rg32, new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }, new byte[] { 0xFF, 0x7F, 0, 255 })]
  [TestCase(XnbSurfaceFormat.Rgba64, new byte[] { 0xFF, 0xFF, 0, 0, 0, 0x80, 0xFF, 0xFF }, new byte[] { 0xFF, 0, 0x80, 0xFF })]
  [Category("Unit")]
  public void PlainFormats(XnbSurfaceFormat format, byte[] texel, byte[] expected)
    => Assert.That(_Decode(_Texture(format, 1, 1, texel)).ToRgba32(), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void FloatFormats_KeepTheirSamples() {
    var single = _Decode(_Texture(XnbSurfaceFormat.Single, 1, 1, BitConverter.GetBytes(0.75f)));
    var half4 = _Decode(_Texture(XnbSurfaceFormat.HalfVector4, 1, 1,
      [.. BitConverter.GetBytes((Half)1), .. BitConverter.GetBytes((Half)0.5), .. BitConverter.GetBytes((Half)0), .. BitConverter.GetBytes((Half)1)]));
    Assert.Multiple(() => {
      Assert.That(BitConverter.ToSingle(single.PixelData, 0), Is.EqualTo(0.75f));
      Assert.That(half4.Format, Is.EqualTo(PixelFormat.RgbaF16));
      Assert.That((float)BitConverter.ToHalf(half4.PixelData, 2), Is.EqualTo(0.5f));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dxt1_KeepsPunchThroughAlpha() {
    byte[] block = [0x1F, 0x00, 0x00, 0xF8, 0xFF, 0xFF, 0xFF, 0xFF];
    Assert.That(_Decode(_Texture(XnbSurfaceFormat.Dxt1, 4, 4, block)).PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void NormalizedByteFormats_AreRefusedByName() {
    var file = XnbReader.FromBytes(XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.NormalizedByte4, 1, 1, new byte[4])));
    Assert.That(() => XnbFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains("NormalizedByte4"));
  }

  [Test]
  [Category("Unit")]
  public void Mips_KeepTheFirstLevel() {
    var file = _Texture(XnbSurfaceFormat.Color, 2, 2, Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(), [9, 9, 9, 9]);
    var read = XnbReader.FromBytes(XnbWriter.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(read.MipCount, Is.EqualTo(2));
      Assert.That(read.Levels[1], Is.EqualTo(new byte[] { 9, 9, 9, 9 }));
      Assert.That(XnbFile.ToRawImage(read).PixelData[15], Is.EqualTo(15));
    });
  }

  [Test]
  [Category("Unit")]
  public void TextureCube_ExposesSixFaces() {
    var faces = Enumerable.Range(0, 6).Select(f => new byte[] { (byte)f, 0, 0, 255 }).ToArray();
    var cube = new XnbFile {
      TypeReaders = [new("Microsoft.Xna.Framework.Content.TextureCubeReader", 0)], Kind = XnbTextureKind.TextureCube,
      SurfaceFormat = XnbSurfaceFormat.Color, Width = 1, Height = 1, MipCount = 1, Levels = faces,
    };
    var read = XnbReader.FromBytes(XnbWriter.ToBytes(cube));
    Assert.Multiple(() => {
      Assert.That(read.Kind, Is.EqualTo(XnbTextureKind.TextureCube));
      Assert.That(XnbFile.ImageCount(read), Is.EqualTo(6));
      Assert.That(XnbFile.ToRawImage(read, 5).PixelData[0], Is.EqualTo(5));
    });
  }

  [Test]
  [Category("Unit")]
  public void Texture3D_ExposesSlices() {
    var volume = new XnbFile {
      TypeReaders = [new("Microsoft.Xna.Framework.Content.Texture3DReader", 0)], Kind = XnbTextureKind.Texture3D,
      SurfaceFormat = XnbSurfaceFormat.Alpha8, Width = 1, Height = 1, Depth = 3, MipCount = 1, Levels = [[10, 20, 30]],
    };
    var read = XnbReader.FromBytes(XnbWriter.ToBytes(volume));
    Assert.Multiple(() => {
      Assert.That(XnbFile.ImageCount(read), Is.EqualTo(3));
      Assert.That(XnbFile.ToRawImage(read, 2).PixelData[3], Is.EqualTo(30));
    });
  }

  [Test]
  [Category("Unit")]
  public void Lz4Compressed_IsUnpacked() {
    var plain = XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.Color, 2, 1, [1, 2, 3, 4, 5, 6, 7, 8]));
    var file = XnbReader.FromBytes(_Lz4(plain));
    Assert.Multiple(() => {
      Assert.That(file.Flags & XnbFile.FlagLz4, Is.EqualTo(XnbFile.FlagLz4));
      Assert.That(XnbFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromRawImage_IsLossless() {
    var image = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = Enumerable.Range(0, 24).Select(i => (byte)(i * 7)).ToArray() };
    var bytes = XnbWriter.ToBytes(XnbFile.FromRawImage(image));
    var read = XnbReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(XnbFile.ToRawImage(read).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(XnbWriter.ToBytes(read), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.Color, 2, 2, new byte[16]));
    for (var length = 0; length < bytes.Length; length += 3) {
      var cut = bytes[..length];
      if (cut.Length >= 10)
        BitConverter.GetBytes(cut.Length).CopyTo(cut, 6);
      Assert.That(() => XnbReader.FromBytes(cut), Throws.InstanceOf<InvalidDataException>(), $"length {length}");
    }
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizes_AreRefusedBeforeAllocating() {
    var bytes = XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.Color, 1, 1, new byte[4]));
    var lz4Bomb = _Lz4(bytes);
    BitConverter.GetBytes(int.MaxValue).CopyTo(lz4Bomb, 10);
    var hugeLevel = (byte[])bytes.Clone();
    BitConverter.GetBytes(int.MaxValue).CopyTo(hugeLevel, bytes.Length - 8);
    var giant = XnbWriter.ToBytes(_Texture(XnbSurfaceFormat.Vector4, 65536, 65536, new byte[16]));
    Assert.Multiple(() => {
      Assert.That(() => XnbReader.FromBytes(lz4Bomb), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => XnbReader.FromBytes(hugeLevel), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => XnbFile.ToRawImage(XnbReader.FromBytes(giant)), Throws.InstanceOf<InvalidDataException>());
    });
  }

  /// <summary>
  /// A 24×10 opaque Color texture written by xnbcli 1.0.7 (LeonBlade, LGPL-3.0) with its LZ4 option
  /// (target 'a'), from a synthetic picture whose texel (x, y) is ((37x + 11y) mod 256,
  /// (5x + 90y) mod 256, (23·(x xor y)) mod 256, 255).
  /// </summary>
  private const string _XnbcliLz4 =
    "WE5CYQVAbQQAAHEEAAD/JQGUAU1pY3Jvc29mdC5YbmEuRnJhbWV3b3JrLkNvbnRlbnQuVGV4dHVyZTJEUmVhZGVyLCAxAAXwBkdy"
    + "YXBoaWNzLCBWZXJzaW9uPTQuMAIAUCwgQ3VsRADwGz1uZXV0cmFsLCBQdWJsaWNLZXlUb2tlbj04NDJjZjhiZTFkZTUwNTUzAAEA"
    + "EAEFAIAYAAAACgAAAA0AIMADEgDw////sgD/JQUX/0oKLv9vD0X/lBRc/7kZc//eHor/AyOh/ygouP9NLc//cjLm/5c3/f+8PBT/"
    + "4UEr/wZGQv8rS1n/UFBw/3VVh/+aWp7/v1+1/+RkzP8JaeP/Lm76/1NzEf8LWhf/MF8A/1VkRf96aS7/n25z/8RzXP/peKH/Dn2K"
    + "/zOCz/9Yh7j/fYz9/6KR5v/Hliv/7JsU/xGgWf82pUL/W6qH/4CvcP+ltLX/yrme/+++4/8Uw8z/OcgR/17N+v8WtC7/O7lF/2C+"
    + "AP+Fwxf/qsiK/8/Nof/00lz/Gddz/z7c5v9j4f3/iOa4/63rz//S8EL/9/VZ/xz6FP9B/yv/ZgSe/4sJtf+wDnD/1ROH//oY+v8f"
    + "HRH/RCLM/2kn4/8hDkX/RhMu/2sYF/+QHQD/tSKh/9oniv//LHP/JDFc/0k2/f9uO+b/k0DP/7hFuP/dSln/Ak9C/ydUK/9MWRT/"
    + "cV61/5Zjnv+7aIf/4G1w/wVyEf8qd/r/T3zj/3SBzP8saFz/UW1z/3Zyiv+bd6H/wHwA/+WBF/8Khi7/L4tF/1SQFP95lSv/nppC"
    + "/8OfWf/opLj/DanP/zKu5v9Xs/3/fLjM/6G94//Gwvr/68cR/xDMcP810Yf/Wtae/3/btf83wnP/XMdc/4HMof+m0Yr/y9YX//Db"
    + "AP8V4EX/OuUu/1/qK/+E7xT/qfRZ/875Qv/z/s//GAO4/z0I/f9iDeb/hxLj/6wXzP/RHBH/9iH6/xsmh/9AK3D/ZTC1/4o1nv9C"
    + "HIr/ZyGh/4wmXP+xK3P/1jAu//s1Rf8gOgD/RT8X/2pEQv+PSVn/tE4U/9lTK//+WOb/I139/0hiuP9tZ8//kmz6/7dxEf/cdsz/"
    + "AXvj/yaAnv9LhbX/cIpw/5WPh/9NdqH/cnuK/5eAc/+8hVz/4YpF/waPLv8rlBf/UJkA/3WeWf+ao0L/v6gr/+StFP8Jsv3/Lrfm"
    + "/1O8z/94wbj/ncYR/8LL+v/n0OP/DNXM/zHatf9W357/e+SH/6DpcP9Y0Lj/fdXP/6La5v/H3/3/7OQU/xHpK/827kL/W/NZ/4D4"
    + "AP+l/Rf/ygIu/+8HRf8UDFz/ORFz/14Wiv+DG6H/qCAo/80lP//yKlb/Fy9t/zw0hP9hOZv/hj6y/6tDyf9jKs//iC+4/600/f/S"
    + "Oeb/9z4r/xxDFP9BSFn/Zk1C/4tSF/+wVwD/1VxF//phLv8fZnP/RGtc/2lwof+OdYr/s3o//9h/KP/9hG3/IolW/0eOm/9sk4T/"
    + "kZjJ/7adsv8=";

  [Test]
  [Category("Unit")]
  public void Lz4File_WrittenByXnbcli_DecodesToItsSource() {
    var file = XnbReader.FromBytes(Convert.FromBase64String(_XnbcliLz4));
    var image = XnbFile.ToRawImage(file);
    var expected = new byte[24 * 10 * 4];
    for (var y = 0; y < 10; ++y)
    for (var x = 0; x < 24; ++x) {
      var at = (y * 24 + x) * 4;
      expected[at] = (byte)((x * 37 + y * 11) % 256);
      expected[at + 1] = (byte)((x * 5 + y * 90) % 256);
      expected[at + 2] = (byte)((x ^ y) * 23 % 256);
      expected[at + 3] = 255;
    }

    Assert.Multiple(() => {
      Assert.That((file.Platform, file.Flags), Is.EqualTo(('a', XnbFile.FlagLz4)));
      Assert.That((image.Width, image.Height), Is.EqualTo((24, 10)));
      Assert.That(image.ToRgba32(), Is.EqualTo(expected));
    });
  }
}
