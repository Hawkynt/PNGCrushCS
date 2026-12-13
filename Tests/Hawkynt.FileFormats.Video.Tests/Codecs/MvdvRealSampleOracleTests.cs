using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class MvdvRealSampleOracleTests {
  [Test]
  [Explicit("Put bbglogo.avi and midway.avi from samples.ffmpeg.org/V-codecs/MVDV/ in MVDV_SAMPLES.")]
  public void EveryMidiVidVqPictureMatchesFFmpeg() {
    var path = System.Environment.GetEnvironmentVariable("MVDV_SAMPLES");
    if (string.IsNullOrWhiteSpace(path)
        || !System.IO.File.Exists(System.IO.Path.Combine(path, "bbglogo.avi"))
        || !System.IO.File.Exists(System.IO.Path.Combine(path, "midway.avi")))
      Assert.Inconclusive("Set MVDV_SAMPLES to the directory containing both corpus files.");
    RealSampleComparison.Run("MVDV_SAMPLES", MvdvVideoDecoder.Accepts, "yuv444p");
  }
}
