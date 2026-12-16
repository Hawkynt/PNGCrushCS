using System;
using FileFormat.Codecs;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CaimansAdpcmCodecTests {

  [Test]
  [Category("Unit")]
  public void ModifiedMagnitudeSevenAndIndexTableMatchCalculatedSamples() {
    var codec = new CaimansAdpcmCodec();
    var samples = new byte[8];
    codec.Decode([0x77, 0x77, 0xf7, 0xff], samples);
    // Initial predictor/index 0/0. Predictors: 14, 66, 238, 783,
    // 2502, -2894, -19832, -32768 (saturated).
    Assert.That(samples, Is.EqualTo(new byte[] { 128, 128, 128, 131, 137, 116, 50, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void PacketBoundariesPreserveStateAndResetStartsASeparateStream() {
    var codec = new CaimansAdpcmCodec();
    var samples = new byte[8];
    codec.Decode([0x77, 0x77], samples.AsSpan(0, 4));
    codec.Decode([0xf7, 0xff], samples.AsSpan(4, 4));
    Assert.That(samples, Is.EqualTo(new byte[] { 128, 128, 128, 131, 137, 116, 50, 0 }));
    codec.Reset();
    codec.Decode([0x77], samples.AsSpan(0, 2));
    Assert.That(samples[..2], Is.EqualTo(new byte[] { 128, 128 }));
  }

  [Test]
  [Category("Unit")]
  public void EncoderWritesNeutralSilenceExactlyAndClearsOddPadding() {
    var codec = new CaimansAdpcmCodec();
    var samples = new byte[7];
    samples.AsSpan().Fill(128);
    var encoded = new byte[] { 255, 255, 255, 255 };
    codec.Encode(samples, encoded);
    Assert.That(encoded, Is.EqualTo(new byte[4]));
    var decoded = new byte[7];
    codec.Reset();
    codec.Decode(encoded, decoded);
    Assert.That(decoded, Is.EqualTo(samples));
  }

  [Test]
  [Category("Unit")]
  public void InvalidBufferDoesNotAdvanceTheState() {
    var codec = new CaimansAdpcmCodec();
    Assert.That(() => codec.Decode(new byte[] { 0x77 }, new byte[3]), Throws.TypeOf<ArgumentException>());
    Assert.That(() => codec.Encode(new byte[3], new byte[1]), Throws.TypeOf<ArgumentException>());
    var overlap = new byte[3];
    Assert.That(() => codec.Decode(overlap.AsSpan(0, 1), overlap.AsSpan(0, 2)), Throws.TypeOf<ArgumentException>());
    var output = new byte[8];
    codec.Decode([0x77, 0x77, 0xf7, 0xff], output);
    Assert.That(output, Is.EqualTo(new byte[] { 128, 128, 128, 131, 137, 116, 50, 0 }));
  }
}
