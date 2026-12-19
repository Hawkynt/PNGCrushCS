using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.DreamcastPvr;
using FileFormat.Pvr;
using FileFormat.VFlashPtx;
using Hawkynt.FileFormats.Images;

namespace FileFormat.PvrLegacy.Tests;

/// <summary>What a legacy PVR texture is, and how each pixel type and flag decodes.</summary>
/// <remarks>
/// The vectors are worked out by hand from the PowerVR Native SDK's legacy header and pixel-type
/// definitions (<c>FileDefinesPVR.h</c>, <c>TextureReaderPVR.cpp</c>), not produced by the code under test.
/// </remarks>
[TestFixture]
public sealed class PvrLegacyTests {

  private static byte[] _Pvr(PvrLegacyPixelType type, int width, int height, byte[] data, uint flags = 0, int mipmaps = 0, int surfaces = 1, bool version2 = true, int bitCount = -1) {
    var header = version2 ? 52 : 44;
    var result = new byte[header + data.Length];
    var span = result.AsSpan();
    BinaryPrimitives.WriteInt32LittleEndian(span, header);
    BinaryPrimitives.WriteInt32LittleEndian(span[4..], height);
    BinaryPrimitives.WriteInt32LittleEndian(span[8..], width);
    BinaryPrimitives.WriteInt32LittleEndian(span[12..], mipmaps);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], flags | (byte)type);
    BinaryPrimitives.WriteInt32LittleEndian(span[20..], data.Length / Math.Max(1, surfaces));
    BinaryPrimitives.WriteInt32LittleEndian(span[24..], bitCount >= 0 ? bitCount : _Bits(type));
    if (version2) {
      "PVR!"u8.CopyTo(span[44..]);
      BinaryPrimitives.WriteInt32LittleEndian(span[48..], surfaces);
    }

    data.CopyTo(span[header..]);
    return result;
  }

  private static int _Bits(PvrLegacyPixelType type) => type switch {
    PvrLegacyPixelType.GlRgba8888 or PvrLegacyPixelType.GlBgra8888 => 32,
    PvrLegacyPixelType.GlRgb888 => 24,
    PvrLegacyPixelType.GlI8 or PvrLegacyPixelType.MglI8 or PvrLegacyPixelType.GlA8 => 8,
    PvrLegacyPixelType.D3dDxt1 or PvrLegacyPixelType.Etc1 or PvrLegacyPixelType.GlPvrtc4 => 4,
    PvrLegacyPixelType.D3dDxt3 or PvrLegacyPixelType.D3dDxt5 => 8,
    _ => 16,
  };

  private static byte[] _Words(params ushort[] words) {
    var data = new byte[words.Length * 2];
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), words[i]);

    return data;
  }

  private static RawImage _Decode(byte[] file) => PvrLegacyFile.ToRawImage(PvrLegacyReader.FromBytes(file));

  private static byte[] _Pixel(RawImage image, int x, int y) => image.PixelData.AsSpan((y * image.Width + x) * 4, 4).ToArray();

  [TestCase(PvrLegacyPixelType.GlRgba4444, (ushort)0xF00F, 0xFF, 0x00, 0x00, 0xFF)]
  [TestCase(PvrLegacyPixelType.GlRgba4444, (ushort)0x0F80, 0x00, 0xFF, 0x88, 0x00)]
  [TestCase(PvrLegacyPixelType.GlRgba5551, (ushort)0xF801, 0xFF, 0x00, 0x00, 0xFF)]
  [TestCase(PvrLegacyPixelType.GlRgba5551, (ushort)0x07C0, 0x00, 0xFF, 0x00, 0x00)]
  [TestCase(PvrLegacyPixelType.GlRgba5551, (ushort)0x0042, 0x00, 0x08, 0x08, 0x00)]
  [TestCase(PvrLegacyPixelType.GlRgb565, (ushort)0x07E0, 0x00, 0xFF, 0x00, 0xFF)]
  [TestCase(PvrLegacyPixelType.GlRgb565, (ushort)0x0821, 0x08, 0x04, 0x08, 0xFF)]
  [TestCase(PvrLegacyPixelType.GlRgb555, (ushort)0x003E, 0x00, 0x00, 0xFF, 0xFF)]
  [TestCase(PvrLegacyPixelType.GlAi88, (ushort)0x8040, 0x40, 0x40, 0x40, 0x80)]
  [TestCase(PvrLegacyPixelType.MglArgb4444, (ushort)0x8F00, 0xFF, 0x00, 0x00, 0x88)]
  [TestCase(PvrLegacyPixelType.MglArgb1555, (ushort)0x801F, 0x00, 0x00, 0xFF, 0xFF)]
  [TestCase(PvrLegacyPixelType.MglArgb1555, (ushort)0x7C00, 0xFF, 0x00, 0x00, 0x00)]
  [TestCase(PvrLegacyPixelType.MglRgb555, (ushort)0x83E0, 0x00, 0xFF, 0x00, 0xFF)]
  [TestCase(PvrLegacyPixelType.MglRgb565, (ushort)0xF800, 0xFF, 0x00, 0x00, 0xFF)]
  [TestCase(PvrLegacyPixelType.MglAi88, (ushort)0x20FF, 0xFF, 0xFF, 0xFF, 0x20)]
  [Category("Unit")]
  public void SixteenBitTexel_Decodes(PvrLegacyPixelType type, ushort texel, int r, int g, int b, int a)
    => Assert.That(_Decode(_Pvr(type, 1, 1, _Words(texel))).PixelData, Is.EqualTo(new[] { (byte)r, (byte)g, (byte)b, (byte)a }));

  [TestCase(PvrLegacyPixelType.GlRgba8888, new byte[] { 1, 2, 3, 4 }, 1, 2, 3, 4)]
  [TestCase(PvrLegacyPixelType.GlBgra8888, new byte[] { 1, 2, 3, 4 }, 3, 2, 1, 4)]
  [TestCase(PvrLegacyPixelType.GlRgb888, new byte[] { 1, 2, 3 }, 1, 2, 3, 0xFF)]
  [TestCase(PvrLegacyPixelType.GlI8, new byte[] { 0x7F }, 0x7F, 0x7F, 0x7F, 0xFF)]
  [TestCase(PvrLegacyPixelType.MglI8, new byte[] { 0x10 }, 0x10, 0x10, 0x10, 0xFF)]
  [TestCase(PvrLegacyPixelType.GlA8, new byte[] { 0x7F }, 0, 0, 0, 0x7F)]
  [Category("Unit")]
  public void ByteTexel_Decodes(PvrLegacyPixelType type, byte[] texel, int r, int g, int b, int a)
    => Assert.That(_Decode(_Pvr(type, 1, 1, texel)).PixelData, Is.EqualTo(new[] { (byte)r, (byte)g, (byte)b, (byte)a }));

  [Test]
  [Category("Unit")]
  public void Rows_RunFromTheTop_UnlessFlipped() {
    var data = new byte[] { 1, 1, 1, 1, 2, 2, 2, 2 };
    Assert.Multiple(() => {
      Assert.That(_Pixel(_Decode(_Pvr(PvrLegacyPixelType.GlRgba8888, 1, 2, data)), 0, 0)[0], Is.EqualTo(1));
      Assert.That(_Pixel(_Decode(_Pvr(PvrLegacyPixelType.GlRgba8888, 1, 2, data, PvrLegacyFile.FlagVerticalFlip)), 0, 0)[0], Is.EqualTo(2));
    });
  }

  /// <summary>4x2 twiddled: the shorter side's bit interleaved below x's (index = y0 | x0 &lt;&lt; 1 | x1 &lt;&lt; 2).</summary>
  [TestCase(0, 0, 0)]
  [TestCase(0, 1, 1)]
  [TestCase(1, 0, 2)]
  [TestCase(1, 1, 3)]
  [TestCase(2, 0, 4)]
  [TestCase(2, 1, 5)]
  [TestCase(3, 0, 6)]
  [TestCase(3, 1, 7)]
  [Category("Unit")]
  public void TwiddledRgba4444_IsUntwiddled(int x, int y, int stored) {
    var words = new ushort[8];
    for (var i = 0; i < 8; ++i)
      words[i] = (ushort)(i << 12 | 0xF);

    var image = _Decode(_Pvr(PvrLegacyPixelType.GlRgba4444, 4, 2, _Words(words), PvrLegacyFile.FlagTwiddle));
    Assert.That(_Pixel(image, x, y)[0], Is.EqualTo(stored * 0x11));
  }

  [Test]
  [Category("Unit")]
  public void TwiddledSquare_InterleavesYBelowX() {
    // 4x4: index = y0 | x0 << 1 | y1 << 2 | x1 << 3, so (x 1, y 2) is stored at 2 | 4 = 6.
    var data = new byte[16];
    data[6] = 0xAB;
    var image = _Decode(_Pvr(PvrLegacyPixelType.GlI8, 4, 4, data, PvrLegacyFile.FlagTwiddle));
    Assert.That(_Pixel(image, 1, 2)[0], Is.EqualTo(0xAB));
  }

  [Test]
  [Category("Unit")]
  public void TwiddledNonPowerOfTwo_IsRefused()
    => Assert.Throws<InvalidDataException>(() => _Decode(_Pvr(PvrLegacyPixelType.GlI8, 3, 2, new byte[6], PvrLegacyFile.FlagTwiddle)));

  [Test]
  [Category("Unit")]
  public void CubeMap_HoldsSixFaces() {
    var data = new byte[6 * 4];
    for (var face = 0; face < 6; ++face)
      data[face * 4] = (byte)(face + 1);

    var file = PvrLegacyReader.FromBytes(_Pvr(PvrLegacyPixelType.GlRgba8888, 1, 1, data, PvrLegacyFile.FlagCubeMap, surfaces: 6));
    Assert.Multiple(() => {
      Assert.That(PvrLegacyFile.ImageCount(file), Is.EqualTo(6));
      for (var face = 0; face < 6; ++face)
        Assert.That(PvrLegacyFile.ToRawImage(file, face).PixelData[0], Is.EqualTo(face + 1));
    });
  }

  [Test]
  [Category("Unit")]
  public void CubeMapWithNoSurfaceCount_StillHoldsSixFaces() {
    var file = PvrLegacyReader.FromBytes(_Pvr(PvrLegacyPixelType.GlI8, 1, 1, new byte[6], PvrLegacyFile.FlagCubeMap, surfaces: 0));
    Assert.That(PvrLegacyFile.ImageCount(file), Is.EqualTo(6));
  }

  [Test]
  [Category("Unit")]
  public void MipMaps_FollowTheTopLevel() {
    // 4x4 RGBA8888 with two levels below it: 64 + 16 + 4 bytes; the top level is all 7s.
    var data = new byte[84];
    Array.Fill(data, (byte)7, 0, 64);
    var bytes = _Pvr(PvrLegacyPixelType.GlRgba8888, 4, 4, data, PvrLegacyFile.FlagMipMap, mipmaps: 2);
    var file = PvrLegacyReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(file.LevelCount, Is.EqualTo(3));
      Assert.That(file.SurfaceSize, Is.EqualTo(84));
      Assert.That(PvrLegacyFile.ToRawImage(file).PixelData, Is.All.EqualTo(7));
      Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(bytes[..^1]));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dxt1_DecodesThroughTheSharedBlockDecoder() {
    // colour 0 pure red, colour 1 pure blue, every index 0.
    var block = new byte[] { 0x00, 0xF8, 0x1F, 0x00, 0, 0, 0, 0 };
    var image = _Decode(_Pvr(PvrLegacyPixelType.D3dDxt1, 4, 4, block));
    Assert.That(_Pixel(image, 3, 3), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void Etc1_DecodesThroughTheSharedBlockDecoder() {
    // An all-nought block: individual mode, black bases, table 0, every index 0, so +2 on each channel.
    var image = _Decode(_Pvr(PvrLegacyPixelType.Etc1, 4, 4, new byte[8]));
    Assert.That(_Pixel(image, 2, 1), Is.EqualTo(new byte[] { 2, 2, 2, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void SmallPvrtc_TakesItsPaddedSize() {
    // A 4x4 PVRTC 4bpp level occupies the 8x8 minimum: 32 bytes.
    var file = PvrLegacyReader.FromBytes(_Pvr(PvrLegacyPixelType.GlPvrtc4, 4, 4, new byte[32]));
    Assert.Multiple(() => {
      Assert.That(file.SurfaceSize, Is.EqualTo(32));
      Assert.That(PvrLegacyFile.ToRawImage(file).PixelData, Has.Length.EqualTo(64));
      Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(_Pvr(PvrLegacyPixelType.GlPvrtc4, 4, 4, new byte[8])));
    });
  }

  [TestCase(PvrLegacyPixelType.GlPvrtcII4, "PVRTC-II")]
  [TestCase(PvrLegacyPixelType.GlPvrtcII2, "PVRTC-II")]
  [TestCase(PvrLegacyPixelType.MglArgb8888, "byte order")]
  [TestCase(PvrLegacyPixelType.MglVy1uy0, "YUV")]
  [TestCase((PvrLegacyPixelType)0x61, "0x61")]
  [Category("Unit")]
  public void UnsupportedTypes_AreRefusedByName(PvrLegacyPixelType type, string message) {
    var file = PvrLegacyReader.FromBytes(_Pvr(type, 8, 8, new byte[64]));
    Assert.That(() => PvrLegacyFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains(message));
  }

  [Test]
  [Category("Unit")]
  public void Version1_IsReadAndDetected() {
    var bytes = _Pvr(PvrLegacyPixelType.GlRgb565, 2, 1, _Words(0xF800, 0x001F), version2: false);
    var file = PvrLegacyReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Version, Is.EqualTo(1));
      Assert.That(file.NumSurfaces, Is.EqualTo(1));
      Assert.That(_Pixel(PvrLegacyFile.ToRawImage(file), 1, 0), Is.EqualTo(new byte[] { 0, 0, 0xFF, 0xFF }));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.PvrLegacy));
      Assert.That(PvrLegacyWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Version1WithImplausibleFields_IsNotDetected() {
    var wrongBits = _Pvr(PvrLegacyPixelType.GlRgb565, 2, 1, _Words(0, 0), version2: false, bitCount: 32);
    var tooManyLevels = _Pvr(PvrLegacyPixelType.GlRgb565, 2, 1, _Words(0, 0), mipmaps: 5, version2: false);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(wrongBits), Is.Not.EqualTo(ImageFormat.PvrLegacy));
      Assert.That(FormatRegistry.DetectFromBytes(tooManyLevels), Is.Not.EqualTo(ImageFormat.PvrLegacy));
    });
  }

  [Test]
  [Category("Unit")]
  public void ReadThenWrite_IsByteIdentical() {
    var bytes = _Pvr(PvrLegacyPixelType.GlRgba4444, 2, 2, _Words(1, 2, 3, 4, 5), PvrLegacyFile.FlagMipMap | PvrLegacyFile.FlagAlpha, mipmaps: 1);
    Assert.That(PvrLegacyWriter.ToBytes(PvrLegacyReader.FromBytes(bytes)), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void RawImage_RoundTripsLosslessly() {
    var rgba = new byte[3 * 2 * 4];
    for (var i = 0; i < rgba.Length; ++i)
      rgba[i] = (byte)(i * 37 + 5);

    var image = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = rgba };
    var bytes = PvrLegacyWriter.ToBytes(PvrLegacyFile.FromRawImage(image));
    var back = PvrLegacyFile.ToRawImage(PvrLegacyReader.FromBytes(bytes));
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.PvrLegacy));
      Assert.That((back.Width, back.Height), Is.EqualTo((3, 2)));
      Assert.That(back.PixelData, Is.EqualTo(rgba));
      Assert.That(PvrLegacyFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(3, 2, 32, "GlRgba8888", "none")));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedOrForeign_IsRefused() {
    var bytes = _Pvr(PvrLegacyPixelType.GlRgba8888, 2, 2, new byte[16]);
    var noMagic = (byte[])bytes.Clone();
    noMagic[44] = (byte)'X';
    var otherSize = (byte[])bytes.Clone();
    otherSize[0] = 48;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(bytes[..^1]));
      Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(bytes[..40]));
      Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(noMagic));
      Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(otherSize));
      Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(_Pvr(PvrLegacyPixelType.GlRgba8888, 0, 2, new byte[16])));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = _Pvr(PvrLegacyPixelType.GlRgba8888, 2, 2, new byte[16], surfaces: 60000);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 30000);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 30000);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 14);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => PvrLegacyReader.FromBytes(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_KeepsEachPvrFormatApart() {
    var legacy = _Pvr(PvrLegacyPixelType.GlRgba8888, 2, 2, new byte[16]);
    var picture = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgba32, PixelData = new byte[64] };
    var v3 = PvrWriter.ToBytes(PvrFile.FromRawImage(picture));
    var dreamcast = DreamcastPvrWriter.ToBytes(DreamcastPvrFile.FromRawImage(picture));
    var ptx = VFlashPtxWriter.ToBytes(VFlashPtxFile.FromRawImage(picture));
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(legacy), Is.EqualTo(ImageFormat.PvrLegacy));
      Assert.That(FormatRegistry.DetectFromBytes(v3), Is.EqualTo(ImageFormat.Pvr));
      Assert.That(FormatRegistry.DetectFromBytes(dreamcast), Is.EqualTo(ImageFormat.DreamcastPvr));
      // A V.Flash PTX header also starts with the little-endian word 44.
      Assert.That(FormatRegistry.DetectFromBytes(ptx), Is.EqualTo(ImageFormat.VFlashPtx));
      Assert.That(FormatRegistry.DetectCandidatesFromExtension(".pvr"), Does.Contain(ImageFormat.PvrLegacy).And.Contain(ImageFormat.Pvr).And.Contain(ImageFormat.DreamcastPvr));
    });
  }
}
