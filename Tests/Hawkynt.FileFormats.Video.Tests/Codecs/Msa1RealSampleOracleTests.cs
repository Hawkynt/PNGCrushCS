using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares real MSA1 films in the native sample grid.</summary>
/// <remarks>Download https://samples.ffmpeg.org/V-codecs/MSA1.wmv into the directory named by MSA1_SAMPLES.</remarks>
[TestFixture]
[Category("Conformance")]
public sealed class Msa1RealSampleOracleTests {
  [Test]
  [Explicit("Point MSA1_SAMPLES at a directory containing MSA1.wmv.")]
  public void EveryPictureMatchesFFmpeg()
    => RealSampleComparison.Run("MSA1_SAMPLES", Msa1VideoDecoder.Accepts, "yuv420p");
}
