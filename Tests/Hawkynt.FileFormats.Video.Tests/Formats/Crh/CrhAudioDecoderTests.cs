using System;
using System.IO;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Crh;

[TestFixture]
public sealed class CrhAudioDecoderTests {

  [Test]
  [Category("Unit")]
  public void MonoUsesBothDeltaScales() {
    Assert.That(CrhAudioDecoder.Decode([0xE8, 0x03, 2, 1, 0xFE, 0xFF], 1),
      Is.EqualTo(new short[] { 1000, 1032, 1544, 1512, 1000 }));
  }

  [Test]
  [Category("Unit")]
  public void StereoKeepsIndependentPredictors() {
    Assert.That(CrhAudioDecoder.Decode([0xE8, 0x03, 0x18, 0xFC, 2, 0xFE, 1, 0xFF], 2),
      Is.EqualTo(new short[] { 1000, -1000, 1032, -1032, 1544, -1544 }));
  }

  [Test]
  [Category("Unit")]
  public void RefusesIncompleteChannelsAndUndocumentedOverflow() {
    Assert.Throws<InvalidDataException>(() => CrhAudioDecoder.Decode([0, 0, 0], 2));
    Assert.Throws<InvalidDataException>(() => CrhAudioDecoder.Decode([0, 0, 0, 0, 1], 2));
    Assert.Throws<InvalidDataException>(() => CrhAudioDecoder.Decode([0xFF, 0x7F, 2], 1));
    Assert.Throws<ArgumentOutOfRangeException>(() => CrhAudioDecoder.Decode([], 3));
  }
}
