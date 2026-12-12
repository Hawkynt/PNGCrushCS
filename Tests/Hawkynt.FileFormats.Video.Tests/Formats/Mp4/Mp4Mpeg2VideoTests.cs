using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mp4;

/// <summary>
/// MPEG-2 video in the ISO base media file: the sample entry the writer synthesises for it, the
/// packets read back through this package's own reader, and what FFmpeg and ffprobe make of the
/// result.
/// </summary>
/// <remarks>
/// 'mp4v' names MPEG-4 visual as well as MPEG-2 video, and the esds inside the sample entry is what
/// tells them apart — the objectTypeIndication byte FFmpeg's demuxer resolves the collision on,
/// measured by flipping it in a file FFmpeg wrote and watching FFmpeg decode the stream as the other
/// codec. The esds bytes asserted here are the form FFmpeg's own writer produces for MPEG-2 in MP4,
/// with the bitrates zeroed because this writer states none.
/// </remarks>
[TestFixture]
public sealed class Mp4Mpeg2VideoTests {

  private DirectoryInfo _directory = null!;

  [SetUp]
  public void SetUp() => this._directory = Directory.CreateTempSubdirectory("mp4-mpeg2");

  [TearDown]
  public void TearDown() {
    try { this._directory.Delete(recursive: true); } catch { /* best effort */ }
  }

  private string _Path(string name) => Path.Combine(this._directory.FullName, name);

  [Test]
  [Category("Unit")]
  public void TheSampleEntryIsThePlainVisualOneWithAnEsdsStatingMpeg2Video() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var mp4 = VideoFormatRegistry.Mux(VideoFormat.Mp4, [stream], packets);

    // The esds is the only one in the file, and it is the first child of the sample entry.
    var esds = ((ReadOnlySpan<byte>)mp4).IndexOf("esds"u8) - 4;
    var entry = esds - 86;

    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(entry, 4)), Is.EqualTo(86 + 36), "the entry's length: the fixed part plus the esds");
      Assert.That(mp4.AsSpan(entry + 4, 4).ToArray(), Is.EqualTo("mp4v"u8.ToArray()), "the entry's four-character code");
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(mp4.AsSpan(entry + 32, 2)), Is.EqualTo((ushort)64), "width");
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(mp4.AsSpan(entry + 34, 2)), Is.EqualTo((ushort)48), "height");
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(mp4.AsSpan(entry + 82, 2)), Is.EqualTo((ushort)12), "depth, as the encoder states it");
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(esds, 4)), Is.EqualTo(8 + 28), "the esds box length");
    });

    var expected = new byte[] {
      0x00, 0x00, 0x00, 0x00, // FullBox version and flags
      0x03, 0x16,             // ES_Descriptor, length 22
      0x00, 0x01,             // ES_ID: the track's
      0x00,                   // flags: no CRC, no URL
      0x04, 0x0e,             // DecoderConfigDescriptor, length 14
      0x61,                   // objectTypeIndication: MPEG-2 video
      0x11,                   // streamType, as FFmpeg states it for video tracks
      0x00, 0x00, 0x00, 0x00, // bufferSizeDB
      0x00, 0x00, 0x00, 0x00, // maxBitrate: none stated
      0x00, 0x00, 0x00, 0x00, // avgBitrate: none stated
      0x06, 0x01,             // SLConfigDescriptor, length 1
      0x02,                   // predefined 2
    };
    Assert.That(mp4.AsSpan(esds + 8, expected.Length).ToArray(), Is.EqualTo(expected), "the esds payload");
  }

  [Test]
  [Category("Unit")]
  public void Mpeg2Video_RoundTripsThroughMp4_PacketForPacket() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var mp4 = VideoFormatRegistry.Mux(VideoFormat.Mp4, [stream], packets);

    Assert.That(VideoFormatRegistry.Detect(mp4), Is.EqualTo(VideoFormat.Mp4));

    var streams = VideoFormatRegistry.ReadStreams(mp4);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That((streams[0].Width, streams[0].Height), Is.EqualTo((64, 48)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(packets.Count));
    });

    var demuxed = VideoFormatRegistry.ReadPackets(mp4).ToList();
    Assert.Multiple(() => {
      Assert.That(demuxed.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())), "every packet byte for byte");
      Assert.That(demuxed.Select(static p => p.IsKeyFrame), Is.EqualTo(packets.Select(static p => p.IsKeyFrame)), "the key flags");
    });

    // The demuxed stream carries the whole sample entry, so the remux passes it through verbatim
    // and the second generation is the first.
    var again = VideoFormatRegistry.Mux(VideoFormat.Mp4, streams, demuxed);
    var second = VideoFormatRegistry.ReadPackets(again).ToList();
    Assert.That(StreamingOracle.Ours(second), Is.EqualTo(StreamingOracle.Ours(demuxed)));
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegReadsOurMpeg2Mp4_WithIdenticalPackets() {
    StreamingOracle.Require();
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var path = this._Path("ours.mp4");
    File.WriteAllBytes(path, VideoFormatRegistry.Mux(VideoFormat.Mp4, [stream], packets));

    var (exit, diagnostics) = StreamingOracle.TryFFmpeg(this._directory.FullName, "-i ours.mp4 -f null -");
    Assert.That(exit, Is.Zero, diagnostics);
    Assert.That(diagnostics.Trim(), Is.Empty, "ffmpeg plays it without a word of complaint");

    // Every picture decodes.
    StreamingOracle.FFmpeg(this._directory.FullName, "-i ours.mp4 -f rawvideo -pix_fmt rgb24 pictures.raw");
    Assert.That(new FileInfo(this._Path("pictures.raw")).Length, Is.EqualTo(64L * 48 * 3 * packets.Count));

    // FFmpeg resolves the sample entry to MPEG-2 video, and reads the same packets we wrote.
    var streams = StreamingOracle.Streams(path);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo("mpeg2video"), "the sample entry's object type indication");
    });

    var ours = StreamingOracle.Ours(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(path)));
    var theirs = StreamingOracle.Packets(path);
    Assert.That(ours.Select(static p => (p.Size, p.Dts, p.Pts, p.Key)), Is.EqualTo(theirs.Select(static p => (p.Size, p.Dts, p.Pts, p.Key))));
  }
}