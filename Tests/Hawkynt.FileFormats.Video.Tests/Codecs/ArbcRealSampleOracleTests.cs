using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class ArbcRealSampleOracleTests {
  [Test]
  [Explicit("Point ARBC_SAMPLES at the AVI files from https://samples.ffmpeg.org/V-codecs/ARBC/.")]
  public void EveryPictureMatchesFFmpeg()
    => RealSampleComparison.Run("ARBC_SAMPLES", ArbcVideoDecoder.Accepts, "rgb24");
}
