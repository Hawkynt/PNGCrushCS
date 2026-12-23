using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Zstd;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Source2Texture.Tests;

[TestFixture]
public sealed class Source2TextureTests {

  /// <summary>Builds a resource with one DATA block holding a version 1 VTEX header, its extra data and the texels after it.</summary>
  private static byte[] _Build(Source2TextureFormat format, int width, int height, int mips, byte[] texels,
    ushort flags = 0, int depth = 1, (uint Method, int[] Sizes)? compressed = null, (int Width, int Height)? display = null) {
    var extras = new List<(uint Type, byte[] Payload)>();
    if (display is { } d)
      extras.Add((3, [0, 0, (byte)d.Width, (byte)(d.Width >> 8), (byte)d.Height, (byte)(d.Height >> 8)]));
    if (compressed is { } c) {
      var payload = new byte[12 + c.Sizes.Length * 4];
      BitConverter.GetBytes(c.Method).CopyTo(payload, 0);
      BitConverter.GetBytes(8).CopyTo(payload, 4);
      BitConverter.GetBytes(c.Sizes.Length).CopyTo(payload, 8);
      for (var i = 0; i < c.Sizes.Length; ++i)
        BitConverter.GetBytes(c.Sizes[i]).CopyTo(payload, 12 + i * 4);
      extras.Add((4, payload));
    }

    var block = new List<byte>();
    block.AddRange(BitConverter.GetBytes((ushort)1));
    block.AddRange(BitConverter.GetBytes(flags));
    block.AddRange(new byte[16]);
    block.AddRange(BitConverter.GetBytes((ushort)width));
    block.AddRange(BitConverter.GetBytes((ushort)height));
    block.AddRange(BitConverter.GetBytes((ushort)depth));
    block.Add((byte)format);
    block.Add((byte)mips);
    block.AddRange(BitConverter.GetBytes(0));
    block.AddRange(BitConverter.GetBytes(extras.Count > 0 ? 8 : 0));
    block.AddRange(BitConverter.GetBytes(extras.Count));
    var payloadAt = 40 + extras.Count * 12;
    for (var i = 0; i < extras.Count; ++i) {
      var entry = 40 + i * 12;
      block.AddRange(BitConverter.GetBytes(extras[i].Type));
      block.AddRange(BitConverter.GetBytes(payloadAt - (entry + 4)));
      block.AddRange(BitConverter.GetBytes(extras[i].Payload.Length));
      payloadAt += extras[i].Payload.Length;
    }

    foreach (var (_, payload) in extras)
      block.AddRange(payload);

    var file = new List<byte>();
    file.AddRange(new byte[4]);
    file.AddRange(BitConverter.GetBytes((ushort)12));
    file.AddRange(BitConverter.GetBytes((ushort)1));
    file.AddRange(BitConverter.GetBytes(8));
    file.AddRange(BitConverter.GetBytes(1));
    file.AddRange("DATA"u8.ToArray());
    file.AddRange(BitConverter.GetBytes(28 - 20));
    file.AddRange(BitConverter.GetBytes(block.Count));
    file.AddRange(block);
    file.AddRange(texels);
    var bytes = file.ToArray();
    BitConverter.GetBytes(bytes.Length).CopyTo(bytes, 0);
    return bytes;
  }

  private static RawImage _Decode(byte[] bytes, int index = 0) => Source2TextureFile.ToRawImage(Source2TextureReader.FromBytes(bytes), index);

