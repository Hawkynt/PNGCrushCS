using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Jam;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Jam;

[TestFixture]
public sealed class JamContainerTests {
  [Test]
  [Category("Unit")]
  public void GivenInterleavedChunks_WhenDemuxed_ThenOrderAndFramingSurvive() {
    var file = _File();
    var container = JamContainer.FromBytes(file);
    var stream = JamContainer.Streams(container).Single();
    var packets = JamContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Jam));
      Assert.That(stream.Width, Is.EqualTo(3));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(stream.CodecId, Is.EqualTo("jam"));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { null, 0, null, 1, 2 }));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(file.Skip(16)));
      Assert.That(JamContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoIO.Mux<JamWriter>([stream], packets), Is.EqualTo(file));
    });
    file[0] ^= 1;
    Assert.That(JamContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLastChunk_WhenWalking_ThenEarlierPacketsSurvive() {
    var file = _File()[..^1];
    using var packets = JamContainer.ReadPackets(JamContainer.FromBytes(file)).GetEnumerator();
    for (var i = 0; i < 4; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(0u)]
  [TestCase(15u)]
  [TestCase(uint.MaxValue)]
  [Category("Unit")]
  public void InvalidChunkLengthIsRejected(uint length) {
    var file = _File();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), length);
    Assert.Throws<InvalidDataException>(() => JamContainer.ReadPackets(JamContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void AdditionalStreamsAreNotSilentlyDropped() {
    var stream = JamContainer.Streams(JamContainer.FromBytes(_File())).Single();
    Assert.Throws<NotSupportedException>(() => JamWriter.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio }], new()));
  }

  [Test]
  [Category("Unit")]
  public void GivenPaletteAndThreeCodingModes_WhenDecoded_ThenRgbPicturesMatch() {
    var file = _File();
    var firstPalette = 32;
    file[firstPalette + 3] = 255;
    file[firstPalette + 7] = 255;
    file[firstPalette + 11] = 255;
    file[firstPalette + 12] = 11;
    file[firstPalette + 15] = 22;
    file[firstPalette + 18] = 33;
    var pictures = VideoFormatRegistry.DecodeFrames(file).ToArray();
    Assert.That(pictures, Has.Length.EqualTo(3));
    Assert.That(pictures[0].Image.PixelData.ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255 }));
    Assert.That(pictures[1].Image.PixelData.ToArray(), Is.EqualTo(new byte[] { 11, 0, 0, 22, 0, 0, 33, 0, 0 }));
    Assert.That(pictures[2].Image.PixelData.ToArray(), Is.EqualTo(pictures[1].Image.PixelData.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void OutOfRangeCopyIsRejected() {
    var file = _File();
    file[^1] = 0;
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.DecodeFrames(file).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void MidstreamFullPaletteAppliesToFollowingPictureOnly() {
    var file = _File();
    file[35] = 255;
    var container = JamContainer.FromBytes(file);
    var packets = JamContainer.ReadPackets(container).ToList();
    var nextPalette = packets[0].Data.ToArray();
    nextPalette[19] = 0;
    nextPalette[20] = 255;
    var nextPicture = packets[1] with { PresentationTimestamp = 1, DecodeTimestamp = 1 };
    var decoder = VideoFormatRegistry.CreateDecoder(JamContainer.Streams(container).Single());
    Assert.That(decoder.TryDecode(packets[0], out _), Is.False);
    Assert.That(decoder.TryDecode(packets[1], out var first), Is.True);
    Assert.That(decoder.TryDecode(new CodedPacket(0, nextPalette), out _), Is.False);
    Assert.That(decoder.TryDecode(nextPicture, out var second), Is.True);
    Assert.That(first.PixelData.Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(second.PixelData.Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void IntraCopyUsesTheAlreadyDecodedPicture() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("JAM "),
      Width = 37, Height = 1,
    };
    // 32 literals in the first flag group, then two literals and a three-byte
    // copy from position zero (distance 34, token low bits 2047).
    byte[] coded = [255, 255, 255, 255, .. Enumerable.Range(1, 32).Select(i => (byte)i),
      3, 0, 0, 0, 33, 34, 255, 7];
    var data = new byte[16 + coded.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)data.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 37);
    coded.CopyTo(data, 16);
    var palette = new byte[784];
    BinaryPrimitives.WriteUInt32LittleEndian(palette, 2);
    BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan(8), 784);
    BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan(12), 768);
    for (var i = 0; i < 256; ++i)
      palette[16 + i * 3] = (byte)i;
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder.TryDecode(new CodedPacket(0, palette), out _), Is.False);
    Assert.That(decoder.TryDecode(new CodedPacket(0, data), out var frame), Is.True);
    Assert.That(frame.PixelData.Where((_, i) => i % 3 == 0),
      Is.EqualTo(Enumerable.Range(1, 34).Select(i => (byte)i).Concat(new byte[] { 1, 2, 3 })));
  }

  internal static byte[] _File() {
    using var file = new MemoryStream();
    file.Write("JAM\0"u8);
    using var writer = new BinaryWriter(file);
    writer.Write(3u);
    writer.Write(1u);
    writer.Write(3u);
    _Chunk(2, 2, 768, new byte[768]);
    _Chunk(0, 2, 3, [1, 2, 3]);
    _Chunk(3, 2, 1, [9]);
    _Chunk(0, 1, 3, [7, 0, 0, 0, 4, 5, 6]);
    _Chunk(0, 0, 3, [0, 0, 0, 0, 0, 4]);
    return file.ToArray();

    void _Chunk(uint type, uint method, uint expanded, byte[] payload) {
      writer.Write(type);
      writer.Write(method);
      writer.Write((uint)(16 + payload.Length));
      writer.Write(expanded);
      writer.Write(payload);
    }
  }
}
