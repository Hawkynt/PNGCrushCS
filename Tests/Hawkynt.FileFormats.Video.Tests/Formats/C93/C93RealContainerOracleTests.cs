using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.C93;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.C93;

[TestFixture]
[Category("Conformance")]
public sealed class C93RealContainerOracleTests {

  [Test]
  [Category("ExternalTool")]
  [Explicit("Set C93_SAMPLES to the FFmpeg cyberia-c93 sample directory.")]
  public void EveryRealFilmRemuxesWithoutChangingPicturesOrPcm() {
    var directory = Environment.GetEnvironmentVariable("C93_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set C93_SAMPLES to a directory of real .c93 files.");
    FFmpegOracle.RequireAvailable();
    var films = Directory.GetFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(path => string.Equals(Path.GetExtension(path), ".c93", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(films, Is.Not.Empty);
    foreach (var film in films) {
      var bytes = File.ReadAllBytes(film);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.C93), film);
      var container = C93Container.FromBytes(bytes);
      var streams = C93Container.Streams(container);
      var packets = C93Container.ReadPackets(container).ToArray();
      var count = packets.Count(p => p.StreamIndex == 0);
      Assert.That(count, Is.EqualTo(streams[0].DeclaredFrameCount), film);
      var remux = VideoIO.Mux<C93Writer>(streams, packets);
      var reopened = C93Container.FromBytes(remux);
      var copy = C93Container.ReadPackets(reopened).ToArray();
      Assert.That(copy.Length, Is.EqualTo(packets.Length), film);
      for (var i = 0; i < packets.Length; ++i) {
        Assert.That(copy[i].StreamIndex, Is.EqualTo(packets[i].StreamIndex), film);
        Assert.That(copy[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), film);
        Assert.That(copy[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp), film);
        Assert.That(copy[i].DecodeTimestamp, Is.EqualTo(packets[i].DecodeTimestamp), film);
        Assert.That(copy[i].Duration, Is.EqualTo(packets[i].Duration), film);
        Assert.That(copy[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame), film);
        Assert.That(copy[i].ContainerPrivateData.ToArray(), Is.EqualTo(packets[i].ContainerPrivateData.ToArray()), film);
      }

      var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".c93");
      try {
        File.WriteAllBytes(path, remux);
        var (originalDecoded, originalDetail, originalPixels) = FFmpegOracle.TryDecodePictures(film, 320, 192, count, "c93");
        Assert.That(originalDecoded, Is.True, originalDetail);
        var (remuxDecoded, remuxDetail, remuxPixels) = FFmpegOracle.TryDecodePictures(path, 320, 192, count, "c93");
        Assert.That(remuxDecoded, Is.True, remuxDetail);
        Assert.That(remuxPixels, Is.EqualTo(originalPixels), film);
        if (streams.Count == 2 && streams[1].Codec == new CodecTag(1)) {
          var audio = streams[1];
          var samples = packets.Where(p => p.StreamIndex == 1).SelectMany(p => p.Data.ToArray()).ToArray();
          var format = audio.BitsPerSample == 8 ? "u8" : "s16le";
          Assert.That(_DecodeAudio(film, format), Is.EqualTo(samples), film);
          Assert.That(_DecodeAudio(path, format), Is.EqualTo(samples), film);
        }
      } finally {
        File.Delete(path);
      }
    }
  }

  internal static byte[] _DecodeAudio(string path, string format) {
    var raw = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".raw");
    try {
      var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
      };
      foreach (var argument in new[] {
        "-hide_banner", "-loglevel", "error", "-y", "-f", "c93", "-i", path,
        "-map", "0:a:0", "-vn", "-f", format, "-c:a", "pcm_" + format, raw,
      })
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg did not start.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        throw new TimeoutException("FFmpeg C93 audio comparison timed out.");
      }

      Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
      return File.ReadAllBytes(raw);
    } finally {
      File.Delete(raw);
    }
  }
}
