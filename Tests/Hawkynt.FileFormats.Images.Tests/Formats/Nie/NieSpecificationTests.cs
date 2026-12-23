using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Nie.Tests;

/// <summary>NIE as the Wuffs specification (doc/spec/nie-spec.md, version 1) lays it out.</summary>
/// <remarks>
/// Set <c>NIA_CORPUS</c> to a folder with Wuffs' <c>test/data</c> files <c>49.bn4.nie</c> and
/// <c>49.bn8.nie</c>. Wuffs' <c>49.png</c> is not a pixel-exact copy of them (channels differ by up
/// to 78), so Deark serves as the oracle instead.
/// </remarks>
[TestFixture]
public sealed class NieSpecificationTests {

  // "Example NIE File": 3x2 bn4, blue, white, red columns.
  private static readonly byte[] _CrudeFlag = Convert.FromHexString(
    "6EC3AF45FF626E340300000002000000FF0000FFFFFFFFFF0000FFFFFF0000FFFFFFFFFF0000FFFF");

  [Test]
  [Category("Conformance")]
  public void SpecificationExample_Decodes() {
    var file = NieReader.FromBytes(_CrudeFlag);
    Assert.That((file.Width, file.Height, file.PixelConfig), Is.EqualTo((3, 2, NiePixelConfig.Bgra8)));
    Assert.That(NieFile.ToRawImage(file).ToRgba32(), Is.EqualTo(Convert.FromHexString("0000FFFFFFFFFFFFFF0000FF0000FFFFFFFFFFFFFF0000FF")));
    Assert.That(FormatRegistry.DetectFromBytes(_CrudeFlag), Is.EqualTo(ImageFormat.Nie));
  }

  [Test]
  [Category("Unit")]
  public void SpecificationExample_RewritesByteForByte()
    => Assert.That(NieWriter.ToBytes(NieReader.FromBytes(_CrudeFlag)), Is.EqualTo(_CrudeFlag));

  [Test]
  [Category("Unit")]
  public void HighBitDimensions_AreRefused() {
    var data = _CrudeFlag.AsSpan().ToArray();
    data[11] = 0x80;
    Assert.Throws<InvalidDataException>(() => NieReader.FromBytes(data));
  }

  /// <summary>Wuffs' 8-bit file is its 16-bit file's high bytes; both decode to the same picture.</summary>
  [Test]
  [Category("Conformance")]
  public void WuffsFiles_EightAndSixteenBitAgree() {
    var folder = _Corpus();
    var eight = NieFile.ToRawImage(NieReader.FromBytes(File.ReadAllBytes(Path.Combine(folder, "49.bn4.nie"))));
    var sixteen = NieFile.ToRawImage(NieReader.FromBytes(File.ReadAllBytes(Path.Combine(folder, "49.bn8.nie"))));
    Assert.That(sixteen.Format, Is.EqualTo(PixelFormat.Rgba64));
    var highBytes = sixteen.PixelData.Where((_, i) => i % 2 == 0).ToArray();
    Assert.That(eight.ToRgba32(), Is.EqualTo(highBytes));
  }

  /// <summary>Deark (on PATH) converts Wuffs' 8-bit file to the same pixels.</summary>
  [Test]
  [Category("Conformance")]
  public void WuffsFile_MatchesDeark() {
    var input = Path.Combine(_Corpus(), "49.bn4.nie");
    var directory = Directory.CreateTempSubdirectory("nieoracle");
    try {
      using (var process = ExternalTool.StartOrIgnore("deark", $"-m nie -od \"{directory.FullName}\" \"{input}\"")) {
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
      }

      var theirs = FormatRegistry.Read(new FileInfo(Directory.GetFiles(directory.FullName, "*.png").Single()))!.ToRgba32();
      Assert.That(NieFile.ToRawImage(NieReader.FromBytes(File.ReadAllBytes(input))).ToRgba32(), Is.EqualTo(theirs));
    } finally {
      directory.Delete(true);
    }
  }

  private static string _Corpus() {
    var folder = Environment.GetEnvironmentVariable("NIA_CORPUS");
    if (string.IsNullOrWhiteSpace(folder) || !File.Exists(Path.Combine(folder, "49.bn4.nie")) || !File.Exists(Path.Combine(folder, "49.bn8.nie")))
      Assert.Inconclusive("Set NIA_CORPUS to a folder with Wuffs' 49.bn4.nie and 49.bn8.nie.");

    return folder!;
  }
}
