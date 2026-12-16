using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Crh;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Crh;

[TestFixture]
public sealed class CrhContainerTests {

  [TestCase(200, 1, "crh-de")]
  [TestCase(240, 2, "crh-nc")]
  [Category("Unit")]
  public void GivenDocumentedTileGeometry_WhenOpened_ThenBothStreamsAreExposed(int height, int channels, string codec) {
    var file = _Fixture(height, channels);
    var container = CrhContainer.FromBytes(file);
    var streams = CrhContainer.Streams(container);
    var packets = CrhContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[0].CodecId, Is.EqualTo(codec));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(height));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(streams[1].Channels, Is.EqualTo(channels));
      Assert.That(streams[1].SampleRate, Is.EqualTo(15000));
      Assert.That(streams[1].ContainerPrivateData.ToArray(), Is.EqualTo(file.AsSpan(2, 48).ToArray()));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0 }));
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(channels == 1 ? 1001L : 1000L));
      Assert.That(packets[3].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file.AsSpan(54, 1000 * channels + 2).ToArray()));
      Assert.That(CrhContainer.ReadPackets(container, 0).Count(), Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenEnumerated_ThenFirstRecordSurvives() {
    var file = _Fixture(200, 1);
    var container = CrhContainer.FromBytes(file[..^1]);
    using var packets = CrhContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongVersion_WhenOpened_ThenRejected() {
    var file = _Fixture(200, 1);
    file[0] = 2;
    Assert.That(CrhContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => CrhContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAmbiguousGeometry_WhenExplicitlySelected_ThenNoVariantIsInvented() {
    var file = _Fixture(240, 2);
    var container = CrhContainer.FromBytes(file, 240);
    Assert.That(CrhContainer.Streams(container)[0].CodecId, Is.EqualTo("crh-nc"));
    Assert.That(CrhContainer.MatchesSignature(file), Is.Null);
  }

  [TestCase(200, 1)]
  [TestCase(240, 2)]
  [Category("Unit")]
  public void GivenOriginalHeaderAndPackets_WhenRemuxed_ThenBytesAreIdentical(int height, int channels) {
    var file = _Fixture(height, channels);
    var container = CrhContainer.FromBytes(file);
    var streams = CrhContainer.Streams(container);
    var packets = CrhContainer.ReadPackets(container).ToArray();
    var remuxed = VideoIO.Mux<CrhWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(file));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<CrhWriter>(streams, packets[..^1]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<CrhWriter>(streams, packets.Reverse()));
  }

  // Structural fixture, not a decodable video. Three opaque component payloads and a
  // byte-packed tile map independently constructed from the published field layout.
  private static byte[] _Fixture(int height, int channels) {
    var audioSize = 1000 * channels + 2;
    var tileSize = height == 200 ? 362 : 434;
    var frameSize = 16 + 3 + 4 + tileSize;
    var file = new byte[54 + 2 * (audioSize + frameSize)];
    BinaryPrimitives.WriteUInt16LittleEndian(file, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2), 15000);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), (ushort)channels);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(50), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(52), 15);
    for (var frame = 0; frame < 2; ++frame) {
      var at = 54 + frame * (audioSize + frameSize) + audioSize;
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), (uint)frameSize);
      for (var plane = 1; plane <= 3; ++plane)
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + plane * 4), 1);
      file[at + 16] = 0x12;
      file[at + 17] = 0x34;
      file[at + 18] = 0x56;
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 19), (uint)tileSize);
      file[at + 23] = file[at + 24] = 0x28; // reversed bits of 20
    }
    return file;
  }
}
