using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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

  // --- XPR2 (Xbox 360) ---

  /// <summary>
  /// SHA-256 of ReverseBox's <c>unswizzle_x360</c> (reversebox/image/swizzling/swizzle_x360.py, run
  /// locally as an oracle; a conversion of the XGAddress2DTiled functions independent of xenia's
  /// code) over the same generated tiled data, block size 1, for the given width and height in blocks
  /// and bytes per block.
  /// </summary>
  [TestCase(32, 32, 4, "42859a4b8abf776193b24ace7d2e1dcc16c140ab9c9232a6f561495ec2edc969")]
  [TestCase(64, 32, 8, "1bab160061bc942a5d24b61f832def5dc4b0952d3ca3604ce585dc42eea01cac")]
  [TestCase(40, 24, 16, "7a187405f8fbe93215fb6b09f66cffd0a02387457a5b8522f50b2eca6c6b187c")]
  [TestCase(128, 64, 1, "291310e4584df299045afc4499428736c23208e74e3e92472b8e71601751a6b7")]
  [TestCase(96, 96, 2, "8ebde7bf8b3edebafd2e2fb78a354b15ebeb27a0a2ae91c7124abc29e8e1a059")]
  [TestCase(16, 8, 8, "55f1ed9b44daf126839dde79ad817091f362656b1b0c6e1612284bfeb3876ea2")]
  [TestCase(33, 70, 4, "0ff7fe49a20333d7959f1affe93be88f5bd15101fb77d7deb9398a9f525c9fb4")]
  [Category("Unit")]
  public void XenosUntile_MatchesReverseBox(int width, int height, int bytesPerBlock, string sha256) {
    // ReverseBox walks pitch × height blocks of tiled data; the rest of the last pages reads as zero.
    var source = new byte[XenosTiling.TiledSize(width, height, bytesPerBlock)];
    _Gen(XenosTiling.Align(width) * XenosTiling.Align(height) * bytesPerBlock).CopyTo(source, 0);
    var output = XenosTiling.Untile(source, width, height, width, bytesPerBlock);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(output)), Is.EqualTo(sha256));
    Assert.That(XenosTiling.Untile(XenosTiling.Tile(output, width, height, bytesPerBlock), width, height, width, bytesPerBlock), Is.EqualTo(output));
  }

  [TestCase(2, 70, 33)]
  [TestCase(6, 100, 65)]
  [TestCase(18, 260, 132)]
  [TestCase(20, 128, 8)]
  [TestCase(6, 1, 1)]
  [Category("Unit")]
  public void XenosTiledExtent_IsTheFurthestVisibleBlock(int format, int width, int height) {
    var texture = new XenosTexture { FetchConstant = _Fetch(format, width, height, true, 0) };
    var (bytes, side, _) = XenosFormats.Layout(format);
    var pitch = XenosTiling.Align(XenosFormats.TiledPitchBlocks(texture));
    long end = 0;
    for (var y = 0; y < (height + side - 1) / side; ++y)
      for (var x = 0; x < (width + side - 1) / side; ++x)
        end = Math.Max(end, XenosTiling.Tiled2D(x, y, pitch, int.Log2(bytes)) + (long)bytes);

    Assert.That(XenosFormats.TiledExtent(texture), Is.EqualTo(end));
  }

  private const uint _SWIZZLE_XYZW = 0 | 1 << 3 | 2 << 6 | 3 << 9;

  private static uint[] _Fetch(int format, int width, int height, bool tiled, int endian, uint swizzle = _SWIZZLE_XYZW, int pitch = 0, int dimension = 1)
    => [
      2u | (uint)((pitch == 0 ? (width + 31) & ~31 : pitch) / 32) << 22 | (tiled ? 1u << 31 : 0),
      (uint)format | (uint)endian << 6,
      (uint)(width - 1) | (uint)(height - 1) << 13,
      swizzle << 1,
      0,
      (uint)dimension << 9,
    ];

  /// <summary>An XPR2 laid out by hand: 16- or 24-byte entries, then 52-byte D3D headers, names, and the data on a 4 KiB boundary.</summary>
  private static byte[] _Xpr2(uint[] fetch, byte[] data, int stride = 16, string name = "tex", string type = "TX2D") {
    var header = new byte[4096 - 12];
    BinaryPrimitives.WriteUInt32BigEndian(header, 1);
    var d3d = 4 + stride;
    var nameAt = d3d + 52;
    Encoding.ASCII.GetBytes(type).CopyTo(header, 4);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), (uint)d3d);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 52);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(stride == 24 ? 20 : 16), (uint)nameAt);
    for (var w = 0; w < 6; ++w)
      BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(d3d + 28 + 4 * w), fetch[w]);

    Encoding.ASCII.GetBytes(name).CopyTo(header, nameAt);
    var file = new byte[12 + header.Length + data.Length];
    "XPR2"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), (uint)header.Length);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), (uint)data.Length);
    header.CopyTo(file, 12);
    data.CopyTo(file, 12 + header.Length);
    // The count sits in the header's first word, at file offset 12.
    return file;
  }

  [TestCase(16)]
  [TestCase(24)]
  [Category("Unit")]
  public void Xpr2_LinearArgb_IsSwappedAndSelected(int stride) {
    // 2x1 8_8_8_8, linear rows of 256 bytes, endian 8in32: stored A R G B, read as x=B y=G z=R w=A, shown Z Y X W.
    var data = new byte[256];
    byte[] first = [0x80, 0x10, 0x20, 0x30], second = [0xFF, 0x40, 0x50, 0x60];
    first.CopyTo(data, 0);
    second.CopyTo(data, 4);
    var file = XboxXprReader.FromSpan(_Xpr2(_Fetch(6, 2, 1, false, 2, 2 | 1 << 3 | 0 << 6 | 3 << 9), data, stride));
    Assert.Multiple(() => {
      Assert.That(file.Xbox360Textures[0].Name, Is.EqualTo("tex"));
      Assert.That(XboxXprFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 0x10, 0x20, 0x30, 0x80, 0x40, 0x50, 0x60, 0xFF }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_TiledDxt1_WithEndian8In16_DecodesAsBc1() {
    // 64x32 DXT1: 16x8 blocks, tiled in one 32x32-block macro tile after a 16-bit swap.
    var blocks = _Gen(16 * 8 * 8);
    var expected = new byte[64 * 32 * 4];
    FileFormat.Core.BlockDecoders.Bc1Decoder.DecodeImage(blocks, 64, 32, expected);
    var tiled = XenosTiling.Tile(blocks, 16, 8, 8);
    for (var i = 0; i < tiled.Length; i += 2)
      (tiled[i], tiled[i + 1]) = (tiled[i + 1], tiled[i]);

    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr2(_Fetch(18, 64, 32, true, 1), tiled)));
    Assert.That(raw.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_Ctx1Block_MixesItsEndPoints() {
    // End points (x=0x30, y=0x90) and (x=0xF0, y=0x00); codes 0, 1, 2, 3 in the first row.
    byte[] block = [0x90, 0x30, 0x00, 0xF0, 0b11_10_01_00, 0, 0, 0];
    var texels = new byte[64];
    XenosFormats.DecodeCtx1Block(block, texels);
    Assert.That(texels[..16], Is.EqualTo(new byte[] { 0x30, 0x90, 0, 255, 0xF0, 0x00, 0, 255, 0x70, 0x60, 0, 255, 0xB0, 0x30, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_SingleComponent_IsRepeated_AndConstantsSelectable() {
    // k_8 linear: x repeated into y, z, w; destination X, 1, 0, X.
    var data = new byte[256];
    data[0] = 0x42;
    var swizzle = 0u | 5u << 3 | 4u << 6 | 3u << 9;
    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr2(_Fetch(2, 1, 1, false, 0, swizzle), data)));
    Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 0x42, 255, 0, 0x42 }));
  }

  [TestCase(4, new byte[] { 0x1F, 0xF8 }, new byte[] { 255, 0, 255, 255 })]
  [TestCase(3, new byte[] { 0x1F, 0x80 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(15, new byte[] { 0x21, 0x43 }, new byte[] { 17, 34, 51, 68 })]
  [TestCase(10, new byte[] { 0x11, 0x22 }, new byte[] { 0x11, 0x22, 0x22, 0x22 })]
  [Category("Unit")]
  public void Xpr2_SixteenBitFormats_CountComponentsFromTheLowBits(int format, byte[] element, byte[] rgba) {
    var data = new byte[256];
    element.CopyTo(data, 0);
    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr2(_Fetch(format, 1, 1, false, 0), data)));
    Assert.That(raw.PixelData, Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_PitchWiderThanTheTexture_IsCropped() {
    // 2x2 8_8_8_8 with a pitch of 128 texels: rows 512 bytes apart.
    var data = new byte[512 + 8];
    data[0] = 1;
    data[512] = 2;
    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr2(_Fetch(6, 2, 2, false, 0, pitch: 128), data)));
    Assert.That(raw.PixelData[0], Is.EqualTo(1));
    Assert.That(raw.PixelData[8], Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_RoundTrip_ThroughTheWriter() {
    var pixels = _Gen(37 * 21 * 4);
    var image = new RawImage { Width = 37, Height = 21, Format = PixelFormat.Bgra32, PixelData = pixels };
    var bytes = XboxXprWriter.ToBytes(XboxXprFile.FromRawImageXbox360(image));
    var file = XboxXprReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo("XPR2"u8.ToArray()));
      Assert.That((12 + BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4))) % 4096, Is.Zero);
      Assert.That(file.Xbox360Textures[0].IsTiled, Is.True);
      Assert.That(XboxXprFile.ToRawImage(file).ToBgra32(), Is.EqualTo(pixels));
      Assert.That(XboxXprWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_TiledLevelWithoutTrailingPadding_IsRead() {
    // A 32x8 8_8_8_8 level reaches only part of its 32x32 macro tile.
    var image = new RawImage { Width = 32, Height = 8, Format = PixelFormat.Bgra32, PixelData = _Gen(32 * 8 * 4) };
    var full = XboxXprFile.FromRawImageXbox360(image).Xbox360Textures[0];
    var extent = (int)XenosFormats.TiledExtent(full);
    Assert.That(extent, Is.LessThan(full.Data.Length));
    var raw = XboxXprFile.ToRawImage(XboxXprReader.FromSpan(_Xpr2(full.FetchConstant, full.Data[..extent])));
    Assert.That(raw.ToBgra32(), Is.EqualTo(image.PixelData));
  }

  [TestCase(3, "cube")]
  [TestCase(2, "volume")]
  [Category("Unit")]
  public void Xpr2_CubeAndVolume_AreRefusedByName(int dimension, string word) {
    var bytes = _Xpr2(_Fetch(6, 4, 4, false, 0, dimension: dimension), new byte[4096]);
    Assert.That(() => XboxXprReader.FromSpan(bytes), Throws.TypeOf<NotSupportedException>().With.Message.Contains(word));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_UnsupportedFormat_IsRefusedByName() {
    var bytes = _Xpr2(_Fetch(38, 4, 4, false, 0), new byte[4096]);
    Assert.That(() => XboxXprReader.FromSpan(bytes), Throws.TypeOf<NotSupportedException>().With.Message.Contains("format"));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_OnlyCubeResources_AreRefusedByName() {
    var bytes = _Xpr2(_Fetch(6, 4, 4, false, 0), new byte[4096], type: "TXCM");
    Assert.That(() => XboxXprReader.FromSpan(bytes), Throws.TypeOf<NotSupportedException>().With.Message.Contains("TXCM"));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = _Xpr2(_Fetch(6, 8192, 8192, true, 0), new byte[4096]);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => XboxXprReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_TruncatedHeader_IsRefused() {
    var bytes = _Xpr2(_Fetch(6, 4, 4, false, 0), new byte[4096]);
    Assert.Throws<InvalidDataException>(() => XboxXprReader.FromSpan(bytes.AsSpan(0, 200)));
  }

  [Test]
  [Category("Unit")]
  public void Xpr2_ImageInfo_ComesFromTheHeader() {
    var bytes = _Xpr2(_Fetch(20, 64, 32, true, 1), new byte[16384]);
    Assert.That(XboxXprFile.ReadImageInfo(bytes.AsSpan(0, 4096)), Is.EqualTo(new ImageInfo(64, 32, 8, "DXT4_5", "Block", 1)));
  }
}
