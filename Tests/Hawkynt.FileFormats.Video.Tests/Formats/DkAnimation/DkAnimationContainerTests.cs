using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DkAnimation;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DkAnimation;

[TestFixture]
public sealed class DkAnimationContainerTests {

  [TestCase(16, 1)]
  [TestCase(50, 2)]
  [Category("Unit")]
  public void GivenWaveHeaderAndTwoChunks_WhenDemuxed_ThenPayloadsAndClockArePreserved(int formatLength, int tag) {
    var data = _Fixture(formatLength, tag);
    var container = DkAnimationContainer.FromBytes(data);
    var streams = DkAnimationContainer.Streams(container);
    var packets = DkAnimationContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(DkAnimationContainer.MatchesSignature(data), Is.True);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.DkAnimation));
      Assert.That(streams[0].CodecId, Is.EqualTo("dkanim"));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(5, 1)));
      Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag((uint)tag)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].CodecPrivateData.Length, Is.EqualTo(formatLength));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 9, 8, 7 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 2, 42 }));
      Assert.That(packets[1].ContainerPrivateData.Length, Is.EqualTo(12));
      Assert.That(packets[2].Data.IsEmpty, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondChunk_WhenWalking_ThenFirstChunkSurvivesAndErrorIsReported() {
    var data = _Fixture(16, 1);
    var container = DkAnimationContainer.FromBytes(data[..^1]);
    using var packets = DkAnimationContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenCorruptSignatureOrOversizePayload_WhenRead_ThenRejected() {
    var data = _Fixture(16, 1);
    data[52] ^= 1;
    Assert.That(DkAnimationContainer.MatchesSignature(data), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => DkAnimationContainer.FromBytes(data));
    data[52] ^= 1;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), uint.MaxValue);
    var container = DkAnimationContainer.FromBytes(data);
    Assert.Throws<InvalidDataException>(() => DkAnimationContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenExternalBackground_WhenOpenedExplicitly_ThenBytesReachTheVideoStream() {
    byte[] background = [40, 0, 0, 0];
    var container = DkAnimationContainer.FromBytes(_Fixture(16, 1), background);
    Assert.That(DkAnimationContainer.Streams(container)[0].CodecPrivateData.ToArray(), Is.EqualTo(background));
  }

  private static byte[] _Fixture(int formatLength, int tag) {
    var first = 14 + formatLength;
    var file = new byte[first + 28 + 5 + 28];
    _Word(0, 1);
    _Word(2, 2);
    _Word(6, 5);
    _Word(8, 1);
    _Word(10, formatLength);
    _Word(14, tag);
    _Word(16, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(18), 22050);
    _Word(26, tag == 1 ? 1 : 512);
    _Word(28, tag == 1 ? 8 : 4);
    _Word(first, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(first + 2), 3);
    _Word(first + 10, 2);
    _Word(first + 12, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(first + 14), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(first + 18), 2);
    "funky!"u8.CopyTo(file.AsSpan(first + 22));
    new byte[] { 9, 8, 7, 2, 42 }.CopyTo(file, first + 28);
    var second = first + 33;
    _Word(second, 1);
    "funky!"u8.CopyTo(file.AsSpan(second + 22));
    return file;

    void _Word(int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset), (ushort)value);
  }
}
