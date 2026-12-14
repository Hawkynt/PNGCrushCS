using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class VqcOracleTests {
  [TestCase("VQC1")]
  [TestCase("VQC2")]
  public void FFmpegDecodesTheSameNativePlanesFromAvi(string tag) {
    FFmpegOracle.RequireAvailable();
    const int width = 64, height = 48;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
      Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VqcVideoEncoder.Create(stream);
    var decoder = VqcVideoDecoder.Create(encoder.DescribeStream());
    var pixels = new byte[width * height * 3 / 2];
    new Random(1500).NextBytes(pixels);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    Assert.That(encoder.TryEncode(picture, 0, out var first), Is.True);
    Array.Fill(pixels, (byte)100);
    Assert.That(encoder.TryEncode(picture, 1, out var second), Is.True);
    Assert.That(decoder.TryDecode(first, out var a), Is.True);
    Assert.That(decoder.TryDecode(second, out var b), Is.True);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [first, second]));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(a.PixelData.Concat(b.PixelData).ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Explicit("Point VQC_SAMPLES at a directory containing fate-suite.ffmpeg.org/vqc/samp1.avi.")]
  public void FateSampleMatchesPublishedFrameChecksum() {
    var directory = Environment.GetEnvironmentVariable("VQC_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set VQC_SAMPLES to the FATE sample directory.");
    var path = Path.Combine(directory!, "samp1.avi");
    Assert.That(File.Exists(path), Is.True, path);
    var frames = VideoFormatRegistry.DecodeFrames(File.ReadAllBytes(path)).Select(f => f.Image).ToArray();
    Assert.That(frames, Has.Length.EqualTo(1));
    var frame = frames[0];
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(320));
      Assert.That(frame.Height, Is.EqualTo(240));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(frame.PixelData, Has.Length.EqualTo(115200));
      // FFmpeg tests/ref/fate/vqc: framecrc uses Adler-32 with an initial value of zero.
      uint a = 0, b = 0;
      foreach (var sample in frame.PixelData) {
        a = (a + sample) % 65521;
        b = (b + a) % 65521;
      }
      Assert.That((b << 16) | a, Is.EqualTo(0xb32bba4fu));
    });
  }

  [Test]
  [Explicit("Point VQC_SAMPLES at a directory containing fate-suite.ffmpeg.org/vqc/samp1.avi.")]
  public void EveryRealPictureMatchesFFmpeg()
    => RealSampleComparison.Run("VQC_SAMPLES", VqcVideoDecoder.Accepts, "yuv420p");
}
