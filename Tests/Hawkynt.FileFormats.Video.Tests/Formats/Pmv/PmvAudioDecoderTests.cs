using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs;

namespace FileFormat.Pmv.Tests;

[TestFixture]
public sealed class PmvAudioDecoderTests {

  [Test]
  [Category("Unit")]
  public void RawRepeatAndSilenceAcrossPackets() {
    var decoder = new PmvAudioDecoder();
    Assert.That(decoder.Decode(_Packet(4, 1, [5, 1, 2, 3, 4])), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    Assert.That(decoder.Decode(_Packet(4, 1, [1])), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    Assert.That(decoder.Decode(_Packet(4, 1, [0])), Is.EqualTo(new byte[] { 128, 128, 128, 128 }));
  }

  [Test]
  [Category("Unit")]
  public void DeltaWidthsAndPredictorSaturation() {
    var decoder = new PmvAudioDecoder();
    Assert.That(decoder.Decode(_Packet(4, 1, [2, 65, 63, 0x0A])), Is.EqualTo(new byte[] { 130, 128, 130, 128 }));
    Assert.That(decoder.Decode(_Packet(4, 1, [3, 65, 66, 63, 62, 0xE4])), Is.EqualTo(new byte[] { 130, 134, 132, 128 }));
    Assert.That(decoder.Decode(_Packet(4, 1, [4, 0, 255, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 0x10, 0x10])),
      Is.EqualTo(new byte[] { 1, 255, 127, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void InterpolationUsesIntegerMidpointsAndHoldsLastSample() {
    var decoder = new PmvAudioDecoder();
    Assert.That(decoder.Decode(_Packet(4, 1, [0x45, 10, 21])), Is.EqualTo(new byte[] { 10, 15, 21, 21 }));
    Assert.That(decoder.Decode(_Packet(8, 1, [0x85, 10, 21])), Is.EqualTo(new byte[] { 10, 12, 15, 18, 21, 21, 21, 21 }));
  }

  [Test]
  [Category("Unit")]
  public void FailedPacketDoesNotChangeHistory() {
    var decoder = new PmvAudioDecoder();
    decoder.Decode(_Packet(4, 1, [5, 1, 2, 3, 4]));
    Assert.Throws<InvalidDataException>(() => decoder.Decode(_Packet(4, 2, [0, 5, 7])));
    Assert.That(decoder.Decode(_Packet(4, 1, [1])), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    Assert.Throws<NotSupportedException>(() => decoder.Decode(_Packet(4, 1, [0xC0])));
    Assert.Throws<NotSupportedException>(() => decoder.Decode(_Packet(4, 1, [6])));
    Assert.Throws<InvalidDataException>(() => decoder.Decode(_Packet(3, 1, [0x40])));
    Assert.Throws<InvalidDataException>(() => decoder.Decode(_Packet(65535, 65535, [0])));
  }

  private static byte[] _Packet(ushort samples, ushort blocks, byte[] payload) {
    var bytes = new byte[8 + payload.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), samples);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), blocks);
    payload.CopyTo(bytes, 8);
    return bytes;
  }
}
