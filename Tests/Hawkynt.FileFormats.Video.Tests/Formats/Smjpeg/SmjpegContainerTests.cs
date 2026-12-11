using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Smjpeg;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Smjpeg;

[TestFixture]
public sealed class SmjpegContainerTests {

  private static RawImage _Pattern(int w, int h, int seed) {
    var rgb = new byte[w * h * 3];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var o = (y * w + x) * 3;
        rgb[o] = (byte)((x * 7 + seed * 37) & 0xFF);
        rgb[o + 1] = (byte)((y * 11 + seed * 29) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) * 5 + seed * 17) & 0xFF);
      }

    return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void SmjpegMjpegClip_RoundTripsMetadataPacketsAndFrames() {
    var frames = new[] { _Pattern(32, 24, 0), _Pattern(32, 24, 1), _Pattern(32, 24, 2) };
    var encoder = MotionJpegVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("MJPG"),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    var meta = new VideoMetadata { TextEntries = [new("comment", "loki-test")] };
    var smj = VideoIO.Mux<SmjpegWriter>([encoder.DescribeStream()], packets, meta);

    Assert.That(SmjpegContainer.MatchesSignature(smj), Is.True);
    Assert.That(VideoFormatRegistry.Detect(smj), Is.EqualTo(VideoFormat.Smjpeg));

    var container = SmjpegContainer.FromBytes(smj);
    var streams = SmjpegContainer.Streams(container);
    var demuxed = SmjpegContainer.ReadPackets(container).ToList();
    var outMeta = SmjpegContainer.Metadata(container);

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("MJPG")));
      Assert.That(streams[0].Width, Is.EqualTo(32));
      Assert.That(streams[0].Height, Is.EqualTo(24));
      Assert.That(demuxed, Has.Count.EqualTo(3));
      Assert.That(demuxed.Select(static p => p.PresentationTimestamp).ToArray(), Is.EqualTo(new long?[] { 0, 40, 80 }));
      Assert.That(outMeta.TextEntries.Any(static e => e.Keyword == "comment" && e.Text == "loki-test"), Is.True);
    });

    var remuxed = VideoIO.Mux<SmjpegWriter>(streams, demuxed, outMeta);
    Assert.That(remuxed, Is.EqualTo(smj));

    var decoded = VideoFormatRegistry.DecodeFrames(smj).ToList();
    Assert.That(decoded, Has.Count.EqualTo(3));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedAndTruncatedSmjpeg_AreRejected() {
    Assert.That(SmjpegContainer.MatchesSignature(new byte[64]), Is.Null);
    Assert.That(() => SmjpegContainer.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegSmjpeg_DemuxesOurOutputAndWeDemuxFFmpegsOutput() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("smjpeg-oracle");
    try {
      // 1. FFmpeg-muxed SMJPEG -> demuxed & decoded by us.
      var ffPath = Path.Combine(dir.FullName, "ff.smj");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=32x24:rate=25:duration=0.12",
        "-c:v", "mjpeg", "-f", "smjpeg", ffPath);

      var ffBytes = File.ReadAllBytes(ffPath);
      Assert.That(VideoFormatRegistry.Detect(ffBytes), Is.EqualTo(VideoFormat.Smjpeg));
      var decoded = VideoFormatRegistry.DecodeFrames(ffBytes).ToList();
      Assert.That(decoded, Has.Count.EqualTo(3));

      // 2. Our muxed SMJPEG -> decoded cleanly by FFmpeg.
      var container = SmjpegContainer.FromBytes(ffBytes);
      var remuxed = VideoIO.Mux<SmjpegWriter>(SmjpegContainer.Streams(container), SmjpegContainer.ReadPackets(container));
      var ourPath = Path.Combine(dir.FullName, "ours.smj");
      File.WriteAllBytes(ourPath, remuxed);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(ourPath, 32, 24, 3);
      Assert.That(ok, Is.True, detail);
      Assert.That(ffRgb.Length, Is.EqualTo(32 * 24 * 3 * 3));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }

  private static void _Run(string exe, params string[] args) {
    var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var stderr = p.StandardError.ReadToEnd();
    p.WaitForExit(30_000);
    Assert.That(p.ExitCode, Is.EqualTo(0), $"{exe} failed: {stderr}");
  }
}
