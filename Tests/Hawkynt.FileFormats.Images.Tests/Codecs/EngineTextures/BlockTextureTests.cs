using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.EngineTextures.Tests;

[TestFixture]
public sealed class BlockTextureTests {

  [TestCase(nameof(BlockCodec.Bc1), 4, 4, 8L)]
  [TestCase(nameof(BlockCodec.Bc1), 5, 5, 32L)]
  [TestCase(nameof(BlockCodec.Bc3), 1, 1, 16L)]
  [TestCase(nameof(BlockCodec.Bc7), 8, 4, 32L)]
  [TestCase(nameof(BlockCodec.EacR11), 4, 8, 16L)]
  [TestCase(nameof(BlockCodec.Pvrtc2Bpp), 16, 8, 32L)]
  [TestCase(nameof(BlockCodec.Pvrtc4Bpp), 8, 8, 32L)]
  [Category("Unit")]
  public void ByteCount_RoundsUpToWholeBlocks(string codec, int width, int height, long expected)
    => Assert.That(BlockTexture.ByteCount(Enum.Parse<BlockCodec>(codec), width, height), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void ByteCount_UsesTheAstcFootprint()
    => Assert.That(BlockTexture.ByteCount(BlockCodec.Astc, 13, 7, 6, 6), Is.EqualTo(3L * 2 * 16));

  [Test]
  [Category("Unit")]
  public void Decode_Bc1_ReturnsRgba32() {
    byte[] block = [0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0];
    var image = BlockTexture.Decode(BlockCodec.Bc1, block, 4, 4);
    Assert.Multiple(() => {
      Assert.That(image.Format, Is.EqualTo(PixelFormat.Rgba32));
      Assert.That(image.PixelData.AsSpan(60, 4).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Decode_Bc6H_ReturnsHalfFloats() {
    var image = BlockTexture.Decode(BlockCodec.Bc6HUnsigned, new byte[16], 4, 4);
    Assert.Multiple(() => {
      Assert.That(image.Format, Is.EqualTo(PixelFormat.RgbF16));
      Assert.That(image.PixelData, Has.Length.EqualTo(16 * 6));
    });
  }

  [Test]
  [Category("Unit")]
  public void Decode_CropsPartialBlocks() {
    var image = BlockTexture.Decode(BlockCodec.Bc3, new byte[16], 3, 2);
    Assert.That((image.Width, image.Height, image.PixelData.Length), Is.EqualTo((3, 2, 24)));
  }

  [Test]
  [Category("Unit")]
  public void Decode_ShortData_IsRefused() {
    Assert.Multiple(() => {
      Assert.That(() => BlockTexture.Decode(BlockCodec.Bc1, new byte[7], 4, 4), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => BlockTexture.Decode(BlockCodec.Bc7, new byte[16], 65535, 65535), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => BlockTexture.Decode(BlockCodec.Bc1, new byte[8], 0, 4), Throws.InstanceOf<InvalidDataException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void RaToRg_MovesAlphaIntoGreen() {
    byte[] rgba = [10, 20, 30, 40];
    BlockTexture.RaToRg(rgba);
    Assert.That(rgba, Is.EqualTo(new byte[] { 10, 40, 0, 255 }));
  }

}
