using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Gav;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Gav;

[TestFixture]
public sealed class GavContainerTests {

  private static byte[] _Fixture(bool local) {
    var payloadLength = (local ? 768 : 0) + 6;
    var file = new byte[784 + 2 * (4 + payloadLength)];
    "GAV "u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 15);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(10), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(12), 1);
    file[14] = local ? (byte)1 : (byte)0;
    file[15] = 0x37;
    file[19] = 63;
    for (var i = 0; i < 2; ++i) {
      var at = 784 + i * (4 + payloadLength);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), (uint)payloadLength);
      at += 4;
      if (local) {
        file[at + 3 + i] = 63;
        at += 768;
      }
      new byte[] { 2, 1, 0, 0x82, 1, 0 }.CopyTo(file, at);
    }
    return file;
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenTwoFrames_WhenDemuxed_ThenGeometryTimingAndPacketsArePreserved(bool local) {
    var file = _Fixture(local);
    Assert.That(GavContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Gav));
    var container = GavContainer.FromBytes(file);
    var stream = GavContainer.Streams(container).Single();
    var packets = GavContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("gav ")));
      Assert.That(stream.Width, Is.EqualTo(4));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(15, 1)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.All(p => p.IsKeyFrame && p.Duration == 1), Is.True);
      Assert.That(GavContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoIO.Mux<GavWriter>([stream], packets), Is.EqualTo(file));
      Assert.That(GavContainer.ReadPacketAt(container, 1).Data.ToArray(), Is.EqualTo(packets[1].Data.ToArray()));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenIndependentFrames_WhenDecoded_ThenEachUsesItsOwnPalette(bool local) {
    var container = GavContainer.FromBytes(_Fixture(local));
    var stream = GavContainer.Streams(container).Single();
    var packets = GavContainer.ReadPackets(container).ToArray();
    for (var i = 1; i >= 0; --i) {
      var decoder = GavVideoDecoder.Create(stream);
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 1, 0, 1, 1 }));
      Assert.That(frame.Palette![3], Is.EqualTo(local && i == 1 ? 0 : 255));
      Assert.That(frame.Palette![4], Is.EqualTo(local && i == 1 ? 255 : 0));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenFirstFrameSurvives() {
    var file = _Fixture(false);
    var container = GavContainer.FromBytes(file[..^1]);
    using var packets = GavContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 2, 1, 0, 0x82, 1, 0 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
    file[0] ^= 1;
    Assert.That(GavContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongStreamOrTimestamp_WhenMuxing_ThenNoUnsupportedTrackIsSilentlyDropped() {
    var container = GavContainer.FromBytes(_Fixture(false));
    var stream = GavContainer.Streams(container).Single();
    var packet = GavContainer.ReadPackets(container).First();
    Assert.Throws<NotSupportedException>(() => GavWriter.Create([stream, new() {
      Index = 1, Kind = MediaStreamKind.Audio,
    }], VideoMetadata.Empty));
    var writer = GavWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packet with { PresentationTimestamp = 4 }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { StreamIndex = 1 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenOversizedRecordOrRun_WhenRead_ThenInvalidDataIsReported() {
    var file = _Fixture(false);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(784), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => GavContainer.ReadPackets(GavContainer.FromBytes(file)).ToArray());
    var container = GavContainer.FromBytes(_Fixture(false));
    var decoder = GavVideoDecoder.Create(GavContainer.Streams(container).Single());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0xff, 1, 0 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 4, 1 }), out _));
  }
}
