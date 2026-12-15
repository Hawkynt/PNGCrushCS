using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares real DXA RGB frames once the native container is registered.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class DxaCodecRealSampleOracleTests {
  [TestCase("meetsquid.dxa")]
  [TestCase("scummvm.dxa")]
  [TestCase("MUSOSP1.dxa")]
  [TestCase("OUTMIN~1.dxa")]
  [TestCase("epic.dxa")]
  [Explicit("Point DXA_SAMPLES at the FFmpeg FATE and game-formats DXA corpora; requires native DXA container support.")]
  public void EveryPictureMatchesFFmpeg(string name) {
    var directory = Environment.GetEnvironmentVariable("DXA_SAMPLES");
    if (string.IsNullOrEmpty(directory))
      Assert.Inconclusive("Set DXA_SAMPLES to a directory containing files from https://fate-suite.ffmpeg.org/dxa/ and https://samples.ffmpeg.org/game-formats/dxa/.");
    var path = Path.Combine(directory!, name);
    Assert.That(File.Exists(path), Is.True, $"Missing corpus file {path}");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(DxaVideoDecoder.Accepts);
    var decoder = DxaVideoDecoder.Create(stream);
    using var expected = new MemoryStream();
    var count = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      expected.Write(picture.ToRgb24());
      ++count;
    }
    Assert.That(count, Is.GreaterThan(0));
    if (stream.DeclaredFrameCount is { } declared)
      Assert.That(count, Is.EqualTo(declared));

    // The shared corpus helper assumes raw PixelData is already in the oracle's
    // pixel format, which does not hold for an indexed picture versus RGB24.
    var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(
      path, stream.Width, stream.Height, count, "rgb24", stream.Width * stream.Height * 3);
    Assert.That(decoded, Is.True, output);
    Assert.That(pixels, Is.EqualTo(expected.ToArray()));
  }
}
