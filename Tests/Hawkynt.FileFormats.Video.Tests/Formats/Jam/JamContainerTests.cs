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
