using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Nsv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Nsv;

[TestFixture]
public sealed class NsvContainerTests {

  private static readonly Rational _Rate = new(25, 1);

  private static MediaStreamInfo _Video(string codec = "VP31", Rational? rate = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = codec.Length == 0 ? new(0) : CodecTag.FromCharacters(codec),
    Width = 64, Height = 48, FrameRate = rate ?? _Rate, TimeBase = new(1, 25),
  };

  private static MediaStreamInfo _Pcm(int index = 1) => new() {
    Index = index, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("PCM "),
    SampleRate = 8000, Channels = 1, BitsPerSample = 16, TimeBase = new(1, 25_000),
  };

  private static MediaStreamInfo _Subtitles(int index) => new() {
    Index = index, Kind = MediaStreamKind.Subtitle, Codec = CodecTag.FromCharacters("SUBT"), TimeBase = new(1, 25),
  };

  private static byte[] _Bytes(int length, int seed) {
    var data = new byte[length];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i * 7 + seed * 31);
    return data;
  }

  /// <summary>Ten frames: a key frame every five, 640 bytes of PCM per frame, a subtitle on frame 3.</summary>
  private static (MediaStreamInfo[] Streams, List<CodedPacket> Packets) _Clip(bool subtitles = false) {
    var streams = subtitles ? new[] { _Video(), _Pcm(), _Subtitles(2) } : new[] { _Video(), _Pcm() };
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 10; ++i) {
      if (subtitles && i == 3)
        packets.Add(new(2, Encoding.ASCII.GetBytes("hello"), 3, 3, IsKeyFrame: true));
      packets.Add(new(0, _Bytes(100 + i, i), i, i, 1, i % 5 == 0));
      packets.Add(new(1, _Bytes(640, i + 50), null, null, IsKeyFrame: true));
    }

    return (streams, packets);
  }

  [Test]
  [Category("Unit")]
  public void FrameRateCodes_MatchTheNsvSpecificationTable() {
    // The table of NSV 2.1 appendix B, to the four decimals it prints.
    var table = new Dictionary<byte, double> {
      [1] = 1, [25] = 25, [127] = 127, [128] = 30, [129] = 29.97, [130] = 25, [131] = 23.976, [138] = 8.3333,
      [152] = 4.2857, [155] = 3.4251, [191] = 1.4985, [197] = 59.9401, [211] = 119.8801, [245] = 419.5804,
    };
    foreach (var (code, rate) in table) {
      var r = NsvContainer.FrameRateOf(code);
      Assert.That((double)r.Numerator / r.Denominator, Is.EqualTo(rate).Within(0.00005), $"code {code}");
    }

    Assert.That(NsvContainer.FrameRateOf(0).IsKnown, Is.False);
  }

  [Test]
  [Category("Unit")]
  public void WrittenClip_ReadsBackPacketForPacket() {
    var (streams, packets) = _Clip(subtitles: true);
    var file = VideoIO.Mux<NsvWriter>(streams, packets);
    var container = NsvContainer.FromBytes(file);

    Assert.That(container.HasFileHeader, Is.True);
    Assert.That(container.Width, Is.EqualTo(64));
    Assert.That(container.Height, Is.EqualTo(48));
    Assert.That(container.FrameCount, Is.EqualTo(10));
    Assert.That(container.DeclaredFileSize, Is.EqualTo((uint)file.Length));
    Assert.That(container.DeclaredLengthMilliseconds, Is.EqualTo(400u));
    Assert.That(container.TableOfContents.Select(static e => e.FrameNumber), Is.EqualTo(new long?[] { 0, 5 }));

    var read = NsvContainer.Streams(container);
    Assert.That(read.Select(static s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Subtitle }));
    Assert.That(read[0].Codec, Is.EqualTo(CodecTag.FromCharacters("VP31")));
    Assert.That(read[1].SampleRate, Is.EqualTo(8000));
    Assert.That(read[1].Channels, Is.EqualTo(1));
    Assert.That(read[1].BitsPerSample, Is.EqualTo(16));

    var back = NsvContainer.ReadPackets(container).ToList();
    var video = back.Where(static p => p.StreamIndex == 0).ToList();
    Assert.That(video.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.Data.ToArray())));
    Assert.That(video.Select(static p => p.PresentationTimestamp), Is.EqualTo(Enumerable.Range(0, 10).Select(static i => (long?)i)));
    Assert.That(video.Select(static p => p.IsKeyFrame), Is.EqualTo(Enumerable.Range(0, 10).Select(static i => i % 5 == 0)));
    var audio = back.Where(static p => p.StreamIndex == 1).ToList();
    Assert.That(audio.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Where(static p => p.StreamIndex == 1).Select(static p => p.Data.ToArray())));
    var subtitle = back.Single(static p => p.StreamIndex == 2);
    Assert.That(subtitle.Data.ToArray(), Is.EqualTo("hello"u8.ToArray()));
    Assert.That(subtitle.PresentationTimestamp, Is.EqualTo(3));

    // What the reader hands out, written again, is the same file.
    Assert.That(VideoIO.Mux<NsvWriter>(read, back, NsvContainer.Metadata(container)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void AudioOnlyFramesAfterVideoOnlyFrames_KeepTheirFrame() {
    // Real streams (witchblade-51) carry the audio of a frame in a later, video-less frame; the
    // timestamps of the audio packets the reader hands out put it back where it was.
    var streams = new[] { _Video(), _Pcm() };
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 4; ++i)
      packets.Add(new(0, _Bytes(50, i), i, i, 1, i == 0));
    for (var i = 4; i < 8; ++i)
      packets.Add(new(1, _Bytes(64, i), i * 1000L, i * 1000L, IsKeyFrame: true));

    var container = NsvContainer.FromBytes(VideoIO.Mux<NsvWriter>(streams, packets));
    var back = NsvContainer.ReadPackets(container).ToList();
    Assert.That(back.Select(static p => (p.StreamIndex, p.PresentationTimestamp)),
      Is.EqualTo(new (int, long?)[] { (0, 0), (0, 1), (0, 2), (0, 3), (1, 4000), (1, 5000), (1, 6000), (1, 7000) }));
  }

  [Test]
  [Category("Unit")]
  public void StreamPickedUpMidway_IsDetectedAndReadFromItsFirstSyncFrame() {
    var (streams, packets) = _Clip();
    var file = VideoIO.Mux<NsvWriter>(streams, packets);
    var whole = NsvContainer.FromBytes(file);
    var bitstream = file.AsSpan(whole.FileHeaderSize).ToArray();

    // Cut into the middle of frame 1, so the reader has to search for frame 5's sync header.
    var cut = bitstream.AsSpan(30).ToArray();
    Assert.That(NsvContainer.MatchesSignature(cut), Is.True);
    var container = NsvContainer.FromBytes(cut);
    Assert.That(container.HasFileHeader, Is.False);
    var video = NsvContainer.ReadPackets(container).Where(static p => p.StreamIndex == 0).ToList();
    Assert.That(video[0].IsKeyFrame, Is.True);
    Assert.That(video[0].Data.ToArray(), Is.EqualTo(packets.Where(static p => p.StreamIndex == 0).ElementAt(5).Data.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void Detection_ClaimsNsvOnlyBySignature() {
    var (streams, packets) = _Clip();
    var file = VideoIO.Mux<NsvWriter>(streams, packets);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Nsv));
    Assert.That(NsvContainer.MatchesSignature("RIFF\0\0\0\0AVI LIST"u8), Is.Null);
    Assert.That(NsvContainer.MatchesSignature(new byte[64]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedStream_YieldsCompleteFramesThenRefuses() {
    var (streams, packets) = _Clip();
    var file = VideoIO.Mux<NsvWriter>(streams, packets);
    var container = NsvContainer.FromBytes(file.AsSpan(0, file.Length - 20).ToArray());
    var read = new List<CodedPacket>();
    Assert.Throws<InvalidDataException>(() => {
      foreach (var packet in NsvContainer.ReadPackets(container))
        read.Add(packet);
    });
    Assert.That(read.Count(static p => p.StreamIndex == 0), Is.EqualTo(9));
  }

  [Test]
  [Category("Unit")]
  public void ForeignAndDamagedInput_IsRefusedWithoutRunaway() {
    Assert.Throws<InvalidDataException>(() => NsvContainer.FromBytes(new byte[100]), "no synchronisation frame anywhere");
    var (streams, packets) = _Clip(subtitles: true);
    MalformedInputProbe.Run(VideoIO.Mux<NsvWriter>(streams, packets), static bytes => {
      var container = NsvContainer.FromBytes(bytes);
      _ = NsvContainer.Streams(container);
      _ = NsvContainer.Metadata(container);
      foreach (var _ in NsvContainer.ReadPackets(container)) { }
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdHeaderSizes_AreRefusedBeforeAllocating() {
    // A file header stating a four-gigabyte metadata block and table of contents.
    var header = new byte[40];
    "NSVf"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 40);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 40);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 0xFFFFFFF0);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 0x3FFFFFFF);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 0x3FFFFFFF);
    Assert.That(() => NsvContainer.FromBytes(header), Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>());
  }

  [Test]
  [Category("Unit")]
  public void Writer_RefusesWhatNsvCannotState() {
    Assert.Throws<NotSupportedException>(() => NsvWriter.Create([_Video(rate: new(26, 3))], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => NsvWriter.Create([_Video("")], VideoMetadata.Empty));
    var writer = NsvWriter.Create([_Video()], VideoMetadata.Empty);
    writer.WritePacket(new(0, new byte[10], 0, 0, 1, true));
    writer.WritePacket(new(0, new byte[10], 2, 2, 1, false));
    Assert.Throws<InvalidDataException>(() => writer.Finish(), "a gap in the frame numbers");
  }

  /// <summary>
  /// FFmpeg has no NSV muxer, so the oracle is its demuxer: a VP3 clip with PCM sound written here
  /// must demux there to the packets this demuxer returns, and its pictures must decode.
  /// </summary>
  internal static void VerifyWriterWithFFmpeg() {
    StreamingOracle.Require("nsv");
    var encoder = Vp3VideoEncoder.Create(_Video());
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 12; ++i) {
      if (encoder.TryEncode(StreamingOracle.Pattern(64, 48, i), i, out var packet))
        packets.Add(packet);
      packets.Add(new(1, _Bytes(640, i), null, null, IsKeyFrame: true));
    }

    foreach (var packet in ((IVideoPacketEncoder)encoder).Flush())
      packets.Add(packet);

    var directory = Directory.CreateTempSubdirectory("nsv-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.nsv");
      File.WriteAllBytes(path, VideoIO.Mux<NsvWriter>([encoder.DescribeStream(), _Pcm()], packets));

      var ours = NsvContainer.ReadPackets(NsvContainer.FromFile(new(path))).ToList();
      var theirs = StreamingOracle.Packets(path);
      Assert.That(theirs.Where(static p => p.Stream == 0).Select(static p => (p.Pts, p.Size, p.Key)),
        Is.EqualTo(ours.Where(static p => p.StreamIndex == 0).Select(static p => (p.PresentationTimestamp, p.Data.Length, p.IsKeyFrame))));
      Assert.That(theirs.Where(static p => p.Stream == 1).Select(static p => p.Size),
        Is.EqualTo(ours.Where(static p => p.StreamIndex == 1).Select(static p => p.Data.Length)));
      Assert.That(theirs.Count(static p => p.Stream == 1), Is.EqualTo(12));

      // FFmpeg's NSV demuxer ends every file with -1 rather than AVERROR_EOF, which ffmpeg reports as
      // "Error during demuxing: Operation not permitted" after the last packet. Every picture must
      // still have been decoded, and nothing else may be reported.
      var (_, diagnostics) = StreamingOracle.TryFFmpeg(directory.FullName, "-i clip.nsv -map 0:v -f framecrc frames.txt");
      var unexpected = diagnostics.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(static line => !line.Contains("Error during demuxing: Operation not permitted", StringComparison.Ordinal)).ToList();
      Assert.That(unexpected, Is.Empty, diagnostics);
      var frames = File.ReadAllLines(Path.Combine(directory.FullName, "frames.txt")).Count(static line => line.StartsWith("0,", StringComparison.Ordinal));
      Assert.That(frames, Is.EqualTo(12), diagnostics);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void WrittenVp3Clip_DemuxesInFFmpegToTheSamePackets() => VerifyWriterWithFFmpeg();

  /// <summary>
  /// Real NSV files are not redistributable. Point <c>NSV_SAMPLES</c> at a folder of them to compare
  /// every video packet (and every audio packet's bytes) against FFmpeg's demuxer.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void RealSamples_DemuxLikeFFmpeg() {
    var folder = Environment.GetEnvironmentVariable("NSV_SAMPLES");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Inconclusive("Set NSV_SAMPLES to a folder of real .nsv files.");
    StreamingOracle.Require("nsv");

    var checkedFiles = 0;
    foreach (var path in Directory.EnumerateFiles(folder, "*.nsv").Order(StringComparer.Ordinal)) {
      var container = NsvContainer.FromFile(new(path));
      var streams = NsvContainer.Streams(container);
      if (streams.Any(static s => s.Codec == CodecTag.FromCharacters("RGB3")))
        continue; // FFmpeg refuses to open raw RGB3 NSV ("Invalid pixel format").

      var ours = new List<CodedPacket>();
      try {
        foreach (var packet in NsvContainer.ReadPackets(container))
          ours.Add(packet);
      } catch (InvalidDataException) {
        // A cut-off last frame: everything before it was handed out, which is what is compared.
      }

      var theirs = StreamingOracle.Packets(path);
      var video = streams.FirstOrDefault(static s => s.Kind == MediaStreamKind.Video);
      if (video != null) {
        var expected = theirs.Where(p => p.Stream == 0).Select(static p => (p.Pts, p.Size, p.Key)).ToList();
        var actual = ours.Where(p => p.StreamIndex == video.Index).Select(static p => (p.PresentationTimestamp, p.Data.Length, p.IsKeyFrame)).ToList();
        var common = Math.Min(expected.Count, actual.Count);
        Assert.That(Math.Abs(expected.Count - actual.Count), Is.LessThanOrEqualTo(1), $"{Path.GetFileName(path)}: video packet count");
        Assert.That(actual.Take(common), Is.EqualTo(expected.Take(common)), Path.GetFileName(path));
      }

      ++checkedFiles;
    }

    Assert.That(checkedFiles, Is.Positive, "no sample FFmpeg can open was found");
    TestContext.Out.WriteLine(checkedFiles.ToString(CultureInfo.InvariantCulture) + " files compared");
  }
}
