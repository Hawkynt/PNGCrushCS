using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Swf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Swf;

[TestFixture]
[Category("ExternalTool")]
[Category("Regression")]
public sealed class SwfRealSampleOracleTests {

  [Test]
  public void FirstVideoStreamMatchesExternalRgbPictures() {
    var directory = Environment.GetEnvironmentVariable("SWF_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SWF_SAMPLE_DIR to the extracted FFmpeg SWF sample corpus.");
    FFmpegOracle.RequireAvailable();
    var files = Directory.GetFiles(directory!, "*.swf", SearchOption.AllDirectories);
    Assert.That(files, Is.Not.Empty);
    var compared = 0;
    foreach (var file in files) {
      var data = File.ReadAllBytes(file);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Swf), file);
      var container = SwfContainer.FromBytes(data);
      var stream = SwfContainer.Streams(container).FirstOrDefault(s => s.Kind == MediaStreamKind.Video);
      if (stream == null)
        continue;
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True, $"{file}: {stream.Codec}");
      var frames = VideoFormatRegistry.DecodeFrames(data, stream.Index).Select(f => f.Image.ToRgb24()).ToArray();
      Assert.That(frames, Is.Not.Empty, file);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(file, "rgb24", null);
      Assert.That(decoded, Is.True, $"{file}: {detail}");
      Assert.That(pictures, Is.EqualTo(frames.SelectMany(f => f).ToArray()), file);
      ++compared;
    }
    Assert.That(compared, Is.GreaterThan(0), "No video sample was compared.");
  }
}
