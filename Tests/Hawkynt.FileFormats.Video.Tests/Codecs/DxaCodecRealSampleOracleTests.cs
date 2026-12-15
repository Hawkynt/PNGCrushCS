using System;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares real DXA RGB frames once the native container is registered.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class DxaCodecRealSampleOracleTests {
  [Test]
  [Explicit("Point DXA_SAMPLES at meetsquid.dxa and scummvm.dxa from https://fate-suite.ffmpeg.org/dxa/. Requires the DXA container.")]
  public void EveryPictureMatchesFFmpeg()
    => RealSampleComparison.Run("DXA_SAMPLES", DxaVideoDecoder.Accepts, "rgb24", static (ours, theirs) => {
      var rgb = ours.ToRgb24();
      if (rgb.Length != theirs.Length)
        return Math.Min(rgb.Length, theirs.Length);
      for (var i = 0; i < rgb.Length; ++i)
        if (rgb[i] != theirs.Span[i])
          return i;
      return -1;
    });
}
