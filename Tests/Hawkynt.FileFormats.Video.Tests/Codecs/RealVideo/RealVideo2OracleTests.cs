using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.RealVideo.Tests;

/// <summary>Compares what is decoded here with what FFmpeg's RealVideo 2 decoder makes of the same film.</summary>
[TestFixture]
public sealed class RealVideo2OracleTests {

  /// <summary>
  /// Has FFmpeg's own RealVideo 2 encoder write a film from one of its synthetic sources, then
  /// compares every picture decoded here with FFmpeg's decoding of it.
  /// </summary>
  /// <remarks>
  /// FFmpeg's encoder writes intra pictures with Annex I prediction and predicted pictures with
  /// one-vector, skipped and intra macroblocks, one slice to a picture. It is not asked to vary the
  /// quantiser within a picture: with <c>-lumi_mask</c>, <c>-p_mask</c> or <c>qp_rd</c> it writes
  /// quantiser changes its own decoder cannot read back. DQUANT, several slices and B pictures come
  /// only from RealNetworks' encoders, which the opt-in real-film test below reaches.
  /// </remarks>
  [TestCase("testsrc2=size=176x144:rate=10:duration=2", "-qscale:v 2")]
  [TestCase("testsrc2=size=176x144:rate=10:duration=2", "-qscale:v 5")]
  [TestCase("testsrc2=size=176x144:rate=10:duration=2", "-qscale:v 12")]
  [TestCase("testsrc2=size=176x144:rate=10:duration=2", "-qscale:v 31")]
  [TestCase("testsrc=size=100x76:rate=10:duration=2", "-qscale:v 6")]
  [TestCase("mandelbrot=size=320x240:rate=10", "-qscale:v 4 -frames:v 15")]
  [TestCase("mandelbrot=size=352x288:rate=10", "-qscale:v 1 -frames:v 4 -mbd rd")]
  [TestCase("testsrc2=size=176x144:rate=10:duration=3", "-b:v 150k -mbd rd -trellis 1")]
  [TestCase("mandelbrot=size=176x144:rate=10", "-b:v 60k -g 300 -frames:v 30")]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FilmsFromFFmpegsEncoderDecodeAsFFmpegDecodesThem(string source, string options) {
    FFmpegOracle.RequireComponent("encoder", "rv20");
    var directory = Directory.CreateTempSubdirectory("rv20-oracle");
    try {
      var path = Path.Combine(directory.FullName, "film.rm");
      _Encode(source, options, path);
      var (pictures, compared) = _Compare(path);
      Assert.That(compared, Is.EqualTo(pictures));
      Assert.That(pictures, Is.GreaterThan(1));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Has FFmpeg decode a film whose pictures change their size through the stream's size table.</summary>
  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void PicturesThatChangeTheirSizeDecodeAsFFmpegDecodesThem() {
    FFmpegOracle.RequireComponent("decoder", "rv20");
    var (stream, packets, expected) = RealVideo2DecoderTests.SizeSwitchingFilm();
    var directory = Directory.CreateTempSubdirectory("rv20-oracle");
    try {
      var path = Path.Combine(directory.FullName, "film.rm");
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.RealMedia.RealMediaWriter>([stream], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(expected.SelectMany(static p => p.PixelData).ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Compares every picture of a folder of real RealVideo 2 films with FFmpeg's decoding.</summary>
  /// <remarks>
  /// FFmpeg never hands out the last reference picture of a stream with B pictures — its RealVideo
  /// decoder has nothing to say to the empty packet at the end — while this decoder hands it out on
  /// <see cref="RealVideo2Decoder.Flush"/>, so that picture is left out here. A film is reported as
  /// different where FFmpeg is wrong: it drops a picture whose slice was cut or that carries parity, takes
  /// direct vectors it has overwritten, and clips the blocks of four-vector and direct macroblocks to a
  /// height that is no whole number of macroblocks. <c>RV20-SPEC.md</c> has the counts for each film.
  /// </remarks>
  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  [Explicit("Set RV20_SAMPLES to a folder of RealVideo 2 films, such as samples.ffmpeg.org/real/.")]
  public void EveryPictureOfRealFilmsMatchesFFmpeg()
    => RealSampleComparison.Run(
      "RV20_SAMPLES", RealVideo2Decoder.Accepts, "yuv420p",
      createDecoder: static stream => new _WithoutFinalPicture(RealVideo2Decoder.Create(stream)));

  private sealed class _WithoutFinalPicture(IVideoFrameDecoder inner) : IVideoFrameDecoder {
    public bool TryDecode(CodedPacket packet, out RawImage frame) => inner.TryDecode(packet, out frame);
  }

  private static (int Pictures, int Identical) _Compare(string path) {
    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(RealVideo2Decoder.Accepts(stream), Is.True);
    var decoder = RealVideo2Decoder.Create(stream);
    var ours = new List<RawImage>();
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index))
      if (packet.Data.Length != 0 && decoder.TryDecode(packet, out var picture))
        ours.Add(picture);

    var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
    Assert.That(decoded, Is.True, detail);
    var size = ours[0].PixelData.Length;
    Assert.That(samples.Length, Is.EqualTo(size * ours.Count), "FFmpeg decoded a different number of pictures");
    var identical = 0;
    for (var n = 0; n < ours.Count; ++n) {
      var theirs = samples.AsSpan(n * size, size);
      var mine = ours[n].PixelData.AsSpan();
      if (!mine.SequenceEqual(theirs)) {
        var at = 0;
        while (mine[at] == theirs[at])
          ++at;
        Assert.Fail($"picture {n} first differs at byte {at} of {size}: {mine[at]} here, {theirs[at]} in FFmpeg");
      }
      ++identical;
    }
    return (ours.Count, identical);
  }

  private static void _Encode(string source, string options, string path) {
    var startInfo = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", source, "-c:v", "rv20" })
      startInfo.ArgumentList.Add(argument);
    foreach (var argument in options.Split(' ', StringSplitOptions.RemoveEmptyEntries))
      startInfo.ArgumentList.Add(argument);
    foreach (var argument in new[] { "-f", "rm", path })
      startInfo.ArgumentList.Add(argument);
    using var process = Process.Start(startInfo)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit(60_000);
    _ = output.Result;
    Assert.That(process.ExitCode, Is.Zero, error);
  }
}
