using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.BethsoftVid;

namespace Hawkynt.FileFormats.Video.Tests.Formats.BethsoftVid;

[TestFixture]
public sealed class BethsoftVidTests {
  internal static byte[] Fixture() => [
    86, 73, 68, 0, 2, 2, 0, 2, 0, 2, 0, 1, 0, 14, 0,
    0x7c, 0, 0, 166, 2, 0, 128, 255,
    2, .. new byte[768],
    3, 2, 0, 0x84, 1, 0,
    0x7d, 1, 0, 42,
    4, 3, 0, 1, 0, 0x81, 1, 2, 0,
    0x14,
  ];

  [Test]
  [Category("Unit")]
  public void GivenInterleavedBlocks_WhenDemuxed_ThenGeometryTimingAndPacketsSurvive() {
    var container = BethsoftVidContainer.FromBytes(Fixture());
    var streams = BethsoftVidContainer.Streams(container);
    var packets = BethsoftVidContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].SampleRate, Is.EqualTo(11111));
      Assert.That(streams[1].Width, Is.EqualTo(2));
      Assert.That(streams[1].Height, Is.EqualTo(2));
      Assert.That(streams[1].TimeBase, Is.EqualTo(new Rational(185, 11111)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 2, 3 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 2, 3, 1, 4 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, true, false }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 128, 255 }));
      Assert.That(packets[1].Data.Length, Is.EqualTo(773));
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(new byte[] { 4, 1, 0, 0x81, 1, 2, 0 }));
    });
    var remux = VideoIO.Mux<BethsoftVidWriter>(streams, packets);
    Assert.That(remux, Is.EqualTo(Fixture()));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLastPicture_WhenWalking_ThenEarlierPacketsRemainAvailable() {
    var container = BethsoftVidContainer.FromBytes(Fixture()[..^3]);
    using var packets = BethsoftVidContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenForeignSignatureOrVersion_WhenProbed_ThenNotClaimed() {
    var data = Fixture();
    Assert.That(BethsoftVidContainer.MatchesSignature(data), Is.True);
    data[4] = 3;
    Assert.That(BethsoftVidContainer.MatchesSignature(data), Is.Not.True);
    data[4] = 2;
    data[0] ^= 1;
    Assert.That(BethsoftVidContainer.MatchesSignature(data), Is.Not.True);
    data[0] ^= 1;
    data[13] = 0;
    Assert.That(BethsoftVidContainer.MatchesSignature(data), Is.Not.True, "Access VID header without the final 14");
    Assert.That(BethsoftVidContainer.ReadPackets(BethsoftVidContainer.FromBytes(data)).Count(), Is.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void GivenMidstreamPaletteAndPredictedRun_WhenRemuxed_ThenBothSurvive() {
    byte[] data = [
      86, 73, 68, 0, 2, 2, 0, 2, 0, 2, 0, 1, 0, 14, 0,
      2, .. new byte[768], 3, 0, 0, 0x84, 1,
      2, 63, .. new byte[767], 1, 1, 0, 0x82, 2, 3, 4,
      0x14,
    ];
    var clip = BethsoftVidContainer.FromBytes(data);
    var streams = BethsoftVidContainer.Streams(clip);
    var packets = BethsoftVidContainer.ReadPackets(clip).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.BethsoftVid));
      Assert.That(packets.Length, Is.EqualTo(2));
      Assert.That(packets[1].Data.Span[0], Is.EqualTo(2));
      Assert.That(packets[1].Data.Span[1], Is.EqualTo(63));
      Assert.That(packets[1].Data.Span[769], Is.EqualTo(1));
      Assert.That(packets[1].IsKeyFrame, Is.False);
      Assert.That(VideoIO.Mux<BethsoftVidWriter>(streams, packets), Is.EqualTo(data));
    });

    var truncated = BethsoftVidContainer.FromBytes(data[..^2]);
    Assert.That(BethsoftVidContainer.Streams(truncated).Count, Is.EqualTo(1));
    using var walk = BethsoftVidContainer.ReadPackets(truncated).GetEnumerator();
    Assert.That(walk.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => walk.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenRunOutsidePicture_WhenWalking_ThenReject() {
    byte[] data = [86, 73, 68, 0, 2, 1, 0, 2, 0, 2, 0, 0, 0, 14, 0, 3, 0, 0, 0x85, 1, 0x14];
    Assert.Throws<InvalidDataException>(() => BethsoftVidContainer.ReadPackets(BethsoftVidContainer.FromBytes(data)).ToArray());
  }
}
