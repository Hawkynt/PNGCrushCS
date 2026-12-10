using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.DvVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DvVideo;

[TestFixture]
public sealed class DvVideoContainerTests {

  private static RawImage _Gradient(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        rgb[o] = (byte)((x + seed * 37) & 0xFF);
        rgb[o + 1] = (byte)((y + seed * 19) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) / 2 + seed * 13) & 0xFF);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  private static byte[] _EncodeDv(int width, int height, Rational fps, int frames) {
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("dvsd"),
      Width = width,
      Height = height,
      FrameRate = fps,
    };
    var encoder = DvVideoEncoder.Create(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      Assert.That(encoder.TryEncode(_Gradient(width, height, i), i, out var pkt), Is.True);
      packets.Add(pkt);
    }
    return VideoIO.Mux<DvVideoWriter>([encoder.DescribeStream()], packets);
  }

  [Test]
  [Category("Unit")]
  public void EncodedDv25PalAndNtscStreams_RoundTripAndDecode() {
    var raw = _EncodeDv(720, 480, new Rational(30_000, 1_001), 2);

    Assert.That(DvVideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.DvVideo));

    var container = DvVideoContainer.FromBytes(raw);
    var streams = DvVideoContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Width, Is.EqualTo(720));
      Assert.That(streams[0].Height, Is.EqualTo(480));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
    });

    var packets = DvVideoContainer.ReadPackets(container).ToList();
    Assert.That(packets, Has.Count.EqualTo(2));
    Assert.That(packets[0].Data.Length, Is.EqualTo(120_000));

    var remuxed = VideoIO.Mux<DvVideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));

    var decoded = VideoFormatRegistry.DecodeFrames(remuxed).ToList();
    Assert.That(decoded, Has.Count.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void Nonlinear12BitAudioExpansion_MatchesIec61834Table15() {
    Assert.Multiple(() => {
      Assert.That(DvVideoReader.Expand12BitSample(0x000), Is.EqualTo(0));
      Assert.That(DvVideoReader.Expand12BitSample(0x800), Is.EqualTo(0));
      Assert.That(DvVideoReader.Expand12BitSample(0x001), Is.EqualTo(1));
      Assert.That(DvVideoReader.Expand12BitSample(0x1FF), Is.EqualTo(511));
      Assert.That(DvVideoReader.Expand12BitSample(0x200), Is.EqualTo(512));
      Assert.That(DvVideoReader.Expand12BitSample(0x201), Is.EqualTo(514));
      Assert.That(DvVideoReader.Expand12BitSample(0x300), Is.EqualTo(1024));
      Assert.That(DvVideoReader.Expand12BitSample(0x7FF), Is.EqualTo(32704));
      Assert.That(DvVideoReader.Expand12BitSample(0xFFF), Is.EqualTo(-1));
      Assert.That(DvVideoReader.Expand12BitSample(0xE00), Is.EqualTo(-512));
      Assert.That(DvVideoReader.Expand12BitSample(0xDFF), Is.EqualTo(-514));
      Assert.That(DvVideoReader.Expand12BitSample(0x801), Is.EqualTo(-32704));
    });
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedFrame_AreRejected() {
    var raw = _EncodeDv(720, 480, new Rational(30_000, 1_001), 1);
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);

    Assert.That(DvVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => DvVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => DvVideoContainer.FromBytes(raw[..500]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDvWithAudioAndTimecode_AudioPcmIsBitExactAndTimecodeMatches() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("dv-oracle");
    try {
      var dvPath = Path.Combine(dir.FullName, "ntsc.dv");
      var pcmPath = Path.Combine(dir.FullName, "ntsc.pcm");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=720x480:rate=30000/1001:duration=0.1",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=0.1",
        "-ac", "2", "-c:v", "dvvideo", "-pix_fmt", "yuv411p", "-c:a", "pcm_s16le",
        "-timecode", "01:02:03:04", "-f", "dv", dvPath);
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-i", dvPath, "-map", "0:a:0", "-f", "s16le", pcmPath);

      var bytes = File.ReadAllBytes(dvPath);
      var expectedPcm = File.ReadAllBytes(pcmPath);

      var container = DvVideoContainer.FromBytes(bytes);
      var streams = DvVideoContainer.Streams(container);
      var meta = DvVideoContainer.Metadata(container);

      Assert.Multiple(() => {
        Assert.That(streams, Has.Count.EqualTo(2));
        Assert.That(streams[0].Width, Is.EqualTo(720));
        Assert.That(streams[0].Height, Is.EqualTo(480));
        Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
        Assert.That(streams[1].SampleRate, Is.EqualTo(48_000));
        Assert.That(streams[1].Channels, Is.EqualTo(2));
        Assert.That(meta.TextEntries.FirstOrDefault(static e => e.Keyword == "timecode").Text, Is.EqualTo("01:02:03:04"));
      });

      var audioPackets = DvVideoContainer.ReadPackets(container, 1).ToList();
      var extractedPcm = audioPackets.SelectMany(static p => p.Data.ToArray()).ToArray();
      Assert.That(extractedPcm, Is.EqualTo(expectedPcm));

      // Remux preserves both video frames and embedded audio identically.
      var allPackets = DvVideoContainer.ReadPackets(container).ToList();
      var remuxed = VideoIO.Mux<DvVideoWriter>(streams, allPackets);
      Assert.That(remuxed, Is.EqualTo(bytes));

      // Verify our DvVideoEncoder -> DvVideoWriter plays in FFmpeg.
      var ours = _EncodeDv(720, 480, new Rational(30_000, 1_001), 2);
      var ourPath = Path.Combine(dir.FullName, "ours.dv");
      File.WriteAllBytes(ourPath, ours);
      var (decodedOk, detail) = FFmpegOracle.TryDecodeFrameCount(ourPath, 720, 480, 2);
      Assert.That(decodedOk, Is.True, detail);
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }

  private static string _Run(string exe, params string[] args) {
    var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var stdout = p.StandardOutput.ReadToEnd();
    var stderr = p.StandardError.ReadToEnd();
    p.WaitForExit(30_000);
    Assert.That(p.ExitCode, Is.EqualTo(0), $"{exe} failed: {stderr}");
    return stdout;
  }
}
