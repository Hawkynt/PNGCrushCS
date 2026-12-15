using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ubb2;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ubb2;

[TestFixture]
public sealed class Ubb2ContainerTests {

  internal static byte[] Fixture() {
    // Two groups: palette, picture, audio lookup, audio; then palette and picture.
    byte[] groups = [
      41, 0, 0, 0x80,
      10, 0, 0, 0, 80, 76, 1, 0, 255, 255,
      9, 0, 0, 0, 73, 86, 0, 0, 7,
      9, 0, 0, 0, 68, 68, 0, 0, 8,
      9, 0, 0, 0, 83, 68, 0, 0, 9,
      24, 0, 0, 0,
      10, 0, 0, 0, 80, 76, 0, 0, 255, 255,
      10, 0, 0, 0, 73, 86, 2, 0, 224, 1,
      0, 0, 0, 0,
    ];
    var file = new byte[64 + groups.Length];
    "UBB2"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 320);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(10), 200);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)file.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 64000);
    groups.CopyTo(file, 64);
    return file;
  }

  [Test]
  public void GivenInterleavedGroups_WhenDemuxed_ThenPayloadsAndMetadataArePreserved() {
    var file = Fixture();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Ubb2));
    var container = Ubb2Container.FromBytes(file);
    var streams = Ubb2Container.Streams(container);
    var packets = Ubb2Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("hnm5")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(200));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 1, 1, 0, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 0, 0, 1, 1 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 7 }));
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 128, 73, 86, 0, 0 }));
      Assert.That(packets.All(p => !p.IsKeyFrame), Is.True);
    });
  }

  [Test]
  public void GivenPackets_WhenRemuxed_ThenTheCanonicalFileIsIdentical() {
    var file = Fixture();
    var container = Ubb2Container.FromBytes(file);
    var result = VideoIO.Mux<Ubb2Writer>(Ubb2Container.Streams(container), Ubb2Container.ReadPackets(container));
    Assert.That(result, Is.EqualTo(file));
  }

  [Test]
  public void GivenTruncatedSecondGroup_WhenEnumerated_ThenFirstGroupSurvives() {
    var container = Ubb2Container.FromBytes(Fixture()[..^6]);
    using var packets = Ubb2Container.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 4; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void GivenWrongMagicOrUnknownChild_WhenRead_ThenRejected() {
    var file = Fixture();
    file[0] ^= 1;
    Assert.That(Ubb2Container.MatchesSignature(file), Is.Not.True);
    file[0] ^= 1;
    file[72] = 88;
    Assert.Throws<NotSupportedException>(() => Ubb2Container.ReadPackets(Ubb2Container.FromBytes(file)).ToArray());
  }
}
