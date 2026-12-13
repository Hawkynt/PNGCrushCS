using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.DeskMatePaint.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class DeskMatePaintOracleTests {

  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("deark-805");
    try {
      using var process = ExternalTool.StartOrIgnore("deark", $"-m deskmate_pnt -od \"{scratch.FullName}\" \"{input}\"");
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
    var pixels = new byte[312 * 176 * 3];
    for (var y = 0; y < 176; ++y)
      for (var x = 0; x < 312; ++x) {
        var at = (y * 312 + x) * 3;
        pixels[at] = pixels[at + 1] = pixels[at + 2] = (byte)((x * 3 + y * 5 + x * y) % 7 < 3 ? 0 : 255);
      }
    var expected = new RawImage { Width = 312, Height = 176, Format = PixelFormat.Rgb24, PixelData = pixels };
    var scratch = Directory.CreateTempSubdirectory("writer-805");
    try {
      var input = Path.Combine(scratch.FullName, "writer.pnt");
      File.WriteAllBytes(input, DeskMatePaintFile.ToBytes(DeskMatePaintFile.FromRawImage(expected)));
      _Compare(input, expected);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  public void DearkAgreesOnStreamsThatDoNotFillTheRaster() {
    var stream = new byte[22 + 2 * 120 + 1];
    "\x13PNT"u8.CopyTo(stream);
    for (var i = 0; i < 120; ++i) {
      stream[22 + 2 * i] = (byte)(i * 37);
      stream[23 + 2 * i] = (byte)(i * 11 + 1);
    }
    stream[^1] = 0xEE;
    var scratch = Directory.CreateTempSubdirectory("short-805");
    try {
      var input = Path.Combine(scratch.FullName, "short.pnt");
      File.WriteAllBytes(input, stream);
      _Compare(input, DeskMatePaintFile.ToRawImage(DeskMatePaintFile.FromSpan(stream)));
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  public void ArchivedSamplesAgreeWithDeark() {
    var root = Environment.GetEnvironmentVariable("DESKMATEPAINT_CORPUS");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Ignore("Set DESKMATEPAINT_CORPUS to the extracted sample corpus.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => new[] { ".pnt" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
      // The corpus also holds a Prism Paint picture under the same extension.
      .Where(path => File.ReadAllBytes(path).AsSpan().StartsWith("\x13PNT"u8)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var bytes = File.ReadAllBytes(sample);
      var file = DeskMatePaintFile.FromSpan(bytes);
      var raw = DeskMatePaintFile.ToRawImage(file);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.DeskMatePaint), sample);
      Assert.That((DeskMatePaintFile.ReadImageInfo(bytes)!.Value.Width, DeskMatePaintFile.ReadImageInfo(bytes)!.Value.Height), Is.EqualTo((raw.Width, raw.Height)), sample);
      _Compare(sample, raw);
      Assert.That(DeskMatePaintFile.ToRawImage(DeskMatePaintFile.FromSpan(DeskMatePaintFile.ToBytes(file))).ToRgb24(), Is.EqualTo(raw.ToRgb24()), sample);
    }
  }
}
