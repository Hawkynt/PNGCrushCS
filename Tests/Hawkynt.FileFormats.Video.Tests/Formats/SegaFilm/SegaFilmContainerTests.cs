using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.SegaFilm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.SegaFilm;

[TestFixture]
public sealed class SegaFilmContainerTests {

  private static RawImage _Pattern(int w, int h, int seed) {
    var rgb = new byte[w * h * 3];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var o = (y * w + x) * 3;
        rgb[o] = (byte)((x * 9 + seed * 43) & 0xFF);
        rgb[o + 1] = (byte)((y * 13 + seed * 29) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) * 7 + seed * 19) & 0xFF);
      }

    return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void SegaFilmRawAndCinepak_RoundTripAndDecodeCleanly() {
    var frames = new[] { _Pattern(32, 24, 0), _Pattern(32, 24, 1) };

    // 1. Raw RGB24 path -> bit-exact round-trip.
    var rawEnc = RawVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.None,
      Width = 32,
      Height = 24,
      BitsPerPixel = 24,
      FrameRate = new Rational(15, 1),
      TimeBase = new Rational(1, 15),
    });
    var rawPkts = frames.Select((f, i) => { Assert.That(rawEnc.TryEncode(f, i, out var p), Is.True); return p; }).ToList();
    var rawCpk = VideoIO.Mux<SegaFilmWriter>([rawEnc.DescribeStream()], rawPkts);

    Assert.That(SegaFilmContainer.MatchesSignature(rawCpk), Is.True);
    Assert.That(VideoFormatRegistry.Detect(rawCpk), Is.EqualTo(VideoFormat.SegaFilm));

    var rawDecoded = VideoFormatRegistry.DecodeFrames(rawCpk).ToList();
    Assert.That(rawDecoded, Has.Count.EqualTo(2));
    for (var i = 0; i < 2; ++i)
      Assert.That(rawDecoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"raw frame {i}");

    // 2. Cinepak path (Sega 2-byte extra header insertion on mux & stripping on demux).
    var cvidEnc = CinepakVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("cvid"),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(15, 1),
      TimeBase = new Rational(1, 15),
    });
    var cvidPkts = frames.Select((f, i) => { Assert.That(cvidEnc.TryEncode(f, i, out var p), Is.True); return p; }).ToList();
    var cvidCpk = VideoIO.Mux<SegaFilmWriter>([cvidEnc.DescribeStream()], cvidPkts);

    var container = SegaFilmContainer.FromBytes(cvidCpk);
    var demuxed = SegaFilmContainer.ReadPackets(container).ToList();
    Assert.That(VideoIO.Mux<SegaFilmWriter>(SegaFilmContainer.Streams(container), demuxed), Is.EqualTo(cvidCpk));
    Assert.That(VideoFormatRegistry.DecodeFrames(cvidCpk).ToList(), Has.Count.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedAndTruncatedSegaFilm_AreRejected() {
    Assert.That(SegaFilmContainer.MatchesSignature(new byte[64]), Is.Null);
    Assert.That(() => SegaFilmContainer.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegSegaFilm_DemuxesOurCpkAndWeDemuxFFmpegsCpk() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("segafilm-oracle");
    try {
      // 1. FFmpeg-muxed Cinepak .cpk -> demuxed & decoded by us.
      var ffPath = Path.Combine(dir.FullName, "ff.cpk");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=32x24:rate=15:duration=0.20",
        "-pix_fmt", "rgb24", "-c:v", "cinepak", "-f", "film_cpk", ffPath);

      var ffBytes = File.ReadAllBytes(ffPath);
      Assert.That(VideoFormatRegistry.Detect(ffBytes), Is.EqualTo(VideoFormat.SegaFilm));
      var ourFrames = VideoFormatRegistry.DecodeFrames(ffBytes).ToList();
      Assert.That(ourFrames, Has.Count.EqualTo(3));

      // 2. Our muxed raw RGB24 .cpk -> decoded bit-exact by FFmpeg.
      var frames = new[] { _Pattern(32, 24, 0), _Pattern(32, 24, 1), _Pattern(32, 24, 2) };
      var rawEnc = RawVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.None,
        Width = 32,
        Height = 24,
        BitsPerPixel = 24,
        FrameRate = new Rational(15, 1),
        TimeBase = new Rational(1, 15),
      });
      var rawPkts = frames.Select((f, i) => { Assert.That(rawEnc.TryEncode(f, i, out var p), Is.True); return p; }).ToList();
      var ourCpk = VideoIO.Mux<SegaFilmWriter>([rawEnc.DescribeStream()], rawPkts);
      var ourPath = Path.Combine(dir.FullName, "ours.cpk");
      File.WriteAllBytes(ourPath, ourCpk);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(ourPath, 32, 24, 3);
      Assert.That(ok, Is.True, detail);
      var fb = 32 * 24 * 3;
      for (var i = 0; i < 3; ++i)
        Assert.That(ffRgb.AsSpan(i * fb, fb).ToArray(), Is.EqualTo(frames[i].ToRgb24()), $"ffmpeg raw frame {i}");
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
