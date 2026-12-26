using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.XboxXpr;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Txd.Tests;

[TestFixture]
public sealed class TxdTests {

  private static TxdTexture _D3D9(uint raster, uint d3dFormat, int width, int height, int depth, byte[] level, byte flags = 0, byte[]? palette = null)
    => new() {
      Platform = TxdFile.PlatformD3D9, Name = "tex", RasterFormat = raster, FormatOrAlpha = d3dFormat,
      Width = width, Height = height, Depth = depth, Compression = flags, Palette = palette, Levels = [level],
    };

  private static byte[] _Bytes(params TxdTexture[] textures) => TxdWriter.ToBytes(new TxdFile { DeviceId = 2, Textures = textures });

  private static byte[] _Decode(TxdTexture texture, int index = 0) => TxdFile.ToRawImage(TxdReader.FromBytes(_Bytes(texture)), index).PixelData;

  /// <summary>One DXT1 block: colour 0 pure blue, colour 1 pure red, c0 &lt;= c1 so index 3 is transparent black.</summary>
  private static readonly byte[] _Dxt1ThreeColour = [0x1F, 0x00, 0x00, 0xF8, 0xFF, 0xFF, 0xFF, 0xFF];

  [Test]
  [Category("Unit")]
  public void Header_ChunksAndDetection() {
    var bytes = _Bytes(_D3D9(0x0500, 21, 2, 1, 32, [1, 2, 3, 4, 5, 6, 7, 8]));
    var file = TxdReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0x16, 0, 0, 0 }));
      Assert.That(BitConverter.ToUInt32(bytes, 4), Is.EqualTo((uint)bytes.Length - 12));
      Assert.That(BitConverter.ToUInt32(bytes, 8), Is.EqualTo(TxdFile.DefaultLibraryStamp));
      Assert.That(BitConverter.ToUInt32(bytes, 12), Is.EqualTo(1u));
      Assert.That(BitConverter.ToUInt16(bytes, 24), Is.EqualTo(1));
      Assert.That(BitConverter.ToUInt16(bytes, 26), Is.EqualTo(2));
      Assert.That(BitConverter.ToUInt32(bytes, 28), Is.EqualTo(0x15u));
      Assert.That(file.DeviceId, Is.EqualTo(2));
      Assert.That(file.Textures[0].Name, Is.EqualTo("tex"));
      Assert.That((file.Textures[0].Width, file.Textures[0].Height, file.Textures[0].Depth), Is.EqualTo((2, 1, 32)));
      Assert.That(TxdFile.MatchesSignature(bytes), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Txd));
      Assert.That(TxdFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignFiles_AreNotTakenForTxd() {
    var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(new byte[200]).ToArray();
    var zeros = new byte[256];
    var dff = _Bytes(_D3D9(0x0500, 21, 1, 1, 32, new byte[4]));
    dff[0] = 0x10; // a clump chunk, the model file next to the dictionary
    var wrongStruct = _Bytes(_D3D9(0x0500, 21, 1, 1, 32, new byte[4]));
    wrongStruct[16] = 8;
    Assert.Multiple(() => {
      Assert.That(TxdFile.MatchesSignature(png), Is.False);
      Assert.That(TxdFile.MatchesSignature(zeros), Is.False);
      Assert.That(TxdFile.MatchesSignature(dff), Is.False);
      Assert.That(TxdFile.MatchesSignature(wrongStruct), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(png), Is.EqualTo(ImageFormat.Png));
      Assert.That(FormatRegistry.DetectFromBytes(dff), Is.Not.EqualTo(ImageFormat.Txd));
    });
  }

  [TestCase(0x0500u, 32, new byte[] { 0x30, 0x20, 0x10, 0x40 }, new byte[] { 0x10, 0x20, 0x30, 0x40 })]
  [TestCase(0x0600u, 32, new byte[] { 0x30, 0x20, 0x10, 0x00 }, new byte[] { 0x10, 0x20, 0x30, 255 })]
  [TestCase(0x0600u, 24, new byte[] { 0x30, 0x20, 0x10 }, new byte[] { 0x10, 0x20, 0x30, 255 })]
  [TestCase(0x0200u, 16, new byte[] { 0x00, 0xF8 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(0x0200u, 16, new byte[] { 0xE0, 0x07 }, new byte[] { 0, 255, 0, 255 })]
  [TestCase(0x0100u, 16, new byte[] { 0x1F, 0x00 }, new byte[] { 0, 0, 255, 0 })]
  [TestCase(0x0100u, 16, new byte[] { 0x00, 0xFC }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(0x0A00u, 16, new byte[] { 0x10, 0x42 }, new byte[] { 132, 132, 132, 255 })]
  [TestCase(0x0300u, 16, new byte[] { 0x21, 0x43 }, new byte[] { 0x33, 0x22, 0x11, 0x44 })]
  [TestCase(0x0400u, 8, new byte[] { 0x7F }, new byte[] { 0x7F, 0x7F, 0x7F, 255 })]
  [Category("Unit")]
  public void D3D9_PlainTexels(uint raster, int depth, byte[] texel, byte[] expected)
    => Assert.That(_Decode(_D3D9(raster, 0, 1, 1, depth, texel)), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void D3D9_Pal8_UsesRgbaPalette() {
    var palette = new byte[256 * 4];
    palette[5 * 4] = 10;
    palette[5 * 4 + 1] = 20;
    palette[5 * 4 + 2] = 30;
    palette[5 * 4 + 3] = 40;
    var pixels = _Decode(_D3D9(0x2500, 0, 2, 1, 8, [5, 0], palette: palette));
    Assert.That(pixels, Is.EqualTo(new byte[] { 10, 20, 30, 40, 0, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void D3D9_Pal4_ReadsOneIndexPerByte() {
    var palette = new byte[32 * 4];
    palette[3 * 4] = 255;
    palette[3 * 4 + 3] = 255;
    var pixels = _Decode(_D3D9(0x4500, 0, 2, 1, 4, [3, 0], palette: palette));
    Assert.That(pixels, Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void D3D9_Dxt1_KeepsAlphaUnlessRasterIs565() {
    var withAlpha = _Decode(_D3D9(0x0100, TxdFile.FourCcDxt1, 4, 4, 16, _Dxt1ThreeColour, flags: 9));
    var opaque = _Decode(_D3D9(0x0200, TxdFile.FourCcDxt1, 4, 4, 16, _Dxt1ThreeColour, flags: 8));
    Assert.Multiple(() => {
      Assert.That(withAlpha.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));
      Assert.That(opaque.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void D3D9_Dxt5_DecodesAlphaAndColour() {
    // Alpha endpoints 255/0 with every index 0, colour block pure red with every index 0.
    byte[] block = [0xFF, 0x00, 0, 0, 0, 0, 0, 0, 0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0];
    var pixels = _Decode(_D3D9(0x0300, TxdFile.FourCcDxt5, 4, 4, 16, block, flags: 9));
    Assert.That(pixels.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void D3D8_CompressionNumberSelectsDxt() {
    var texture = new TxdTexture {
      Platform = TxdFile.PlatformD3D8, RasterFormat = 0x0200, FormatOrAlpha = 0, Width = 4, Height = 4, Depth = 16,
      Compression = 1, Levels = [_Dxt1ThreeColour],
    };
    var bytes = _Bytes(texture);
    var read = TxdReader.FromBytes(bytes).Textures[0];
    Assert.Multiple(() => {
      Assert.That(read.Platform, Is.EqualTo(TxdFile.PlatformD3D8));
      Assert.That(read.Compression, Is.EqualTo(1));
      Assert.That(TxdFile.ToRawImage(TxdReader.FromBytes(bytes)).PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 255 }));
      Assert.That(TxdWriter.ToBytes(TxdReader.FromBytes(bytes)), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Xbox_UnswizzlesAndSwapsPaletteToBgra() {
    var linear = Enumerable.Range(0, 16 * 4).Select(i => (byte)i).ToArray();
    var swizzled = XboxSwizzle.Swizzle(linear, 4, 4, 4);
    var texture = new TxdTexture {
      Platform = TxdFile.PlatformXbox, RasterFormat = 0x0500, FormatOrAlpha = 1, Width = 4, Height = 4, Depth = 32,
      Levels = [swizzled],
    };
    var pixels = _Decode(texture);

    var palette = new byte[256 * 4];
    palette[7 * 4] = 30; // B
    palette[7 * 4 + 1] = 20;
    palette[7 * 4 + 2] = 10; // R
    palette[7 * 4 + 3] = 255;
    var paletted = texture with { RasterFormat = 0x2500, Depth = 8, Palette = palette, Levels = [Enumerable.Repeat((byte)7, 16).ToArray()] };

    Assert.Multiple(() => {
      Assert.That(pixels.AsSpan(4 * 5, 4).ToArray(), Is.EqualTo(new byte[] { 22, 21, 20, 23 }));
      Assert.That(_Decode(paletted).AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 10, 20, 30, 255 }));
      var bytes = _Bytes(texture);
      Assert.That(TxdWriter.ToBytes(TxdReader.FromBytes(bytes)), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Xbox_Dxt1CodeAndAlphaFlag() {
    var texture = new TxdTexture {
      Platform = TxdFile.PlatformXbox, RasterFormat = 0x0100, FormatOrAlpha = 1, Width = 4, Height = 4, Depth = 16,
      Compression = 0x0C, Levels = [_Dxt1ThreeColour],
    };
    Assert.Multiple(() => {
      Assert.That(_Decode(texture)[3], Is.EqualTo(0));
      Assert.That(_Decode(texture with { FormatOrAlpha = 0 })[3], Is.EqualTo(255));
    });
  }

  // --- PS2 native textures ---

  private static string _Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "TxdFixtures", name);

  /// <summary>
  /// Dictionaries written by librw's own PS2 driver (commit 18532c2e, built locally with a small
  /// harness: generated pictures through <c>Raster::setFromImage</c> and <c>TexDictionary::streamWrite</c>),
  /// and the SHA-256 of librw's <c>Raster::toImage</c> + <c>Image::convertTo32</c> output for each.
  /// They cover new-style rasters (GIF packets) with swizzled PSMT8 and PSMT4, a 4-bit raster of a
  /// library older than 3.1.0.1 (not swizzled), mipmap chains before the palette, and C8888/C1555 texels.
  /// </summary>
  [TestCase("ps2_pal8_32_64.txd", "b955fadc46ab9fbd8b1ae27478e0dc567ad1abdc2fd67374bfd0bdd3ef9da29a")]
  [TestCase("ps2_pal8_32_8x4.txd", "6fe6a5abeec70af07b4baba7b546d1210d40f1b78c6625293f877fa212b88004")]
  [TestCase("ps2_pal8_32_mip.txd", "b955fadc46ab9fbd8b1ae27478e0dc567ad1abdc2fd67374bfd0bdd3ef9da29a")]
  [TestCase("ps2_pal4_32_64.txd", "1172e1f773c1e53bdc1672d133cf1a4e85aaaf2e89cce2fba3acf7da1a517e40")]
  [TestCase("ps2_pal4_32_old.txd", "1172e1f773c1e53bdc1672d133cf1a4e85aaaf2e89cce2fba3acf7da1a517e40")]
  [TestCase("ps2_pal4_32_mip.txd", "974c22e5f83423b20d6d1c4c9b3dc8b76cc6c6b54836a6011a4f1192498e10f1")]
  [TestCase("ps2_pal4_32_8x8.txd", "5e4e90d009f4567e6a5f6731f2df8225faacd2b7eb6986e3b794eca67c7151f0")]
  [TestCase("ps2_c8888_32.txd", "d87bf13f260b39c405995fd520fce6946fe06e3f099a0d91f180f026a0b57e26")]
  [TestCase("ps2_c8888_mip.txd", "92bb086e1345d4fd9463ca37919e9e9af9973bcbd94e1fb1fbb7bf14d7aea91e")]
  [TestCase("ps2_c1555_16.txd", "836e3cb3ed4c4770ef3f7a785fc6400e35e5a2cd115daf3551b3d1094b855e5a")]
  [Category("Integration")]
  public void Ps2_LibrwWrittenFiles_DecodeAsLibrw(string name, string sha256) {
    var bytes = File.ReadAllBytes(_Fixture(name));
    var file = TxdReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Textures[0].Platform, Is.EqualTo(TxdFile.PlatformPs2FourCc));
      Assert.That(file.Textures[0].Name, Is.EqualTo("tex"));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(TxdFile.ToRawImage(file, 0).PixelData)), Is.EqualTo(sha256));
      Assert.That(TxdWriter.ToBytes(file), Is.EqualTo(bytes), "rewritten byte for byte");
    });
  }

  [Test]
  [Category("Unit")]
  public void Ps2_SwizzleOfAFourRowGroup_MatchesLibrw() {
    // librw's swizzle(): row 0 of a 16-wide group keeps x 0-7 in even bytes 0-14 and 8-15 at 32-46.
    Assert.Multiple(() => {
      Assert.That(TxdPs2.Swizzle(0, 0, 4), Is.EqualTo(0));
      Assert.That(TxdPs2.Swizzle(1, 0, 4), Is.EqualTo(4));
      Assert.That(TxdPs2.Swizzle(8, 0, 4), Is.EqualTo(2));
      Assert.That(TxdPs2.Swizzle(0, 1, 4), Is.EqualTo(32));
      Assert.That(TxdPs2.Swizzle(0, 2, 4), Is.EqualTo(17));
      Assert.That(TxdPs2.UnpackVersion(0x1803FFFF), Is.EqualTo(0x36003u));
      Assert.That(TxdPs2.UnpackVersion(0x310), Is.EqualTo(0x31000u));
    });
  }

  /// <summary>The librw-written 8-bit texture restated as a version-1 raster: no GIF packets, still swizzled.</summary>
  [Test]
  [Category("Unit")]
  public void Ps2_Version1Raster_IsSwizzledWithoutGifPackets() {
    var file = TxdReader.FromBytes(File.ReadAllBytes(_Fixture("ps2_pal8_32_64.txd")));
    var texture = file.Textures[0];
    var header = (byte[])texture.Ps2RasterHeader!.Clone();
    var pixelSize = BitConverter.ToInt32(header, 48);
    var paletteSize = BitConverter.ToInt32(header, 52);
    var data = texture.Levels[0];
    byte[] stripped = [.. data.AsSpan(0x50, pixelSize - 0x50), .. data.AsSpan(pixelSize + 0x50, paletteSize - 0x50)];
    BitConverter.TryWriteBytes(header.AsSpan(14), (short)1);
    BitConverter.TryWriteBytes(header.AsSpan(48), pixelSize - 0x50);
    BitConverter.TryWriteBytes(header.AsSpan(52), paletteSize - 0x50);
    var old = texture with { Ps2RasterHeader = header, Levels = [stripped] };
    Assert.That(TxdFile.ToRawImage(new TxdFile { Textures = [old] }, 0).PixelData, Is.EqualTo(TxdFile.ToRawImage(file, 0).PixelData));
  }

  private static TxdTexture _Ps2(int width, int height, int depth, uint format, short version, byte[] pixels, byte[] palette, uint stamp = TxdFile.DefaultLibraryStamp) {
    var header = new byte[64];
    BitConverter.TryWriteBytes(header.AsSpan(0), width);
    BitConverter.TryWriteBytes(header.AsSpan(4), height);
    BitConverter.TryWriteBytes(header.AsSpan(8), depth);
    BitConverter.TryWriteBytes(header.AsSpan(12), (ushort)(format | 4));
    BitConverter.TryWriteBytes(header.AsSpan(14), version);
    BitConverter.TryWriteBytes(header.AsSpan(48), pixels.Length);
    BitConverter.TryWriteBytes(header.AsSpan(52), palette.Length);
    return new() {
      Platform = TxdFile.PlatformPs2FourCc, Name = "p", RasterFormat = format, RasterType = 4, Width = width, Height = height,
      Depth = depth, Ps2RasterHeader = header, Ps2RasterStamp = stamp, Levels = [[.. pixels, .. palette]],
    };
  }

  [Test]
  [Category("Unit")]
  public void Ps2_Version0Pal8_IsLinearWithAnEightTexelMinimumRow_AndCsm1Palette() {
    // 4x2 texels, rows padded to 8 bytes; palette entry 8 is stored at 16 (CSM1), alpha 0x80 is opaque.
    byte[] pixels = [0, 8, 16, 1, 9, 9, 9, 9, 2, 3, 0, 0, 9, 9, 9, 9];
    var palette = new byte[1024];
    for (var i = 0; i < 256; ++i)
      (palette[i * 4], palette[i * 4 + 1], palette[i * 4 + 2], palette[i * 4 + 3]) = ((byte)i, 0, 0, 0x80);

    var image = TxdFile.ToRawImage(new TxdFile { Textures = [_Ps2(4, 2, 8, 0x2500, 0, pixels, palette)] }, 0);
    Assert.That(Enumerable.Range(0, 8).Select(i => (int)image.PixelData[i * 4]), Is.EqualTo(new[] { 0, 16, 8, 1, 2, 3, 0, 0 }));
    Assert.That(image.PixelData[3], Is.EqualTo(255));
  }

  [Test]
  [Category("Unit")]
  public void Ps2_C1555Palette_ReadsRedFromTheLowBits() {
    // Not checked against librw: its rasterToImage copies 16-bit palettes without converting them.
    byte[] pixels = [0x10, 0, 0, 0, 0, 0, 0, 0];
    var palette = new byte[32];
    BitConverter.TryWriteBytes(palette.AsSpan(0), (ushort)0x801F);
    BitConverter.TryWriteBytes(palette.AsSpan(2), (ushort)0x7C00);
    var image = TxdFile.ToRawImage(new TxdFile { Textures = [_Ps2(2, 1, 4, 0x4100, 0, pixels, palette)] }, 0);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0, 255, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void Ps2_AbsurdSizes_AreRefusedBeforeAllocating() {
    var texture = _Ps2(65535, 65535, 8, 0x2500, 2, new byte[0x60], new byte[0x50 + 1024]);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => TxdFile.ToRawImage(new TxdFile { Textures = [texture] }, 0), Throws.TypeOf<InvalidDataException>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Ps2_TruncatedPixelStruct_IsRefused() {
    var bytes = File.ReadAllBytes(_Fixture("ps2_pal8_32_64.txd"));
    var file = TxdReader.FromBytes(bytes);
    var texture = file.Textures[0] with { Levels = [file.Textures[0].Levels[0][..100]] };
    Assert.That(() => TxdFile.ToRawImage(new TxdFile { Textures = [texture] }, 0), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void Ps2_WithoutFourCc_IsRefusedByName() {
    var ps2 = new TxdTexture { Platform = TxdFile.PlatformPs2, Levels = [[4, 0, 0, 0, 1, 2, 3, 4]] };
    var file = TxdReader.FromBytes(_Bytes(ps2));
    Assert.That(() => TxdFile.ToRawImage(file, 0), Throws.TypeOf<NotSupportedException>().With.Message.Contains("PS2"));
  }

  /// <summary>Compares every <c>name.txd</c> with librw's <c>name.rgba</c> dump in <c>TXD_PS2_ORACLE_DIR</c> (large files kept out of the repository).</summary>
  [Test]
  [Category("Regression")]
  public void Ps2_LocalOracleDumps_Match() {
    var dir = Environment.GetEnvironmentVariable("TXD_PS2_ORACLE_DIR");
    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
      Assert.Ignore("TXD_PS2_ORACLE_DIR is not set.");

    var files = Directory.GetFiles(dir!, "*.txd");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var expected = File.ReadAllBytes(Path.ChangeExtension(path, ".rgba"));
      Assert.That(TxdFile.ToRawImage(TxdReader.FromFile(new FileInfo(path)), 0).PixelData, Is.EqualTo(expected), path);
    }
  }

  [Test]
  [Category("Unit")]
  public void MultipleTextures_AreImagesInOrder() {
    var bytes = _Bytes(_D3D9(0x0400, 0, 1, 1, 8, [10]) with { Name = "a" }, _D3D9(0x0400, 0, 1, 1, 8, [20]) with { Name = "b" });
    var file = TxdReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Textures.Select(t => t.Name), Is.EqualTo(new[] { "a", "b" }));
      Assert.That(TxdFile.ToRawImage(file, 1).PixelData[0], Is.EqualTo(20));
      Assert.That(TxdFile.ReadImageInfo(bytes)!.Value.FrameCount, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromRawImage_IsLossless() {
    var image = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = Enumerable.Range(0, 24).Select(i => (byte)(i * 11)).ToArray() };
    var bytes = TxdWriter.ToBytes(TxdFile.FromRawImage(image));
    var back = TxdFile.ToRawImage(TxdReader.FromBytes(bytes));
    Assert.Multiple(() => {
      Assert.That((back.Width, back.Height), Is.EqualTo((3, 2)));
      Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
      Assert.That(TxdWriter.ToBytes(TxdReader.FromBytes(bytes)), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Bytes(_D3D9(0x0500, 21, 2, 2, 32, new byte[16]));
    for (var length = 0; length < bytes.Length; length += 7)
      Assert.That(() => TxdReader.FromBytes(bytes[..length]), Throws.InstanceOf<InvalidDataException>(), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizes_AreRefusedBeforeAllocating() {
    var bytes = _Bytes(_D3D9(0x0500, 21, 1, 1, 32, new byte[4]));
    var manyTextures = (byte[])bytes.Clone();
    manyTextures[24] = 0xFF;
    manyTextures[25] = 0xFF;

    // The level size field sits right before the level's four bytes at the end of the struct.
    var hugeLevel = (byte[])bytes.Clone();
    var levelSize = bytes.Length - 12 - 12 - 4 - 4;
    BitConverter.GetBytes(0x7FFFFFF0).CopyTo(hugeLevel, levelSize);

    var hugeImage = TxdReader.FromBytes(bytes);
    var giant = hugeImage with { Textures = [hugeImage.Textures[0] with { Width = 65535, Height = 65535 }] };

    Assert.Multiple(() => {
      Assert.That(() => TxdReader.FromBytes(manyTextures), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => TxdReader.FromBytes(hugeLevel), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => TxdFile.ToRawImage(TxdReader.FromBytes(TxdWriter.ToBytes(giant))), Throws.InstanceOf<InvalidDataException>());
    });
  }
}
