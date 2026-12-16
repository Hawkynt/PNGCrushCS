using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CastlesM;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CastlesM;

[TestFixture]
[Category("Unit")]
public sealed class CastlesMContainerTests {

  private static byte[] _Fixture() => [
    .. "BYON PIZZA"u8, 2, 0, 4, 0, 0x34, 0x12,
    5, 0, 0, 1, 2, 63, 0x40,
    2, 0, 0x81, 0x7f,
  ];

  [Test]
  public void HeaderAndPacketsExposeTheFixtureWithoutInventingTiming() {
    var file = _Fixture();
    var container = CastlesMContainer.FromBytes(file);
    var stream = CastlesMContainer.Streams(container).Single();
    var packets = CastlesMContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.CastlesM));
      Assert.That(stream.CodecId, Is.EqualTo("byon-m"));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("BYON")));
      Assert.That(stream.Width, Is.EqualTo(4));
      Assert.That(stream.Height, Is.EqualTo(2));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(6));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x34, 0x12 }));
      Assert.That(stream.TimeBase.IsKnown, Is.False);
      Assert.That(stream.FrameRate.IsKnown, Is.False);
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [0, 1, 2, 63, 0x40], [0x81, 0x7f] }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null && p.DecodeTimestamp == null), Is.True);
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
      Assert.That(CastlesMContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoIO.Mux<CastlesMWriter>([stream], packets), Is.EqualTo(file));
    });
  }

  [TestCase(new byte[] { 0x40, 0x7f }, true)]
  [TestCase(new byte[] { 0x80, 0x40, 0x7f }, true)]
  [TestCase(new byte[] { 0x81, 0x40 }, false)]
  [TestCase(new byte[] { 0x83 }, false)]
  [TestCase(new byte[] { 0x40 }, false)]
  [TestCase(new byte[] { 0x40, 0x40, 0x40 }, false)]
  [TestCase(new byte[] { 0, 1, 2 }, false)]
  [TestCase(new byte[] { 0, 1, 2, 64, 0x40 }, false)]
  public void IndependentFrameRequiresCompleteValidTileCoverage(byte[] payload, bool expected) {
    byte[] file = [.. "BYON PIZZA"u8, 2, 0, 4, 0, 0, 0, (byte)payload.Length, 0, .. payload];
    var packet = CastlesMContainer.ReadPackets(CastlesMContainer.FromBytes(file)).Single();
    Assert.That(packet.IsKeyFrame, Is.EqualTo(expected));
    Assert.That(packet.Data.ToArray(), Is.EqualTo(payload));
  }

  [TestCase(1)]
  [TestCase(3)]
  public void TruncatedSecondFrameIsReportedAfterFirstFrame(int bytesRemoved) {
    var file = _Fixture()[..^bytesRemoved];
    using var packets = CastlesMContainer.ReadPackets(CastlesMContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 0, 1, 2, 63, 0x40 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void BadSignatureAndDimensionsAreRefused() {
    var file = _Fixture();
    file[0] ^= 1;
    Assert.That(CastlesMContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.CastlesM));
    Assert.Throws<InvalidDataException>(() => CastlesMContainer.FromBytes(file));
    file = _Fixture();
    file[10] = 0;
    Assert.Throws<InvalidDataException>(() => CastlesMContainer.FromBytes(file));
    file = _Fixture();
    file[12] = 3;
    Assert.Throws<InvalidDataException>(() => CastlesMContainer.FromBytes(file));
    Assert.Throws<InvalidDataException>(() => CastlesMContainer.FromBytes(_Fixture()[..15]));
  }

  [Test]
  public void WriterRefusesUnsupportedStreamsAndOversizedPackets() {
    var stream = CastlesMContainer.Streams(CastlesMContainer.FromBytes(_Fixture())).Single();
    Assert.Throws<NotSupportedException>(() => CastlesMWriter.Create([stream, stream], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => CastlesMWriter.Create([new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = stream.Codec, Width = 4, Height = 2,
    }], VideoMetadata.Empty));
    var writer = CastlesMWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, Array.Empty<byte>())));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[65536])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(1, new byte[] { 0x40 })));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 0x40 }, PresentationTimestamp: 12)));
    writer.WritePacket(new(0, new byte[] { 0x81, 0x40 }));
    Assert.That(writer.Finish().Length, Is.GreaterThan(16));
  }
}
