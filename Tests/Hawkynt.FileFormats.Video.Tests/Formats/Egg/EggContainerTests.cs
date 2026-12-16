using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Egg;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Egg;

[TestFixture]
public sealed class EggContainerTests {

  private const int _HEADER_SIZE = 2048;
  private const int _FRAME_SIZE = 20480;

  private static byte[] _File(uint count, int payloadSize) {
    var data = new byte[_HEADER_SIZE + payloadSize];
    "EGG\0"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 0x350);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), count);
    return data;
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoFrames_WhenDemuxed_ThenOpaquePacketsArePreservedInOrder() {
    var data = _File(2, 2 * _FRAME_SIZE);
    data[_HEADER_SIZE + 24] = 0x42;
    data[_HEADER_SIZE + _FRAME_SIZE + 24] = 0x91;
    var container = EggContainer.FromBytes(data);
    var stream = EggContainer.Streams(container).Single();
    var packets = EggContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Egg));
      Assert.That(stream.CodecId, Is.EqualTo("egg"));
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(packets, Has.Length.EqualTo(2));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(data.AsSpan(_HEADER_SIZE, _FRAME_SIZE).ToArray()));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(data.AsSpan(_HEADER_SIZE + _FRAME_SIZE, _FRAME_SIZE).ToArray()));
      Assert.That(packets.All(p => p.StreamIndex == 0 && !p.IsKeyFrame && p.PresentationTimestamp == null), Is.True);
      Assert.That(EggContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Egg)!.SupportsWrite, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedMarkerOrVariant_WhenProbed_ThenItIsNotClaimed() {
    var data = _File(0, 0);
    Assert.That(EggContainer.MatchesSignature(data), Is.True);
    data[0] ^= 1;
    Assert.That(EggContainer.MatchesSignature(data), Is.False);
    data[0] ^= 1;
    data[7] ^= 1;
    Assert.That(EggContainer.MatchesSignature(data), Is.False);
    Assert.Throws<NotSupportedException>(() => EggContainer.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenFirstFrameSurvives() {
    var container = EggContainer.FromBytes(_File(2, _FRAME_SIZE + 5));
    using var packets = EggContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.Length, Is.EqualTo(_FRAME_SIZE));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenHugeCountOrTrailingBytes_WhenWalking_ThenInvalidDataIsReported() {
    var huge = EggContainer.FromBytes(_File(uint.MaxValue, 0));
    var trailing = EggContainer.FromBytes(_File(0, 1));
    Assert.Throws<InvalidDataException>(() => EggContainer.ReadPackets(huge).ToArray());
    Assert.Throws<InvalidDataException>(() => EggContainer.ReadPackets(trailing).ToArray());
    Assert.Throws<InvalidDataException>(() => EggContainer.FromBytes(new byte[12]));
  }

  [Test]
  [Category("Unit")]
  public void GivenCompleteFrames_WhenReassembled_ThenEveryPacketSurvives() {
    var original = _File(2, 2 * _FRAME_SIZE);
    new Random(1287).NextBytes(original.AsSpan(_HEADER_SIZE));
    var packets = VideoFormatRegistry.ReadPackets(original);
    var remuxed = EggPacketFixture.Assemble(packets);
    Assert.That(remuxed, Is.EqualTo(original));
    Assert.That(VideoFormatRegistry.ReadStreams(remuxed).Single().DeclaredFrameCount, Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void GivenForeignStreamOrWrongSize_WhenReassembled_ThenRejected() {
    Assert.Throws<InvalidDataException>(() => EggPacketFixture.Assemble([new CodedPacket(1, new byte[_FRAME_SIZE])]));
    Assert.Throws<InvalidDataException>(() => EggPacketFixture.Assemble([new CodedPacket(0, new byte[_FRAME_SIZE - 1])]));
  }
}
