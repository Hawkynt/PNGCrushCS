using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mux;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mux;

[TestFixture]
public sealed class MuxContainerTests {

  [Test]
  [Category("Unit")]
  public void IndexedFramesKeepPaletteChangesAndAudioInStorageOrder() {
    var file = CreateFixture(0);
    var container = MuxContainer.FromBytes(file);
    var streams = MuxContainer.Streams(container);
    var packets = MuxContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(MuxContainer.MatchesSignature(file), Is.True);
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("mux"));
      Assert.That(streams[0].Width, Is.EqualTo(2));
      Assert.That(streams[0].Height, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.EqualTo(11025));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(packets.Select(p => p.StreamIndex == 1 ? p.ContainerPrivateData.Span[0] : p.Data.Span[0]),
        Is.EqualTo(new byte[] { 7, 0x70, 0x64, 5, 6, 0x65, 0x6F, 5, 4 }));
      Assert.That(packets[1].Data.Span[6], Is.EqualTo(10));
      Assert.That(packets[5].Data.Span[6], Is.EqualTo(20));
      Assert.That(packets[1].PresentationTimestamp, Is.Zero);
      Assert.That(packets[5].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[4].PresentationTimestamp, Is.EqualTo(3));
      Assert.That(packets[4].Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
      Assert.That(MuxContainer.ReadPackets(container, 1).Count(), Is.EqualTo(2));
    });
  }

  [TestCase(0, 1)]
  [TestCase(2, 0)]
  [Category("Unit")]
  public void IndexedSeekStartsAtNearestIndependentPaletteAndPicture(int mode, int expectedStart) {
    var container = MuxContainer.FromBytes(CreateFixture((byte)mode));
    var stream = MuxContainer.Streams(container)[0];
    var packets = MuxContainer.ReadPacketsFrom(container, 0, 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(expectedStart));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets.All(p => p.StreamIndex == 0), Is.True);
      Assert.That(MuxContainer.ReadPackets(container).Count(p => p.IsKeyFrame), Is.EqualTo(mode == 0 ? 2 : 1));
      Assert.That(MuxContainer.Seek(container, 0, 1), Is.EqualTo(expectedStart));
      Assert.That(MuxContainer.Seek(container, 0, 2), Is.Null);
    });

    var complete = VideoIO.Decode<FileFormat.Codecs.MuxVideoDecoder>(MuxContainer.ReadPackets(container, 0), stream).Last();
    var sought = VideoIO.Decode<FileFormat.Codecs.MuxVideoDecoder>(packets, stream).Last();
    Assert.Multiple(() => {
      Assert.That(sought.Image.PixelData, Is.EqualTo(complete.Image.PixelData));
      Assert.That(sought.Image.Palette, Is.EqualTo(complete.Image.Palette));
    });
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(6)]
  [TestCase(8)]
  [Category("Unit")]
  public void NativePacketCopyPreservesAllCodingBytes(int mode) {
    var file = CreateFixture((byte)mode);
    var container = MuxContainer.FromBytes(file);
    var packets = MuxContainer.ReadPackets(container).ToArray();
    Assert.That(packets[6].Data.Span[6], Is.EqualTo(mode));
    var written = VideoIO.Mux<MuxWriter>(MuxContainer.Streams(container), packets);
    Assert.That(written, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedChunkReportsErrorAfterCompletePackets() {
    var file = CreateFixture(0);
    var second = (int)(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(36)) & 0x3FFFFFFF);
    var container = MuxContainer.FromBytes(file[..(second + 7)]);
    using var packets = MuxContainer.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 4; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void InvalidSignatureAndIndexAreRejected() {
    var file = CreateFixture(0);
    file[0] ^= 1;
    Assert.That(MuxContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<NotSupportedException>(() => MuxContainer.FromBytes(file));

    file = CreateFixture(0);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), 31);
    Assert.Throws<InvalidDataException>(() => MuxContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesNonNativeStreams() {
    Assert.Throws<NotSupportedException>(() => MuxWriter.Create(
      [new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG") }],
      VideoMetadata.Empty));
  }

  internal static byte[] CreateFixture(byte mode, bool canonical = false) {
    using var output = new MemoryStream();
    var header = new byte[44];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xAA07);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 44);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), canonical ? (ushort)2 : (ushort)3);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 50000);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 11025);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), 0x8000002C);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), uint.MaxValue);
    output.Write(header);

    var palette = new byte[768];
    palette[0] = palette[3] = 10;
    _Chunk(output, 7, [1, 2, 3], canonical);
    _Chunk(output, 0x70, palette, canonical);
    // Mode zero: four literal palette indices; the first control word is all zero.
    var intra = new byte[21];
    BinaryPrimitives.WriteUInt32LittleEndian(intra.AsSpan(5), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(intra.AsSpan(9), 4);
    intra.AsSpan(17).Fill(1);
    _Chunk(output, canonical ? (byte)0x6F : (byte)0x64, intra, canonical);
    _Chunk(output, 5, [0, 0], canonical);

    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), (uint)output.Position | 0x40000000);
    _Chunk(output, 6, [4, 5], canonical);
    palette[0] = palette[3] = 20;
    _Chunk(output, canonical ? (byte)0x70 : (byte)0x65, palette, canonical);
    intra[0] = mode;
    _Chunk(output, 0x6F, intra, canonical);
    _Chunk(output, 5, [1, 0], canonical);
    _Chunk(output, 4, [], canonical);
    output.Position = 0;
    output.Write(header);
    return output.ToArray();
  }

  private static void _Chunk(Stream output, byte type, byte[] payload, bool canonical) {
    Span<byte> header = stackalloc byte[6];
    header[0] = type;
    header[1] = canonical ? (byte)0 : (byte)0x12;
    BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)payload.Length);
    output.Write(header);
    output.Write(payload);
  }
}
