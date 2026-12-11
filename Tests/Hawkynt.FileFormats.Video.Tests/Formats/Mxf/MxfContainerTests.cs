using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Mxf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mxf;

[TestFixture]
public sealed class MxfContainerTests {

  private const int _SAMPLE_RATE = 48000;

  private static RawImage _Pattern(int w, int h, int seed) {
    var rgb = new byte[w * h * 3];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var o = (y * w + x) * 3;
        rgb[o] = (byte)((x * 5 + seed * 41) & 0xFF);
        rgb[o + 1] = (byte)((y * 9 + seed * 23) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) * 3 + seed * 17) & 0xFF);
      }

    return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  /// <summary>Encodes <paramref name="frames"/> pictures with the registered encoder for <paramref name="tag"/>.</summary>
  internal static (MediaStreamInfo Stream, List<CodedPacket> Packets) Encode(string tag, int width, int height, int frames) {
    var entry = VideoFormatRegistry.AllEncoders.First(e => e.Codec == CodecTag.FromCharacters(tag));
    var encoder = entry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters(tag),
      Width = width,
      Height = height,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i)
      if (encoder.TryEncode(_Pattern(width, height, i), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    return (encoder.DescribeStream(), packets);
  }

  private static MediaStreamInfo _Pcm(int index, int channels = 2, int bits = 16) => new() {
    Index = index,
    Kind = MediaStreamKind.Audio,
    Codec = CodecTag.FromCharacters("sowt"),
    TimeBase = new Rational(1, _SAMPLE_RATE),
    SampleRate = _SAMPLE_RATE,
    Channels = channels,
    BitsPerSample = bits,
  };

  private static byte[] _Tone(int samples, int channels, int bits) {
    var bytes = new byte[samples * channels * bits / 8];
    for (var i = 0; i < bytes.Length; ++i)
      bytes[i] = (byte)(i * 7 + (i >> 5));
    return bytes;
  }

  private static byte[] _Mpeg2WithSound(out List<CodedPacket> video, out byte[] sound, int frames = 6) {
    var (stream, packets) = Encode("MPG2", 64, 48, frames);
    video = packets;
    sound = _Tone(frames * 1920, 2, 16);
    var all = new List<CodedPacket>(packets) { new(1, sound, 0, 0, sound.Length / 4, true) };
    return VideoIO.Mux<MxfWriter>([stream, _Pcm(1)], all);
  }

  // ============================================================================================
  // Unit
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void Mpeg2AndPcm_RoundTripPacketsAndDetect() {
    var mxf = _Mpeg2WithSound(out var video, out var sound);

    Assert.That(MxfContainer.MatchesSignature(mxf), Is.True);
    Assert.That(VideoFormatRegistry.Detect(mxf), Is.EqualTo(VideoFormat.Mxf));

    var container = MxfContainer.FromBytes(mxf);
    var streams = MxfContainer.Streams(container);
    var packets = MxfContainer.ReadPackets(container).ToList();
    var audio = packets.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray();

    Assert.Multiple(() => {
      Assert.That(container.OperationalPattern, Is.EqualTo("OP1a"));
      Assert.That(container.IsClosedAndComplete, Is.True);
      Assert.That(container.HasRandomIndexPack, Is.True);
      Assert.That(container.StartTimecode, Is.EqualTo("00:00:00:00"));
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("MPG2")));
      Assert.That(streams[0].Width, Is.EqualTo(64));
      Assert.That(streams[0].Height, Is.EqualTo(48));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(_SAMPLE_RATE));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(16));
      Assert.That(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.Data.ToArray()),
        Is.EqualTo(video.Select(static p => p.Data.ToArray())));
      Assert.That(packets.Count(static p => p.StreamIndex == 1), Is.EqualTo(video.Count));
      Assert.That(packets.First(static p => p.StreamIndex == 1).Data.Length, Is.EqualTo(1920 * 4));
      Assert.That(audio, Is.EqualTo(sound));
      Assert.That(packets.Where(static p => p.StreamIndex == 1).Select(static p => p.PresentationTimestamp),
        Is.EqualTo(Enumerable.Range(0, video.Count).Select(static i => (long?)(i * 1920))));
    });

    Assert.That(VideoFormatRegistry.DecodeFrames(mxf).Count(), Is.EqualTo(video.Count));
  }

  [Test]
  [Category("Unit")]
  public void Remux_DemuxMuxDemux_YieldsIdenticalPackets() {
    var first = MxfContainer.FromBytes(_Mpeg2WithSound(out _, out _));
    var streams = MxfContainer.Streams(first);
    var packets = MxfContainer.ReadPackets(first).ToList();

    var second = MxfContainer.FromBytes(VideoIO.Mux<MxfWriter>(streams, packets));
    var again = MxfContainer.ReadPackets(second).ToList();

    Assert.That(again.Select(static p => (p.StreamIndex, Convert.ToHexString(p.Data.Span), p.PresentationTimestamp, p.DecodeTimestamp, p.IsKeyFrame)),
      Is.EqualTo(packets.Select(static p => (p.StreamIndex, Convert.ToHexString(p.Data.Span), p.PresentationTimestamp, p.DecodeTimestamp, p.IsKeyFrame))));
    Assert.That(MxfContainer.Streams(second).Select(static s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels)),
      Is.EqualTo(streams.Select(static s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels))));
  }

  [TestCase("dvsd", 720, 576)]
  [TestCase("AVdn", 1280, 720)]
  [TestCase("apcn", 64, 48)]
  [TestCase("UYVY", 64, 48)]
  [TestCase("v210", 96, 48)]
  [Category("Unit")]
  public void IntraCodecs_RoundTripAndDecode(string tag, int width, int height) {
    var (stream, packets) = Encode(tag, width, height, 3);
    var mxf = VideoIO.Mux<MxfWriter>([stream], packets);
    var container = MxfContainer.FromBytes(mxf);

    Assert.Multiple(() => {
      Assert.That(MxfContainer.Streams(container)[0].Width, Is.EqualTo(width));
      Assert.That(MxfContainer.Streams(container)[0].Height, Is.EqualTo(height));
      Assert.That(MxfContainer.ReadPackets(container).Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
      Assert.That(MxfContainer.ReadPackets(container).All(static p => p.IsKeyFrame), Is.True);
    });
    Assert.That(VideoFormatRegistry.DecodeFrames(mxf).Count(), Is.EqualTo(3));
  }

  [Test]
  [Category("Unit")]
  public void RunIn_OfSixteenBytes_IsSkipped() {
    var mxf = _Mpeg2WithSound(out var video, out _);
    var withRunIn = new byte[mxf.Length + 0x10];
    for (var i = 0; i < 0x10; ++i)
      withRunIn[i] = (byte)(0xA0 + i);
    mxf.CopyTo(withRunIn, 0x10);

    Assert.That(VideoFormatRegistry.Detect(withRunIn), Is.EqualTo(VideoFormat.Mxf));
    var container = MxfContainer.FromBytes(withRunIn);
    Assert.That(container.RunInLength, Is.EqualTo(0x10));
    Assert.That(MxfContainer.ReadPackets(container, 0).Select(static p => p.Data.ToArray()), Is.EqualTo(video.Select(static p => p.Data.ToArray())));
    Assert.That(MxfContainer.Seek(container, 0, 2), Is.Not.Null);
  }

  [Test]
  [Category("Unit")]
  public void GrowingFile_WithoutFooterAndCutInsideAFrame_ListsEssence() {
    var mxf = _Mpeg2WithSound(out var video, out _);
    var complete = MxfContainer.FromBytes(mxf);
    var footer = complete.Partitions.ToList().FindIndex(static p => p.Kind == "footer");
    Assert.That(footer, Is.EqualTo(2));

    // Cut a few bytes into the last picture element: the footer, the index and the last frame are gone.
    var lastVideo = MxfContainer.ReadPackets(complete, 0).Last();
    var cutAt = _IndexOf(mxf, lastVideo.Data.ToArray()) + 10;
    var growing = mxf[..cutAt];

    var container = MxfContainer.FromBytes(growing);
    Assert.Multiple(() => {
      Assert.That(container.IsTruncated, Is.True);
      Assert.That(container.IsClosedAndComplete, Is.False);
      Assert.That(MxfContainer.Streams(container), Has.Count.EqualTo(2));
      Assert.That(MxfContainer.ReadPackets(container, 0).Count(), Is.EqualTo(video.Count - 1));
    });
  }

  [Test]
  [Category("Unit")]
  public void EncryptedTriplet_IsRefusedByName() {
    var mxf = _Mpeg2WithSound(out var video, out _);
    var first = video[0].Data.ToArray();
    var at = _IndexOf(mxf, first) - 20; // key + four-byte BER length
    var sourceKey = mxf.AsSpan(at, 16).ToArray();

    // SMPTE ST 429-6 triplet: context id, plaintext offset, source key, source length, encrypted value.
    var value = new List<byte>();
    void Field(byte[] bytes) {
      value.Add(0x83);
      value.Add((byte)(bytes.Length >> 16));
      value.Add((byte)(bytes.Length >> 8));
      value.Add((byte)bytes.Length);
      value.AddRange(bytes);
    }
    Field(new byte[16]);
    Field(new byte[8]);
    Field(sourceKey);
    Field(BitConverter.GetBytes((long)first.Length).Reverse().ToArray());
    Field(first);

    byte[] key = [0x06, 0x0E, 0x2B, 0x34, 0x02, 0x04, 0x01, 0x07, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x7E, 0x01, 0x00];
    var triplet = key.Concat(new byte[] { 0x83, (byte)(value.Count >> 16), (byte)(value.Count >> 8), (byte)value.Count }).Concat(value).ToArray();
    var encrypted = mxf[..at].Concat(triplet).Concat(mxf[(at + 20 + first.Length)..]).ToArray();

    var container = MxfContainer.FromBytes(encrypted);
    Assert.That(MxfContainer.Streams(container), Has.Count.EqualTo(2));
    Assert.That(() => MxfContainer.ReadPackets(container).ToList(),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("encrypted essence"));
  }

  [Test]
  [Category("Unit")]
  public void UnreferencedEssence_IsCarriedNotDropped() {
    var mxf = _Mpeg2WithSound(out var video, out _);
    var first = video[0].Data.ToArray();
    var at = _IndexOf(mxf, first) - 20;
    var copy = (byte[])mxf.Clone();
    copy[at + 15] = 0x7F; // element number no track declares

    var container = MxfContainer.FromBytes(copy);
    var streams = MxfContainer.Streams(container);
    Assert.That(streams, Has.Count.EqualTo(3));
    Assert.That(streams[2].Name, Is.EqualTo("unreferenced essence"));
    Assert.That(MxfContainer.ReadPackets(container, 2).Single().Data.ToArray(), Is.EqualTo(first));
  }

  [Test]
  [Category("Unit")]
  public void IndexSeek_LandsOnTheKeyFrame() {
    var mxf = _Mpeg2WithSound(out var video, out _, frames: 8);
    var container = MxfContainer.FromBytes(mxf);
    for (var n = 0; n < video.Count; ++n) {
      var point = MxfContainer.Seek(container, 0, n);
      Assert.That(point, Is.Not.Null, $"edit unit {n}");
      var fromKey = MxfContainer.ReadPacketsFrom(container, 0, n).ToList();
      Assert.That(fromKey[0].IsKeyFrame, Is.True);
      Assert.That(fromKey[(int)(point!.Value.StoredEditUnit - point.Value.KeyFrameStoredEditUnit)].Data.ToArray(),
        Is.EqualTo(video[(int)point.Value.StoredEditUnit].Data.ToArray()));
    }
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusals_AreNamed() {
    var (stream, _) = Encode("MPG2", 64, 48, 1);
    Assert.Multiple(() => {
      Assert.That(() => MxfWriter.Create([_Pcm(0)], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>().With.Message.Contains("one video stream"));
      Assert.That(() => MxfWriter.Create([new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avc1"), FrameRate = new(25, 1) }], VideoMetadata.Empty),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("AVC"));
      Assert.That(() => MxfWriter.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("twos"), BitsPerSample = 16, Channels = 2, SampleRate = 48000 }], VideoMetadata.Empty),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("little-endian PCM"));
    });
  }

  [Test]
  [Category("Unit")]
  public void GarbageAndZeroes_AreRejected() {
    Assert.That(MxfContainer.MatchesSignature(new byte[256]), Is.Null);
    Assert.That(() => MxfContainer.FromBytes(new byte[256]), Throws.TypeOf<InvalidDataException>());
    var mxf = _Mpeg2WithSound(out _, out _);
    Assert.That(() => MxfContainer.FromBytes(mxf[..40]), Throws.TypeOf<InvalidDataException>());
  }

  private static int _IndexOf(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle);

  // ============================================================================================
  // Conformance: files FFmpeg muxed, read here, compared with ffprobe
  // ============================================================================================

  private static string _Tool(string name) {
    var dir = Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!;
    var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? name + ".exe" : name);
    return File.Exists(exe) ? exe : name;
  }

  private static string _Run(string exe, params string[] args) => _RunCapturing(exe, args).Output;

  private static (string Output, string Log) _RunCapturing(string exe, params string[] args) {
    var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in args)
      psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var stderrTask = p.StandardError.ReadToEndAsync();
    var stdout = p.StandardOutput.ReadToEnd();
    p.WaitForExit(120_000);
    var stderr = stderrTask.Result;
    Assert.That(p.ExitCode, Is.EqualTo(0), $"{exe} {string.Join(' ', args)} failed: {stderr}");
    return (stdout, stderr);
  }

  private static string _FFmpeg(DirectoryInfo dir, string name, params string[] args) {
    var path = Path.Combine(dir.FullName, name);
    _Run(FFmpegOracle.ExecutablePath!, ["-hide_banner", "-loglevel", "error", "-y", .. args, path]);
    return path;
  }

  private sealed record ProbePacket(int Stream, long? Pts, long? Dts, int Size, bool Key, string Md5);

  /// <summary>
  /// ffprobe's packets, and whether libavformat threw away the demuxer's video DTS: when the codec
  /// header admits reordering (MPEG-2 without low_delay) but the index states none, its generic
  /// "invalid dts/pts combination" path re-derives DTS from the decoder delay. That is not MXF.
  /// </summary>
  private static (List<ProbePacket> Packets, bool DtsRederived) _ProbePacketsAndLog(string path) {
    var (output, log) = _RunCapturing(_Tool("ffprobe"), "-v", "debug", "-show_packets", "-show_data_hash", "md5",
      "-show_entries", "packet=stream_index,pts,dts,size,flags,data_hash", "-of", "compact=p=0", path);
    long? Number(string s) => s == "N/A" ? null : long.Parse(s, CultureInfo.InvariantCulture);
    var packets = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => {
      var f = line.Trim().Split('|').Select(static kv => kv.Split('=', 2)).ToDictionary(static kv => kv[0], static kv => kv[1]);
      return new ProbePacket(int.Parse(f["stream_index"], CultureInfo.InvariantCulture), Number(f["pts"]), Number(f["dts"]),
        int.Parse(f["size"], CultureInfo.InvariantCulture), f["flags"].StartsWith('K'), f["data_hash"]["MD5:".Length..].ToLowerInvariant());
    }).ToList();
    return (packets, log.Contains("invalid dts/pts combination", StringComparison.Ordinal));
  }

  private static List<ProbePacket> _ProbePackets(string path) => _ProbePacketsAndLog(path).Packets;

  private static List<Dictionary<string, string>> _ProbeStreams(string path) {
    var output = _Run(_Tool("ffprobe"), "-v", "error", "-show_streams",
      "-show_entries", "stream=codec_type,width,height,r_frame_rate,sample_rate,channels", "-of", "compact=p=0", path);
    return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
      .Select(static line => line.Trim().Split('|').Select(static kv => kv.Split('=', 2)).Where(static kv => kv.Length == 2)
        .ToDictionary(static kv => kv[0], static kv => kv[1]))
      .ToList();
  }

  private static string _Md5(ReadOnlySpan<byte> data) => Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();

  /// <summary>Our packets agree with ffprobe's packet for packet: size, bytes, timestamps, key flags.</summary>
  private static void _AssertPacketsMatch(string path) {
    var (expected, dtsRederived) = _ProbePacketsAndLog(path);
    var container = MxfContainer.FromFile(new(path));
    var actual = MxfContainer.ReadPackets(container).ToList();
    var streams = MxfContainer.Streams(container);

    Assert.That(actual, Has.Count.EqualTo(expected.Count), "packet count");
    for (var i = 0; i < expected.Count; ++i) {
      var (e, a) = (expected[i], actual[i]);
      var kind = streams[a.StreamIndex].Kind;
      Assert.Multiple(() => {
        Assert.That(a.StreamIndex, Is.EqualTo(e.Stream), $"packet {i} stream");
        Assert.That(a.Data.Length, Is.EqualTo(e.Size), $"packet {i} size");
        Assert.That(_Md5(a.Data.Span), Is.EqualTo(e.Md5), $"packet {i} bytes");
        Assert.That(a.PresentationTimestamp, Is.EqualTo(e.Pts), $"packet {i} pts");
        if (kind == MediaStreamKind.Audio || (!dtsRederived && (e.Dts != e.Pts || a.DecodeTimestamp != null)))
          Assert.That(a.DecodeTimestamp, Is.EqualTo(e.Dts), $"packet {i} dts");
        Assert.That(a.IsKeyFrame, Is.EqualTo(e.Key), $"packet {i} key flag");
      });
    }
  }

  private static void _AssertStreamsMatch(string path) {
    var expected = _ProbeStreams(path);
    var streams = MxfContainer.Streams(MxfContainer.FromFile(new(path)));
    Assert.That(streams, Has.Count.EqualTo(expected.Count));
    for (var i = 0; i < streams.Count; ++i) {
      var (e, s) = (expected[i], streams[i]);
      if (e["codec_type"] == "video") {
        Assert.That(s.Kind, Is.EqualTo(MediaStreamKind.Video));
        Assert.That(s.Width, Is.EqualTo(int.Parse(e["width"], CultureInfo.InvariantCulture)), "width");
        Assert.That(s.Height, Is.EqualTo(int.Parse(e["height"], CultureInfo.InvariantCulture)), "height");
        Assert.That($"{s.FrameRate.Numerator}/{s.FrameRate.Denominator}", Is.EqualTo(e["r_frame_rate"]), "frame rate");
      } else {
        Assert.That(s.Kind, Is.EqualTo(MediaStreamKind.Audio));
        Assert.That(s.SampleRate, Is.EqualTo(int.Parse(e["sample_rate"], CultureInfo.InvariantCulture)), "sample rate");
        Assert.That(s.Channels, Is.EqualTo(int.Parse(e["channels"], CultureInfo.InvariantCulture)), "channels");
      }
    }
  }

  private static DirectoryInfo _Scratch() => Directory.CreateTempSubdirectory("mxf-oracle");

  private static void _Clean(DirectoryInfo dir) {
    try { dir.Delete(recursive: true); } catch { /* best effort */ }
  }

  private static readonly string[] _Lavfi = ["-f", "lavfi", "-i", "testsrc=size=320x240:rate=25", "-f", "lavfi", "-i", "sine=r=48000"];

  [TestCase("op1a-mpeg2-longgop", new[] { "-t", "1", "-c:v", "mpeg2video", "-g", "12", "-bf", "2", "-c:a", "pcm_s16le", "-f", "mxf" })]
  [TestCase("op1a-mpeg2-24bit", new[] { "-t", "0.5", "-c:v", "mpeg2video", "-g", "6", "-bf", "1", "-c:a", "pcm_s24le", "-f", "mxf" })]
  [TestCase("op1a-dnxhd", new[] { "-t", "0.2", "-s", "1280x720", "-c:v", "dnxhd", "-b:v", "90M", "-pix_fmt", "yuv422p", "-an", "-f", "mxf" })]
  [TestCase("op1a-prores", new[] { "-t", "0.2", "-c:v", "prores_ks", "-profile:v", "3", "-c:a", "pcm_s16le", "-f", "mxf" })]
  [TestCase("opatom-video", new[] { "-t", "0.6", "-map", "0:v", "-c:v", "mpeg2video", "-g", "6", "-bf", "2", "-f", "mxf_opatom" })]
  [TestCase("opatom-audio", new[] { "-t", "0.4", "-map", "1:a", "-c:a", "pcm_s16le", "-mxf_audio_edit_rate", "25", "-f", "mxf_opatom" })]
  [Category("Conformance")]
  public void FFmpegMuxedFile_StreamsAndPacketsMatchFfprobe(string name, string[] args) {
    FFmpegOracle.RequireAvailable();
    var dir = _Scratch();
    try {
      var path = _FFmpeg(dir, name + ".mxf", [.. _Lavfi, .. args]);
      _AssertStreamsMatch(path);
      _AssertPacketsMatch(path);
    } finally {
      _Clean(dir);
    }
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegMuxedDv_StreamsAndPacketsMatchFfprobe() {
    FFmpegOracle.RequireAvailable();
    var dir = _Scratch();
    try {
      var path = _FFmpeg(dir, "dv.mxf", "-f", "lavfi", "-i", "testsrc=size=720x576:rate=25", "-t", "0.2", "-pix_fmt", "yuv420p", "-c:v", "dvvideo", "-f", "mxf");
      _AssertStreamsMatch(path);
      _AssertPacketsMatch(path);
      Assert.That(VideoFormatRegistry.DecodeFrames(File.ReadAllBytes(path)).Count(), Is.EqualTo(5));
    } finally {
      _Clean(dir);
    }
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegMuxedD10_StreamsAndPacketsMatchFfprobe() {
    FFmpegOracle.RequireAvailable();
    var dir = _Scratch();
    try {
      var path = _FFmpeg(dir, "d10.mxf",
        "-f", "lavfi", "-i", "testsrc=size=720x608:rate=25", "-f", "lavfi", "-i", "sine=r=48000", "-t", "0.2",
        "-pix_fmt", "yuv422p", "-c:v", "mpeg2video", "-g", "1", "-intra_vlc", "1", "-non_linear_quant", "1", "-q", "2",
        "-qmin", "1", "-qmax", "12", "-dc", "10", "-ps", "1", "-flags", "+ildct+low_delay", "-minrate", "50000k",
        "-maxrate", "50000k", "-b:v", "50000k", "-bufsize", "2000000", "-rc_init_occupancy", "2000000",
        "-rc_buf_aggressivity", "0.25", "-c:a", "pcm_s16le", "-ar", "48000", "-f", "mxf_d10");
      var container = MxfContainer.FromFile(new(path));
      Assert.That(MxfContainer.Streams(container)[0].Codec, Is.EqualTo(CodecTag.FromCharacters("MPG2")));
      _AssertStreamsMatch(path);
      _AssertPacketsMatch(path);
    } finally {
      _Clean(dir);
    }
  }

  [Test]
  [Category("Conformance")]
  public void FrameWrappedMpeg2_ElementaryStreamEqualsFFmpegStreamCopy() {
    FFmpegOracle.RequireAvailable();
    var dir = _Scratch();
    try {
      var path = _FFmpeg(dir, "es.mxf", [.. _Lavfi, "-t", "1", "-c:v", "mpeg2video", "-g", "12", "-bf", "2", "-c:a", "pcm_s16le", "-f", "mxf"]);
      var copied = _FFmpeg(dir, "es.m2v", "-i", path, "-map", "0:v", "-c", "copy", "-f", "mpeg2video");
      var ours = MxfContainer.ReadPackets(MxfContainer.FromFile(new(path)), 0).SelectMany(static p => p.Data.ToArray()).ToArray();
      Assert.That(_Md5(ours), Is.EqualTo(_Md5(File.ReadAllBytes(copied))));
    } finally {
      _Clean(dir);
    }
  }

  [Test]
  [Category("Conformance")]
  public void IndexSeekOnLongGop_FindsThePacketFfprobeShowsAtThatPts() {
    FFmpegOracle.RequireAvailable();
    var dir = _Scratch();
    try {
      var path = _FFmpeg(dir, "seek.mxf", [.. _Lavfi, "-t", "2", "-c:v", "mpeg2video", "-g", "12", "-bf", "2", "-an", "-f", "mxf"]);
      var probe = _ProbePackets(path).Where(static p => p.Stream == 0).ToList();
      var container = MxfContainer.FromFile(new(path));
      foreach (var n in new long[] { 0, 5, 13, 26, 37, 49 }) {
        var point = MxfContainer.Seek(container, 0, n);
        Assert.That(point, Is.Not.Null, $"edit unit {n}");
        var packets = MxfContainer.ReadPacketsFrom(container, 0, n).ToList();
        var target = packets[(int)(point!.Value.StoredEditUnit - point.Value.KeyFrameStoredEditUnit)];
        var expected = probe.Single(p => p.Pts == n);
        Assert.Multiple(() => {
          Assert.That(_Md5(target.Data.Span), Is.EqualTo(expected.Md5), $"edit unit {n}");
          Assert.That(target.PresentationTimestamp, Is.EqualTo(n));
          Assert.That(packets[0].IsKeyFrame, Is.True);
          Assert.That(probe[(int)point.Value.KeyFrameStoredEditUnit].Key, Is.True);
          Assert.That(point.Value.KeyFrameStoredEditUnit, Is.LessThanOrEqualTo(point.Value.StoredEditUnit));
        });
      }
    } finally {
      _Clean(dir);
    }
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegMuxedFile_RemuxedHere_KeepsEveryPacket() {
    FFmpegOracle.RequireAvailable();
    var dir = _Scratch();
    try {
      var path = _FFmpeg(dir, "remux.mxf", [.. _Lavfi, "-t", "1", "-c:v", "mpeg2video", "-g", "12", "-bf", "2", "-c:a", "pcm_s16le", "-f", "mxf"]);
      var first = MxfContainer.FromFile(new(path));
      var packets = MxfContainer.ReadPackets(first).ToList();
      var ours = Path.Combine(dir.FullName, "ours.mxf");
      File.WriteAllBytes(ours, VideoIO.Mux<MxfWriter>(MxfContainer.Streams(first), packets));

      // Our reader and ffprobe both see the original packets in our file.
      var again = MxfContainer.ReadPackets(MxfContainer.FromFile(new(ours))).ToList();
      Assert.That(again.Select(static p => (p.StreamIndex, _Md5(p.Data.Span), p.PresentationTimestamp, p.DecodeTimestamp)),
        Is.EqualTo(packets.Select(static p => (p.StreamIndex, _Md5(p.Data.Span), p.PresentationTimestamp, p.DecodeTimestamp))));
      _AssertPacketsMatch(ours);
    } finally {
      _Clean(dir);
    }
  }

  [TestCase("MPG2", 64, 48)]
  [TestCase("dvsd", 720, 576)]
  [TestCase("AVdn", 1280, 720)]
  [TestCase("apcn", 64, 48)]
  [TestCase("UYVY", 64, 48)]
  [TestCase("v210", 96, 48)]
  [Category("Conformance")]
  public void FFmpegDecodesOurMxf(string tag, int width, int height) {
    FFmpegOracle.RequireAvailable();
    var dir = _Scratch();
    try {
      var (stream, packets) = Encode(tag, width, height, 3);
      var sound = _Tone(3 * 1920, 2, 16);
      var mxf = VideoIO.Mux<MxfWriter>([stream, _Pcm(1)], [.. packets, new(1, sound, 0, 0, null, true)]);
      var path = Path.Combine(dir.FullName, "ours.mxf");
      File.WriteAllBytes(path, mxf);

      var (ok, detail, pictures) = FFmpegOracle.TryDecodePictures(path, width, height, 3);
      Assert.That(ok, Is.True, detail);
      Assert.That(pictures.Length, Is.EqualTo(width * height * 3 * 3));
      _AssertStreamsMatch(path);
      _AssertPacketsMatch(path);
    } finally {
      _Clean(dir);
    }
  }
}
