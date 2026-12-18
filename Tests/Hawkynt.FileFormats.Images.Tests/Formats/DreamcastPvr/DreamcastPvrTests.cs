using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Pvr;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DreamcastPvr.Tests;

/// <summary>What a Sega Dreamcast PVR texture is, and how each layout and texel format decodes.</summary>
/// <remarks>
/// The vectors are worked out by hand from the PuyoTools wiki layout, the KallistiOS texture-format
/// documentation and pvrtex's conversion formulas, not produced by the code under test.
/// </remarks>
[TestFixture]
public sealed class DreamcastPvrTests {

  private static byte[] _Pvr(DreamcastPvrPixelFormat pixel, DreamcastPvrDataFormat layout, int width, int height, byte[] data, bool gbix = true) {
    var result = new byte[(gbix ? 16 : 0) + 16 + data.Length];
    var at = 0;
    if (gbix) {
      "GBIX"u8.CopyTo(result);
      BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), 8);
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), 0xCAFE);
      at = 16;
    }

    "PVRT"u8.CopyTo(result.AsSpan(at));
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at + 4), 8 + data.Length);
    result[at + 8] = (byte)pixel;
    result[at + 9] = (byte)layout;
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at + 12), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at + 14), (ushort)height);
    data.CopyTo(result, at + 16);
    return result;
  }

  private static byte[] _Words(int count, params (int Index, ushort Value)[] set) {
    var data = new byte[count * 2];
    foreach (var (index, value) in set)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(index * 2), value);

    return data;
  }

  private static RawImage _Decode(byte[] file) => DreamcastPvrFile.ToRawImage(DreamcastPvrReader.FromBytes(file));

  private static byte[] _Pixel(RawImage image, int x, int y) => image.PixelData.AsSpan((y * image.Width + x) * 4, 4).ToArray();

  [TestCase(1, 0, 4, 4, 2)]
  [TestCase(0, 1, 4, 4, 1)]
  [TestCase(1, 1, 4, 4, 3)]
  [TestCase(2, 0, 4, 4, 8)]
  [TestCase(0, 2, 4, 4, 4)]
  [TestCase(3, 3, 4, 4, 15)]
  [TestCase(4, 0, 8, 4, 16)]
  [TestCase(5, 1, 8, 4, 19)]
  [TestCase(0, 4, 4, 8, 16)]
  [Category("Unit")]
  public void Twiddle_PutsYInTheEvenBitsAndXInTheOdd_AndRunsSquaresAlongTheLongerSide(int x, int y, int width, int height, int expected)
    => Assert.That(DreamcastPvrCodec.Twiddle(x, y, width, height), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void Header_ReadsGbixAndPvrt() {
    var file = DreamcastPvrReader.FromBytes(_Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.SquareTwiddled, 4, 4, new byte[32]));
    Assert.Multiple(() => {
      Assert.That(file.HasGlobalIndex, Is.True);
      Assert.That(file.GlobalIndex, Is.EqualTo(0xCAFEu));
      Assert.That(file.PixelFormat, Is.EqualTo(DreamcastPvrPixelFormat.Rgb565));
      Assert.That(file.DataFormat, Is.EqualTo(DreamcastPvrDataFormat.SquareTwiddled));
      Assert.That(file.Width, Is.EqualTo(4));
      Assert.That(file.Height, Is.EqualTo(4));
    });
  }

  [Test]
  [Category("Unit")]
  public void GbixLengthOfNought_StillFindsThePvrtChunkAt16() {
    var data = _Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.SquareTwiddled, 4, 4, new byte[32]);
    data.AsSpan(4, 4).Clear();
    Assert.That(DreamcastPvrReader.FromBytes(data).Width, Is.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void SquareTwiddled_Rgb565_StoresTexelsInMortonOrder() {
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.SquareTwiddled, 4, 4, _Words(16, (2, 0xF800), (1, 0x07E0), (8, 0x001F))));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0xFF }));
      Assert.That(_Pixel(raw, 0, 1), Is.EqualTo(new byte[] { 0, 0xFF, 0, 0xFF }));
      Assert.That(_Pixel(raw, 2, 0), Is.EqualTo(new byte[] { 0, 0, 0xFF, 0xFF }));
      Assert.That(_Pixel(raw, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0xFF }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Rectangle_Argb1555_IsRowMajor() {
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Argb1555, DreamcastPvrDataFormat.Rectangle, 3, 2, _Words(6, (4, 0x8000 | 0x10 << 10 | 0x1F), (1, 0x7C00))));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 1, 1), Is.EqualTo(new byte[] { 0x84, 0, 0xFF, 0xFF }));
      Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Stride_Argb4444_IsRowMajor() {
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Argb4444, DreamcastPvrDataFormat.Stride, 2, 1, _Words(2, (1, 0x8C3F))));
    Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0xCC, 0x33, 0xFF, 0x88 }));
  }

  [Test]
  [Category("Unit")]
  public void RectangleTwiddled_IsARunOfTwiddledSquares() {
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.RectangleTwiddled, 8, 4, _Words(32, (19, 0xFFFF))));
    Assert.That(_Pixel(raw, 5, 1), Is.EqualTo(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void Yuv422_PairsHorizontalNeighbours_WithPvrtexCoefficients() {
    // Y0 100 with U 192, then Y1 50 with V 96: u = 64, v = -32.
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Yuv422, DreamcastPvrDataFormat.Rectangle, 2, 1, _Words(2, (0, 100 << 8 | 192), (1, 50 << 8 | 96))));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 0, 0), Is.EqualTo(new byte[] { 56, 100, 210, 0xFF }));
      Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 6, 50, 160, 0xFF }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Yuv422_Twiddled_PairsTheTexelsThatAreHorizontalNeighboursOnScreen() {
    // In twiddled order (0,0) is texel 0 and (1,0) is texel 2.
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Yuv422, DreamcastPvrDataFormat.SquareTwiddled, 2, 2, _Words(4, (0, 100 << 8 | 192), (2, 50 << 8 | 96), (1, 0x80 << 8 | 128), (3, 0x80 << 8 | 128))));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 6, 50, 160, 0xFF }));
      Assert.That(_Pixel(raw, 0, 1), Is.EqualTo(new byte[] { 0x80, 0x80, 0x80, 0xFF }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Bump_FlatNormalPointsUp() {
    // Polar byte 0xFF inverts to nought: the normal is (0, 0, 1), which maps to (128, 128, 255).
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Bump, DreamcastPvrDataFormat.Rectangle, 1, 1, _Words(1, (0, 0xFF00))));
    Assert.That(_Pixel(raw, 0, 0), Is.EqualTo(new byte[] { 128, 128, 255, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Vq_EachIndexCoversA2x2SquareFromTheCodebook() {
    var data = new byte[2048 + 4];
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(5 * 8), 0xF800);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(5 * 8 + 2), 0x07E0);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(5 * 8 + 4), 0x001F);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(5 * 8 + 6), 0xFFFF);
    data[2048 + 2] = 5; // half-grid (1, 0) in twiddled order
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.Vq, 4, 4, data));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 2, 0), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0xFF }));
      Assert.That(_Pixel(raw, 2, 1), Is.EqualTo(new byte[] { 0, 0xFF, 0, 0xFF }));
      Assert.That(_Pixel(raw, 3, 0), Is.EqualTo(new byte[] { 0, 0, 0xFF, 0xFF }));
      Assert.That(_Pixel(raw, 3, 1), Is.EqualTo(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
    });
  }

  [TestCase(DreamcastPvrDataFormat.SmallVq, 16, 16)]
  [TestCase(DreamcastPvrDataFormat.SmallVq, 32, 32)]
  [TestCase(DreamcastPvrDataFormat.SmallVq, 64, 128)]
  [TestCase(DreamcastPvrDataFormat.SmallVq, 128, 256)]
  [TestCase(DreamcastPvrDataFormat.SmallVqMipmaps, 32, 64)]
  [TestCase(DreamcastPvrDataFormat.SmallVqMipmaps, 64, 256)]
  [TestCase(DreamcastPvrDataFormat.Vq, 8, 256)]
  [Category("Unit")]
  public void SmallVq_CodebookSizeFollowsTheWidth(DreamcastPvrDataFormat format, int width, int entries)
    => Assert.That(DreamcastPvrCodec.CodebookEntries(format, width), Is.EqualTo(entries));

  [TestCase(DreamcastPvrDataFormat.SquareTwiddledMipmaps, 8, 2 + 2 + 8 + 32)]
  [TestCase(DreamcastPvrDataFormat.SquareTwiddledMipmapsAlt, 8, 6 + 2 + 8 + 32)]
  [TestCase(DreamcastPvrDataFormat.Index4Mipmaps, 8, 1 + 1 + 2 + 8)]
  [TestCase(DreamcastPvrDataFormat.Index8Mipmaps, 8, 3 + 1 + 4 + 16)]
  [TestCase(DreamcastPvrDataFormat.VqMipmaps, 8, 1 + 1 + 4)]
  [Category("Unit")]
  public void Mipmaps_AreStoredSmallestFirst_WithThe1x1LevelPadded(DreamcastPvrDataFormat format, int width, int expected)
    => Assert.That(DreamcastPvrCodec.Layout(format, width, width).Mipmaps, Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void SquareTwiddledMipmaps_DecodesTheFullSizeLevelAtTheEnd() {
    var data = new byte[2 + 2 + 8 + 32];
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12 + 2 * 2), 0xF800);
    var raw = _Decode(_Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.SquareTwiddledMipmaps, 4, 4, data));
    Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void Index4_LowNibbleFirst_WithTheGvpOrAGreyRamp() {
    var data = new byte[8];
    data[1] = 0x50; // twiddled texels 2 and 3: index 0 then 5; texel 3 is (1, 1)
    var file = _Pvr(DreamcastPvrPixelFormat.Argb1555, DreamcastPvrDataFormat.Index4, 4, 4, data);
    Assert.That(_Pixel(_Decode(file), 1, 1), Is.EqualTo(new byte[] { 0x4F, 0x4F, 0x4F, 0xFF }));

    var directory = Directory.CreateTempSubdirectory();
    try {
      File.WriteAllBytes(Path.Combine(directory.FullName, "t.pvr"), file);
      var pvp = new byte[16 + 16 * 2];
      "PVPL"u8.CopyTo(pvp);
      BinaryPrimitives.WriteInt32LittleEndian(pvp.AsSpan(4), pvp.Length - 8);
      pvp[8] = (byte)DreamcastPvrPixelFormat.Rgb565;
      BinaryPrimitives.WriteUInt16LittleEndian(pvp.AsSpan(14), 16);
      BinaryPrimitives.WriteUInt16LittleEndian(pvp.AsSpan(16 + 5 * 2), 0x07E0);
      File.WriteAllBytes(Path.Combine(directory.FullName, "t.pvp"), pvp);
      var raw = DreamcastPvrFile.ToRawImage(DreamcastPvrReader.FromFile(new FileInfo(Path.Combine(directory.FullName, "t.pvr"))));
      Assert.That(_Pixel(raw, 1, 1), Is.EqualTo(new byte[] { 0, 0xFF, 0, 0xFF }));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_RoundTripsColoursTheTexelFormatHolds() {
    var levels = new byte[] { 0, 0x42, 0x84, 0xFF };
    var rgba = new byte[8 * 4 * 4];
    for (var i = 0; i < 32; ++i) {
      rgba[i * 4] = levels[i % 4];
      rgba[i * 4 + 1] = levels[(i / 4) % 4];
      rgba[i * 4 + 2] = levels[(i / 16) % 2 * 3];
      rgba[i * 4 + 3] = (byte)(i % 3 == 0 ? 0 : 0xFF);
    }

    // 0x42 and 0x84 survive five bits; alpha is only nought or full, so ARGB1555 is chosen.
    var image = new RawImage { Width = 8, Height = 4, Format = PixelFormat.Rgba32, PixelData = rgba };
    var file = DreamcastPvrFile.FromRawImage(image);
    var back = DreamcastPvrFile.ToRawImage(DreamcastPvrReader.FromBytes(DreamcastPvrWriter.ToBytes(file)));
    Assert.Multiple(() => {
      Assert.That(file.PixelFormat, Is.EqualTo(DreamcastPvrPixelFormat.Argb1555));
      Assert.That(file.DataFormat, Is.EqualTo(DreamcastPvrDataFormat.RectangleTwiddled));
      Assert.That(back.PixelData, Is.EqualTo(rgba));
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesAHandBuiltFileByteForByte() {
    var original = _Pvr(DreamcastPvrPixelFormat.Argb4444, DreamcastPvrDataFormat.VqMipmaps, 8, 8,
      Enumerable.Range(0, 2048 + 1 + 1 + 4 + 16).Select(i => (byte)(i * 7)).ToArray());
    Assert.That(DreamcastPvrWriter.ToBytes(DreamcastPvrReader.FromBytes(original)), Is.EqualTo(original));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_UnknownAndNonPowerOfTwoTwiddled_AreRefused() {
    var good = _Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.SquareTwiddled, 4, 4, new byte[32]);
    var unknown = good.ToArray();
    unknown[25] = 0x0E;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => DreamcastPvrReader.FromBytes(good[..^1]));
      Assert.Throws<InvalidDataException>(() => DreamcastPvrReader.FromBytes(unknown));
      Assert.Throws<InvalidDataException>(() => DreamcastPvrReader.FromBytes(_Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.SquareTwiddled, 3, 3, new byte[18])));
      Assert.Throws<InvalidDataException>(() => DreamcastPvrReader.FromBytes("PVR\u0003 is PowerVR v3, not this"u8.ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.Rectangle, 4, 4, new byte[32]);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 0x1000);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(30), 0x1000);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => DreamcastPvrReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_TellsDreamcastPvrFromPowerVrV3ByTheirChunks() {
    var dreamcast = _Pvr(DreamcastPvrPixelFormat.Rgb565, DreamcastPvrDataFormat.SquareTwiddled, 4, 4, new byte[32]);
    var image = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgba32, PixelData = new byte[64] };
    var v3 = PvrWriter.ToBytes(PvrFile.FromRawImage(image));
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(dreamcast), Is.EqualTo(ImageFormat.DreamcastPvr));
      Assert.That(FormatRegistry.DetectFromBytes(dreamcast[16..]), Is.EqualTo(ImageFormat.DreamcastPvr));
      Assert.That(FormatRegistry.DetectFromBytes(v3), Is.EqualTo(ImageFormat.Pvr));
      Assert.That(FormatRegistry.DetectCandidatesFromExtension(".pvr"), Does.Contain(ImageFormat.Pvr).And.Contain(ImageFormat.DreamcastPvr));
    });
  }
}
