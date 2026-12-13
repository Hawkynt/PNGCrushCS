using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Moflex;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Moflex;

[TestFixture]
public sealed class MoflexContainerTests {

  // Two variable blocks; the first video packet spans them, while the other eye completes first.
  private static byte[] _Fixture() => [
    0x4c, 0x32, 0xaa, 0xab, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x7f, 0x01, 0x0c, 0x00, 0x00, 0x00, 0x1e, 0x00, 0x01, 0x00, 0x10, 0x00, 0x08, 0x01, 0x01, 0x03, 0x0d, 0x01, 0x00, 0x00, 0x1e, 0x00, 0x01, 0x00, 0x10, 0x00, 0x08, 0x01, 0x01, 0x04, 0x02, 0x06, 0x02, 0x02, 0x00, 0x1f, 0x3f, 0x00, 0x04, 0x02, 0x03, 0x00, 0x00, 0x00, 0x01, 0x80, 0x01, 0x80, 0x12, 0xf2, 0x00, 0x00, 0x00, 0x00, 0x00, 0x80, 0x00, 0x01, 0x6c, 0x80, 0x00, 0x00, 0x00, 0x00, 0x40, 0x34, 0x12, 0xb2, 0x00, 0x00, 0x00, 0x00, 0x00, 0x56, 0x7c, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x44, 0x00
  ];

  [Test]
  [Category("Unit")]
  public void GivenTwoViewsAudioAndTimeline_WhenDemuxed_ThenEveryEndpointIsRetained() {
    var file = _Fixture();
    var container = MoflexContainer.FromBytes(file);
    var streams = MoflexContainer.Streams(container);
    var packets = MoflexContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(MoflexContainer.MatchesSignature(file), Is.True);
      Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Data }));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(30, 1)));
      Assert.That(streams[1].ContainerPrivateData.ToArray()[^1], Is.EqualTo(4));
      Assert.That(streams[2].SampleRate, Is.EqualTo(8000));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 2, 0, 3 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 0x80, 0x12, 0x56 }));
      Assert.That(packets[2].IsKeyFrame, Is.True);
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(0));
      Assert.That(MoflexContainer.ReadPackets(container).Count(), Is.EqualTo(4));
    });
    file[0] ^= 0x80;
    Assert.That(MoflexContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLaterPayload_WhenEnumerated_ThenCompletePacketsPrecedeError() {
    var file = _Fixture()[..^2];
    using var packets = MoflexContainer.ReadPackets(MoflexContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenCodedMedia_WhenRemuxed_ThenPayloadAndTimingSurvive() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, CodecId = "pcm_s16le",
      SampleRate = 8000, Channels = 1, TimeBase = new Rational(1, 8000),
    };
    var data = Enumerable.Range(0, 9000).Select(i => (byte)i).ToArray();
    var writer = MoflexWriter.Create([stream], VideoMetadata.Empty);
    writer.WritePacket(new(0, data, PresentationTimestamp: 80, DecodeTimestamp: 80, IsKeyFrame: true));
    var container = MoflexContainer.FromBytes(writer.Finish());
    var packet = MoflexContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(packet.Data.ToArray(), Is.EqualTo(data));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(80));
      Assert.That(MoflexContainer.Streams(container)[0].SampleRate, Is.EqualTo(8000));
    });
  }
}
