using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Cup;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cup;

[TestFixture]
public sealed class CupContainerTests {

  internal static byte[] Chunk(string tag, params byte[][] parts) {
    var payload = parts.SelectMany(p => p).ToArray();
    var chunk = new byte[8 + payload.Length];
    Encoding.ASCII.GetBytes(tag).CopyTo(chunk, 0);
    BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4), (uint)chunk.Length);
    payload.CopyTo(chunk, 8);
    return chunk;
  }

  internal static byte[] Fixture(bool audio = true) {
    var palette = new byte[768];
    palette[3] = 123;
    var head = Chunk("HEAD", [66, 0, 2, 0, 1, 0]);
    var sound = Chunk("SFXB", Chunk("WRAP", Chunk("OFFS", [12, 0, 0, 0]), Chunk("DATA", [128, 129])));
    var first = Chunk("BLOK", Chunk("FRAM", [0x82, 0, 0, 0, 0, 1, 0, 0, 0, 3, 0, 4, 1, 1]));
    var second = Chunk("BLOK", Chunk("RGBS", palette), Chunk("RATE", [100, 0]), Chunk("SNDE", [0, 0, 0, 0, 1, 0, 0, 0, 0, 128]));
    return Chunk("BEAN", head, Chunk("RGBS", new byte[768]), audio ? sound : [], Chunk("DATA", first, second, Chunk("BLOK", Chunk("TOIL", [0, 0]))));
  }

  [Test]
  [Category("Unit")]
  public void GivenCup_WhenDemuxed_ThenPreservesBankPaletteAndTiming() {
    var file = Fixture();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cup));
    var container = CupContainer.FromBytes(file);
    var streams = CupContainer.Streams(container);
    var packets = CupContainer.ReadPackets(container).ToArray();
    var video = packets.Where(p => p.StreamIndex == 0).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("cup"));
      Assert.That(streams[0].Width, Is.EqualTo(2));
      Assert.That(streams[0].Height, Is.EqualTo(1));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(1000, 66)));
      Assert.That(streams[0].CodecPrivateData.Length, Is.EqualTo(768));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(packets[0].StreamIndex, Is.EqualTo(1));
      Assert.That(video.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 66, 166 }));
      Assert.That(video.Select(p => p.Duration), Is.EqualTo(new long?[] { 66, 100, 100 }));
      Assert.That(video[1].Data.Span[..4].ToArray(), Is.EqualTo("RGBS"u8.ToArray()));
      Assert.That(video.All(p => !p.IsKeyFrame), Is.True);
    });
    Assert.That(VideoIO.Mux<CupWriter>(streams, packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedBlock_WhenWalked_ThenEarlierBlocksSurvive() {
    var file = Fixture(false);
    var container = CupContainer.FromBytes(file[..^1]);
    using var packets = CupContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedSignature_WhenProbed_ThenCupIsNotClaimed() {
    var file = Fixture();
    file[0] ^= 1;
    Assert.That(CupContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Cup));
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingSoundBank_WhenMuxed_ThenWriterRefuses() {
    var container = CupContainer.FromBytes(Fixture());
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<CupWriter>(CupContainer.Streams(container), CupContainer.ReadPackets(container).Where(p => p.StreamIndex == 0)));
  }
}
