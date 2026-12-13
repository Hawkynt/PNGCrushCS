using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compare every decoded ClearVideo picture in a local corpus to FFmpeg's YUV420P output.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class ClearVideoRealSampleOracleTests {

  [Test]
  [Explicit("Set CLEARVIDEO_SAMPLES to the downloaded FFmpeg UCOD sample directory.")]
  public void EveryPictureMatchesFFmpeg()
    => RealSampleComparison.Run("CLEARVIDEO_SAMPLES", ClearVideoDecoder.Accepts, "yuv420p");
}
