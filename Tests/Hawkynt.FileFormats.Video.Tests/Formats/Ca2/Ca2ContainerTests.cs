using System;
using System.IO;
using System.Linq;
using FileFormat.Ca2;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ca2;

[TestFixture]
public sealed class Ca2ContainerTests {

  // Opaque test payloads exercise framing, not the scalable-RLE decoder.
  private static byte[] _Film(bool bigEndian) => [
    2, 1, 2, 3, 4, 5, 6,
    0, 0, (byte)(bigEndian ? 0 : 8), (byte)(bigEndian ? 8 : 0),
    2, 0x81, 2, 0x81, 2, 0x81, 2, 0x81,
    0, 0, (byte)(bigEndian ? 0 : 5), (byte)(bigEndian ? 5 : 0),
    1, 2, 3, 4, 5,
    0, 0, 0, 0,
  ];

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenDocumentedRecords_WhenDemuxed_ThenPaletteAndOpaqueFramesArePreserved(bool bigEndian) {
    var file = _Film(bigEndian);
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

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenOriginalPackets_WhenRemuxed_ThenFileIsByteExact(bool bigEndian) {
    var file = _Film(bigEndian);
    var container = Ca2Container.FromBytes(file);
    var output = VideoIO.Mux<Ca2Writer>(Ca2Container.Streams(container),
      Ca2Container.ReadPackets(container), Ca2Container.Metadata(container));
    Assert.That(output, Is.EqualTo(file));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenTruncatedSecondRecord_WhenWalked_ThenFirstPacketSurvives(bool bigEndian) {
    var file = _Film(bigEndian)[..25];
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
    var badMarker = _Film(false);
    badMarker[7] = 1;
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes(badMarker)).ToArray());
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes(_Film(false)[..28])).ToArray());
    Assert.Throws<InvalidDataException>(() => Ca2Container.ReadPackets(Ca2Container.FromBytes([.. _Film(false), 1])).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenIncompatiblePacketsOrStreams_WhenMuxed_ThenWriterRefuses() {
    var container = Ca2Container.FromBytes(_Film(false));
    var streams = Ca2Container.Streams(container);
    var packet = Ca2Container.ReadPackets(container).First();
    Assert.Throws<NotSupportedException>(() => Ca2Writer.Create(
      [streams[0], new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    var writer = Ca2Writer.Create(streams, VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { StreamIndex = 1 }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { ContainerPrivateData = default }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { Data = new byte[1] }));
    Assert.Throws<NotSupportedException>(() => Ca2Writer.Create(streams, new() { Title = "Not stored in CA2" }));
  }
}
