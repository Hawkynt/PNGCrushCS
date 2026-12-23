using System;
using System.IO;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Crh;

[TestFixture]
public sealed class CrhAudioDecoderTests {

  [Test]
  [Category("Unit")]
  public void MonoUsesBothDeltaScales() {
    // 3 is +1 x 16, 2 is +1 x 512, 0xFD (-3) is -2 x 16, 0xFE (-2) is -1 x 512.
    Assert.That(CrhAudioDecoder.Decode([0xE8, 0x03, 3, 2, 0xFD, 0xFE], 1),
      Is.EqualTo(new short[] { 1000, 1016, 1528, 1496, 984 }));
  }

  [Test]
  [Category("Unit")]
  public void StereoKeepsIndependentPredictors() {
    Assert.That(CrhAudioDecoder.Decode([0xE8, 0x03, 0x18, 0xFC, 5, 0xFB, 2, 0xFE], 2),
      Is.EqualTo(new short[] { 1000, -1000, 1032, -1048, 1544, -1560 }));
  }

  [Test]
  [Category("Unit")]
  public void RefusesIncompleteChannelsAndWrapsOverflowLikeTheOracle() {
    Assert.Throws<InvalidDataException>(() => CrhAudioDecoder.Decode([0, 0, 0], 2));
    Assert.Throws<InvalidDataException>(() => CrhAudioDecoder.Decode([0, 0, 0, 0, 1], 2));
    Assert.That(CrhAudioDecoder.Decode([0xFF, 0x7F, 2], 1), Is.EqualTo(new short[] { 32767, -32257 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => CrhAudioDecoder.Decode([], 3));
  }
}
