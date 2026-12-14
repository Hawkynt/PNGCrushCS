using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.QdvImage.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class QdvImageCompactOracleTests {
  /// <summary>A 32-pixel-wide picture using every one of <paramref name="colors"/> distinct palette entries.</summary>
  internal static RawImage Ramp(int colors) {
    const int width = 32;
    var height = (colors + width - 1) / width + 1;
    var pixels = new byte[width * height];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i % colors);
    var palette = new byte[colors * 3];
    for (var i = 0; i < colors; ++i) {
      palette[i * 3] = (byte)i;
      palette[i * 3 + 1] = (byte)(255 - i);
      palette[i * 3 + 2] = (byte)(i * 7);
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = colors };
  }

  [Test]
  public void DearkReadsCompactPalette() => AssertDearkDecodes(new RawImage { Width = 3, Height = 1, Format = PixelFormat.Indexed8,
      PixelData = [0,1,0], Palette = [255,0,0,0,255,0], PaletteCount = 2 }, false);

  [TestCase(2)]
  [TestCase(16)]
  [TestCase(200)]
  [TestCase(256)]
  public void DearkReadsDefaultWriterOutput(int colors) => AssertDearkDecodes(Ramp(colors), true);

  private static void AssertDearkDecodes(RawImage raw, bool autodetect) {
    var folder = Directory.CreateTempSubdirectory("qdv-oracle-");
    try {
      var input = Path.Combine(folder.FullName, "picture.qdv");
      File.WriteAllBytes(input, QdvImageWriter.ToBytes(QdvImageFile.FromRawImage(raw)));
      var module = autodetect ? string.Empty : "-m qdv ";
      using var process = ExternalTool.StartOrIgnore("deark", $"{module}-od \"{folder.FullName}\" \"{input}\"");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) { process.Kill(); Assert.Fail("Deark timed out."); }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var output = Directory.EnumerateFiles(folder.FullName, "*.png").Single();
      var actual = FormatRegistry.Read(new FileInfo(output));
      Assert.That(actual, Is.Not.Null);
      Assert.That(actual!.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
    } finally { folder.Delete(recursive: true); }
  }
}
