using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.ZxTimexUlaPlus.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class ZxTimexUlaPlusOracleTests {
  [Test]
  public void RecoilReadsAllFourPaletteGroups() {
    var file = new ZxTimexUlaPlusFile { BitmapData = new byte[6144], AttributeData = new byte[6144], PaletteData = new byte[64] };
    for (var i = 0; i < 64; ++i) file.PaletteData[i] = (byte)(i * 4);
    for (var i = 0; i < 6144; ++i) { file.BitmapData[i] = (byte)(i * 17); file.AttributeData[i] = (byte)i; }
    var folder = Directory.CreateTempSubdirectory("tcu-oracle-");
    try {
      var input = Path.Combine(folder.FullName, "writer.tcu");
      var output = Path.Combine(folder.FullName, "decoded.png");
      File.WriteAllBytes(input, ZxTimexUlaPlusFile.ToBytes(file));
      using var process = ExternalTool.StartOrIgnore("recoil2png", $"-o \"{output}\" \"{input}\"");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) { process.Kill(); Assert.Fail("RECOIL timed out."); }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var actual = FormatRegistry.Read(new FileInfo(output));
      Assert.That(actual, Is.Not.Null);
      Assert.That(actual!.ToRgb24(), Is.EqualTo(ZxTimexUlaPlusFile.ToRawImage(file).ToRgb24()));
    } finally { folder.Delete(recursive: true); }
  }
}
