using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compare the published pig-vixl.avi corpus without RGB conversion.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class VideoXLRealSampleOracleTests {

  [Test]
  [Explicit("Point VIXL_SAMPLES at a directory holding pig-vixl.avi from fate-suite.ffmpeg.org/vixl/.")]
  public void EveryRealPictureMatchesFFmpeg()
    => RealSampleComparison.Run("VIXL_SAMPLES", VideoXLVideoDecoder.Accepts, "yuv411p");
}
