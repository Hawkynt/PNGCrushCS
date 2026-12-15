using System;
using System.IO;
using System.Linq;
using FileFormat.Bmv;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Bmv;

[TestFixture]
[Category("Unit")]
public sealed class BmvContainerTests {

  [Test]
  public void CountedAudioPrecedesItsVideoAndRoundTrips() {
    var file = new byte[1 + 4 + 67 + 4 + 1 + 1];
    file[1] = 0x23;
    file[2] = 67;
    file[5] = 1;
    file[6] = 0xFE;
    file[71] = 0x42;
    file[72] = 2;
    file[73] = 1;
    file[76] = 0x44;
    file[77] = 1;
    var container = BmvContainer.FromBytes(file);
    var streams = BmvContainer.Streams(container);
    var packets = BmvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[0].Width, Is.EqualTo(640));
      Assert.That(streams[0].Height, Is.EqualTo(429));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 12)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1 }));
      Assert.That(packets[0].Duration, Is.EqualTo(32));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file.AsSpan(5, 66).ToArray()));
      Assert.That(packets[1].Data.Span[0], Is.EqualTo(0x23));
      Assert.That(packets[1].Data.Span[^1], Is.EqualTo(0x42));
      Assert.That(BmvContainer.ReadPackets(container, 1).Count(), Is.EqualTo(1));
      Assert.That(BmvContainer.MatchesSignature(file), Is.Null);
    });
    var muxed = VideoIO.Mux<BmvWriter>(streams, packets);
    Assert.That(muxed, Is.EqualTo(file[1..]));
    var roundTrip = BmvContainer.ReadPackets(BmvContainer.FromBytes(muxed)).ToArray();
    Assert.That(roundTrip.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
  }

  [TestCase(new byte[] { 2, 1 })]
  [TestCase(new byte[] { 2, 4, 0, 0, 5 })]
  [TestCase(new byte[] { 0x22, 2, 0, 0, 1, 5 })]
  [TestCase(new byte[] { 2, 0, 0, 0 })]
  public void TruncatedOrInvalidRecordFailsAfterEarlierPacket(byte[] suffix) {
    byte[] file = [2, 1, 0, 0, 42, .. suffix];
    using var packets = BmvContainer.ReadPackets(BmvContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 2, 42 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void WriterRefusesMissingOrInconsistentEmbeddedAudio() {
    var container = BmvContainer.FromBytes([0x22, 2, 0, 0, 0, 42, 1]);
    var streams = BmvContainer.Streams(container);
    var packets = BmvContainer.ReadPackets(container).ToArray();
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<BmvWriter>(streams, [packets[1]]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<BmvWriter>(streams, [packets[0] with { Data = new byte[] { 1 } }, packets[1]]));
  }

  [Test]
  public void WriterCombinesSeparateAudioWithNewVideoAndPreservesKeyFrameSemantics() {
    var streams = BmvContainer.Streams(BmvContainer.FromBytes([1]));
    var audio = new byte[66];
    audio[0] = 1;
    var picture = new byte[770];
    picture[0] = 0x0B; // intra with complete palette, no scroll
    picture[769] = 4;
    var file = VideoIO.Mux<BmvWriter>(streams, [
      new CodedPacket(1, audio, 0, 0, 32),
      new CodedPacket(0, picture, 0, 0, 1, IsKeyFrame: true),
      new CodedPacket(0, new byte[] { 3, 4 }, 1, 1, 1),
    ]);
    var packets = BmvContainer.ReadPackets(BmvContainer.FromBytes(file)).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(audio));
      Assert.That(packets[1].Data.Span[0], Is.EqualTo(0x2B));
      Assert.That(packets[1].Data.Span[1..67].ToArray(), Is.EqualTo(audio));
      Assert.That(packets[1].Data.Span[67..].ToArray(), Is.EqualTo(picture[1..]));
      Assert.That(packets[1].IsKeyFrame, Is.True);
      Assert.That(packets[2].IsKeyFrame, Is.False);
    });
  }

  [Test]
  public void ExtensionIsRegisteredWithoutClaimingArbitraryBytes() {
    Assert.That(VideoFormatRegistry.ByExtension(".bmv"), Does.Contain(VideoFormat.Bmv));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Bmv)!.Mux, Is.Not.Null);
  }
}
