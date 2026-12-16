using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares real KMVC films, including LOGO1.AVI, after palette expansion.</summary>
/// <remarks>Download the AVI files from https://samples.ffmpeg.org/V-codecs/KMVC/
/// and https://fate-suite.ffmpeg.org/KMVC/ into the KMVC_SAMPLES directory.</remarks>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class KmvcRealSampleOracleTests {
  [Test]
  [Explicit("Point KMVC_SAMPLES at a directory containing the KMVC AVI corpus.")]
  public void EveryPictureMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("KMVC_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set KMVC_SAMPLES to the directory containing the KMVC AVI files.");
    FFmpegOracle.RequireAvailable();

    var files = Directory.GetFiles(directory!).Where(static p =>
      Path.GetExtension(p).Equals(".avi", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var file in files) {
      var bytes = File.ReadAllBytes(file);
      var stream = VideoFormatRegistry.ReadStreams(bytes).Single(KmvcVideoDecoder.Accepts);
      var decoder = KmvcVideoDecoder.Create(stream);
      var packets = VideoFormatRegistry.ReadPackets(bytes, stream.Index).Where(static p => !p.Data.IsEmpty).ToArray();
      Assert.That(packets, Is.Not.Empty, file);
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(file, "rgb24", packets.Length, tolerateDiagnostics: true);
      Assert.That(decoded, Is.True, file + ": " + detail);
      var length = checked(stream.Width * stream.Height * 3);
      Assert.That(samples.Length, Is.EqualTo(checked(packets.Length * length)), file);
      for (var i = 0; i < packets.Length; ++i) {
        Assert.That(decoder.TryDecode(packets[i], out var picture), Is.True, file);
        Assert.That(picture.ToRgb24().AsSpan().SequenceEqual(samples.AsSpan(i * length, length)), Is.True,
          $"{Path.GetFileName(file)} frame {i}");
      }
    }
  }
}
