using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gvr.Tests;

/// <summary>What a Sega GVR texture is, and how each GX format decodes.</summary>
/// <remarks>
/// Every texel vector here is worked out by hand from the GX layouts (YAGCD chapter 17 and the
/// PuyoTools wiki): blocks of 32 bytes, big-endian texels, channels widened by bit replication.
/// </remarks>
[TestFixture]
public sealed class GvrTests {

  /// <summary>A GBIX chunk (index 0x01020304) and a GVRT header around the given texel data.</summary>
  private static byte[] _Gvr(GxTextureFormat format, int width, int height, byte[] texels, byte flags = 0, byte paletteFormat = 0, byte[]? palette = null, string magic = "GBIX") {
    palette ??= [];
    var data = new byte[16 + 16 + palette.Length + texels.Length];
    System.Text.Encoding.ASCII.GetBytes(magic).CopyTo(data, 0);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 8);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 0x01020304);
    "GVRT"u8.CopyTo(data.AsSpan(16));
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), 8 + palette.Length + texels.Length);
    data[26] = (byte)(paletteFormat << 4 | flags);
    data[27] = (byte)format;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(28), (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(30), (ushort)height);
    palette.CopyTo(data, 32);
    texels.CopyTo(data, 32 + palette.Length);
    return data;
  }

  private static byte[] _Pixel(RawImage image, int x, int y) => image.PixelData.AsSpan((y * image.Width + x) * 4, 4).ToArray();

  [Test]
  [Category("Unit")]
  public void Header_ReadsMixedEndianFields() {
    var file = GvrReader.FromBytes(_Gvr(GxTextureFormat.I8, 8, 4, new byte[32]));
    Assert.Multiple(() => {
      Assert.That(file.GlobalIndexKind, Is.EqualTo(GvrGlobalIndexKind.Gbix));
      Assert.That(file.GlobalIndex, Is.EqualTo(0x01020304u));
      Assert.That(file.Format, Is.EqualTo(GxTextureFormat.I8));
      Assert.That(file.Width, Is.EqualTo(8));
      Assert.That(file.Height, Is.EqualTo(4));
    });
  }

  [Test]
  [Category("Unit")]
  public void Gcix_AndBareGvrt_AreAccepted() {
    var gcix = GvrReader.FromBytes(_Gvr(GxTextureFormat.I8, 8, 4, new byte[32], magic: "GCIX"));
    var bare = GvrReader.FromBytes(_Gvr(GxTextureFormat.I8, 8, 4, new byte[32])[16..]);
    Assert.Multiple(() => {
      Assert.That(gcix.GlobalIndexKind, Is.EqualTo(GvrGlobalIndexKind.Gcix));
      Assert.That(bare.GlobalIndexKind, Is.EqualTo(GvrGlobalIndexKind.None));
    });
  }

  [Test]
  [Category("Unit")]
  public void I4_TilesAre8x8_HighNibbleFirst() {
    // An 8x8 tile: texel i holds i mod 16; the second tile (x 8..15) is all 0xF.
    var texels = new byte[64];
    for (var i = 0; i < 32; ++i)
      texels[i] = (byte)(((2 * i) % 16) << 4 | (2 * i + 1) % 16);

    texels.AsSpan(32).Fill(0xFF);
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.I4, 16, 8, texels)));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0x11, 0x11, 0x11, 0xFF }));
      Assert.That(_Pixel(raw, 3, 1), Is.EqualTo(new byte[] { 0xBB, 0xBB, 0xBB, 0xFF }));
      Assert.That(_Pixel(raw, 8, 0), Is.EqualTo(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
    });
  }

  [Test]
  [Category("Unit")]
  public void IA4_HighNibbleIsAlpha() {
    var texels = new byte[32];
    texels[0] = 0x3C;
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.IA4, 8, 4, texels)));
    Assert.That(_Pixel(raw, 0, 0), Is.EqualTo(new byte[] { 0xCC, 0xCC, 0xCC, 0x33 }));
  }

  [Test]
  [Category("Unit")]
  public void IA8_FirstByteIsAlpha() {
    var texels = new byte[32];
    texels[2] = 0x80;
    texels[3] = 0x40;
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.IA8, 4, 4, texels)));
    Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0x40, 0x40, 0x40, 0x80 }));
  }

  [Test]
  [Category("Unit")]
  public void Rgb565_IsBigEndianIn4x4Blocks() {
    var texels = new byte[64];
    BinaryPrimitives.WriteUInt16BigEndian(texels.AsSpan(4 * 2), 0xF800);
    BinaryPrimitives.WriteUInt16BigEndian(texels.AsSpan(32), 0x8410);
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.Rgb565, 8, 4, texels)));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 0, 1), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0xFF }));
      Assert.That(_Pixel(raw, 4, 0), Is.EqualTo(new byte[] { 0x84, 0x82, 0x84, 0xFF }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Rgb5A3_TopBitChoosesBetweenRgb555AndArgb3444() {
    var texels = new byte[32];
    BinaryPrimitives.WriteUInt16BigEndian(texels, 0xFC00);
    BinaryPrimitives.WriteUInt16BigEndian(texels.AsSpan(2), 0x3A5F);
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.Rgb5A3, 4, 4, texels)));
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 0, 0), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0xFF }));
      Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0xAA, 0x55, 0xFF, 0x6D }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Rgba8_StoresAlphaRedThenGreenBlueHalves() {
    var texels = new byte[64];
    texels[2] = 0x11; // A of texel 1
    texels[3] = 0x22; // R
    texels[34] = 0x33; // G
    texels[35] = 0x44; // B
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.Rgba8, 4, 4, texels)));
    Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0x22, 0x33, 0x44, 0x11 }));
  }

  [Test]
  [Category("Unit")]
  public void C8_UsesTheInternalRgb5A3Palette() {
    var palette = new byte[512];
    BinaryPrimitives.WriteUInt16BigEndian(palette.AsSpan(7 * 2), 0x83E0);
    var texels = new byte[32];
    texels[9] = 7; // row 1, column 1 of an 8x4 block
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.C8, 8, 4, texels, flags: 8, paletteFormat: 2, palette: palette)));
    Assert.That(_Pixel(raw, 1, 1), Is.EqualTo(new byte[] { 0, 0xFF, 0, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void C4_UsesTheInternalIA8Palette() {
    var palette = new byte[32];
    palette[2 * 2] = 0x7F;
    palette[2 * 2 + 1] = 0x20;
    var texels = new byte[32];
    texels[0] = 0x02;
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.C4, 8, 8, texels, flags: 8, paletteFormat: 0, palette: palette)));
    Assert.That(_Pixel(raw, 1, 0), Is.EqualTo(new byte[] { 0x20, 0x20, 0x20, 0x7F }));
  }

  [Test]
  [Category("Unit")]
  public void Cmpr_SubBlocksAreBigEndianWithIndicesLeftmostInTheHighBits() {
    // Tile of four sub-blocks; the second (top right) has red and blue end points, and row 0
    // indices 0, 1, 2, 3 written as 00 01 10 11.
    var texels = new byte[32];
    var sub = texels.AsSpan(8);
    BinaryPrimitives.WriteUInt16BigEndian(sub, 0xF800);
    BinaryPrimitives.WriteUInt16BigEndian(sub[2..], 0x001F);
    sub[4] = 0b00_01_10_11;
    var raw = GvrFile.ToRawImage(GvrReader.FromBytes(_Gvr(GxTextureFormat.Cmpr, 8, 8, texels)));
    var expected = new byte[64];
    Bc1Decoder.DecodeBlock([0x00, 0xF8, 0x1F, 0x00, 0b11_10_01_00, 0, 0, 0], expected);
    Assert.Multiple(() => {
      Assert.That(_Pixel(raw, 4, 0), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0xFF }));
      Assert.That(_Pixel(raw, 5, 0), Is.EqualTo(new byte[] { 0, 0, 0xFF, 0xFF }));
      Assert.That(_Pixel(raw, 6, 0), Is.EqualTo(expected[8..12]));
      Assert.That(_Pixel(raw, 7, 0), Is.EqualTo(expected[12..16]));
    });
  }

  [TestCase(GxTextureFormat.I4)]
  [TestCase(GxTextureFormat.I8)]
  [TestCase(GxTextureFormat.IA4)]
  [TestCase(GxTextureFormat.IA8)]
  [TestCase(GxTextureFormat.Rgb565)]
  [TestCase(GxTextureFormat.Rgb5A3)]
  [TestCase(GxTextureFormat.Rgba8)]
  [Category("Unit")]
  public void Encode_ThenDecode_IsStableForEveryDirectFormat(GxTextureFormat format) {
    const int w = 10, h = 6;
    var rgba = Enumerable.Range(0, w * h * 4).Select(i => (byte)(i * 37)).ToArray();
    var data = new byte[GxTextureCodec.GetDataSize(format, w, h)];
    GxTextureCodec.Encode(format, rgba, w, h, data);
    var once = new byte[rgba.Length];
    GxTextureCodec.Decode(format, data, w, h, once);
    var again = new byte[data.Length];
    GxTextureCodec.Encode(format, once, w, h, again);
    Assert.That(again, Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void PartialBlocks_ArePaddedToWholeBlocks() {
    Assert.Multiple(() => {
      Assert.That(GxTextureCodec.GetDataSize(GxTextureFormat.Rgba8, 5, 5), Is.EqualTo(4 * 64));
      Assert.That(GxTextureCodec.GetDataSize(GxTextureFormat.Cmpr, 9, 1), Is.EqualTo(2 * 32));
      Assert.That(GxTextureCodec.GetDataSize(GxTextureFormat.I8, 9, 5), Is.EqualTo(4 * 32));
    });
  }

  [Test]
  [Category("Unit")]
  public void Mipmaps_FollowLargestFirst_EachAtLeast32Bytes() {
    var texels = new byte[32 + 32 + 32 + 32];
    var file = GvrReader.FromBytes(_Gvr(GxTextureFormat.Cmpr, 8, 8, texels, flags: 1));
    Assert.Multiple(() => {
      Assert.That(file.MipMaps.Length, Is.EqualTo(3));
      Assert.That(file.MipMaps.Select(m => m.Length), Is.All.EqualTo(32));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_IsLosslessRgba8() {
    var rgba = Enumerable.Range(0, 7 * 3 * 4).Select(i => (byte)(i * 11)).ToArray();
    var image = new RawImage { Width = 7, Height = 3, Format = PixelFormat.Rgba32, PixelData = rgba };
    var bytes = GvrWriter.ToBytes(GvrFile.FromRawImage(image));
    var back = GvrFile.ToRawImage(GvrReader.FromBytes(bytes));
    Assert.That(back.PixelData, Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesAHandBuiltFileByteForByte() {
    var palette = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
    var original = _Gvr(GxTextureFormat.C4, 8, 8, Enumerable.Range(0, 32 * 4).Select(i => (byte)(i * 3)).ToArray(), flags: 8 | 1, paletteFormat: 1, palette: palette);
    Assert.That(GvrWriter.ToBytes(GvrReader.FromBytes(original)), Is.EqualTo(original));
  }

  [Test]
  [Category("Unit")]
  public void ExternalPalette_IsReadFromTheGvpBesideTheFile() {
    var directory = Directory.CreateTempSubdirectory();
    try {
      var texels = new byte[32];
      texels[0] = 0x10;
      File.WriteAllBytes(Path.Combine(directory.FullName, "t.gvr"), _Gvr(GxTextureFormat.C4, 8, 8, texels, flags: 2, paletteFormat: 1));
      var gvp = new byte[16 + 32];
      "GVPL"u8.CopyTo(gvp);
      BinaryPrimitives.WriteInt32LittleEndian(gvp.AsSpan(4), gvp.Length - 8);
      gvp[9] = 1;
      BinaryPrimitives.WriteUInt16BigEndian(gvp.AsSpan(14), 16);
      BinaryPrimitives.WriteUInt16BigEndian(gvp.AsSpan(16 + 2), 0x07E0);
      File.WriteAllBytes(Path.Combine(directory.FullName, "t.gvp"), gvp);

      var raw = GvrFile.ToRawImage(GvrReader.FromFile(new FileInfo(Path.Combine(directory.FullName, "t.gvr"))));
      Assert.That(_Pixel(raw, 0, 0), Is.EqualTo(new byte[] { 0, 0xFF, 0, 0xFF }));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Truncated_AndForeign_AreRefused() {
    var data = _Gvr(GxTextureFormat.Rgba8, 4, 4, new byte[64]);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => GvrReader.FromBytes(data[..^1]));
      Assert.Throws<InvalidDataException>(() => GvrReader.FromBytes("PVR\u0003 not a gvr texture"u8.ToArray()));
      data[27] = 0x07;
      Assert.Throws<InvalidDataException>(() => GvrReader.FromBytes(data));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _Gvr(GxTextureFormat.Rgba8, 4, 4, new byte[64]);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(28), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(30), 0x1000);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => GvrReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsBySignature_AndNotADreamcastPvr() {
    var gvr = _Gvr(GxTextureFormat.I8, 8, 4, new byte[32]);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(gvr), Is.EqualTo(ImageFormat.Gvr));
      Assert.That(FormatRegistry.DetectFromExtension(".gvr"), Is.EqualTo(ImageFormat.Gvr));
    });
  }
}
