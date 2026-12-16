using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares real VCR1 capture files against FFmpeg's native planes.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class Vcr1RealSampleOracleTests {

  [Test]
  [Explicit("Set VCR1_SAMPLES to a directory of real ATI VCR1 AVI films (including VCR1test.avi and kezi00.avi).")]
  public void EveryPictureOfARealVcr1FilmMatchesFFmpeg()
    => RealSampleComparison.Run("VCR1_SAMPLES", Vcr1VideoDecoder.Accepts, "yuv410p");
}
