using System;
using System.Collections.Generic;
using System.IO;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Jpeg.Tests;

/// <summary>
/// The progressive writer, checked by libjpeg-turbo's djpeg.
/// </summary>
/// <remarks>
/// The progressive and the baseline form of one picture carry the same quantised coefficients, so
/// djpeg must decode them to the same samples, and must do so without a warning. Before the scan
/// coder was converted from libjpeg-turbo's <c>jcphuff.c</c>, djpeg called every progressive file
/// this writer made corrupt: "bad Huffman code" for the refinement scans, which mistook a
/// coefficient still below the scan's precision for a new one and wrote a ZRL after correction bits
/// that belong behind it, and "extraneous bytes before marker" for the subsampled ones, whose
/// non-interleaved luma scans covered the blocks of whole MCUs rather than of the component.
/// </remarks>
[TestFixture]
public sealed class ProgressiveWriterOracleTests {

  /// <summary>Sizes on, one short of and one past the 8- and 16-sample block and MCU edges.</summary>
  private static readonly (int Width, int Height)[] _Sizes = [
    (1, 1), (7, 5), (16, 16), (17, 9), (33, 17), (64, 48), (129, 97), (250, 3),
  ];

  private static byte[] _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    var random = new Random(width * 7919 + height);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1) ^ random.Next(48));
      pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      pixels[at + 2] = (byte)((x * y + random.Next(16)) & 0xFF);
    }

    return pixels;
  }

  private static IEnumerable<(string Name, byte[] Pixels, int Width, int Height, JpegSubsampling Subsampling, bool IsGrayscale)> _Pictures() {
    foreach (var (width, height) in _Sizes) {
      var pixels = _Picture(width, height);
      yield return ($"{width}x{height}-grey", pixels, width, height, JpegSubsampling.Chroma444, true);
      foreach (var subsampling in new[] { JpegSubsampling.Chroma444, JpegSubsampling.Chroma422, JpegSubsampling.Chroma420 })
        yield return ($"{width}x{height}-{subsampling}", pixels, width, height, subsampling, false);
    }
  }

  /// <summary>Decodes a file with djpeg, failing on any warning; skips when djpeg is not installed.</summary>
  private static byte[] _Djpeg(DirectoryInfo directory, string name, byte[] jpeg) {
    var input = Path.Combine(directory.FullName, name + ".jpg");
    var output = Path.Combine(directory.FullName, name + ".pnm");
    File.WriteAllBytes(input, jpeg);

    using (var djpeg = ExternalTool.StartOrIgnore("djpeg", $"-pnm -outfile \"{output}\" \"{input}\"")) {
      var complaint = djpeg.StandardError.ReadToEnd();
      djpeg.WaitForExit();
      Assert.That(complaint.Trim(), Is.Empty, $"djpeg warned about {name}");
      Assert.That(djpeg.ExitCode, Is.Zero, $"djpeg refused {name}");
    }

    return File.ReadAllBytes(output);
  }

  private static void _InScratch(string label, Action<DirectoryInfo> test) {
    var directory = Directory.CreateTempSubdirectory(label);
    try {
      test(directory);
    } finally {
      try { directory.Delete(recursive: true); } catch (IOException) { /* the temp tree is the OS's problem now */ }
    }
  }

  [Test]
  [Category("Conformance")]
  public void ProgressiveFile_DecodesInDjpegCleanlyToItsBaselineForm(
    [Values] bool optimizeHuffman
  ) => _InScratch("jpeg-progressive-djpeg", directory => {
    foreach (var (name, pixels, width, height, subsampling, isGrayscale) in _Pictures()) {
      var baseline = JpegWriter.LossyEncode(pixels, width, height, 85, JpegMode.Baseline, subsampling, optimizeHuffman, isGrayscale);
      var progressive = JpegWriter.LossyEncode(pixels, width, height, 85, JpegMode.Progressive, subsampling, optimizeHuffman, isGrayscale);

      var expected = _Djpeg(directory, name + "-baseline", baseline);
      var actual = _Djpeg(directory, name + "-progressive", progressive);
      Assert.That(actual, Is.EqualTo(expected), $"{name}: the progressive form must decode to the baseline form's samples");
    }
  });

  /// <summary>Restart markers in every scan, DC and AC, at intervals that do and do not divide a row.</summary>
  [Test]
  [Category("Conformance")]
  public void ProgressiveFileWithRestarts_DecodesInDjpegCleanlyToItsBaselineForm(
    [Values(1, 3, 7)] int restartInterval
  ) => _InScratch("jpeg-progressive-restart-djpeg", directory => {
    foreach (var (name, pixels, width, height, subsampling, isGrayscale) in _Pictures()) {
      var baseline = JpegWriter.LossyEncode(pixels, width, height, 85, JpegMode.Baseline, subsampling, true, isGrayscale);
      var expected = _Djpeg(directory, name + "-baseline", baseline);

      foreach (var optimizeHuffman in new[] { false, true }) {
        var image = JpegManagedDecoder.DecodeToCoefficients(baseline);
        image.RestartInterval = restartInterval;
        var progressive = JpegCoefficientWriter.Write(image, JpegMode.Progressive, optimizeHuffman, stripMetadata: true);

        var label = $"{name}-rst{restartInterval}-{(optimizeHuffman ? "optimised" : "standard")}";
        Assert.That(_Djpeg(directory, label, progressive), Is.EqualTo(expected),
          $"{label}: the progressive form must decode to the baseline form's samples");
      }
    }
  });
}
