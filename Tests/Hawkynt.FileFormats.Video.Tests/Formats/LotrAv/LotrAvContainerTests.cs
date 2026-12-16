using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.LotrAv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.LotrAv;

[TestFixture]
public sealed class LotrAvContainerTests {

  internal static byte[] Fixture() {
    var data = new byte[768 + 14 * 732 + 1008 + 504 * 64 + 732 + 1008];
    data[3] = 63;
    for (var i = 768; i < 768 + 14 * 732; ++i)
      data[i] = (byte)(i & 255);
    var first = 768 + 14 * 732;
    data.AsSpan(first, 1008).Fill(255);
    data.AsSpan(first + 1008, 504 * 64).Fill(1);
    data.AsSpan(first + 1008 + 504 * 64, 732).Fill(128);
    // Frame one references the previous frame at (0,0).
    return data;
  }

  [Test]
  [Category("Unit")]
  public void GivenNativeClip_WhenDemuxed_ThenGeometryAndPacketsArePreserved() {
    var bytes = Fixture();
    var container = LotrAvContainer.FromBytes(bytes);
    var streams = LotrAvContainer.Streams(container);
    var packets = LotrAvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("lotr-av"));
      Assert.That(streams[0].Width, Is.EqualTo(224));
      Assert.That(streams[0].Height, Is.EqualTo(144));
      Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(bytes[..768]));
      Assert.That(streams[1].SampleRate, Is.EqualTo(11025));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
      Assert.That(packets, Has.Length.EqualTo(17));
      Assert.That(packets.Take(14).Select(p => p.StreamIndex), Is.All.EqualTo(1));
      Assert.That(packets[13].PresentationTimestamp, Is.EqualTo(13 * 732));
      Assert.That(packets[14].Data.Length, Is.EqualTo(1008 + 504 * 64));
      Assert.That(packets[14].IsKeyFrame, Is.True);
      Assert.That(packets[15].PresentationTimestamp, Is.EqualTo(14 * 732));
      Assert.That(packets[16].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[16].Data.Length, Is.EqualTo(1008));
      Assert.That(packets[16].IsKeyFrame, Is.False);
      Assert.That(LotrAvContainer.MatchesSignature(bytes), Is.Null);
      Assert.That(VideoFormatRegistry.ByExtension(".av"), Does.Contain(VideoFormat.LotrAv));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.LotrAv)!.SupportsWrite, Is.True);
    });
    Assert.That(VideoIO.Mux<LotrAvWriter>(streams, packets), Is.EqualTo(bytes));
    Assert.That(LotrAvContainer.ReadPackets(container, 0).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLaterFrame_WhenWalking_ThenEarlierPacketsSurvive() {
    var container = LotrAvContainer.FromBytes(Fixture()[..^1]);
    using var packets = LotrAvContainer.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 16; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedRawTile_WhenWalking_ThenFrameIsNotEmitted() {
    var container = LotrAvContainer.FromBytes(Fixture()[..(768 + 14 * 732 + 1008 + 63)]);
    using var packets = LotrAvContainer.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 14; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenRawAndReferencePictures_WhenDecoded_ThenAllPixelsMatch() {
    var container = LotrAvContainer.FromBytes(Fixture());
    var decoder = VideoFormatRegistry.CreateDecoder(LotrAvContainer.Streams(container)[0]);
    var packets = LotrAvContainer.ReadPackets(container, 0).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out var first), Is.True);
    Assert.That(first.PixelData, Is.All.EqualTo(1));
    Assert.That(first.ToRgb24().Take(3), Is.EqualTo(new byte[] { 252, 0, 0 }));
    Assert.That(decoder.TryDecode(packets[1], out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));

    // An out-of-bounds reference must fail without modifying the already returned picture.
    var malformed = new byte[1008];
    malformed[0] = 254;
    malformed[1] = 255;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, malformed, 2), out _));
    Assert.That(first.PixelData, Is.All.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void GivenCurrentFrameReference_WhenDecoded_ThenRawTilesAreInstalledFirst() {
    var container = LotrAvContainer.FromBytes(Fixture());
    var decoder = VideoFormatRegistry.CreateDecoder(LotrAvContainer.Streams(container)[0]);
    var packet = new byte[1008 + 64];
    // Every descriptor refers to the current frame at (0,0), except the first tile, which is raw.
    packet[0] = packet[1] = 255;
    packet.AsSpan(1008).Fill(17);
    Assert.That(decoder.TryDecode(new CodedPacket(0, packet, 0), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(17));
  }

  [Test]
  [Category("Unit")]
  public void LaterRawPictureDoesNotResetBothReferenceBuffers() {
    // At frame two, a zero descriptor addresses the current buffer, which still
    // contains frame zero, not the all-raw frame one.
    var rawSize = 1008 + 504 * 64;
    var start = 768 + 14 * 732;
    var bytes = new byte[start + 2 * (rawSize + 732) + 1008];
    bytes.AsSpan(start, 1008).Fill(255);
    bytes.AsSpan(start + 1008, rawSize - 1008).Fill(17);
    var second = start + rawSize + 732;
    bytes.AsSpan(second, 1008).Fill(255);
    bytes.AsSpan(second + 1008, rawSize - 1008).Fill(23);

    var container = LotrAvContainer.FromBytes(bytes);
    var packets = LotrAvContainer.ReadPackets(container, 0).ToArray();
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
    var decoder = VideoFormatRegistry.CreateDecoder(LotrAvContainer.Streams(container)[0]);
    Assert.That(decoder.TryDecode(packets[0], out _), Is.True);
    Assert.That(decoder.TryDecode(packets[1], out _), Is.True);
    Assert.That(decoder.TryDecode(packets[2], out var picture), Is.True);
    Assert.That(picture.PixelData, Is.All.EqualTo(17));
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongPacketOrderOrSize_WhenMuxing_ThenReject() {
    var container = LotrAvContainer.FromBytes(Fixture());
    var writer = LotrAvWriter.Create(LotrAvContainer.Streams(container), VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new CodedPacket(0, new byte[1008])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new CodedPacket(1, new byte[731])));
    Assert.Throws<InvalidDataException>(() => writer.Finish());
  }
}
