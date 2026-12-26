using System;
using System.IO;
using System.Linq;
using FileFormat.Ca2;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ca2;

[TestFixture]
public sealed class Ca2ContainerTests {

  // Opaque test payloads exercise framing, not the scalable-RLE decoder. As in BRIEFA1.CA2, a record
  // size counts its own four-byte prefix and the zero-size terminator is padded with four zero bytes.
  private static byte[] _Film() => [
    2, 1, 2, 3, 4, 5, 6,
    0, 0, 12, 0,
    2, 0x81, 2, 0x81, 2, 0x81, 2, 0x81,
    0, 0, 9, 0,
    1, 2, 3, 4, 5,
    0, 0, 0, 0, 0, 0, 0, 0,
  ];

  [Test]
  [Category("Unit")]
  public void GivenDocumentedRecords_WhenDemuxed_ThenPaletteAndOpaqueFramesArePreserved() {
    var file = _Film();
    var container = Ca2Container.FromBytes(file);
    var stream = Ca2Container.Streams(container).Single();
    var packets = Ca2Container.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("ca2"));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("CA2 ")));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(200));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(file[..7]));
      Assert.That(stream.FrameRate.IsKnown, Is.False);
      Assert.That(stream.TimeBase.IsKnown, Is.False);
      Assert.That(packets, Has.Length.EqualTo(2));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file[11..19]));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(file[23..28]));
      Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(file[7..11]));
      Assert.That(packets.All(p => p.StreamIndex == 0 && p.PresentationTimestamp == null && !p.IsKeyFrame), Is.True);
      Assert.That(Ca2Container.ReadPackets(container, 1), Is.Empty);
      Assert.That(Ca2Container.MatchesSignature(file), Is.Null);
      Assert.That(VideoFormatRegistry.ByExtension(".ca2"), Does.Contain(VideoFormat.Ca2));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenOriginalPackets_WhenRemuxed_ThenFileIsByteExact() {
    var file = _Film();
    var container = Ca2Container.FromBytes(file);
    var output = VideoIO.Mux<Ca2Writer>(Ca2Container.Streams(container),
      Ca2Container.ReadPackets(container), Ca2Container.Metadata(container));
    Assert.That(output, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAnUnpaddedTerminator_WhenWalked_ThenItIsAccepted() {
    var container = Ca2Container.FromBytes(_Film()[..^4]);
    Assert.That(Ca2Container.ReadPackets(container).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondRecord_WhenWalked_ThenFirstPacketSurvives() {
    var file = _Film()[..25];
    var container = Ca2Container.FromBytes(file);
    using var packets = Ca2Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(file[11..19]));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenMalformedRecords_WhenWalked_ThenReaderRefuses() {
    Assert.Throws<InvalidDataException>(() => Ca2Container.FromBytes([2, 1, 2]));
    var badMarker = _Film();
    badMarker[7] = 1;
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes(badMarker)).ToArray());
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes(_Film()[..28])).ToArray());
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes([.. _Film(), 0])).ToArray());
    var padded = _Film();
    padded[^1] = 1;
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes(padded)).ToArray());
    var tooShort = _Film();
    tooShort[9] = 4;
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes(tooShort)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenIncompatiblePacketsOrStreams_WhenMuxed_ThenWriterRefuses() {
    var container = Ca2Container.FromBytes(_Film());
    var streams = Ca2Container.Streams(container);
    var packet = Ca2Container.ReadPackets(container).First();
    Assert.Throws<NotSupportedException>(() => Ca2Writer.Create(
      [streams[0], new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    var writer = Ca2Writer.Create(streams, VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { StreamIndex = 1 }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { ContainerPrivateData = new byte[] { 0, 0, 8, 0 } }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { Data = new byte[1] }));
    Assert.Throws<NotSupportedException>(() => Ca2Writer.Create(streams, new() { Title = "Not stored in CA2" }));
  }

  [Test]
  [Category("Unit")]
  public void GivenPacketsWithoutPrefix_WhenMuxed_ThenTheWriterFillsTheRecordSize() {
    var container = Ca2Container.FromBytes(_Film());
    var packets = Ca2Container.ReadPackets(container).Select(static p => p with { ContainerPrivateData = default });
    Assert.That(VideoIO.Mux<Ca2Writer>(Ca2Container.Streams(container), packets), Is.EqualTo(_Film()));
  }
}
