using System;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.H263.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class IntelH263RealSampleOracleTests {

  [Test]
  [Explicit("Set I263_SAMPLES to a directory containing the I263 AVI corpus.")]
  public void GivenRealI263Films_WhenDecoding_ThenSamplesAgreeWithFFmpeg() {
    RealSampleComparison.Run("I263_SAMPLES", IntelH263VideoDecoder.Accepts, "yuv420p", static (ours, theirs) => {
      var left = ours.PixelData.AsSpan();
      var right = theirs.Span;
      if (left.Length != right.Length)
        return 0;
      // H.263 Annex A permits small implementation-dependent inverse-transform differences.
      for (var i = 0; i < left.Length; ++i)
        if (Math.Abs(left[i] - right[i]) > 2)
          return i;
      return -1;
    }, IntelH263VideoDecoder.CreateReferenceOnly);
  }
}
