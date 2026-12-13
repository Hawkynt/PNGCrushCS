using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.DxpImage.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class DxpImageOracleTests {

  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("deark-807");
    try {
      using var process = ExternalTool.StartOrIgnore("deark", $"-m dxp_image -od \"{scratch.FullName}\" \"{input}\"");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill();
        Assert.Fail("Deark timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var output = scratch.GetFiles("*.png").Single();
      var actual = FormatRegistry.Read(output);
      Assert.That(actual, Is.Not.Null);
      Assert.That((actual!.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)));
      Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  public void ExternalDecoderReadsWriterPixels() {
    var pixels = new byte[19 * 3 * 3];
    for (var y = 0; y < 3; ++y)
      for (var x = 0; x < 19; ++x) {
        var at = (y * 19 + x) * 3;
        pixels[at] = pixels[at + 1] = pixels[at + 2] = (byte)((x * 3 + y * 5 + x * y) % 7 < 3 ? 0 : 255);
      }
    var expected = new RawImage { Width = 19, Height = 3, Format = PixelFormat.Rgb24, PixelData = pixels };
    var scratch = Directory.CreateTempSubdirectory("writer-807");
    try {
      var input = Path.Combine(scratch.FullName, "writer.dxp");
      File.WriteAllBytes(input, DxpImageFile.ToBytes(DxpImageFile.FromRawImage(expected)));
      _Compare(input, expected);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  /// <summary>
  /// The archived corpus is zlib RGB24 throughout, so the RGB565 rounding and the raw payload are held
  /// to Deark here: 64 by 32 little-endian words cover every red, green and blue code at least once.
  /// </summary>
  [TestCase(16, false)]
  [TestCase(16, true)]
  [TestCase(24, false)]
  [TestCase(24, true)]
  public void DearkAgreesOnEveryDepthAndCompression(int depth, bool compressed) {
    const int width = 64, height = 32;
    var native = new byte[width * height * depth / 8];
    for (var i = 0; i < width * height; ++i)
      if (depth == 16) {
        var word = (ushort)(((i & 31) << 11) | (((i >> 5) & 63) << 5) | ((i * 7) & 31));
        native[i * 2] = (byte)word;
        native[i * 2 + 1] = (byte)(word >> 8);
      } else {
        native[i * 3] = (byte)i;
        native[i * 3 + 1] = (byte)(i >> 3);
        native[i * 3 + 2] = (byte)(i * 5);
      }

    var file = new DxpImageFile { Width = width, Height = height, BitsPerPixel = depth, Compressed = compressed, PixelData = native };
    var scratch = Directory.CreateTempSubdirectory("modes-807");
    try {
      var input = Path.Combine(scratch.FullName, "modes.dxp");
      File.WriteAllBytes(input, DxpImageFile.ToBytes(file));
      _Compare(input, DxpImageFile.ToRawImage(file));
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  public void ArchivedSamplesAgreeWithDeark() {
    var root = Environment.GetEnvironmentVariable("DXPIMAGE_CORPUS");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Ignore("Set DXPIMAGE_CORPUS to the extracted sample corpus.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => new[] { ".dxp" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var bytes = File.ReadAllBytes(sample);
      var file = DxpImageFile.FromSpan(bytes);
      var raw = DxpImageFile.ToRawImage(file);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.DxpImage), sample);
      Assert.That((DxpImageFile.ReadImageInfo(bytes)!.Value.Width, DxpImageFile.ReadImageInfo(bytes)!.Value.Height), Is.EqualTo((raw.Width, raw.Height)), sample);
      _Compare(sample, raw);
      Assert.That(DxpImageFile.ToRawImage(DxpImageFile.FromSpan(DxpImageFile.ToBytes(file))).ToRgb24(), Is.EqualTo(raw.ToRgb24()), sample);
    }
  }
}
