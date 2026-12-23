using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.XboxXpr.Tests;

[TestFixture]
public sealed class XboxXprTests {

  private static byte[] _Gen(int n) => [.. Enumerable.Range(0, n).Select(i => (byte)((i * 7) ^ (i >> 7) ^ (i >> 11)))];

  /// <summary>SHA-256 of xemu's own <c>unswizzle_box</c> (hw/xbox/nv2a/pgraph/swizzle.c, built locally) over the same data.</summary>
  [TestCase(4, 2, 4, "c285d37eb1c5c69eb9773a6357a845a192f4067c8c2a06d99ab69fe05c8be895")]
  [TestCase(8, 8, 1, "02f9f29d9ce6832be5c88fda18210e92fc8653a57fa730dcb7b5a657f41f10fb")]
  [TestCase(16, 4, 2, "90b536006329ef87c711202a612325ac2ab0bfcb485759a2e6d8f8e33d6d07e3")]
  [TestCase(2, 32, 4, "8de594c0094916ecbcdc6ab12d101a6ab1c1142b02e720cbd40abba5b287181c")]
  [TestCase(64, 64, 4, "579610938f168510382a5f35f003f8285b1cb8359957d8f1036fe1230ff8d513")]
  [Category("Unit")]
  public void Unswizzle_MatchesXemu(int width, int height, int bpp, string sha256) {
    var source = _Gen(width * height * bpp);
    var output = XboxSwizzle.Unswizzle(source, width, height, bpp);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(output)), Is.EqualTo(sha256));
    Assert.That(XboxSwizzle.Swizzle(output, width, height, bpp), Is.EqualTo(source));
  }

  [Test]
  [Category("Unit")]
  public void Unswizzle_InterleavesXInTheLowestBit() {
    // 4x2, one byte a pixel: offsets are x0 | y0<<1 | x1<<2.
    byte[] stored = [0, 1, 4, 5, 2, 3, 6, 7];
    Assert.That(XboxSwizzle.Unswizzle(stored, 4, 2, 1), Is.EqualTo(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 }));
  }

  // --- The container, laid out by hand from xboxdevwiki's description ---

  private static uint _Format(int color, int log2W, int log2H) => 0x29u | (uint)color << 8 | 1u << 16 | (uint)log2W << 20 | (uint)log2H << 24;

  /// <summary>An XPR0 of the given resource headers (Common, Data offset, extra words) and data, with an optional extra resource first.</summary>
  private static byte[] _Xpr(IEnumerable<uint[]> headers, byte[] data, int headerSize = 2048) {
    var file = new byte[headerSize + data.Length];
    file.AsSpan(0, headerSize).Fill(0xAD);
    "XPR0"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)headerSize);
    var at = 12;
    foreach (var words in headers)
      foreach (var word in words) {
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), word);
        at += 4;
      }

    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), 0xFFFFFFFF);
    data.CopyTo(file, headerSize);
    return file;
  }

  private static uint[] _Texture(uint offset, uint format, uint size = 0) => [0x00040001, offset, 0, format, size];

  [Test]
  [Category("Unit")]
  public void SwizzledA8R8G8B8_IsDecoded() {
    var pixels = _Gen(4 * 2 * 4);
    var file = XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(0x06, 2, 1))], XboxSwizzle.Swizzle(pixels, 4, 2, 4)));
    var raw = XboxXprFile.ToRawImage(file);
    Assert.That((raw.Width, raw.Height), Is.EqualTo((4, 2)));
    Assert.That(raw.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void OtherResourcesAreSkipped() {
    // A vertex buffer, a push buffer of 24 bytes, user data, then the texture.
    var pixels = _Gen(2 * 2 * 4);
    uint[] vertexBuffer = [0x00800001, 0, 0];
    uint[] pushBuffer = [0x00020001, 0, 0, 16, 16, 0];
    uint[] userData = [0x80000000, 8, 0x11111111, 0x22222222];
    var data = new byte[16 + 16];
    XboxSwizzle.Swizzle(pixels, 2, 2, 4).CopyTo(data, 16);
    var file = XboxXprReader.FromSpan(_Xpr([vertexBuffer, pushBuffer, userData, _Texture(16, _Format(0x06, 1, 1))], data));
    Assert.That(XboxXprFile.ToRawImage(file).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void LinearTexture_UsesThePitchOfItsSizeWord() {
    // 3x2 LU_IMAGE_A8R8G8B8, pitch 64 bytes.
    var data = new byte[64 + 12];
    for (var i = 0; i < 12; ++i) {
      data[i] = (byte)(i + 1);
      data[64 + i] = (byte)(i + 101);
    }

    var file = XboxXprReader.FromSpan(_Xpr([_Texture(0, 0x29u | 0x12u << 8 | 1u << 16, 2u | 1u << 12 | 0u << 24)], data));
    var raw = XboxXprFile.ToRawImage(file);
    Assert.That((raw.Width, raw.Height), Is.EqualTo((3, 2)));
    Assert.That(raw.PixelData[..12], Is.EqualTo(data[..12]));
    Assert.That(raw.PixelData[12..], Is.EqualTo(data[64..76]));
  }

  [Test]
  [Category("Unit")]
  public void Dxt1_IsLinearBlocks() {
    byte[] block = [0x00, 0xF8, 0x1F, 0x00, 0x55, 0x00, 0x00, 0x00];
    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(0x0C, 2, 2))], block)));
    var rgba = raw.ToRgba32();
    Assert.That(rgba[..4], Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
    Assert.That(rgba[16..20], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void P8_TakesThePaletteAfterIt() {
    byte[] indices = [0, 1, 2, 3];
    var palette = new byte[1024];
    palette[4] = 10; palette[5] = 20; palette[6] = 30; palette[7] = 40;
    var data = indices.Concat(new byte[124]).Concat(palette).ToArray();
    var file = XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(0x0B, 1, 1)), [0x00030001, 128, 0]], data));
    var bgra = XboxXprFile.ToRawImage(file).ToBgra32();
    var swizzledIndexOfOne = Array.IndexOf(XboxSwizzle.Unswizzle(indices, 2, 2, 1), (byte)1);
    Assert.That(bgra[(swizzledIndexOfOne * 4)..(swizzledIndexOfOne * 4 + 4)], Is.EqualTo(new byte[] { 10, 20, 30, 40 }));
  }

  [TestCase(0x02, (ushort)0x7C00, new byte[] { 0, 0, 255, 0 })]
  [TestCase(0x02, (ushort)0xFC00, new byte[] { 0, 0, 255, 255 })]
  [TestCase(0x03, (ushort)0x03E0, new byte[] { 0, 255, 0, 255 })]
  [TestCase(0x04, (ushort)0x8F00, new byte[] { 0, 0, 255, 136 })]
  [TestCase(0x05, (ushort)0x07E0, new byte[] { 0, 255, 0, 255 })]
  [Category("Unit")]
  public void SixteenBitFormats_AreDecoded(int format, ushort value, byte[] bgra) {
    var data = new byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(data, value);
    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(format, 0, 0))], data)));
    Assert.That(raw.ToBgra32(), Is.EqualTo(bgra));
  }

  [Test]
  [Category("Unit")]
  public void A8_IsWhiteWithAlpha() {
    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(0x19, 0, 0))], [0x42])));
    Assert.That(raw.ToBgra32(), Is.EqualTo(new byte[] { 255, 255, 255, 0x42 }));
  }

  [Test]
  [Category("Unit")]
  public void MultipleTextures_AreFrames() {
    var data = new byte[256];
    var file = XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(0x06, 1, 1)), _Texture(128, _Format(0x06, 2, 2))], data));
    Assert.That(XboxXprFile.ImageCount(file), Is.EqualTo(2));
    Assert.That(XboxXprFile.ToRawImage(file, 1).Width, Is.EqualTo(4));
  }

  [TestCase(4, 4)]
  [TestCase(5, 3)]
  [Category("Integration")]
  public void RawImage_RoundTrips(int width, int height) {
    var pixels = _Gen(width * height * 4);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = pixels };
    var bytes = FormatIO.Encode<XboxXprFile>(image);
    Assert.That(bytes[..4], Is.EqualTo("XPR0"u8.ToArray()));
    Assert.That(bytes[100], Is.EqualTo(0xAD), "the header is padded with 0xAD");
    Assert.That(XboxXprFile.ToRawImage(XboxXprReader.FromSpan(bytes)).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_IsRefusedByName() {
    var data = new byte[64];
    "XPR2"u8.CopyTo(data);
    Assert.Throws<NotSupportedException>(() => XboxXprReader.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void CubeMap_IsRefusedByName() {
    var data = new byte[6 * 16];
    Assert.Throws<NotSupportedException>(() => XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(0x06, 1, 1) | 4)], data)));
  }

  [Test]
  [Category("Unit")]
  public void UnknownFormat_IsRefusedByName() {
    Assert.Throws<NotSupportedException>(() => XboxXprReader.FromSpan(_Xpr([_Texture(0, _Format(0x28, 1, 1))], new byte[8])));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Xpr([_Texture(0, _Format(0x06, 2, 2))], new byte[64]);
    foreach (var length in (int[])[0, 12, 40, 2048, 2048 + 63])
      Assert.Throws<InvalidDataException>(() => XboxXprReader.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void MissingEndMarker_IsRefused() {
    var bytes = _Xpr([_Texture(0, _Format(0x06, 0, 0))], new byte[4], headerSize: 36);
    Assert.Throws<InvalidDataException>(() => XboxXprReader.FromSpan(bytes.AsSpan(0, 32).ToArray().Concat(new byte[4]).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = _Xpr([_Texture(0, _Format(0x06, 15, 15))], new byte[64]);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => XboxXprReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_ComesFromTheHeadersAlone() {
    var bytes = _Xpr([_Texture(0, _Format(0x0C, 3, 2)), _Texture(32, _Format(0x06, 1, 1))], new byte[48]);
    var info = XboxXprFile.ReadImageInfo(bytes.AsSpan(0, 64));
    Assert.That(info, Is.EqualTo(new ImageInfo(8, 4, 4, "0x0C", "DXT", 2)));
  }

  [Test]
  [Category("Integration")]
  public void Registry_DetectsXpr0BySignature() {
    var bytes = FormatIO.Encode<XboxXprFile>(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Bgra32, PixelData = new byte[16] });
    var path = Path.Combine(Path.GetTempPath(), $"xpr-{Guid.NewGuid():N}.xpr");
    try {
      File.WriteAllBytes(path, bytes);
      Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(ImageFormat.XboxXpr));
    } finally {
      File.Delete(path);
    }
  }
}
