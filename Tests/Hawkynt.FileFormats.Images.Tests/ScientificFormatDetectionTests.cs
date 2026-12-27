using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Hawkynt.FileFormats.Images.Tests;

/// <summary>
/// Medical and scientific formats share extensions with each other and with older formats (.v, .img, .im, .pic,
/// .mif, .raw, .hed): each file is still named by what it holds, and no older file goes to a newer format.
/// </summary>
[TestFixture]
public sealed class ScientificFormatDetectionTests {

  /// <summary>The formats, each with the extensions of the fixtures that are its files rather than what an oracle read from them.</summary>
  private static readonly (ImageFormat Format, string[] Extensions)[] _formats = [
    (ImageFormat.Spider, [".spi", ".spider"]),
    (ImageFormat.DeltaVision, [".dv"]),
    (ImageFormat.PrincetonSpe, [".spe"]),
    (ImageFormat.ImagicStack, [".hed", ".img"]),
    (ImageFormat.TiaSeries, [".ser"]),
    (ImageFormat.Gipl, [".gipl", ".gz"]),
    (ImageFormat.MrTrix, [".mif", ".mih", ".gz"]),
    (ImageFormat.VtkImage, [".vti", ".vtk"]),
    (ImageFormat.Ecat, [".v"]),
    (ImageFormat.ParRec, [".par"]),
    (ImageFormat.LabEyeIm, [".im"]),
    (ImageFormat.Gould, [".gould"]),
    (ImageFormat.Hips, [".hips", ".hips2"]),
    (ImageFormat.Vista, [".v", ".vp"]),
    (ImageFormat.Kontron, [".img"]),
    (ImageFormat.TkImgRaw, [".raw"]),
    (ImageFormat.MetaMorphStk, [".stk"]),
    (ImageFormat.WinMips, [".pic"]),
    (ImageFormat.NasaRasterMetafile, [".rm"]),
    (ImageFormat.Liff, [".liff"]),
  ];

  private static IEnumerable<TestCaseData> _Formats()
    => _formats.Select(static f => new TestCaseData(f.Format, f.Extensions).SetArgDisplayNames(f.Format.ToString()));

  private static string _FixtureFolder(ImageFormat format) => Path.Combine(AppContext.BaseDirectory, format + "Fixtures");

  private static string _Name(string path) => Path.GetRelativePath(AppContext.BaseDirectory, path);

  [TestCaseSource(nameof(_Formats))]
  public void EveryFixtureIsDetectedAsItsFormat(ImageFormat format, string[] extensions) {
    var files = Directory.EnumerateFiles(_FixtureFolder(format), "*", SearchOption.AllDirectories)
      .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
      .Order(StringComparer.Ordinal)
      .ToArray();
    Assert.That(files, Is.Not.Empty);

    Assert.That(
      files.Select(static f => (File: _Name(f), Format: FormatRegistry.DetectFromFile(new(f)))).Where(f => f.Format != format),
      Is.Empty);
  }

  [Test]
  public void NoFixtureOfAnotherFormatIsTakenOver() {
    var scientific = _formats.Select(static f => f.Format).ToHashSet();
    var own = _formats.Select(static f => _FixtureFolder(f.Format)).ToHashSet(StringComparer.Ordinal);
    var files = Directory.EnumerateDirectories(AppContext.BaseDirectory)
      .Where(d => !own.Contains(d))
      .SelectMany(static d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
      .Order(StringComparer.Ordinal)
      .ToArray();
    Assert.That(files, Is.Not.Empty);

    Assert.That(
      files.Select(static f => (File: _Name(f), Format: FormatRegistry.DetectFromFile(new(f)))).Where(f => scientific.Contains(f.Format)),
      Is.Empty);
  }
  /// <summary>The openings of files whose extension a scientific format claims, but which are no pictures.</summary>
  private static IEnumerable<TestCaseData> _OtherFiles() {
    yield return new TestCaseData(".rm", new byte[] { 0x2E, 0x52, 0x4D, 0x46, 0, 0, 0, 0x12, 0, 1 }).SetArgDisplayNames("RealMedia");
    yield return new TestCaseData(".dv", new byte[] { 0x1F, 0x07, 0x00, 0x3F, 0x68, 0x68, 0x68 }).SetArgDisplayNames("raw DV video");
    yield return new TestCaseData(".stk", new byte[] { 0x20, 0, 0x49, 0x4E, 0x54, 0x52, 0x4F, 0x2E }).SetArgDisplayNames("Coktel Vision archive");
  }

  [TestCaseSource(nameof(_OtherFiles))]
  public void AnExtensionBetterKnownForOtherFilesDoesNotNameThem(string extension, byte[] opening) {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + extension));
    try {
      var bytes = new byte[4096];
      opening.CopyTo(bytes, 0);
      File.WriteAllBytes(file.FullName, bytes);

      Assert.That(FormatRegistry.DetectCandidatesFromExtension(extension), Is.Not.Empty);
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Unknown));
    } finally {
      file.Delete();
    }
  }

  [Test]
  public void APictureNamedAsGouldFileKeepsItsOwnFormat() {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".gould"));
    try {
      File.WriteAllBytes(file.FullName, SharedExtensionCases.Written(ImageFormat.Png)!);
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Png));
    } finally {
      file.Delete();
    }
  }
}
