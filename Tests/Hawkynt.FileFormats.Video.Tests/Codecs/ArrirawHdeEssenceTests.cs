using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ArrirawHdeEssenceTests {
  [TestCase(0)]
  [TestCase(1)]
  [Category("Unit")]
  public void RawGroupsAndReorderedDifferencesPreserveSensorOrder(int interleave) {
    var data = _Frame(interleave, (plane, row) => {
      var value = 100 + plane * 20 + row * 3;
      var group = new byte[25];
      for (var i = 1; i < group.Length; i += 3) {
        group[i] = (byte)(value >> 4);
        group[i + 1] = (byte)((value << 4) | (value >> 8));
        group[i + 2] = (byte)value;
      }

      // indicator 4: eight two-bit +1 differences, eight zero-width differences.
      return [.. group, 4, 0xAA, 0xAA, 0xAA, 0xAA];
    });

    var frame = ArrirawHdeEssence.Decode(data, 34, 4, 12, RawCfaPattern.Grbg);
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Grbg, 12)));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 34; ++x) {
        var plane = (y % 2) * 2 + x % 2;
        var expected = 100 + plane * 20 + (y / 2) * 3 + (x >= 32 ? 1 : 0);
        Assert.That(_Sample(frame, x, y), Is.EqualTo(expected), $"({x},{y})");
      }
  }

  [Test]
  [Category("Unit")]
  public void EqualWidthDifferencesResetAtEachRowAndCarryAcrossGroups() {
    // indicator 6: two bits per difference. 10 = +1, 01 = -1.
    var data = _Frame(1, (_, _) => [6, 0x99, 0x99, 0x99, 0x9A, 1]);
    var frame = ArrirawHdeEssence.Decode(data, 34, 4, 12, RawCfaPattern.Grbg);
    for (var y = 0; y < 4; ++y) {
      Assert.That(_Sample(frame, 0, y), Is.EqualTo(1));
      Assert.That(_Sample(frame, 2, y), Is.Zero);
      Assert.That(_Sample(frame, 30, y), Is.EqualTo(2));
      Assert.That(_Sample(frame, 32, y), Is.EqualTo(2));
    }
  }

  [TestCase(16)]
  [TestCase(28)]
  [TestCase(172)]
  [TestCase(255)]
  [Category("Unit")]
  public void UndisclosedAndReservedIndicatorsAreRefused(int indicator)
    => Assert.Throws<NotSupportedException>(() => ArrirawHdeEssence.Decode(_Frame(0, (_, _) => [(byte)indicator, 1]), 34, 4, 12, RawCfaPattern.Grbg));

  [Test]
  [Category("Unit")]
  public void BadMaskParityAndTruncationAreRefused() {
    var badMask = _Frame(0, (_, _) => [4, 0xFF, 0xFF, 0, 0, 1]);
    Assert.Throws<InvalidDataException>(() => ArrirawHdeEssence.Decode(badMask, 34, 4, 12, RawCfaPattern.Grbg));
    var data = _Frame(0, (_, _) => [1, 1]);
    Assert.Throws<InvalidDataException>(() => ArrirawHdeEssence.Decode(data[..^1], 34, 4, 12, RawCfaPattern.Grbg));
    data[60] ^= 1; // first row parity byte
    Assert.Throws<InvalidDataException>(() => ArrirawHdeEssence.Decode(data, 34, 4, 12, RawCfaPattern.Grbg));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndBitFlippedStreamsEitherDecodeOrRefuseCleanly() {
    var random = new Random(1556);
    var original = _Frame(1, (_, _) => [6, 0x99, 0x99, 0x99, 0x9A, 1]);
    Assert.That(ArrirawHdeEssence.Decode(original, 34, 4, 12, RawCfaPattern.Grbg).Width, Is.EqualTo(34));
    for (var trial = 0; trial < 2000; ++trial) {
      var data = (byte[])original.Clone();
      if (trial % 3 == 0)
        data = data[..random.Next(data.Length)];
      else
        for (var flips = random.Next(1, 7); flips > 0; --flips)
          data[random.Next(data.Length)] ^= (byte)(1 << random.Next(8));
      try {
        _ = ArrirawHdeEssence.Decode(data, 34, 4, 12, RawCfaPattern.Grbg);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void NegativeRealSampleIsRefused()
    => Assert.Throws<InvalidDataException>(() => ArrirawHdeEssence.Decode(_Frame(0, (_, _) => [3, 0x80, 0, 1]), 34, 4, 12, RawCfaPattern.Grbg));

  [Test]
  [Category("Unit")]
  public void ThirteenBitRawSampleRetainsItsHighBit() {
    // Two-by-two mosaic: each plane has one real site, followed by fifteen filler sites.
    var bytes = _Header(0, 1, 1, 13);
    for (var plane = 0; plane < 4; ++plane) {
      var group = new byte[27];
      group[1] = 0xFF;
      group[2] = 0xF8;
      _AppendRow(bytes, plane, group);
    }
    var frame = ArrirawHdeEssence.Decode(bytes.ToArray(), 2, 2, 13, RawCfaPattern.Grbg);
    Assert.That(_Sample(frame, 0, 0), Is.EqualTo(8191));
    Assert.That(_Sample(frame, 1, 1), Is.EqualTo(8191));
  }

  [TestCase("GRBg", RawCfaPattern.Grbg)]
  [TestCase("gBRG", RawCfaPattern.Gbrg)]
  [TestCase("RGgB", RawCfaPattern.Rggb)]
  [TestCase("BgGR", RawCfaPattern.Bggr)]
  [Category("Unit")]
  public void MxfHdeInfersPhaseFromTheExplicitPlaneIds(string ids, RawCfaPattern phase) {
    var data = _Frame(1, (_, _) => [1, 1]);
    for (var p = 0; p < 4; ++p)
      data[13 + 10 * p] = (byte)ids[p];

    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AH12"),
      CodecId = "urn:smpte:ul:060e2b34.0401010d.04010201.02010201",
      BitsPerPixel = 12, Width = 34, Height = 4,
    };
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(phase, 12)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[34 * 4 * 2]));
  }

  [Test]
  [Category("Unit")]
  public void LegacyArxStreamDecodesThroughTheRegistry() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AH12"),
      CodecId = "ARRIRAW HDE", BitsPerPixel = 12, Width = 34, Height = 4,
    };
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder.TryDecode(new(0, _Frame(0, (_, _) => [1, 1])), out var frame), Is.True);
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Grbg, 12)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[34 * 4 * 2]));
    Assert.That(ArrirawVideoEncoder.Accepts(stream), Is.False);
  }

  private static ushort _Sample(RawImage frame, int x, int y)
    => BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan((y * frame.Width + x) * 2));

  private static List<byte> _Header(int interleave, int width, int height, int precision) {
    List<byte> bytes = [0x48, 0x44, 0x45, 0x30, 1, 0, 0, 0, 0, 0, 4, (byte)interleave, 1];
    foreach (var id in "GRBg") {
      bytes.AddRange([(byte)id, 0, 0, 0, (byte)width, 0, 0, 0, (byte)height, (byte)precision]);
    }
    return bytes;
  }

  private static byte[] _Frame(int interleave, Func<int, int, byte[]> groups) {
    var bytes = _Header(interleave, 17, 2, 12);
    for (var i = 0; i < 8; ++i) {
      var plane = interleave == 0 ? i / 2 : i % 4;
      var row = interleave == 0 ? i % 2 : i / 4;
      _AppendRow(bytes, i, groups(plane, row));
    }
    return bytes.ToArray();
  }

  private static void _AppendRow(List<byte> bytes, int index, byte[] groups) {
    byte[] header = [0x52, 0x4F, 0, (byte)index, 0, 0, (byte)groups.Length, 0];
    // Exhaustively find a parity byte satisfying Table 6, independent of the decoder.
    ulong[] masks = [0xFFFFFFFE00000040, 0xFFFF0001FFFC0020, 0xFF00FF01FE03F810,
      0xF0F0F0F1E1E3C708, 0xCCCCCCCD999B3684, 0xAAAAAAAB5556AD82, ulong.MaxValue];
    for (var p = 0; p < 256; ++p) {
      header[7] = (byte)p;
      var word = BinaryPrimitives.ReadUInt64BigEndian(header);
      if (Array.TrueForAll(masks, mask => (BitOperations.PopCount(word & mask) & 1) == 0)) {
        bytes.AddRange(header);
        bytes.AddRange(groups);
        return;
      }
    }
    throw new InvalidOperationException("No valid row parity.");
  }
}
