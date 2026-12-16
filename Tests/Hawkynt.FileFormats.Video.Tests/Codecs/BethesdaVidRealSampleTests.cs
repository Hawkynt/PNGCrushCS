using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class BethesdaVidRealSampleTests {

  [TestCase("20041106.vid")]
  [TestCase("ANIM0000.VID")]
  [TestCase("ANIM0001.VID")]
  [TestCase("ANIM0011.VID")]
  [TestCase("DAG2.VID")]
  [Explicit("Set BETHSOFTVID_SAMPLES to the directory containing the FFmpeg Bethesda VID corpus; requires native demuxer #1200.")]
  public void EveryPictureMatchesFFmpeg(string name) {
    var directory = Environment.GetEnvironmentVariable("BETHSOFTVID_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set BETHSOFTVID_SAMPLES to the sample corpus directory.");
    var path = Path.Combine(directory!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing corpus file {name}.");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(BethesdaVidVideoDecoder.Accepts);
    var decoder = BethesdaVidVideoDecoder.Create(stream);
    // Compare RGB rather than just indices, so palette changes are covered.
    var expected = VideoFormatRegistry.ReadPackets(bytes, stream.Index)
      .Select(p => decoder.TryDecode(p, out var image) ? image.ToRgb24() : null)
      .Where(static image => image != null).SelectMany(static image => image!).ToArray();
    var frameBytes = checked(stream.Width * stream.Height * 3);
    var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", tolerateDiagnostics: true);
    Assert.That(decoded, Is.True, detail);
    Assert.That(expected.Length, Is.GreaterThanOrEqualTo(frameBytes));
    Assert.That(expected.Length % frameBytes, Is.Zero);
    Assert.That(pictures, Is.EqualTo(expected), "Every decoded frame, including palette colors, must agree.");
  }
}
