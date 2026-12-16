using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Smush;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Smush;

[TestFixture]
public sealed class SmushContainerTests {

  private static byte[] _Chunk(string tag, byte[] payload) {
    var result = new byte[8 + payload.Length];
    Encoding.ASCII.GetBytes(tag).CopyTo(result, 0);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)payload.Length);
    payload.CopyTo(result, 8);
    return result;
  }

  private static byte[] _San() {
    var header = new byte[774];
    header[0] = 1;
    header[2] = 2;
    header[6] = 0x12;
    header[7] = 0x34;
    header[8] = 0x56;
    return _Chunk("ANIM", [
      .._Chunk("AHDR", header),
      .._Chunk("FRME", _Chunk("NPAL", new byte[768])),
      .._Chunk("FRME", [.._Chunk("FOBJ", new byte[14]), .._Chunk("IACT", new byte[4])]),
    ]);
  }

  private static byte[] _Snm() {
    var header = new byte[14];
    header[0] = 1;
    header[2] = 1;
    header[8] = 32;
    header[10] = 16;
    var audio = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(audio, 22050);
    audio[4] = 2;
    var wave = new byte[14];
    wave[3] = 20;
    return _Chunk("SANM", [
      .._Chunk("SHDR", header),
      .._Chunk("FLHD", _Chunk("Wave", audio)),
      .._Chunk("FRME", [.._Chunk("Wave", wave), .._Chunk("Bl16", new byte[560])]),
    ]);
  }

  [Test]
  [Category("Unit")]
  public void SanKeepsWholeFrameAndInitialPalette() {
    var file = _San();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Smush));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("SANM")));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.CodecPrivateData.Span[..6].ToArray(), Is.EqualTo(new byte[] { 1, 0, 0x56, 0x34, 0x12, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo((byte[])[.._Chunk("FOBJ", new byte[14]), .._Chunk("IACT", new byte[4])]));
    });
  }

  [Test]
  [Category("Unit")]
  public void SnmDemuxesInterleavedWaveAndBl16() {
    var file = _Snm();
    var streams = VideoFormatRegistry.ReadStreams(file);
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Width, Is.EqualTo(32));
      Assert.That(streams[0].Height, Is.EqualTo(16));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0 }));
      Assert.That(packets[0].Duration, Is.EqualTo(20));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].Data.Length, Is.EqualTo(560));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void PacketCopyPreservesOriginalContainer(bool snm) {
    var file = snm ? _Snm() : _San();
    var output = VideoFormatRegistry.Mux(VideoFormat.Smush, VideoFormatRegistry.ReadStreams(file),
      VideoFormatRegistry.ReadPackets(file), VideoFormatRegistry.ReadMetadata(file));
    Assert.That(output, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastFrameRetainsEarlierCompleteFrame() {
    var file = _San()[..^1];
    var container = SmushContainer.FromBytes(file);
    using var packets = SmushContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void SnmPlacementIsNotPartOfFrameCountAndSurvivesPacketCopy() {
    var file = _Snm();
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20), 11);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(22), 23);
    var streams = VideoFormatRegistry.ReadStreams(file);
    Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(1));
    var output = VideoFormatRegistry.Mux(VideoFormat.Smush, streams,
      VideoFormatRegistry.ReadPackets(file), VideoFormatRegistry.ReadMetadata(file));
    Assert.That(output, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void SnmSequenceZeroIsKeyButLaterSequenceIsNot() {
    var file = _Snm();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(packets[1].IsKeyFrame, Is.True);
    var at = file.AsSpan().IndexOf("Bl16"u8);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 8 + 16), 1);
    Assert.That(VideoFormatRegistry.ReadPackets(file).Last().IsKeyFrame, Is.False);
  }

  [Test]
  [Category("Unit")]
  public void GzipWrappedMovieDemuxesAndRemuxesToCanonicalUncompressedMovie() {
    var original = _Snm();
    var wrapped = _Gzip(original);
    Assert.That(VideoFormatRegistry.Detect(wrapped), Is.EqualTo(VideoFormat.Smush));
    var output = VideoFormatRegistry.Mux(VideoFormat.Smush, VideoFormatRegistry.ReadStreams(wrapped),
      VideoFormatRegistry.ReadPackets(wrapped), VideoFormatRegistry.ReadMetadata(wrapped));
    Assert.That(output, Is.EqualTo(original));
    Assert.That(SmushContainer.MatchesSignature(_Gzip(new byte[24])), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GzipMovieWithFalseDeclaredSizeIsRejected() {
    var original = _Snm();
    BinaryPrimitives.WriteUInt32BigEndian(original.AsSpan(4), 16);
    Assert.Throws<InvalidDataException>(() => SmushContainer.FromBytes(_Gzip(original)));
  }

  private static byte[] _Gzip(byte[] bytes) {
    using var output = new MemoryStream();
    using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
      gzip.Write(bytes);
    return output.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void SanEmbeddedAudioAndGameCommandsRemainDistinguishable() {
    var header = new byte[774];
    header[0] = 1;
    header[2] = 1;
    var iact = new byte[19];
    iact[0] = 8;
    iact[2] = 46;
    iact[18] = 0x7f;
    var command = new byte[8];
    command[0] = 8;
    command[2] = 1;
    var payload = new byte[] { 1, 2, 3 };
    var movie = _Chunk("ANIM", [
      .._Chunk("AHDR", header),
      .._Chunk("FRME", [
        .._Chunk("FOBJ", new byte[15]), // real SAN files can omit odd FOBJ padding
        .._Chunk("IACT", iact),         // total position is now even
        .._Chunk("IACT", command),
        .._Chunk("PSAD", payload), 0,   // padded odd PSAD
        .._Chunk("XPAL", new byte[4]),
      ]),
    ]);
    var container = SmushContainer.FromBytes(movie);
    var chunks = SmushContainer.ReadSanFrameChunks(container).ToArray();
    Assert.That(chunks.Select(c => c.Tag.ToString()), Is.EqualTo(new[] { "FOBJ", "IACT", "IACT", "PSAD", "XPAL" }));
    var audio = chunks.Where(c => c.IsAudio).ToArray();
    Assert.Multiple(() => {
      Assert.That(audio.Length, Is.EqualTo(2));
      Assert.That(audio[0].FrameIndex, Is.Zero);
      Assert.That(audio[0].Data.ToArray(), Is.EqualTo(iact));
      Assert.That(audio[1].Data.ToArray(), Is.EqualTo(payload));
      Assert.That(VideoFormatRegistry.ReadStreams(movie).Count, Is.EqualTo(1));
      Assert.That(VideoFormatRegistry.ReadPackets(movie).Single().Data.Length, Is.GreaterThan(iact.Length + payload.Length));
    });
  }

  [Test]
  [Category("Unit")]
  public void SanSubchunkWalkRejectsTruncationWithoutChangingOpaqueDemux() {
    var header = new byte[774];
    header[0] = 1;
    header[2] = 1;
    var part = _Chunk("PSAD", new byte[2]);
    BinaryPrimitives.WriteUInt32BigEndian(part.AsSpan(4), 100);
    var container = SmushContainer.FromBytes(_Chunk("ANIM", [
      .._Chunk("AHDR", header), .._Chunk("FRME", part),
    ]));
    Assert.That(SmushContainer.ReadPackets(container).Count(), Is.EqualTo(1));
    Assert.Throws<InvalidDataException>(() => SmushContainer.ReadSanFrameChunks(container).ToArray());
  }

  [TestCase(24u, 24)]
  [TestCase(0u, 12)]
  [TestCase(71u, 12)]
  [Category("Unit")]
  public void ExtendedAhdrUsesDeclaredRateOrReferenceFallback(uint rate, int expected) {
    var header = new byte[786];
    header[0] = 2;
    header[2] = 1;
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(774), rate);
    var file = _Chunk("ANIM", [.._Chunk("AHDR", header), .._Chunk("FRME", [])]);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(expected, 1)));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, expected)));
  }

  [Test]
  [Category("Unit")]
  public void WaveExtendedDurationAndAudioSampleClockRemainIndependent() {
    var header = new byte[14];
    header[0] = 1;
    header[2] = 2;
    header[8] = 32;
    header[10] = 16;
    var audio = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(audio, 22050);
    audio[4] = 2;
    var first = new byte[14];
    BinaryPrimitives.WriteUInt32BigEndian(first, uint.MaxValue);
    BinaryPrimitives.WriteUInt32BigEndian(first.AsSpan(8), 1024);
    var second = new byte[14];
    BinaryPrimitives.WriteUInt32BigEndian(second, 512);
    var file = _Chunk("SANM", [
      .._Chunk("SHDR", header),
      .._Chunk("FLHD", _Chunk("Wave", audio)),
      .._Chunk("ANNO", "test\0"u8.ToArray()),
      .._Chunk("FRME", [.._Chunk("Wave", first), .._Chunk("Bl16", new byte[560])]),
      .._Chunk("FRME", [.._Chunk("Bl16", new byte[560]), .._Chunk("Wave", second)]),
    ]);
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 1024 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 1024, 1, 1, 512 }));
    });
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.Smush, VideoFormatRegistry.ReadStreams(file), packets,
      VideoFormatRegistry.ReadMetadata(file)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void UnknownMovieChunkIsRefusedByName() {
    var header = new byte[774];
    header[0] = 1;
    header[2] = 1;
    var file = _Chunk("ANIM", [.._Chunk("AHDR", header), .._Chunk("TEST", [])]);
    var ex = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.ReadPackets(file).ToArray());
    Assert.That(ex!.Message, Does.Contain("TEST"));
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesNonSequentialPacketTiming() {
    var file = _San();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    packets[0] = packets[0] with { PresentationTimestamp = 42 };
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Smush,
      VideoFormatRegistry.ReadStreams(file), packets));
  }

  [Test]
  [Category("Unit")]
  public void AnimAloneIsNotASmushSignature() {
    Assert.That(SmushContainer.MatchesSignature("ANIM0000FORM"u8), Is.Not.True);
  }
}
