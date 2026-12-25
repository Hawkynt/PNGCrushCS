using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Lxf;
using Hawkynt.FileFormats.Video.Tests.Formats;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lxf;

[TestFixture]
public sealed class LxfContainerTests {

  private static byte[] _Header(int version, int type, Action<byte[]> fill) {
    var size = version == 1 ? 72 : 60;
    var header = new byte[size];
    "LEITCH\0\0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)version);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)size);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)type);
    fill(header);
    var sum = 0u;
    for (var i = 0; i < size; i += 4)
      sum += BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(i));
    // The vendor places the checksum after the type-specific fields: byte 64 in version 1, 56 in version 0.
    var checksumAt = version == 1 ? 64 : 56;
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(checksumAt), 0u - sum);
    return header;
  }

  /// <summary>
  /// A version-0 clip built by hand from the vendor's layout: segment packet with a PAL time code type and two
  /// audio tracks, one MPEG-2 video packet with 4 bytes of metadata and 2 of VBI before its 6 coded bytes, and
  /// one audio packet of two planar 16-bit tracks of 3 samples at field 2.
  /// </summary>
  internal static byte[] VersionZeroClip() {
    var output = new List<byte>();
    output.AddRange(_Header(0, 2, h => {
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(32), 0);
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(36), 120);
    }));
    var segment = new byte[120];
    BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(32), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(40), 2);
    segment[60] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(116), 2 << 2);
    output.AddRange(segment);

    output.AddRange(_Header(0, 0, h => {
      BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(28), 2);
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(32), 2 | 1u << 22);
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(36), 6);
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(44), 2);
    }));
    output.AddRange([0xAA, 0xBB]);
    output.AddRange([1, 2, 3, 4, 5, 6]);

    output.AddRange(_Header(0, 1, h => {
      BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(24), 2);
      BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(28), 2);
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(40), 16 << 6 | 16);
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(44), 3);
      BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(48), 6);
    }));
    output.AddRange([10, 11, 12, 13, 14, 15, 20, 21, 22, 23, 24, 25]);
    return [.. output];
  }

  [Test]
  [Category("Unit")]
  public void VersionZeroHeadersAreReadAtTheirOwnSize() {
    var file = VersionZeroClip();
    var container = LxfContainer.FromBytes(file);
    var streams = LxfContainer.Streams(container);
    var packets = LxfContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Lxf));
      Assert.That(container.Version, Is.EqualTo(0));
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("mpeg2video"));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(streams[1].CodecId, Is.EqualTo("pcm_s16le_planar"));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(packets.Length, Is.EqualTo(2));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }), "metadata and VBI are not part of the frame");
      Assert.That(packets[0].IsKeyFrame, Is.True, "picture type 1 is an open-GOP I picture");
      Assert.That(packets[1].Data.Length, Is.EqualTo(12));
      Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(1920), "field 2 of 50 per second");
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAbsurdAndForeignInputIsRefused() {
    var file = VersionZeroClip();
    var absurd = VersionZeroClip();
    BinaryPrimitives.WriteUInt32LittleEndian(absurd.AsSpan(180 + 36), 0x7FFF_FFF0);
    var huge = VersionZeroClip();
    BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(12), 0x1000);
    var full = LxfContainer.ReadPackets(LxfContainer.FromBytes(file)).Count();
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => LxfContainer.FromBytes("LEITHC\0\0abcdefgh"u8.ToArray()));
      // A packet the end of the file cuts short is dropped, as FFmpeg drops it, whatever size it claims.
      Assert.That(LxfContainer.ReadPackets(LxfContainer.FromBytes(file[..^3])).Count(), Is.LessThan(full));
      Assert.That(LxfContainer.ReadPackets(LxfContainer.FromBytes(absurd)).Count(), Is.LessThan(full));
      Assert.Throws<InvalidDataException>(() => LxfContainer.FromBytes(huge));
      Assert.Throws<InvalidDataException>(() => LxfContainer.FromBytes(file[..20]));
    });
  }

  private static (IReadOnlyList<MediaStreamInfo> Streams, List<CodedPacket> Packets, byte[] Interleaved) _Clip(int frames) {
    var (video, encoded) = StreamingOracle.Clip("MPG2", frames);
    var samples = 48000 * frames / 25 + 7;
    var interleaved = new byte[samples * 4];
    for (var i = 0; i < interleaved.Length; ++i)
      interleaved[i] = (byte)(i * 13 + (i >> 8));
    var streams = new List<MediaStreamInfo> {
      video,
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), CodecId = "pcm_s16le", SampleRate = 48000, Channels = 2, BitsPerSample = 16, TimeBase = new(1, 48000) },
    };
    var packets = new List<CodedPacket>(encoded);
    for (var at = 0; at < interleaved.Length; at += 4000)
      packets.Add(new(1, interleaved.AsMemory(at, Math.Min(4000, interleaved.Length - at)), at / 4, at / 4, IsKeyFrame: true));
    return (streams, packets, interleaved);
  }

  [Test]
  [Category("Unit")]
  public void WriterOutputCarriesEveryFrameAndEverySampleWithValidChecksums() {
    var (streams, packets, interleaved) = _Clip(20);
    var file = VideoIO.Mux<LxfWriter>(streams, packets);
    var container = LxfContainer.FromBytes(file);
    var read = LxfContainer.ReadPackets(container).ToArray();
    var frames = read.Where(static p => p.StreamIndex == 0).ToArray();
    var expected = packets.Where(static p => p.StreamIndex == 0).ToArray();
    var audio = read.Where(static p => p.StreamIndex == 1).ToArray();
    var restored = new List<byte>();
    foreach (var packet in audio) {
      var plane = packet.Data.Length / 2;
      for (var s = 0; s < plane / 2; ++s) {
        restored.AddRange(packet.Data.Slice(s * 2, 2).ToArray());
        restored.AddRange(packet.Data.Slice(plane + s * 2, 2).ToArray());
      }
    }

    Assert.Multiple(() => {
      Assert.That(LxfContainer.Streams(container)[1].CodecId, Is.EqualTo("pcm_s16le_planar"));
      Assert.That(container.DeclaredFrameCount, Is.EqualTo(expected.Length));
      Assert.That(frames.Select(static p => p.Data.ToArray()), Is.EqualTo(expected.Select(static p => p.Data.ToArray())));
      Assert.That(frames[0].IsKeyFrame, Is.True);
      Assert.That(audio.Take(audio.Length - 1).All(static p => p.Data.Length == 1920 * 4), Is.True);
      Assert.That(restored.ToArray(), Is.EqualTo(interleaved));
      foreach (var at in _Idents(file)) {
        var sum = 0u;
        var size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 12));
        for (var i = 0; i < size; i += 4)
          sum += BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + i));
        Assert.That(sum, Is.Zero, $"checksum of the header at byte {at}");
      }
    });
  }

  private static IEnumerable<int> _Idents(byte[] file) {
    var at = 0;
    while (at < file.Length) {
      var header = LxfContainer.ReadHeader(file, at);
      yield return at;
      at = header.PayloadOffset + header.PayloadLength;
    }
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesWhatLxfCannotCarry() {
    var (streams, _, _) = _Clip(2);
    var fast = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"), CodecId = "mpeg2video", FrameRate = new(50, 1) };
    var resampled = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), CodecId = "pcm_s16le", SampleRate = 44100, Channels = 2, BitsPerSample = 16 };
    var h264 = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avc1"), FrameRate = new(25, 1) };
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => LxfWriter.Create([fast], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => LxfWriter.Create([streams[0], resampled], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => LxfWriter.Create([h264], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => LxfWriter.Create([streams[1], streams[0]], VideoMetadata.Empty));
    });
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegDemuxesTheWriterOutputToTheSamePackets() {
    StreamingOracle.Require("lxf");
    var (streams, packets, _) = _Clip(40);
    var file = VideoIO.Mux<LxfWriter>(streams, packets);
    var temp = Directory.CreateTempSubdirectory("lxf-oracle-");
    try {
      var path = Path.Combine(temp.FullName, "clip.lxf");
      File.WriteAllBytes(path, file);
      var (exit, diagnostics) = StreamingOracle.TryFFmpeg(temp.FullName, "-i clip.lxf -f null -");
      Assert.That(exit, Is.Zero, diagnostics);
      Assert.That(diagnostics, Does.Not.Contain("checksum"), diagnostics);
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Size, p.Key)).ToArray();
      var ours = LxfContainer.ReadPackets(LxfContainer.FromBytes(file)).Select(static p => (p.StreamIndex, p.Data.Length, p.IsKeyFrame)).ToArray();
      Assert.That(theirs, Is.EqualTo(ours));
      var theirVideo = StreamingOracle.Packets(path).Where(static p => p.Stream == 0).Select(static p => p.Dts).ToArray();
      Assert.That(theirVideo, Is.EqualTo(Enumerable.Range(0, theirVideo.Length).Select(static i => (long?)i).ToArray()));
      var (decoded, output) = FFmpegOracle.TryDecodeFirstFrame(path, 64, 48);
      Assert.That(decoded, Is.True, output);
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>
  /// Real LXF files (FFmpeg ticket #656's <c>cut.lxf</c>; not redistributable, so not committed): every packet as
  /// FFmpeg's demuxer states it, and the packet copy through this writer demuxing to the same packets again.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void RealFilesDemuxLikeFFmpegAndSurviveAPacketCopy() {
    var root = Environment.GetEnvironmentVariable("LXF_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set LXF_SAMPLES to a folder of real .lxf files.");

    StreamingOracle.Require("lxf");
    var files = Directory.GetFiles(root!, "*.lxf");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var container = LxfContainer.FromBytes(File.ReadAllBytes(path));
      var packets = LxfContainer.ReadPackets(container).ToArray();
      var ours = packets.Select(static p => (p.StreamIndex, p.Data.Length, p.IsKeyFrame)).ToArray();
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Size, p.Key)).ToArray();
      Assert.That(ours, Is.EqualTo(theirs), path);
      Assert.That(packets.Where(static p => p.StreamIndex == 1).Select(static p => p.PresentationTimestamp),
        Is.EqualTo(StreamingOracle.Packets(path).Where(static p => p.Stream == 1).Select(static p => p.Pts)), path);

      var copy = VideoIO.Mux<LxfWriter>(LxfContainer.Streams(container), packets);
      var again = LxfContainer.ReadPackets(LxfContainer.FromBytes(copy)).ToArray();
      Assert.That(again.Where(static p => p.StreamIndex == 0).Select(static p => p.Data.ToArray()),
        Is.EqualTo(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.Data.ToArray())), path);
      Assert.That(again.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).Count(),
        Is.EqualTo(packets.Where(static p => p.StreamIndex == 1).Sum(static p => p.Data.Length)), path);
      var temp = Directory.CreateTempSubdirectory("lxf-copy-");
      try {
        var copyPath = Path.Combine(temp.FullName, "copy.lxf");
        File.WriteAllBytes(copyPath, copy);
        Assert.That(StreamingOracle.Packets(copyPath).Select(static p => (p.Stream, p.Size, p.Key)),
          Is.EqualTo(again.Select(static p => (p.StreamIndex, p.Data.Length, p.IsKeyFrame))), path);
      } finally {
        temp.Delete(true);
      }
    }
  }
}
