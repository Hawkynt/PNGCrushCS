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
  [Test]
  public void DearkReadsCompactPalette() {
    var raw = new RawImage { Width = 3, Height = 1, Format = PixelFormat.Indexed8,
      PixelData = [0,1,0], Palette = [255,0,0,0,255,0], PaletteCount = 2 };
    var folder = Directory.CreateTempSubdirectory("qdv-oracle-");
    try {
      var input = Path.Combine(folder.FullName, "compact.qdv");
      File.WriteAllBytes(input, QdvImageWriter.ToBytes(QdvImageFile.FromRawImage(raw, true)));
      using var process = ExternalTool.StartOrIgnore("deark", $"-m qdv -od \"{folder.FullName}\" \"{input}\"");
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
