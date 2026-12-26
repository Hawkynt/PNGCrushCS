using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Gxf;
using Hawkynt.FileFormats.Video.Tests.Formats;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Gxf;

[TestFixture]
public sealed class GxfContainerTests {

  /// <summary>
  /// A clip built by hand from SMPTE ST 360: a map packet with one PAL MPEG-2 track and one 16-bit
  /// audio track, one audio packet whose field information marks samples 2 to 5 valid, one I picture
  /// and an end-of-stream packet.
  /// </summary>
  internal static byte[] HandBuiltClip() {
    var output = new List<byte>();
    void Header(byte type, int length) {
      output.AddRange([0, 0, 0, 0, 1, type]);
      output.AddRange(_BigEndian((uint)length));
      output.AddRange([0, 0, 0, 0, 0xE1, 0xE2]);
    }

    // Material section: name "EXT:/PDR/default/demo" and first/last field tags.
    var material = new List<byte> { 0x40, 22 };
    material.AddRange("EXT:/PDR/default/demo"u8.ToArray());
    material.Add(0);
    material.AddRange([0x41, 4, 0, 0, 0, 0, 0x42, 4, 0, 0, 0, 2]);

    // Track section: MPEG-2 PAL (type 12) id 0 at 25 fps, two fields per frame; PCM s16 (type 10) id 1.
    var tracks = new List<byte> { 0x80 | 12, 0xC0, 0, 12, 0x50, 4, 0, 0, 0, 6, 0x52, 4, 0, 0, 0, 2 };
    tracks.AddRange([0x80 | 10, 0xC1, 0, 0]);

    var map = new List<byte> { 0xE0, 0xFF };
    map.AddRange(_BigEndian16(material.Count));
    map.AddRange(material);
    map.AddRange(_BigEndian16(tracks.Count));
    map.AddRange(tracks);
    Header(0xBC, 16 + map.Count);
    output.AddRange(map);

    // Audio: 8 samples stored, 2..5 valid (exclusive end), field 0.
    Header(0xBF, 16 + 16 + 16);
    output.AddRange([10, 1, 0, 0, 0, 0, 0, 2, 0, 5, 0, 0, 0, 0, 1, 0]);
    output.AddRange(Enumerable.Range(0, 16).Select(static i => (byte)(0x10 + i)));

    // Video: an 8-byte "picture", I frame (0x0D), field 0.
    Header(0xBF, 16 + 16 + 8);
    output.AddRange([12, 0, 0, 0, 0, 0, 0x0D, 0, 0, 8, 0, 0, 0, 0, 1, 0]);
    output.AddRange([0, 0, 1, 0, 0, 0x0F, 0xFF, 0xF8]);

    Header(0xFB, 16);
    return [.. output];
  }

  private static byte[] _BigEndian(uint value) {
    var bytes = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    return bytes;
  }

  private static byte[] _BigEndian16(int value) => [(byte)(value >> 8), (byte)value];

