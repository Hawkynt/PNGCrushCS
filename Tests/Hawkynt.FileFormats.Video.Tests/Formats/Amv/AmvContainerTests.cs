using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Amv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Amv;

[TestFixture]
public sealed class AmvContainerTests {
  private static byte[] _Fixture() {
    // Independent wire layout: zero-sized RIFF/LIST, odd video, 2205-sample audio.
    var data = new byte[324 + 8 + 3 + 8 + 1111 + 8];
    "RIFF"u8.CopyTo(data);
    "AMV LIST"u8.CopyTo(data.AsSpan(8));
    "hdrlamvh"u8.CopyTo(data.AsSpan(20));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), 56);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 100000);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(64), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(68), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(72), 10);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(76), 1);
    "LIST"u8.CopyTo(data.AsSpan(88));
    "strlstrh"u8.CopyTo(data.AsSpan(96));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(104), 56);
    "strf"u8.CopyTo(data.AsSpan(164));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(168), 36);
    "LIST"u8.CopyTo(data.AsSpan(208));
    "strlstrh"u8.CopyTo(data.AsSpan(216));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(224), 48);
    "strf"u8.CopyTo(data.AsSpan(276));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(280), 20);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(284), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(286), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(288), 22050);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(292), 44100);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(296), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(298), 16);
    "LIST"u8.CopyTo(data.AsSpan(304));
    "movi"u8.CopyTo(data.AsSpan(312));
    "00dc"u8.CopyTo(data.AsSpan(316));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(320), 3);
    data[324] = 1; data[325] = 2; data[326] = 3;
    "01wb"u8.CopyTo(data.AsSpan(327));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(331), 1111);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(339), 2205);
    "AMV_END_"u8.CopyTo(data.AsSpan(1446));
    return data[..1454];
  }

  [Test]
  [Category("Unit")]
  public void ZeroSizedListsAndOddPacketDemuxWithoutPadding() {
    var file = _Fixture();
    var container = AmvContainer.FromBytes(file);
    var streams = AmvContainer.Streams(container);
    var packets = AmvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Amv));
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("amv"));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 10)));
      Assert.That(streams[1].CodecId, Is.EqualTo("adpcm_ima_amv"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(packets.Length, Is.EqualTo(2));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(packets[1].Duration, Is.EqualTo(2205));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesBothStreams() {
    var source = AmvContainer.FromBytes(_Fixture());
    var packets = AmvContainer.ReadPackets(source).ToArray();
    var result = VideoIO.Mux<AmvWriter>(AmvContainer.Streams(source), packets);
    var actual = AmvContainer.ReadPackets(AmvContainer.FromBytes(result)).ToArray();
    Assert.Multiple(() => {
      Assert.That(result.AsSpan(4, 4).ToArray(), Is.EqualTo(new byte[4]));
      Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(actual.Select(p => p.Duration), Is.EqualTo(packets.Select(p => p.Duration)));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPacketIsRefusedLazily() {
    var source = AmvContainer.FromBytes(_Fixture()[..340]);
    Assert.Throws<InvalidDataException>(() => AmvContainer.ReadPackets(source).ToArray());
  }
  [Test]
  [Category("Unit")]
  public void RiffAlignedOddPacketIsAlsoAccepted() {
    var source = _Fixture();
    var aligned = new byte[source.Length + 1];
    source.AsSpan(0, 327).CopyTo(aligned);
    source.AsSpan(327).CopyTo(aligned.AsSpan(328));
    var packets = AmvContainer.ReadPackets(AmvContainer.FromBytes(aligned)).ToArray();
    Assert.That(packets.Length, Is.EqualTo(2));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(source.AsSpan(335, 1111).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void RejectedTimestampDoesNotInsertPaddingOrAdvanceTime() {
    var source = AmvContainer.FromBytes(_Fixture());
    var packets = AmvContainer.ReadPackets(source).ToArray();
    var writer = AmvWriter.Create(AmvContainer.Streams(source), VideoMetadata.Empty);
    writer.WritePacket(packets[0]);
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packets[0] with { PresentationTimestamp = 9 }));
    writer.WritePacket(packets[1]);
    var actual = AmvContainer.ReadPackets(AmvContainer.FromBytes(writer.Finish())).ToArray();
    Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void NonRepresentablePacketDurationIsRejected() {
    var source = AmvContainer.FromBytes(_Fixture());
    var packet = AmvContainer.ReadPackets(source).First();
    var writer = AmvWriter.Create(AmvContainer.Streams(source), VideoMetadata.Empty);
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packet with { Duration = 2 }));
  }
  [Test]
  [Category("Unit")]
  public void TitleCannotBeSilentlyDiscarded() {
    var source = AmvContainer.FromBytes(_Fixture());
    Assert.Throws<NotSupportedException>(() => AmvWriter.Create(AmvContainer.Streams(source), new() { Title = "Example" }));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedAudioTimeBaseIsRefused() {
    var source = AmvContainer.FromBytes(_Fixture());
    var streams = AmvContainer.Streams(source).ToArray();
    streams[1] = new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = streams[1].Codec,
      SampleRate = 22050, Channels = 1, BitsPerSample = 16, TimeBase = new Rational(1, 10),
    };
    Assert.Throws<NotSupportedException>(() => AmvWriter.Create(streams, VideoMetadata.Empty));
  }
}
