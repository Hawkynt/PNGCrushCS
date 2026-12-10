using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Filmstrip;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Filmstrip;

[TestFixture]
public sealed class FilmstripContainerTests {

  private static RawImage _Pattern(int width, int height, int seed) {
    var rgba = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 4;
        rgba[o] = (byte)((x * 13 + seed * 41) & 0xFF);
        rgba[o + 1] = (byte)((y * 17 + seed * 29) & 0xFF);
        rgba[o + 2] = (byte)(((x + y) * 7 + seed * 19) & 0xFF);
        rgba[o + 3] = 255;
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  [Test]
  [Category("Unit")]
  public void RawVideoEncodedFilmstrip_RoundTripsLosslesslyAndDecodes() {
    var frames = new[] { _Pattern(32, 16, 0), _Pattern(32, 16, 1), _Pattern(32, 16, 2) };
    var encoder = RawVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.None,
      Width = 32,
      Height = 16,
      BitsPerPixel = 32,
      FrameRate = new Rational(24, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    var flm = VideoIO.Mux<FilmstripWriter>([encoder.DescribeStream()], packets);
    Assert.That(FilmstripContainer.MatchesSignature(flm), Is.True);
    Assert.That(VideoFormatRegistry.Detect(flm), Is.EqualTo(VideoFormat.Filmstrip));

    var container = FilmstripContainer.FromBytes(flm);
    var streams = FilmstripContainer.Streams(container);
    var demuxed = FilmstripContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams[0].Width, Is.EqualTo(32));
      Assert.That(streams[0].Height, Is.EqualTo(16));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(24, 1)));
      Assert.That(demuxed, Has.Count.EqualTo(3));
    });

    var remuxed = VideoIO.Mux<FilmstripWriter>(streams, demuxed);
    Assert.That(remuxed, Is.EqualTo(flm));

    var decoded = VideoFormatRegistry.DecodeFrames(flm).ToList();
    Assert.That(decoded, Has.Count.EqualTo(3));
    for (var i = 0; i < 3; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Unit")]
  public void FlimaticImageAndZeroedTrailer_AreRejected() {
    var flimatic = new byte[1024];
    for (var i = 0; i < flimatic.Length; ++i)
      flimatic[i] = (byte)(i * 11 + 3);
    Assert.That(FilmstripContainer.MatchesSignature(flimatic), Is.Null);
    Assert.That(() => FilmstripContainer.FromBytes(flimatic), Throws.TypeOf<InvalidDataException>());

    var zeroed = new byte[128];
    Assert.That(FilmstripContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => FilmstripContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegFilmstripDemuxAndMux_MatchBitExact() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("filmstrip-oracle");
    try {
      // 1. FFmpeg-written .flm -> demuxed & decoded by us -> remuxed -> bit-identical!
      var ffFlm = Path.Combine(dir.FullName, "ff.flm");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=32x16:rate=25:duration=0.12",
        "-pix_fmt", "rgba", "-f", "filmstrip", ffFlm);

      var bytes = File.ReadAllBytes(ffFlm);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Filmstrip));
      var container = FilmstripContainer.FromBytes(bytes);
      var packets = FilmstripContainer.ReadPackets(container).ToList();
      Assert.That(packets, Has.Count.EqualTo(3));

      var remuxed = VideoIO.Mux<FilmstripWriter>(FilmstripContainer.Streams(container), packets);
      Assert.That(remuxed, Is.EqualTo(bytes));

      // 2. Compare our decoded RGB24 frames against FFmpeg's own decode of the same .flm file.
      var ourDecoded = VideoFormatRegistry.DecodeFrames(bytes).Select(static f => f.Image.ToRgb24()).ToList();
      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(ffFlm, 32, 16, 3);
      Assert.That(ok, Is.True, detail);
      var frameBytes = 32 * 16 * 3;
      for (var i = 0; i < 3; ++i)
        Assert.That(ourDecoded[i], Is.EqualTo(ffRgb.AsSpan(i * frameBytes, frameBytes).ToArray()), $"frame {i}");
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