  [Test]
  [Category("Unit")]
  public void HandBuiltClipDeclaresItsTracksAndTrimsAudioToTheValidSamples() {
    var file = HandBuiltClip();
    var container = GxfContainer.FromBytes(file);
    var streams = GxfContainer.Streams(container);
    var packets = GxfContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Gxf));
      Assert.That(container.MaterialName, Is.EqualTo("demo"));
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("mpeg2video"));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 50)));
      Assert.That(streams[1].CodecId, Is.EqualTo("pcm_s16le"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48000));
      Assert.That(packets.Length, Is.EqualTo(2));
      Assert.That(packets[0].StreamIndex, Is.EqualTo(1));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0x14, 0x15, 0x16, 0x17, 0x18, 0x19 }));
      Assert.That(packets[1].StreamIndex, Is.EqualTo(0));
      Assert.That(packets[1].IsKeyFrame, Is.True);
      Assert.That(packets[1].DecodeTimestamp, Is.EqualTo(0));
      Assert.That(GxfContainer.Metadata(container).Title, Is.EqualTo("demo"));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndForeignInputIsRefused() {
    var file = HandBuiltClip();
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => GxfContainer.FromBytes(new byte[40]));
      Assert.Throws<NotSupportedException>(() => GxfContainer.FromBytes("#POINTS 3\n#ROWS 2\n"u8.ToArray()));
      Assert.Throws<InvalidDataException>(() => GxfContainer.FromBytes(file[..^30]), "cut inside the media preamble");
      var cut = GxfContainer.ReadPackets(GxfContainer.FromBytes(file[..^20])).Last();
      Assert.That((cut.Data.Length, cut.IsKeyFrame), Is.EqualTo((4, false)), "a media packet cut short keeps what remains, flagged as no key frame like FFmpeg's corrupt packet");
      Assert.That(VideoFormatRegistry.Detect("#GRID eXchange\n#POINTS 3\n"u8.ToArray()), Is.Not.EqualTo(VideoFormat.Gxf));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdPacketLengthIsRefusedBeforeAnythingIsRead() {
    var file = HandBuiltClip();
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(6), 0x00FF_FFF0);
    Assert.Throws<InvalidDataException>(() => GxfContainer.FromBytes(file));
    var second = HandBuiltClip();
    var media = second.AsSpan().IndexOf(new byte[] { 0, 0, 0, 0, 1, 0xBF });
    BinaryPrimitives.WriteUInt32BigEndian(second.AsSpan(media + 6), 0x7FFF_FFFF);
    Assert.Throws<InvalidDataException>(() => GxfContainer.FromBytes(second));
  }

  private static (IReadOnlyList<MediaStreamInfo> Streams, List<CodedPacket> Packets, byte[] Audio) _Clip(int frames) {
    var (video, encoded) = StreamingOracle.Clip("MPG2", frames);
    var audio = new byte[48000 * 2 * frames / 25 + 6];
    for (var i = 0; i < audio.Length; ++i)
      audio[i] = (byte)(i * 7 + (i >> 9));
    var streams = new List<MediaStreamInfo> {
      video,
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), CodecId = "pcm_s16le", SampleRate = 48000, Channels = 1, BitsPerSample = 16, TimeBase = new(1, 48000) },
    };
    var packets = new List<CodedPacket>(encoded);
    for (var at = 0; at < audio.Length; at += 3840)
      packets.Add(new(1, audio.AsMemory(at, Math.Min(3840, audio.Length - at)), at / 2, at / 2, IsKeyFrame: true));
    return (streams, packets, audio);
  }

  [Test]
  [Category("Unit")]
  public void WriterOutputDemuxesToTheSamePicturesAndSamples() {
    var (streams, packets, audio) = _Clip(30);
    var file = VideoIO.Mux<GxfWriter>(streams, packets, new() { Title = "roundtrip" });
    var container = GxfContainer.FromBytes(file);
    var read = GxfContainer.ReadPackets(container).ToArray();
    var pictures = read.Where(static p => p.StreamIndex == 0).ToArray();
    var expected = packets.Where(static p => p.StreamIndex == 0).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Gxf));
      Assert.That(container.MaterialName, Is.EqualTo("roundtrip"));
      Assert.That(GxfContainer.Streams(container).Count, Is.EqualTo(3), "video, audio and the time code track");
      Assert.That(GxfContainer.Streams(container)[2].Kind, Is.EqualTo(MediaStreamKind.Data));
      Assert.That(pictures.Length, Is.EqualTo(expected.Length));
      for (var i = 0; i < pictures.Length; ++i) {
        var original = expected[i].Data.ToArray();
        var stored = pictures[i].Data.ToArray();
        Assert.That(stored.Length, Is.EqualTo((original.Length + 3) & ~3), $"picture {i} is padded to whole words");
        Assert.That(stored[..original.Length], Is.EqualTo(original), $"picture {i}");
        Assert.That(pictures[i].DecodeTimestamp, Is.EqualTo(i * 2));
      }

      var samples = read.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray();
      Assert.That(samples, Is.EqualTo(audio));
      Assert.That(read.Count(static p => p.StreamIndex == 1), Is.EqualTo((audio.Length / 2 + 32767) / 32768));
    });
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesWhatGxfCannotCarry() {
    var (streams, _, _) = _Clip(2);
    var stereo = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), CodecId = "pcm_s16le", SampleRate = 48000, Channels = 2, BitsPerSample = 16 };
    var resampled = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), CodecId = "pcm_s16le", SampleRate = 44100, Channels = 1, BitsPerSample = 16 };
    var odd = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"), CodecId = "mpeg2video", FrameRate = new(15, 1), Width = 64, Height = 48,
    };
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => GxfWriter.Create([streams[0], stereo], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => GxfWriter.Create([streams[0], resampled], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => GxfWriter.Create([odd], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => GxfWriter.Create([streams[1] , streams[0]], VideoMetadata.Empty));
    });
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegDemuxesTheWriterOutputToTheSamePackets() {
    StreamingOracle.Require("gxf");
    var (streams, packets, _) = _Clip(60);
    var file = VideoIO.Mux<GxfWriter>(streams, packets);
    var temp = Directory.CreateTempSubdirectory("gxf-oracle-");
    try {
      var path = Path.Combine(temp.FullName, "clip.gxf");
      File.WriteAllBytes(path, file);
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Dts, p.Size)).ToArray();
      var ours = GxfContainer.ReadPackets(GxfContainer.FromBytes(file)).Select(static p => (p.StreamIndex, p.DecodeTimestamp, p.Data.Length)).ToArray();
      Assert.That(theirs, Is.EqualTo(ours));
      var (decoded, output) = FFmpegOracle.TryDecodeFirstFrame(path, 64, 48);
      Assert.That(decoded, Is.True, output);
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>
  /// Real GXF files from <c>samples.ffmpeg.org/GXF/</c> (not redistributable, so not committed): every
  /// packet as FFmpeg's demuxer states it.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void RealFilesDemuxLikeFFmpeg() {
    var root = Environment.GetEnvironmentVariable("GXF_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set GXF_SAMPLES to a folder of real .gxf files.");

    StreamingOracle.Require("gxf");
    var files = Directory.GetFiles(root!, "*.gxf").Where(static f => new FileInfo(f).Length < 100_000_000).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var container = GxfContainer.FromBytes(File.ReadAllBytes(path));
      var ours = GxfContainer.ReadPackets(container).Select(static p => (p.StreamIndex, p.DecodeTimestamp, p.Data.Length)).ToArray();
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Dts, p.Size)).ToArray();
      Assert.That(ours, Is.EqualTo(theirs), path);
    }
  }
}
