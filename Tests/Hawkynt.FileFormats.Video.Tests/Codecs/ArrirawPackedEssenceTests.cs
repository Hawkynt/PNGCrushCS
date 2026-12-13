using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ArrirawPackedEssenceTests {
  // Eight 12-bit values, written MSB-first in three little-endian 32-bit words.
  private static readonly byte[] _Packed12 = [0x78, 0x56, 0x34, 0x12, 0xF0, 0xDE, 0xBC, 0x9A, 0x01, 0xF0, 0xFF, 0x00];

  [Test]
  [Category("Unit")]
  public void Ordinary12BitPackingSwapsAdjacentSamples() {
    var frame = ArrirawPackedEssence.Decode(_Packed12, 4, 2, 12, swapPairs: true);
    _AssertMosaic(frame, 4, 2, 12, [0x456, 0x123, 0xABC, 0x789, 0, 0xDEF, 1, 0xFFF]);
  }

  [Test]
  [Category("Unit")]
  public void Reverse12BitPackingDoesNotSwapSamples() {
    var frame = ArrirawPackedEssence.Decode(_Packed12, 4, 2, 12, swapPairs: false);
    _AssertMosaic(frame, 4, 2, 12, [0x123, 0x456, 0x789, 0xABC, 0xDEF, 0, 0xFFF, 1]);
  }

  [Test]
  [Category("Unit")]
  public void ThirteenBitPackingPreservesHighBitsAcrossWordBoundaries() {
    // Independently assembled from the binary representation of the expected sample sequence.
    byte[] packed = [
      0x00, 0x00, 0xFC, 0xFF, 0x00, 0x40, 0x23, 0x03, 0x9F, 0x57, 0xF3, 0x2A, 0x40, 0x00, 0x00, 0xFE,
      0x32, 0x30, 0x04, 0x44, 0xC0, 0x14, 0x14, 0x02, 0x42, 0x40, 0x07, 0xC7, 0xB0, 0x14, 0x54, 0x42,
      0x35, 0x34, 0x06, 0xB6, 0x80, 0x0F, 0xCF, 0xC1, 0x25, 0x64, 0x44, 0x84, 0x54, 0x0A, 0x3A, 0x31,
      0x17, 0xD7, 0xC2, 0x56,
    ];
    ushort[] expected = [
      0x1FFF, 0x1000, 1, 0x1234, 0, 0xABC, 0x1ABC, 0x1FFE,
      0, 0x101, 0x202, 0x303, 0x404, 0x505, 0x606, 0x707,
      0x808, 0x909, 0xA0A, 0xB0B, 0xC0C, 0xD0D, 0xE0E, 0xF0F,
      0x1010, 0x1111, 0x1212, 0x1313, 0x1414, 0x1515, 0x1616, 0x1717,
    ];
    _AssertMosaic(ArrirawPackedEssence.Decode(packed, 8, 4, 13, swapPairs: false), 8, 4, 13, expected);
  }

  [TestCase(0, 2)]
  [TestCase(-1, 2)]
  [TestCase(int.MaxValue, int.MaxValue)]
  [TestCase(2, 2)]
  [Category("Unit")]
  public void InvalidOrNonWordAlignedGeometryIsRefused(int width, int height)
    => Assert.Throws<InvalidDataException>(() => ArrirawPackedEssence.Decode(_Packed12, width, height, 12, swapPairs: true));

  [TestCase(0)]
  [TestCase(11)]
  [TestCase(13)]
  [TestCase(16)]
  [Category("Unit")]
  public void IncorrectPacketLengthIsRefused(int length)
    => Assert.Throws<InvalidDataException>(() => ArrirawPackedEssence.Decode(new byte[length], 4, 2, 12, swapPairs: true));

  [Test]
  [Category("Unit")]
  public void UnsupportedPackingModesAreRefused() {
    Assert.Throws<NotSupportedException>(() => ArrirawPackedEssence.Decode(_Packed12, 4, 2, 10, swapPairs: false));
    Assert.Throws<NotSupportedException>(() => ArrirawPackedEssence.Decode(_Packed12, 4, 2, 13, swapPairs: true));
  }

  [Test]
  [Category("Unit")]
  public void IndependentPicturesDoNotShareOutputOrPredictorState() {
    var first = ArrirawPackedEssence.Decode(_Packed12, 4, 2, 12, swapPairs: true);
    var second = ArrirawPackedEssence.Decode(new byte[12], 4, 2, 12, swapPairs: true);
    Assert.That(second.PixelData, Is.EqualTo(new byte[16]));
    _AssertMosaic(first, 4, 2, 12, [0x456, 0x123, 0xABC, 0x789, 0, 0xDEF, 1, 0xFFF]);
  }

  [Test]
  [Category("Unit")]
  public void AWordAlignedFullHdRasterIsAccepted() {
    const int width = 1920, height = 1080;
    var frame = ArrirawPackedEssence.Decode(new byte[width * height * 3 / 2], width, height, 12, swapPairs: false);
    Assert.That(frame.PixelData.Length, Is.EqualTo(width * height * 2));
    Assert.That(frame.PixelData[0], Is.Zero);
    Assert.That(frame.PixelData[^1], Is.Zero);
  }

  [TestCase(RawCfaPattern.Grbg)]
  [TestCase(RawCfaPattern.Gbrg)]
  [TestCase(RawCfaPattern.Bggr)]
  [TestCase(RawCfaPattern.Rggb)]
  [Category("Unit")]
  public void CfaPhaseChangesMetadataNotSampleOrder(RawCfaPattern phase) {
    var baseline = ArrirawPackedEssence.Decode(_Packed12, 4, 2, 12, swapPairs: true);
    var frame = ArrirawPackedEssence.Decode(_Packed12, 4, 2, 12, swapPairs: true, phase: phase);
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(phase, 12)));
    Assert.That(frame.PixelData, Is.EqualTo(baseline.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void InvalidCfaPhaseIsRefused()
    => Assert.Throws<ArgumentOutOfRangeException>(() => ArrirawPackedEssence.Decode(_Packed12, 4, 2, 12, swapPairs: true, phase: (RawCfaPattern)99));

  [TestCase(0, 12, 0)]
  [TestCase(1023, 12, 1023)]
  [TestCase(1024, 12, 1024)]
  [TestCase(1535, 12, 2046)]
  [TestCase(1536, 12, 2049)]
  [TestCase(4095, 12, 65503)]
  [TestCase(4096, 13, 65599)]
  [TestCase(5119, 13, 262015)]
  [TestCase(8191, 13, 16769023)]
  [Category("Unit")]
  public void LinearizationFollowsRdd54EquationOne(int code, int precision, int expected)
    => Assert.That(ArrirawLinearization.Expand(code, precision), Is.EqualTo(expected));

  [TestCase(-1, 12)]
  [TestCase(4096, 12)]
  [TestCase(8192, 13)]
  [TestCase(10, 11)]
  [Category("Unit")]
  public void LinearizationRejectsInvalidPrecisionOrCode(int code, int precision)
    => Assert.Throws<ArgumentOutOfRangeException>(() => ArrirawLinearization.Expand(code, precision));

  private static void _AssertMosaic(RawImage frame, int width, int height, int precision, ushort[] expected) {
    Assert.That(frame.Width, Is.EqualTo(width));
    Assert.That(frame.Height, Is.EqualTo(height));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Grbg, precision)));
    Assert.That(frame.PixelData.Length, Is.EqualTo(expected.Length * 2));
    for (var i = 0; i < expected.Length; ++i)
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i * 2)), Is.EqualTo(expected[i]), $"Sample {i}");
  }
}
