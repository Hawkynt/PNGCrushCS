using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Lms;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lms;

[TestFixture]
public sealed class LmsContainerTests {

  private const int _GROUP = 122880;
  private const int _VIDEO_START = 0;
  private const int _AUDIO_START = 98304;
  private const int _FRAME = 8192;

  [Test]
  public void GivenTwoGroupsWhenDemuxedThenEveryPacketAndFramingByteSurvivesRemux() {
    var bytes = new byte[2 * _GROUP];
    new Random(1250).NextBytes(bytes);
    var container = LmsContainer.FromBytes(bytes);
    var streams = LmsContainer.Streams(container);
    var packets = LmsContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Width, Is.EqualTo(128));
      Assert.That(streams[0].Height, Is.EqualTo(128));
      Assert.That(streams[0].FrameRate.IsKnown, Is.False);
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(packets.Length, Is.EqualTo(26));
      Assert.That(packets[12].StreamIndex, Is.EqualTo(1));
      Assert.That(packets[12].PresentationTimestamp, Is.EqualTo(0));
      Assert.That(packets[12].Data.ToArray(), Is.EqualTo(bytes[(_AUDIO_START + 2048)..(_AUDIO_START + 10868)]
        .Concat(bytes[(_AUDIO_START + 14336)..(_AUDIO_START + 23156)]).ToArray()));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(bytes[_VIDEO_START..(_VIDEO_START + _FRAME)]));
      Assert.That(packets[13].StreamIndex, Is.EqualTo(0));
      Assert.That(packets[13].PresentationTimestamp, Is.EqualTo(12));
      Assert.That(packets[25].StreamIndex, Is.EqualTo(1));
      Assert.That(packets[25].PresentationTimestamp, Is.EqualTo(12));
      Assert.That(packets.Where(p => p.StreamIndex == 0).All(p => p.IsKeyFrame), Is.True);
      Assert.That(VideoIO.Mux<LmsWriter>(streams, packets), Is.EqualTo(bytes));
    });
  }

  [Test]
  public void GivenTruncatedFrameWhenWalkedThenCompleteFramesPrecedeTheError() {
    var container = LmsContainer.FromBytes(new byte[_GROUP + _FRAME + 1]);
    using var packets = LmsContainer.ReadPackets(container, 0).GetEnumerator();
    for (var i = 0; i < 13; ++i) {
      Assert.That(packets.MoveNext(), Is.True);
      Assert.That(packets.Current.PresentationTimestamp, Is.EqualTo(i));
    }
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void GivenNoMagicWhenProbedThenOnlyExtensionCanIdentifyLms() {
    Assert.That(LmsContainer.MatchesSignature(new byte[_GROUP]), Is.Null);
    Assert.That(VideoFormatRegistry.ByExtension(".lms"), Does.Contain(VideoFormat.Lms));
    Assert.That(VideoFormatRegistry.Detect(new byte[_GROUP]), Is.Not.EqualTo(VideoFormat.Lms));
  }

  [Test]
  public void GivenTileIndicesWhenDecodedThenStripsColumnsAndNibblesAreExpanded() {
    var bytes = new byte[_GROUP];
    bytes[_VIDEO_START] = 0x1F;
    bytes[_VIDEO_START + 32] = 0x20;
    bytes[_VIDEO_START + 128] = 0x30;
    bytes[_VIDEO_START + 2048] = 0x40;
    var container = LmsContainer.FromBytes(bytes);
    var stream = LmsContainer.Streams(container)[0];
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var packet = LmsContainer.ReadPackets(container, 0).First();
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Gray8));
      Assert.That(frame.PixelData[0], Is.EqualTo(17));
      Assert.That(frame.PixelData[1], Is.EqualTo(255));
      Assert.That(frame.PixelData[8 * 128], Is.EqualTo(34));
      Assert.That(frame.PixelData[8], Is.EqualTo(51));
      Assert.That(frame.PixelData[32 * 128], Is.EqualTo(68));
    });
  }

  [Test]
  public void GivenIncompleteOrMisorderedGroupWhenMuxedThenItIsRefused() {
    var container = LmsContainer.FromBytes(new byte[_GROUP]);
    var streams = LmsContainer.Streams(container);
    var packets = LmsContainer.ReadPackets(container).ToArray();
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<LmsWriter>(streams, packets.Take(12)));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<LmsWriter>(streams, packets.Skip(1)));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<LmsWriter>(streams, packets.Skip(12).Concat(packets.Take(12))));
  }
}
