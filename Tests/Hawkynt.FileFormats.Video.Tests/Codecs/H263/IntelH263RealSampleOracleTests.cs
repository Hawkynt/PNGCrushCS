using System;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.H263.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class IntelH263RealSampleOracleTests {

  // H.263 Annex A only bounds the inverse transform's accuracy, so its rounding differences accumulate
  // across predicted pictures. On samples.mplayerhq.hu's i263.avi and i263_2.avi every reference picture
  // stays above 57 dB against FFmpeg; 50 dB leaves room without hiding a desynchronised bitstream.
  private const double _MINIMUM_PSNR = 50;

  [Test]
  [Explicit("Set I263_SAMPLES to a directory containing the I263 AVI corpus.")]
  public void GivenRealI263Films_WhenDecoding_ThenSamplesAgreeWithFFmpeg() {
    RealSampleComparison.Run("I263_SAMPLES", IntelH263VideoDecoder.Accepts, "yuv420p", static (ours, theirs) => {
      var left = ours.PixelData.AsSpan();
      var right = theirs.Span;
      if (left.Length != right.Length)
        return 0;
      double squared = 0;
      var first = -1;
      for (var i = 0; i < left.Length; ++i) {
        var difference = left[i] - right[i];
        if (difference == 0)
          continue;
        squared += difference * difference;
        if (first < 0)
          first = i;
      }
      if (first < 0)
        return -1;
      var psnr = 10 * Math.Log10(255.0 * 255.0 * left.Length / squared);
      return psnr >= _MINIMUM_PSNR ? -1 : first;
    }, IntelH263VideoDecoder.CreateReferenceOnly);
  }
}
