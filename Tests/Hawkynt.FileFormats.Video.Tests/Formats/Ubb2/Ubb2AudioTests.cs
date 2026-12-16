using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Ubb2;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ubb2;

[TestFixture]
public sealed class Ubb2AudioTests {

  private static CodedPacket _Audio(bool table, byte[] payload)
    => new(1, payload, ContainerPrivateData: new byte[] { 0, (byte)(table ? 'D' : 'S'), (byte)'D', 0, 0 });

  private static byte[] _Table(short delta, params byte[] codes) {
    var data = new byte[512 + codes.Length];
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(2), delta);
    codes.CopyTo(data, 512);
    return data;
  }

  [Test]
  public void GivenMonoDeltas_WhenDecodingMultipleChunks_ThenPredictorWrapsAndSurvivesTableUpdate() {
    var decoder = new Ubb2AudioDecoder(1);
    Assert.That(decoder.Decode(_Audio(false, _Table(32767, 1, 1))), Is.EqualTo(new short[] { 32767, -2 }));
    Assert.That(decoder.Decode(_Audio(false, [1])), Is.EqualTo(new short[] { 32765 }));
    Assert.That(decoder.Decode(_Audio(true, _Table(4, 1))), Is.EqualTo(new short[] { -32767 }));
    Assert.That(decoder.Decode(_Audio(false, [0, 1])), Is.EqualTo(new short[] { -32767, -32763 }));
  }

  [Test]
  public void GivenStereoDeltas_WhenDecoded_ThenChannelsHaveIndependentPredictors() {
    var decoder = new Ubb2AudioDecoder(2);
    Assert.That(decoder.Decode(_Audio(true, _Table(3))), Is.Empty);
    Assert.That(decoder.Decode(_Audio(false, [1, 0, 1, 1, 0, 1])), Is.EqualTo(new short[] { 3, 0, 6, 3, 6, 6 }));
  }

  [Test]
  public void GivenMalformedAudio_WhenRejected_ThenPredictorAndTableRemainUnchanged() {
    var decoder = new Ubb2AudioDecoder(2);
    Assert.Throws<InvalidDataException>(() => decoder.Decode(_Audio(false, [1])));
    Assert.That(decoder.Decode(_Audio(true, _Table(3, 1, 1))), Is.EqualTo(new short[] { 3, 3 }));
    Assert.Throws<InvalidDataException>(() => decoder.Decode(_Audio(true, _Table(9, 1))));
    Assert.That(decoder.Decode(_Audio(false, [1, 1])), Is.EqualTo(new short[] { 6, 6 }));
  }

  [TestCase(512, 1)]
  [TestCase(3158, 1)]
  [TestCase(3160, 2)]
  public void GivenFirstSoundChunk_WhenProbed_ThenReferenceChannelHeuristicIsExposed(int length, int channels) {
    var file = new byte[64 + 4 + 8 + length + 4];
    "UBB2"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(10), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(64), (uint)(12 + length));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(68), (uint)(8 + length));
    "SD"u8.CopyTo(file.AsSpan(72));
    var stream = Ubb2Container.Streams(Ubb2Container.FromBytes(file))[1];
    Assert.That(stream.Channels, Is.EqualTo(channels));
    Assert.That(stream.BitsPerSample, Is.EqualTo(16));
    Assert.That(stream.SampleRate, Is.EqualTo(22050));
  }
}