  [Test]
  [Category("Unit")]
  public void Header_BlocksAndDetection() {
    var bytes = _Build(Source2TextureFormat.Rgba8888, 2, 1, 1, [1, 2, 3, 4, 5, 6, 7, 8]);
    var file = Source2TextureReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(file.BlockTypes, Is.EqualTo(new[] { "DATA" }));
      Assert.That((file.TextureVersion, file.Width, file.Height, file.Depth, file.MipCount), Is.EqualTo(((ushort)1, 2, 1, 1, 1)));
      Assert.That(file.Format, Is.EqualTo(Source2TextureFormat.Rgba8888));
      Assert.That(Source2TextureFile.MatchesSignature(bytes), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Source2Texture));
      Assert.That(Source2TextureFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(2));
      Assert.That(_Decode(bytes).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignFiles_AreNotTakenForSource2() {
    var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(new byte[200]).ToArray();
    var noData = _Build(Source2TextureFormat.Rgba8888, 1, 1, 1, new byte[4]);
    noData[16] = (byte)'R'; // DATA becomes RATA
    var badFormat = _Build(Source2TextureFormat.Rgba8888, 1, 1, 1, new byte[4]);
    badFormat[28 + 26] = 200;
    Assert.Multiple(() => {
      Assert.That(Source2TextureFile.MatchesSignature(png), Is.False);
      Assert.That(Source2TextureFile.MatchesSignature(new byte[64]), Is.False);
      Assert.That(Source2TextureFile.MatchesSignature(noData), Is.False);
      Assert.That(Source2TextureFile.MatchesSignature(badFormat), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(png), Is.EqualTo(ImageFormat.Png));
    });
  }

  [Test]
  [Category("Unit")]
  public void Mips_AreStoredSmallestFirst() {
    byte[] level1 = [9, 9, 9, 9];
    var level0 = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
    var image = _Decode(_Build(Source2TextureFormat.Rgba8888, 2, 2, 2, [.. level1, .. level0]));
    Assert.That(image.PixelData, Is.EqualTo(level0));
  }

  [TestCase(Source2TextureFormat.Bgra8888, new byte[] { 3, 2, 1, 4 }, new byte[] { 1, 2, 3, 4 })]
  [TestCase(Source2TextureFormat.I8, new byte[] { 0x40 }, new byte[] { 0x40, 0x40, 0x40, 255 })]
  [TestCase(Source2TextureFormat.IA88, new byte[] { 0x40, 0x80 }, new byte[] { 0x40, 0x40, 0x40, 0x80 })]
  [TestCase(Source2TextureFormat.R8Unorm, new byte[] { 0x40 }, new byte[] { 0x40, 0, 0, 255 })]
  [TestCase(Source2TextureFormat.R16, new byte[] { 0xFF, 0xFF }, new byte[] { 0xFF, 0, 0, 255 })]
  [TestCase(Source2TextureFormat.RG1616, new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }, new byte[] { 0xFF, 0x7F, 0, 255 })]
  [TestCase(Source2TextureFormat.Rgba16161616, new byte[] { 0xFF, 0xFF, 0, 0, 0, 0x80, 0xFF, 0xFF }, new byte[] { 0xFF, 0, 0x80, 0xFF })]
  [TestCase(Source2TextureFormat.R32UInt, new byte[] { 0x00, 0x01, 0, 0 }, new byte[] { 255, 0, 0, 255 })]
  [Category("Unit")]
  public void PlainFormats(Source2TextureFormat format, byte[] texel, byte[] expected)
    => Assert.That(_Decode(_Build(format, 1, 1, 1, texel)).ToRgba32(), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void FloatFormats_KeepTheirSamples() {
    var r32 = _Decode(_Build(Source2TextureFormat.R32F, 1, 1, 1, BitConverter.GetBytes(0.5f)));
    var rgba16F = _Decode(_Build(Source2TextureFormat.Rgba16161616F, 1, 1, 1,
      [.. BitConverter.GetBytes((Half)1), .. BitConverter.GetBytes((Half)0.25), .. BitConverter.GetBytes((Half)0), .. BitConverter.GetBytes((Half)1)]));
    Assert.Multiple(() => {
      Assert.That(r32.Format, Is.EqualTo(PixelFormat.RgbF32));
      Assert.That(BitConverter.ToSingle(r32.PixelData, 0), Is.EqualTo(0.5f));
      Assert.That(BitConverter.ToSingle(r32.PixelData, 4), Is.EqualTo(0f));
      Assert.That(rgba16F.Format, Is.EqualTo(PixelFormat.RgbaF16));
      Assert.That((float)BitConverter.ToHalf(rgba16F.PixelData, 2), Is.EqualTo(0.25f));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dxt1_IsDecodedWithoutAlpha() {
    byte[] block = [0x1F, 0x00, 0x00, 0xF8, 0xFF, 0xFF, 0xFF, 0xFF];
    var image = _Decode(_Build(Source2TextureFormat.Dxt1, 4, 4, 1, block));
    Assert.That(image.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void BlockLevels_ArePaddedToWholeBlocks() {
    // A 2×2 DXT5 level still takes one 16-byte block; the 1×1 level before it another.
    byte[] small = new byte[16];
    byte[] large = [0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0];
    var image = _Decode(_Build(Source2TextureFormat.Dxt5, 2, 2, 2, [.. small, .. large]));
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((2, 2)));
      Assert.That(image.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void CubeMaps_ExposeSixFaces() {
    var faces = Enumerable.Range(0, 6).SelectMany(f => new byte[] { (byte)f, 0, 0, 255 }).ToArray();
    var bytes = _Build(Source2TextureFormat.Rgba8888, 1, 1, 1, faces, flags: Source2TextureFile.FlagCube);
    var file = Source2TextureReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(Source2TextureFile.ImageCount(file), Is.EqualTo(6));
      Assert.That(Source2TextureFile.ToRawImage(file, 4).PixelData[0], Is.EqualTo(4));
      Assert.That(() => Source2TextureFile.ToRawImage(file, 6), Throws.InstanceOf<ArgumentOutOfRangeException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void DisplayRect_CropsTheLevel() {
    var texels = Enumerable.Range(0, 16 * 4).Select(i => (byte)i).ToArray();
    var image = _Decode(_Build(Source2TextureFormat.Rgba8888, 4, 4, 1, texels, display: (3, 2)));
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((3, 2)));
      Assert.That(image.PixelData.AsSpan(12, 4).ToArray(), Is.EqualTo(new byte[] { 16, 17, 18, 19 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Lz4CompressedMip_IsUnpacked() {
    // 1 literal zero, a 58-byte overlapping match, 5 closing literals: 64 zero bytes.
    byte[] packed = [0x1F, 0x00, 0x01, 0x00, 39, 0x50, 0, 0, 0, 0, 0];
    var image = _Decode(_Build(Source2TextureFormat.Rgba8888, 4, 4, 1, packed, compressed: (1, [packed.Length])));
    Assert.That(image.PixelData, Is.EqualTo(new byte[64]));
  }

  [Test]
  [Category("Unit")]
  public void ZstdCompressedMip_IsUnpacked() {
    var texels = Enumerable.Range(0, 256 * 4).Select(i => (byte)(i / 64)).ToArray();
    var packed = ZstdCodec.Compress(texels);
    Assert.That(packed.Length, Is.LessThan(texels.Length));
    var image = _Decode(_Build(Source2TextureFormat.Rgba8888, 16, 16, 1, packed, compressed: (2, [packed.Length])));
    Assert.That(image.PixelData, Is.EqualTo(texels));
  }

  [Test]
  [Category("Unit")]
  public void EmbeddedPng_IsDecoded() {
    var source = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 255, 4, 5, 6, 255] };
    var png = FileFormat.Png.PngWriter.ToBytes(FileFormat.Png.PngFile.FromRawImage(source));
    var image = _Decode(_Build(Source2TextureFormat.PngRgba8888, 2, 1, 1, [.. png, 0xAA, 0xBB]));
    Assert.That(image.ToRgba32(), Is.EqualTo(source.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void A8_IsRefusedByName() {
    var file = Source2TextureReader.FromBytes(_Build(Source2TextureFormat.A8, 1, 1, 1, [7]));
    Assert.That(() => Source2TextureFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains("A8"));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Build(Source2TextureFormat.Rgba8888, 2, 2, 1, new byte[16], display: (2, 2));
    for (var length = 0; length < bytes.Length; length += 3)
      Assert.That(() => Source2TextureReader.FromBytes(bytes[..length]), Throws.InstanceOf<InvalidDataException>(), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizes_AreRefusedBeforeAllocating() {
    var giant = _Build(Source2TextureFormat.Rgba32323232F, 65535, 65535, 1, new byte[64]);
    var lz4Bomb = _Build(Source2TextureFormat.Rgba32323232F, 65535, 65535, 1, new byte[64], compressed: (1, [64]));
    var manyBlocks = _Build(Source2TextureFormat.Rgba8888, 1, 1, 1, new byte[4]);
    BitConverter.GetBytes(100000).CopyTo(manyBlocks, 12);
    Assert.Multiple(() => {
      Assert.That(() => Source2TextureReader.FromBytes(giant), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => Source2TextureFile.ToRawImage(Source2TextureReader.FromBytes(lz4Bomb)), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => Source2TextureReader.FromBytes(manyBlocks), Throws.InstanceOf<InvalidDataException>());
    });
  }
}
