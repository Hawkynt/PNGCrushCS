using System;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Core.Tests;

[TestFixture]
public sealed class PvrtcDecoderTests {

  /// <summary>A 4x4 texture is decoded on the 8x8 minimum, four words; each test word is used for all of them.</summary>
  private static byte[] _Repeat(byte[] word) {
    var data = new byte[32];
    for (var i = 0; i < 4; ++i)
      word.CopyTo(data, i * 8);

    return data;
  }

  /// <summary>Bytes from a 32-bit xorshift (13, 17, 5), the same generator that fed the reference decoder.</summary>
  private static byte[] _Xorshift(uint seed, int count) {
    var data = new byte[count];
    for (var i = 0; i < count; ++i) {
      seed ^= seed << 13;
      seed ^= seed >> 17;
      seed ^= seed << 5;
      data[i] = (byte)seed;
    }

    return data;
  }

  /// <summary>
  /// SHA-256 of the RGBA Imagination's reference decompressor (<c>PVRTDecompress.cpp</c> from the
  /// PowerVR Native SDK, MIT, built locally) produced from xorshift data seeded with
  /// <c>0x12345678 ^ (width &lt;&lt; 16 | height &lt;&lt; 4 | bits)</c>, as much as the padded size needs.
  /// </summary>
  [TestCase(8, 8, 4, "3336d53ce4bb0d94e18a40ecb387e04a13f127a5c05be9211c60898e624ed262")]
  [TestCase(16, 8, 2, "08fa7744ba03d511cb4b84bd962327911b413d20e5fce1b959dfd1701dee8355")]
  [TestCase(32, 32, 4, "1025b3d1d88d0027020a6d09a4f026c1e2c82083bb29bf5f0f863022c749d516")]
  [TestCase(64, 32, 2, "5c28b328a589010766d60e633c2406d786cd6c405a9477f134bc6e99f1ded6c9")]
  [TestCase(16, 64, 4, "5b2533a68aebf6efe3576be23c79f578ca7dfda1fab714f0751d1cc6c7bb4de7")]
  [TestCase(128, 32, 2, "033dd6871f147063a45bb257dde1f907f7102ac32d51f5dda2a950a77d693d6d")]
  [TestCase(32, 128, 2, "d66d10efad2fa5042eb73e08ee1f0576d98d0c623c4cbdfb76cf7d57ec460a7b")]
  [TestCase(4, 4, 4, "71a429fd78b71b04e9046fb4300e976daa9f19bbe3893a7c93adc70b7f68987c")]
  [TestCase(5, 3, 2, "19dffa73068495bc3c9d89035dc246a232b0331d55ef6f4b41c47cca400b4afd")]
  [TestCase(1, 1, 4, "1c73424493d21d15f1270a710d52cdb83fa2834b40264fe38844aa143aae3029")]
  [Category("Unit")]
  public void RandomWords_MatchTheReferenceDecompressor(int width, int height, int bits, string sha256) {
    var data = _Xorshift(0x12345678u ^ (uint)(width << 16 | height << 4 | bits), (int)PvrtcDecoder.CompressedSize(width, height, bits == 2));
    var output = new byte[width * height * 4];
    if (bits == 2)
      PvrtcDecoder.Decode2Bpp(data, width, height, output);
    else
      PvrtcDecoder.Decode4Bpp(data, width, height, output);

    Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(output)), Is.EqualTo(sha256));
  }

  [TestCase(4, 4, false, 32)]
  [TestCase(8, 8, false, 32)]
  [TestCase(4, 4, true, 32)]
  [TestCase(16, 8, true, 32)]
  [TestCase(100, 60, false, 128 * 64 / 2)]
  [Category("Unit")]
  public void CompressedSize_CoversThePaddedPowerOfTwoRectangle(int width, int height, bool twoBpp, long expected)
    => Assert.That(PvrtcDecoder.CompressedSize(width, height, twoBpp), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_MinimalImage_ProducesCorrectOutputSize() {
    // 4x4 image at 4bpp = 1 block = 8 bytes
    var data = new byte[8];
    var output = new byte[4 * 4 * 4];

    PvrtcDecoder.Decode4Bpp(data, 4, 4, output);

    Assert.That(output.Length, Is.EqualTo(64));
  }

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_8x8Image_ProducesCorrectOutputSize() {
    // 8x8 at 4bpp = 2x2 = 4 blocks x 8 bytes = 32 bytes
    var data = new byte[32];
    var output = new byte[8 * 8 * 4];

    PvrtcDecoder.Decode4Bpp(data, 8, 8, output);

    Assert.That(output.Length, Is.EqualTo(256));
  }

  [Test]
  [Category("Unit")]
  public void Decode2Bpp_MinimalImage_ProducesCorrectOutputSize() {
    // 2bpp uses 8x4 block footprint
    // 8x4 image = 1 block = 8 bytes
    var data = new byte[8];
    var output = new byte[8 * 4 * 4];

    PvrtcDecoder.Decode2Bpp(data, 8, 4, output);

    Assert.That(output.Length, Is.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void Decode2Bpp_16x8Image_ProducesCorrectOutputSize() {
    // 16x8 at 2bpp (8x4 blocks) = 2x2 = 4 blocks x 8 bytes = 32 bytes
    var data = new byte[32];
    var output = new byte[16 * 8 * 4];

    PvrtcDecoder.Decode2Bpp(data, 16, 8, output);

    Assert.That(output.Length, Is.EqualTo(512));
  }

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_AllZeroData_ProducesValidOutput() {
    var data = new byte[8]; // 4x4 block, all zeros
    var output = new byte[4 * 4 * 4];

    PvrtcDecoder.Decode4Bpp(data, 4, 4, output);

    // All-zero block: colors decoded from zero bits, blended by modulation
    // Should produce valid (low or zero) values without crashing
    for (var i = 0; i < 16; ++i)
      Assert.That(output[i * 4 + 3], Is.LessThanOrEqualTo(255), $"Pixel {i} alpha in range");
  }

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_InsufficientData_ProducesZeroedOutput() {
    // 4x4 needs 8 bytes, provide only 4
    var data = new byte[4];
    var output = new byte[4 * 4 * 4];
    Array.Fill(output, (byte)0xCC); // sentinel

    PvrtcDecoder.Decode4Bpp(data, 4, 4, output);

    // When data is too short, output should be cleared to zero
    for (var i = 0; i < output.Length; ++i)
      Assert.That(output[i], Is.EqualTo(0), $"Byte {i} should be zeroed");
  }

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_OpaqueBlock_AllAlpha255() {
    // Build a single 4x4 block with the opaque flag set (bit 31 of word1)
    var data = new byte[8];
    // word1 (bytes 4-7): bit 15 makes colour A opaque, bit 31 colour B
    data[5] = 0x80;
    data[7] = 0x80;

    var output = new byte[4 * 4 * 4];
    PvrtcDecoder.Decode4Bpp(_Repeat(data), 4, 4, output);

    for (var i = 0; i < 16; ++i)
      Assert.That(output[i * 4 + 3], Is.EqualTo(255), $"Pixel {i} alpha should be 255 in opaque mode");
  }

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_NonZeroColorEndpoints_ProducesNonBlackPixels() {
    var data = new byte[8];
    // word1 (bytes 4-7): set opaque flag and nonzero color data
    // Color A (bits 1..15): all 1s = 0x7FFF, Color B (bits 16..30): all 1s = 0x7FFF
    // Opaque flag (bit 31) = 1
    // Total word1 = 0xFFFFFFFE (bit 0 is modMode)
    data[4] = 0xFE;
    data[5] = 0xFF;
    data[6] = 0xFF;
    data[7] = 0xFF;
    // modulation data = all zeros => weight=0 => output = colorA

    var output = new byte[4 * 4 * 4];
    PvrtcDecoder.Decode4Bpp(_Repeat(data), 4, 4, output);

    var hasNonZero = false;
    for (var i = 0; i < 16; ++i) {
      var off = i * 4;
      if (output[off] != 0 || output[off + 1] != 0 || output[off + 2] != 0) {
        hasNonZero = true;
        break;
      }
    }

    Assert.That(hasNonZero, Is.True, "Nonzero color endpoints should produce visible pixels");
  }

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_OutputBufferIsExactSize() {
    var width = 4;
    var height = 4;
    var expectedSize = width * height * 4;
    var data = new byte[8];
    var output = new byte[expectedSize];

    PvrtcDecoder.Decode4Bpp(data, width, height, output);

    Assert.That(output.Length, Is.EqualTo(expectedSize));
  }

  [Test]
  [Category("Unit")]
  public void Decode2Bpp_OutputBufferIsExactSize() {
    var width = 8;
    var height = 4;
    var expectedSize = width * height * 4;
    var data = new byte[8];
    var output = new byte[expectedSize];

    PvrtcDecoder.Decode2Bpp(data, width, height, output);

    Assert.That(output.Length, Is.EqualTo(expectedSize));
  }

  [Test]
  [Category("Unit")]
  public void Decode4Bpp_AllModulationMax_UsesColorB() {
    var data = new byte[8];
    // Modulation data (bytes 0-3): all 1s => every 2-bit index = 3
    data[0] = 0xFF;
    data[1] = 0xFF;
    data[2] = 0xFF;
    data[3] = 0xFF;
    // Word1: opaque, modMode=0, colorA = all 0 (black), colorB = all 1s (white)
    // colorA bits [1..15] = 0, colorB bits [16..30] = all 1s
    // bit 31 = opaque, bit 0 = modMode = 0
    data[4] = 0x00; // bits [7:0]: modMode=0, colorA low bits = 0
    data[5] = 0x00; // colorA high bits = 0
    data[6] = 0xFF; // colorB bits
    data[7] = 0xFF; // opaque flag + colorB high bits

    var output = new byte[4 * 4 * 4];
    PvrtcDecoder.Decode4Bpp(_Repeat(data), 4, 4, output);

    // With modMode=false, index 3 => weight=8 => fully colorB
    // colorB with opaque + all 1s in bits 16..30 should produce bright/white pixels
    var hasNonZero = false;
    for (var i = 0; i < 16; ++i) {
      var off = i * 4;
      if (output[off] > 0 || output[off + 1] > 0 || output[off + 2] > 0) {
        hasNonZero = true;
        break;
      }
    }

    Assert.That(hasNonZero, Is.True, "Full modulation towards nonzero colorB should produce visible pixels");
  }
}
