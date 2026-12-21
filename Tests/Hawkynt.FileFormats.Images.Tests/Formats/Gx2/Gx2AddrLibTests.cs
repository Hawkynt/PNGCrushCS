using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Gtx;

namespace FileFormat.Gx2.Tests;

/// <summary>
/// The test surfaces of wiiu_swizzle (MIT): Cemu rendered textures whose every 4 bytes hold their own
/// index, so the tiled data is 0, 1, 2, ... and the linear data captured from Cemu is the address map.
/// Only the SHA-256 of wiiu_swizzle's <c>src/data/*_deswizzled.bin</c> files is kept here.
/// </summary>
[TestFixture]
public sealed class Gx2AddrLibTests {

  private static byte[] _IndexPattern(int length) {
    var data = new byte[length];
    for (var i = 0; i < length / 4; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), (uint)i);

    return data;
  }

  private static string _Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

  private static GtxSurface _Surface(uint dimension, int width, int height, int depth, int mips, uint format, uint swizzle, int pitch, int tiledLength, uint[] mipOffsets) {
    var tiled = _IndexPattern(tiledLength);
    var offsets = new uint[13];
    mipOffsets.CopyTo(offsets, 0);
    return new() {
      Dimension = dimension,
      Width = width,
      Height = height,
      Depth = depth,
      MipCount = mips,
      Format = format,
      TileMode = Gx2TileMode.Tiled2DThin1,
      Swizzle = swizzle,
      Pitch = pitch,
      MipOffsets = offsets,
      ComponentSelectors = [0, 1, 2, 3],
      ImageData = tiled,
      MipData = mips > 1 ? tiled[(int)mipOffsets[0]..] : [],
    };
  }

  private static byte[] _AllLevels(GtxSurface surface) {
    using var stream = new MemoryStream();
    for (var level = 0; level < surface.MipCount; ++level)
      stream.Write(GtxFile.UntileLevel(surface, level));

    return stream.ToArray();
  }

  [Test]
  public void Bc1_1024x1024_MatchesCemu() {
    var surface = _Surface(1, 1024, 1024, 1, 1, 0x31, 853504, 256, 696320, []);
    Assert.That(_Sha(GtxFile.UntileLevel(surface, 0)), Is.EqualTo("3c10aeb9b8cee7dd8815303d8dc0fc2c8db1bfd12f7b7ff33b71eea953a69d0c"));
  }

  [Test]
  public void Bc1_256x256_MipChain_MatchesCemu() {
    var surface = _Surface(1, 256, 256, 1, 8, 0x31, 132352, 64, 46848, [32768, 9472, 11520, 12032, 12544, 13056, 13568]);
    Assert.That(_Sha(_AllLevels(surface)), Is.EqualTo("b52fa86b38df68798bf418c3d6d64f42a1fdcd2d38a803f727c598513002990b"));
  }

  [Test]
  public void Bc3_1024x256_MipChain_BaseLevelMatchesCemu() {
    // The capture holds the base level only, so only level 0 is compared.
    var surface = _Surface(1, 1024, 256, 1, 11, 0x33, 197888, 256, 357632, [262144, 65536, 83200, 87296, 89344, 90368, 91392, 92416, 93440, 94464]);
    Assert.That(_Sha(GtxFile.UntileLevel(surface, 0)), Is.EqualTo("6555311274e09f92757dee8c6c551ce953aa3ef5650a6a2f9091c78b9b6d7711"));
  }

  [Test]
  public void Bc1_64x64_Cube_MipChain_MatchesCemu() {
    var surface = _Surface(3, 64, 64, 6, 2, 0x31, 67328, 32, 28672, [24576]);
    // wiiu_swizzle's capture is face-major: every face's levels together.
    var levels = new[] { GtxFile.UntileLevel(surface, 0), GtxFile.UntileLevel(surface, 1) };
    using var stream = new MemoryStream();
    for (var face = 0; face < 6; ++face)
      foreach (var level in levels) {
        var faceBytes = level.Length / 6;
        stream.Write(level, face * faceBytes, faceBytes);
      }

    Assert.That(_Sha(stream.ToArray()), Is.EqualTo("b5d6128e4e8cef7b77e575660ec7208e834bac25d8f79153518cce215def0b98"));
  }

  [Test]
  public void TileThenUntile_IsLossless() {
    var linear = _IndexPattern(48 * 40 * 4);
    foreach (var mode in (Gx2TileMode[])[Gx2TileMode.LinearAligned, Gx2TileMode.Tiled1DThin1, Gx2TileMode.Tiled2DThin1, Gx2TileMode.Tiled2BThin1, Gx2TileMode.Tiled2DThin4]) {
      var info = Gx2AddrLib.ComputeSurfaceInfo(mode, 32, 48, 40, 1, 0, false, false);
      var tiled = new byte[info.Size];
      Gx2AddrLib.Tile(linear, tiled, 48, 40, 1, info, 32, 0x300);
      var back = new byte[linear.Length];
      Gx2AddrLib.Untile(tiled, back, 48, 40, 1, info, 32, 0x300);
      Assert.That(back, Is.EqualTo(linear), mode.ToString());
    }
  }

  [Test]
  public void ShortData_IsRefused() {
    var info = Gx2AddrLib.ComputeSurfaceInfo(Gx2TileMode.Tiled2DThin1, 32, 64, 64, 1, 0, false, false);
    Assert.That(() => Gx2AddrLib.Untile(new byte[16], new byte[64 * 64 * 4], 64, 64, 1, info, 32, 0), Throws.InstanceOf<InvalidDataException>());
  }
}
