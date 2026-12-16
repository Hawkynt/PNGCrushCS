using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CfdfAudioDecoderTests {

  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void V40EmitsOrSkipsSeedAndExpandsSignedNibblePairsAndRepeats(int framing) {
    var decoder = CfdfAudioDecoder.Create(_Stream("CFDA", framing));
    var packet = new CodedPacket(0, new byte[] { 64, 65, 0x80, 0x2f, 0xc1 });
    var pcm = decoder.Decode(packet);
    Assert.That(pcm, Is.EqualTo(framing == 1
      ? new short[] { 0, 256, 768, 512, 512, 512 }
      : new short[] { 512, 1536, 1024, 1024, 1024 }));
  }

  [Test]
  [Category("Unit")]
  public void V41UsesSignedSevenBitArithmeticAndContinuousPredictor() {
    var decoder = CfdfAudioDecoder.Create(_Stream("CFDD", 0));
    Assert.That(decoder.Decode(new(0, new byte[] { 0x81, 1, 0x7f, 0xc0, 0x7f })),
      Is.EqualTo(new short[] { 512, 544, 512, -32768, 32736 }));
    Assert.That(decoder.Decode(new(0, new byte[] { 1, 1 })), Is.EqualTo(new short[] { -32768, -32736 }));
    decoder.Reset();
    Assert.That(decoder.Decode(new(0, new byte[] { 1 })), Is.EqualTo(new short[] { 32 }));
  }

  [Test]
  [Category("Unit")]
  public void IMAEmitsPredictorAndIgnoresLastHighNibble() {
    var decoder = CfdfAudioDecoder.Create(_Stream("CFDI", 3));
    Assert.That(decoder.Decode(new(0, new byte[] { 100, 0, 0, 0xf1, 0x78 })),
      Is.EqualTo(new short[] { 100, 101, 90, 88 }));
    Assert.Throws<InvalidDataException>(() => decoder.Decode(new(0, new byte[] { 0, 0, 89, 0 })));
  }

  [Test]
  [Category("Unit")]
  public void TrimmingPreservesContinuousPredictorAndInvalidPacketsDoNotChangeState() {
    var decoder = CfdfAudioDecoder.Create(_Stream("CFDD", 0));
    Assert.That(decoder.Decode(new(0, new byte[] { 1, 2 }, Duration: 1,
      ContainerPrivateData: new byte[] { 1, 0, 0, 0 })), Is.EqualTo(new short[] { 32 }));
    Assert.Throws<InvalidDataException>(() => decoder.Decode(new(0, new byte[] { 127 }, Duration: 2)));
    Assert.That(decoder.Decode(new(0, new byte[] { 1 })), Is.EqualTo(new short[] { 128 }));
    Assert.Throws<InvalidDataException>(() => CfdfAudioDecoder.Create(_Stream("CFDA", 1))
      .Decode(new(0, new byte[] { 64, 0x81, 0 })));
  }

  private static MediaStreamInfo _Stream(string tag, int framing) => new() {
    Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(tag),
    Channels = 1, SampleRate = 22050, CodecPrivateData = new byte[] { (byte)framing },
  };
}
