using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Sga;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Sga;

[TestFixture]
public sealed class SgaContainerTests {

  private static byte[] _Chunk(byte type, int dataLength) {
    var chunk = new byte[12 + dataLength];
    chunk[0] = type;
    BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(2), (ushort)(8 + dataLength));
    if (type == 0xA1) {
      BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(8), 1024);
      chunk[10] = 1;
    } else {
      chunk[9] = 1;
      chunk[10] = 2;
      chunk[11] = 3;
    }
    chunk.AsSpan(12).Fill(0x55);
    return chunk;
  }

  [Test]
  [Category("Unit")]
  public void SectorlessVideoAndAudioPreserveCodedBytesAndClock() {
    var video = _Chunk(0xC1, 120);
    var audio = _Chunk(0xA1, 40);
    byte[] file = [..video, ..audio];
    var container = SgaContainer.FromBytes(file);
    var streams = SgaContainer.Streams(container);
    var packets = SgaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Sga));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[0].Height, Is.EqualTo(24));
      Assert.That(streams[1].SampleRate, Is.EqualTo(16276));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(video));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(audio[12..]));
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(audio[..12]));
      Assert.That(packets[1].Duration, Is.EqualTo(40));
      Assert.That(VideoIO.Mux<SgaWriter>(streams, packets), Is.EqualTo(file));
    });
    file[0] ^= 0x80;
    Assert.That(SgaContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void FreshSectorCountIsNotPartOfTheNextChunk() {
    var first = _Chunk(0xC1, 2036);
    var second = _Chunk(0xC6, 120);
    var file = new byte[4096];
    first.CopyTo(file, 0);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(2048), (ushort)second.Length);
    second.CopyTo(file, 2050);
    Assert.That(SgaContainer.ReadPackets(SgaContainer.FromBytes(file)).Select(p => p.Data.ToArray()),
      Is.EqualTo(new[] { first, second }));
  }

  [Test]
  [Category("Unit")]
  public void BlankSectorDoesNotInterruptAChunk() {
    var video = _Chunk(0xC6, 2200);
    var file = new byte[6144];
    video.AsSpan(0, 2048).CopyTo(file);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(4096), (ushort)(video.Length - 2048));
    video.AsSpan(2048).CopyTo(file.AsSpan(4098));
    Assert.That(SgaContainer.ReadPackets(SgaContainer.FromBytes(file)).Single().Data.ToArray(), Is.EqualTo(video));
  }

  [Test]
  [Category("Unit")]
  public void OddAudioPayloadIsPaddedOnMuxButPaddingIsNotASample() {
    var audio = _Chunk(0xA1, 3);
    var video = _Chunk(0xC1, 120);
    byte[] file = [..audio, 0, ..video];
    var container = SgaContainer.FromBytes(file);
    var packets = SgaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(audio[12..]));
      Assert.That(packets[0].Duration, Is.EqualTo(3));
      Assert.That(VideoIO.Mux<SgaWriter>(SgaContainer.Streams(container), packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void ClassicSectorContinuationIsNotPartOfThePacket() {
    var video = _Chunk(0xC6, 2200);
    var file = new byte[4096];
    video.AsSpan(0, 2048).CopyTo(file);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(2048), (ushort)(video.Length - 2048));
    video.AsSpan(2048).CopyTo(file.AsSpan(2050));
    var packet = SgaContainer.ReadPackets(SgaContainer.FromBytes(file)).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(video));
  }

  [Test]
  [Category("Unit")]
  public void ZeroFilledSectorContinuationIsNotMistakenForLinearPadding() {
    var video = _Chunk(0xC6, 2200);
    video.AsSpan(12).Clear();
    var file = new byte[4096];
    video.AsSpan(0, 2048).CopyTo(file);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(2048), (ushort)(video.Length - 2048));
    video.AsSpan(2048).CopyTo(file.AsSpan(2050));
    Assert.That(SgaContainer.ReadPackets(SgaContainer.FromBytes(file)).Single().Data.ToArray(), Is.EqualTo(video));
  }

  [TestCase(0xC1)]
  [TestCase(0xC6)]
  [TestCase(0xC8)]
  [TestCase(0xCA)]
  [Category("Unit")]
  public void TileCodingDoesNotChangeTheContainerPacketBoundary(int type) {
    var video = _Chunk((byte)type, 120);
    var container = SgaContainer.FromBytes(video);
    Assert.That(SgaContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(video));
  }

  [Test]
  [Category("Unit")]
  public void BranchIdentifiersDoNotCollapseStreams() {
    var first = _Chunk(0xC1, 120);
    var second = _Chunk(0xC8, 120);
    second[1] = 1;
    byte[] file = [..first, ..second, ..first];
    var container = SgaContainer.FromBytes(file);
    var streams = SgaContainer.Streams(container);
    var packets = SgaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1 }));
      Assert.That(VideoIO.Mux<SgaWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void UndocumentedMetadataIsRefusedInsteadOfDropped() {
    var video = _Chunk(0xC1, 120);
    byte[] file = [..video, 0xF2, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0];
    using var packets = SgaContainer.ReadPackets(SgaContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(Assert.Throws<NotSupportedException>(() => packets.MoveNext())!.Message, Does.Contain("SGA"));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedChunkFailsAfterCompletePrecedingPacket() {
    var video = _Chunk(0xC1, 120);
    byte[] file = [..video, .._Chunk(0xC8, 80)[..20]];
    using var packets = SgaContainer.ReadPackets(SgaContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(video));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }
}
