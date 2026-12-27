using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace FileFormat.Txd.Tests;

/// <summary>
/// GameCube native textures (platform 6, big-endian struct, GX texels). The layout is derived
/// from Magic.TXD's rwlib header struct and checked against real GameCube dictionaries.
/// </summary>
[TestFixture]
public sealed class TxdGameCubeTests {

  /// <summary>RenderWare 3.7.0.2, the stamp of the real GameCube dictionaries.</summary>
  private const uint _Stamp = 0x1C020037;

  /// <summary>A newest-layout struct body: the 104-byte header, the palette, the texel length and the texels.</summary>
  private static byte[] _Body(int width, int height, int depth, int levels, byte format, byte paletteFormat, byte[] palette, byte[] texels) {
    var body = new byte[104 + palette.Length + 4 + texels.Length];
    BinaryPrimitives.WriteUInt32BigEndian(body, 6);
    BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(4), 0x1101);
    BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16), 1);
    Encoding.ASCII.GetBytes("logo").CopyTo(body, 24);
    BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(88), 0x4104);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(92), (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(94), (ushort)height);
    body[96] = (byte)depth;
    body[97] = (byte)levels;
    body[98] = format;
    body[99] = paletteFormat;
    BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(100), 1);
    palette.CopyTo(body, 104);
    BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(104 + palette.Length), (uint)texels.Length);
    texels.CopyTo(body, 108 + palette.Length);
    return body;
  }

  private static byte[] _Dictionary(byte[] body, uint stamp = _Stamp)
    => TxdWriter.ToBytes(new TxdFile {
      LibraryStamp = stamp,
      Textures = [new TxdTexture { Platform = TxdFile.PlatformGameCube, LibraryStamp = stamp, Levels = [body] }],
    });

  /// <summary>C4 with an RGB5A3 palette: opaque red, opaque green, transparent red, opaque blue.</summary>
  private static byte[] _C4Body() {
    var palette = new byte[32];
    BinaryPrimitives.WriteUInt16BigEndian(palette, 0xFC00);
    BinaryPrimitives.WriteUInt16BigEndian(palette.AsSpan(2), 0x83E0);
    BinaryPrimitives.WriteUInt16BigEndian(palette.AsSpan(4), 0x0F00);
    BinaryPrimitives.WriteUInt16BigEndian(palette.AsSpan(6), 0x700F);
    var texels = new byte[32];
    texels[0] = 0x01;
    texels[1] = 0x23;
    return _Body(8, 8, 4, 1, 8, 2, palette, texels);
  }

  [Test]
  [Category("Unit")]
  public void C4WithRgb5A3Palette_DecodesFromTheBigEndianStruct_AndRewritesByteForByte() {
    var bytes = _Dictionary(_C4Body());
    var file = TxdReader.FromBytes(bytes);
    var texture = file.Textures[0];
    var image = TxdFile.ToRawImage(file, 0);
    Assert.Multiple(() => {
      Assert.That(texture.Platform, Is.EqualTo(TxdFile.PlatformGameCube));
      Assert.That((texture.Name, texture.Width, texture.Height, texture.Depth, texture.LevelCount), Is.EqualTo(("logo", 8, 8, 4, 1)));
      Assert.That(TxdFile.ReadImageInfo(bytes)?.Compression, Does.Contain("GameCube C4"));
      Assert.That((image.Width, image.Height), Is.EqualTo((8, 8)));
      Assert.That(image.PixelData[..16], Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 255, 0, 0, 0, 0, 0, 255, 255 }));
      Assert.That(image.PixelData[16..20], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(TxdWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Rgb565WithAMipChain_DecodesTheLargestLevel() {
    // 4x4 RGB565 is one block of 32 bytes; its 2x2 level is padded to a whole block as well.
    var texels = new byte[64];
    for (var i = 0; i < 16; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(texels.AsSpan(i * 2), 0x001F);
    var image = TxdFile.ToRawImage(TxdReader.FromBytes(_Dictionary(_Body(4, 4, 16, 2, 4, 0xFF, [], texels))), 0);
    Assert.That(image.PixelData.Chunk(4).All(static p => p.SequenceEqual(new byte[] { 0, 0, 255, 255 })), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void HeaderBefore3303_IsRefusedByName() {
    var file = TxdReader.FromBytes(_Dictionary(_C4Body(), 0x0C02FFFF));
    Assert.That(() => TxdFile.ToRawImage(file, 0), Throws.TypeOf<NotSupportedException>().With.Message.Contains("3.3.0.2"));
  }

  [Test]
  [Category("Unit")]
  public void UnknownGxFormat_IsRefusedByName() {
    var file = TxdReader.FromBytes(_Dictionary(_Body(8, 8, 4, 1, 0x0A, 2, new byte[32], new byte[64])));
    Assert.That(() => TxdFile.ToRawImage(file, 0), Throws.TypeOf<NotSupportedException>().With.Message.Contains("0x0A"));
  }

  [Test]
  [Category("Unit")]
  public void TexelsShorterThanTheLargestLevel_AreRefused() {
    var file = TxdReader.FromBytes(_Dictionary(_Body(16, 16, 4, 1, 8, 2, new byte[32], new byte[32])));
    Assert.That(() => TxdFile.ToRawImage(file, 0), Throws.TypeOf<InvalidDataException>());
  }

  /// <summary>
  /// Real GameCube dictionaries (Shadow the Hedgehog, RenderWare 3.7.0.2; not committed) in
  /// <c>TXD_GC_SAMPLES</c>, C4/C8 with RGB565 and RGB5A3 palettes. The same GX texels and palettes
  /// wrapped in a TPL were decoded by wimgt 2.42a: four textures are identical (their SHA-256 is
  /// wimgt's), gamemenu, bg and routedisplay differ by at most 1 in a colour channel and never in
  /// alpha, because wimgt rounds 5-bit colours by 255/31 where the shared GX codec replicates bits.
  /// </summary>
  [TestCase("FadeLogo.txd", 0, "logo", 1, 1, "df3f619804a92fdb4057192dc43dd748ea778adc52bc498ce80524c014b81119")]
  [TestCase("Advertise_EN.txd", 0, "Movie_EN00", 256, 256, "2e3f2a5285dac9aa796318af5e6c31700b9cc10d4409c26d1e83c21b54e9488d")]
  [TestCase("SelectMode_EN.txd", 0, "gamemenu", 256, 256, "6c6a849ea7ec27a61faab46c33fad36df098c3560aceccd1b780913e23344eca")]
  [TestCase("SelectMode_EN.txd", 1, "selectmode", 512, 512, "5def1b0d05a935035dc0bf25f358bf4df620c273ab5880aa474decc6ae78c540")]
  [TestCase("SelectMode_EN.txd", 2, "bg", 512, 512, "5af3ca33e8a7f360a891cb53b14a1db647c2eeff42295ba2c7ed9b3e038ee038")]
  [TestCase("SelectMode_EN.txd", 3, "routedisplay", 256, 128, "93e3d3662dac03a40f07513b7a40eda6889fe8dab5f16d3a9694ff7d65592b94")]
  [TestCase("SelectMode_EN.txd", 4, "missionpics", 1024, 512, "0183e7f033a0b32c664c86d21ecf184256c121badf524aa023241359c449183d")]
  [Category("Regression")]
  public void RealGameCubeDictionary_DecodesAsWimgt_AndRewritesByteForByte(string name, int index, string texture, int width, int height, string sha256) {
    var dir = Environment.GetEnvironmentVariable("TXD_GC_SAMPLES");
    if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, name)))
      Assert.Ignore("Set TXD_GC_SAMPLES to a folder with the GameCube dictionaries.");

    var bytes = File.ReadAllBytes(Path.Combine(dir!, name));
    var file = TxdReader.FromBytes(bytes);
    var image = TxdFile.ToRawImage(file, index);
    Assert.Multiple(() => {
      Assert.That(file.Textures[index].Name, Is.EqualTo(texture));
      Assert.That((image.Width, image.Height), Is.EqualTo((width, height)));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(image.PixelData)), Is.EqualTo(sha256));
      Assert.That(TxdWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }
}
