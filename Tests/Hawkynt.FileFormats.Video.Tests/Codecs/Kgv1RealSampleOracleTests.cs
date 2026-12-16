using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares KGV1 captures at their native five-bit RGB precision.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class Kgv1RealSampleOracleTests {
  [Test]
  [Explicit("Point KGV1_SAMPLES at a directory containing kgv1.avi and strider-attract-mountain.avi.")]
  public void EveryPictureMatchesFFmpeg()
    => RealSampleComparison.Run("KGV1_SAMPLES", Kgv1VideoDecoder.Accepts, "rgb24", static (ours, theirs) => {
      var samples = theirs.Span;
      for (var i = 0; i < ours.PixelData.Length; ++i)
        if ((ours.PixelData[i] >> 3) != (samples[i] >> 3))
          return i;
      return -1;
    });
}
