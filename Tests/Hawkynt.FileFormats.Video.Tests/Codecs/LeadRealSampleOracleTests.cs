using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>FFmpeg FATE's four real LEAD packets and its committed framecrc reference values.</summary>
/// <remarks>
/// Download the AVI files from https://fate-suite.ffmpeg.org/lead/ to LEAD_SAMPLES.
/// Expected values are from FFmpeg tests/ref/fate/lead-yuv420p, lead-yuv420p-half,
/// lead-yuv420p-zero and lead-yuv444p, produced with -idct simple -fflags +bitexact.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class LeadRealSampleOracleTests {
  [TestCase("BeforeEmboss1.avi", 320, 240, PixelFormat.Yuv420P8, 0xf54ce70cu)]
  [TestCase("DaDa_CMP1.avi", 480, 320, PixelFormat.Yuv420P8, 0xf2767ee6u)]
  [TestCase("lead_0x0.avi", 352, 288, PixelFormat.Yuv420P8, 0xdfddebe5u)]
  [TestCase("version320x240i1.avi", 320, 240, PixelFormat.Yuv444P8, 0xfe90096au)]
  [Explicit("Requires the public FFmpeg FATE LEAD AVI files under LEAD_SAMPLES.")]
  public void RealFatePicturesMatchCommittedReference(string file, int width, int height, PixelFormat format, uint checksum) {
    var root = Environment.GetEnvironmentVariable("LEAD_SAMPLES");
    var path = root == null ? null : Path.Combine(root, file);
    if (path == null || !File.Exists(path))
      Assert.Inconclusive("Download the FFmpeg FATE lead/*.avi samples and set LEAD_SAMPLES.");

    var bytes = File.ReadAllBytes(path!);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(LeadVideoDecoder.Accepts);
    var decoder = LeadVideoDecoder.Create(stream);
    var count = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      if (!decoder.TryDecode(packet, out var picture))
        continue;
      Assert.Multiple(() => {
        Assert.That(picture.Width, Is.EqualTo(width));
        Assert.That(picture.Height, Is.EqualTo(height));
        Assert.That(picture.Format, Is.EqualTo(format));
        Assert.That(_FrameCrc(picture.PixelData), Is.EqualTo(checksum));
      });
      ++count;
    }
    Assert.That(count, Is.EqualTo(1), "Each FATE reference contains exactly one decoded picture.");
  }

  private static uint _FrameCrc(ReadOnlySpan<byte> pixels) {
    uint a = 0, b = 0;
    foreach (var value in pixels) {
      a = (a + value) % 65521;
      b = (b + a) % 65521;
    }
    return (b << 16) | a;
  }
}
