using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Heif;
using NUnit.Framework;

namespace FileFormat.Heif.Tests;

/// <summary>Uncompressed HEIF items (ISO/IEC 23001-17, item type <c>unci</c>).</summary>
/// <remarks>
/// The fixtures are libheif's own test files (<c>tests/data</c>, LGPL-3.0 project), covering the
/// component, pixel, mixed, row and tile-component interleaves, tiling, row/tile alignment, pixel
/// padding, sub-byte and 16-bit components, 4:2:0/4:2:2 chroma and <c>cmpC</c>/<c>icef</c> generic
/// compression with deflate, zlib and Brotli. The hashes are SHA-256 of the RGB24 that libheif
/// 1.23.7's <c>heif-dec</c> (built with WITH_UNCOMPRESSED_CODEC) decodes them to. 5/6-bit and
/// 16-bit samples go through ImageMagick's PNG depth conversion on that side, which rounds to the
/// nearest byte where this reader truncates; those two files are compared within one or two levels.
/// </remarks>
[TestFixture]
public sealed class UncompressedItemTests {

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Heif", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  [TestCase("uncompressed_comp_RGB", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("uncompressed_pix_RGB_tiled", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("uncompressed_row_RGB_tiled_row_tile_align", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("uncompressed_tile_RGB_tiled", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("uncompressed_pix_R7G7+1B7_tiled", "0060661ce12b3728f7c8c3a784884cae1de1078cbd26f97cc5d38383df447c49")]
  [TestCase("uncompressed_comp_R7+1G7+1B7+1_tiled", "0060661ce12b3728f7c8c3a784884cae1de1078cbd26f97cc5d38383df447c49")]
  [TestCase("uncompressed_pix_ABGR", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("uncompressed_row_RGxB", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("uncompressed_comp_B16R16G16", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("uncompressed_comp_M", "40e1a5f295cbcac6445e01f7357d510f33e789c1d1d435d639e861849039ee31")]
  [TestCase("uncompressed_mix_YUV_420", "ba9e97435d49846ce4d1583011e62c4e9f1cd3d43cf9c9bdd6cbbf961da881db")]
  [TestCase("uncompressed_comp_YVU_422", "ba9e97435d49846ce4d1583011e62c4e9f1cd3d43cf9c9bdd6cbbf961da881db")]
  [TestCase("uncompressed_comp_YUV_tiled", "a5de344efd3bb7b38661f5f080961ad6eead96e56ccda7f068ac6779f0f36f95")]
  [TestCase("uncompressed_pix_R8G8B8A8_bsz0_psz5_tiled", "41f80d30bdc9dc357f03afbaa8c9dc8025794a4f1db1a4963d1bcead1e67dd9a")]
  [TestCase("rgb_generic_compressed_defl", "e780b3317947304c6f8fa1b23be4fe9f61678bb31668f5b6d6dbb2b30548a693")]
  [TestCase("rgb_generic_compressed_zlib_tiled", "e780b3317947304c6f8fa1b23be4fe9f61678bb31668f5b6d6dbb2b30548a693")]
  [TestCase("rgb_generic_compressed_brotli", "e780b3317947304c6f8fa1b23be4fe9f61678bb31668f5b6d6dbb2b30548a693")]
  [TestCase("rgb_generic_compressed_zlib_rows", "e780b3317947304c6f8fa1b23be4fe9f61678bb31668f5b6d6dbb2b30548a693")]
  [Category("Conformance")]
  public void FromBytes_DecodesToWhatLibheifDecodes(string name, string sha256) {
    var file = HeifReader.FromBytes(_Fixture(name + ".heif"));
    Assert.That(file.Compression, Is.EqualTo(HeifCompression.Uncompressed));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(file.PixelData)), Is.EqualTo(sha256));
  }

  [TestCase("uncompressed_tile_R5G6B5_tiled", 1)]
  [TestCase("uncompressed_mix_Y16U16V16_420", 2)]
  [Category("Conformance")]
  public void FromBytes_ScaledDepths_AgreeWithLibheifWithinRounding(string name, int tolerance) {
    var file = HeifReader.FromBytes(_Fixture(name + ".heif"));
    var expected = _Fixture(name + ".rgb");
    Assert.That(file.PixelData.Length, Is.EqualTo(expected.Length));
    for (var i = 0; i < expected.Length; ++i)
      Assert.That(Math.Abs(file.PixelData[i] - expected[i]), Is.LessThanOrEqualTo(tolerance), $"byte {i}");
  }

  [Test]
  public void ReadImageInfo_NamesTheCompression() {
    var info = HeifReader.ReadImageInfo(_Fixture("rgb_generic_compressed_brotli.heif"));
    Assert.That(info, Is.Not.Null);
    Assert.That(info!.Value.Compression, Is.EqualTo("brot"));
  }

  [TestCase(1, 1)]
  [TestCase(17, 9)]
  [TestCase(64, 48)]
  public void Writer_RoundTripsExactly(int width, int height) {
    var pixels = new byte[width * height * 3];
    new Random(width * 31 + height).NextBytes(pixels);
    var file = new HeifFile { Width = width, Height = height, PixelData = pixels, Compression = HeifCompression.Uncompressed };

    var bytes = HeifWriter.ToBytes(file);
    var back = HeifReader.FromBytes(bytes);

    Assert.Multiple(() => {
      Assert.That(back.Compression, Is.EqualTo(HeifCompression.Uncompressed));
      Assert.That((back.Width, back.Height), Is.EqualTo((width, height)));
      Assert.That(back.PixelData, Is.EqualTo(pixels));
    });
  }

  [Test]
  public void Truncated_IsRefused() {
    var bytes = _Fixture("uncompressed_comp_RGB.heif");
    for (var cut = 16; cut < bytes.Length; cut += 61)
      Assert.That(() => HeifReader.FromBytes(bytes[..cut]), Throws.InstanceOf<Exception>(), $"cut at {cut}");
  }

  [Test]
  public void AnAbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = HeifWriter.ToBytes(new HeifFile { Width = 4, Height = 4, PixelData = new byte[48], Compression = HeifCompression.Uncompressed });
    var ispe = bytes.AsSpan().IndexOf("ispe"u8);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(ispe + 8), 60000);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(ispe + 12), 60000);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => HeifReader.FromBytes(bytes), Throws.InstanceOf<Exception>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20));
  }

  [Test]
  public void AnUnsupportedLayout_IsRefusedByName() {
    var bytes = HeifWriter.ToBytes(new HeifFile { Width = 4, Height = 4, PixelData = new byte[48], Compression = HeifCompression.Uncompressed });
    // uncC: version/flags(4), profile(4), component_count(4), then per component index(2) depth-1(1) format(1) align(1).
    var uncC = bytes.AsSpan().IndexOf("uncC"u8);
    bytes[uncC + 4 + 12 + 3] = 1; // component_format 1: IEEE float
    var error = Assert.Throws<NotSupportedException>(() => HeifReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("unci").Or.Contain("float").IgnoreCase);
  }
}
