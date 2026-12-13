using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares FIC's native YUV samples, including the default cursor overlay.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class FicRealSampleOracleTests {

  [Test]
  [Explicit("Set FIC_SAMPLES to a directory containing fic-partial-2MB.avi and ficv.avi.")]
  public void RealFicPicturesMatchFFmpeg()
    => RealSampleComparison.Run("FIC_SAMPLES", FicVideoDecoder.Accepts, "yuv420p");
}
