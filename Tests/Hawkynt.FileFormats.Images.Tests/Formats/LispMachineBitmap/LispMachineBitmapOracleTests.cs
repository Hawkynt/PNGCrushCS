using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.LispMachineBitmap.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class LispMachineBitmapOracleTests {
  [Test]
  public void NetpbmWriterAndReaderAgree() {
    var folder = Directory.CreateTempSubdirectory("lispm-oracle-");
    try {
      var pgm = Path.Combine(folder.FullName, "source.pgm");
      File.WriteAllBytes(pgm, [.. "P5\n3 2\n255\n"u8, 0, 64, 255, 17, 128, 200]);
      var native = _Run("pgmtolispm", pgm);
      var file = LispMachineBitmapFile.FromSpan(native);
      var raw = LispMachineBitmapFile.ToRawImage(file);
      Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 0,64,255,17,128,200 }));
      var target = Path.Combine(folder.FullName, "writer.lispm");
      File.WriteAllBytes(target, LispMachineBitmapFile.ToBytes(LispMachineBitmapFile.FromRawImage(raw)));
      var result = FormatRegistry.Read(_Run("lispmtopgm", target));
      Assert.That(result, Is.Not.Null);
      Assert.That(result!.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
    } finally { folder.Delete(recursive: true); }
  }
  private static byte[] _Run(string tool, string path) {
    using var process = ExternalTool.StartOrIgnore(tool, $"\"{path}\"");
    using var output = new MemoryStream();
    var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(30000)) { process.Kill(); Assert.Fail("Netpbm timed out."); }
    copy.GetAwaiter().GetResult();
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return output.ToArray();
  }
}
