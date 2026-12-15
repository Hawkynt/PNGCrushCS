using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Hnm4;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hnm4;

[TestFixture]
public sealed class Hnm4ContainerTests {

  private static byte[] _File(ushort width = 320, ushort height = 200) {
    var bytes = new byte[64 + 31 + 13];
    "HNM4"u8.CopyTo(bytes);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), width);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), height);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)bytes.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(24), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), (uint)width * height);
    // Two superchunks: PL, SD, IZ, then IU. Each nested chunk is nine bytes.
    bytes[64] = 31;
    bytes[67] = 0x80;
    bytes[95] = 13;
    var at = 68;
    foreach (var tag in new[] { "PL", "SD", "IZ", "IU" }) {
      if (at == 95)
        at += 4;
      bytes[at] = 9;
      bytes[at + 4] = (byte)tag[0];
      bytes[at + 5] = (byte)tag[1];
      bytes[at + 8] = 42;
      at += 9;
    }
    return bytes;
  }

  [TestCase(320, 200, 0x40)]
  [TestCase(640, 480, 0x4a)]
  [Category("Unit")]
  public void DemuxAndRemuxPreserveOpaqueChunks(int width, int height, int variant) {
    var file = _File((ushort)width, (ushort)height);
    var container = Hnm4Container.FromBytes(file);
    var streams = Hnm4Container.Streams(container);
    var packets = Hnm4Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Hnm4));
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("hnm4video"));
      Assert.That(streams[0].Width, Is.EqualTo(width));
      Assert.That(streams[0].Height, Is.EqualTo(height));
      Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { (byte)variant }));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 24)));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(streams[1].Channels, Is.Zero);
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 0, 1 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { false, false, false, false }));
      Assert.That(Hnm4Container.ReadPackets(container, 1).Count(), Is.EqualTo(1));
    });
    var remux = VideoIO.Mux<Hnm4Writer>(streams, packets);
    Assert.That(remux, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void IntraWithoutPriorPaletteIsAnIndependentRestartPoint() {
    var file = _File();
    // Replace the palette with another sound chunk: no palette state exists yet.
    file[72] = (byte)'S';
    file[73] = (byte)'D';
    var packets = Hnm4Container.ReadPackets(Hnm4Container.FromBytes(file)).ToArray();
    Assert.That(packets[2].IsKeyFrame, Is.True);
    Assert.That(packets[3].IsKeyFrame, Is.False);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastChunkLeavesEarlierPacketsAvailable() {
    var file = _File()[..^1];
    using var packets = Hnm4Container.ReadPackets(Hnm4Container.FromBytes(file)).GetEnumerator();
    for (var i = 0; i < 3; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void MalformedChunkAndWrongMagicAreRejected() {
    var file = _File();
    file[68] = 7;
    Assert.Throws<InvalidDataException>(() => Hnm4Container.ReadPackets(Hnm4Container.FromBytes(file)).ToArray());
    file[0] ^= 1;
    Assert.That(Hnm4Container.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void SoundFormatFieldDoesNotInventAudioOrChannels() {
    var file = _File();
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 2);
    var container = Hnm4Container.FromBytes(file);
    Assert.That(Hnm4Container.Streams(container)[1].SampleRate, Is.EqualTo(22050));
    file[81] = (byte)'P';
    file[82] = (byte)'L';
    container = Hnm4Container.FromBytes(file);
    var streams = Hnm4Container.Streams(container);
    Assert.That(streams, Has.Count.EqualTo(1));
    Assert.That(VideoIO.Mux<Hnm4Writer>(streams, Hnm4Container.ReadPackets(container)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void IndexedPacketCopyRetainsOpaqueTailAndRefusesChangedContent() {
    var body = _File();
    var indexed = body.Concat(new byte[] { 8, 0, 0, 0, (byte)'T', (byte)'A', (byte)'B', 0 }).ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(indexed.AsSpan(12), (uint)indexed.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(indexed.AsSpan(20), (uint)body.Length);
    var container = Hnm4Container.FromBytes(indexed);
    var streams = Hnm4Container.Streams(container);
    var packets = Hnm4Container.ReadPackets(container).ToArray();
    Assert.That(VideoIO.Mux<Hnm4Writer>(streams, packets), Is.EqualTo(indexed));

    var changed = packets[0].Data.ToArray();
    changed[^1] ^= 1;
    packets[0] = packets[0] with { Data = changed };
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<Hnm4Writer>(streams, packets));
  }

  [Test]
  [Category("Unit")]
  public void MissingTailIndexDoesNotHideCompletePackets() {
    var file = _File();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)file.Length + 8);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), (uint)file.Length);
    using var packets = Hnm4Container.ReadPackets(Hnm4Container.FromBytes(file[..^1])).GetEnumerator();
    for (var i = 0; i < 3; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void UnknownChunkIsRefusedAndIvIsPreserved() {
    var file = _File();
    file[104] = (byte)'V';
    Assert.That(Hnm4Container.ReadPackets(Hnm4Container.FromBytes(file)).Last().Data.Span[5], Is.EqualTo((byte)'V'));
    file[104] = (byte)'X';
    Assert.Throws<NotSupportedException>(() => Hnm4Container.ReadPackets(Hnm4Container.FromBytes(file)).ToArray());
  }
}
