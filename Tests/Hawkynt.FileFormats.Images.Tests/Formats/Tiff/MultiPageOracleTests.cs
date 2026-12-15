using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Tiff.Tests;

/// <summary>
/// Every page of a multi-page TIFF decoded the same way as the first, held to libtiff's decode.
/// </summary>
/// <remarks>
/// The fixtures are what ImageMagick 7.1.2 writes for <c>magick a.png b.png c.png out.tif</c>, which
/// picks each page's layout from its own content: an 8-bit palette page, a 16-bit RGB page, a 4-bit
/// grey page, and an 8-bit grey page with unassociated alpha. <c>im-mixed.tif</c> was assembled with
/// tiffcp from pages written separately with JPEG (YCbCr), LZW (palette), Deflate (16-bit grey) and
/// CCITT Group 4 (bilevel). Beside each page is libtiff's decode of it: the file split with tiffsplit
/// and each piece turned into RGBA with tiff2rgba. <c>magick 'file.tif[n]' -depth 8 rgba:-</c> gives
/// the same bytes for every page but one: the LZW palette page of <c>im-mixed.tif</c>, whose
/// colormap holds 16-bit entries that are not multiples of 257, which libtiff narrows to their high byte
/// and ImageMagick rounds.
/// </remarks>
[TestFixture]
public sealed class MultiPageOracleTests {

  private static string _Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "TiffPages", name);

  private static IEnumerable<TestCaseData> _Pages() {
    foreach (var (file, pages) in new[] { ("im-default", 3), ("im-alpha", 3), ("im-mixed", 4) })
      for (var page = 0; page < pages; ++page)
        yield return new TestCaseData(file, page, file == "im-mixed" && page == 0 ? _JpegTolerance : 0).SetName($"{file} page {page + 1}");
  }

  /// <summary>
  /// How far the JPEG page may stray: libtiff hands it to libjpeg, this package to its own decoder,
  /// and the two differ in their inverse DCT and chroma upsampling, never in the picture.
  /// </summary>
  private const int _JpegTolerance = 8;

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_Pages))]
  public void Page_DecodesAsLibtiffDecodesIt(string file, int page, int tolerance) {
    var tiff = TiffReader.FromFile(new FileInfo(_Fixture(file + ".tif")));
    var expected = File.ReadAllBytes(_Fixture($"{file}.{page}.rgba"));

    var actual = TiffFile.ToRawImage(tiff, page).ToRgba32();

    Assert.That(actual, Has.Length.EqualTo(expected.Length));
    var worst = 0;
    var at = -1;
    for (var i = 0; i < expected.Length; ++i) {
      var difference = Math.Abs(actual[i] - expected[i]);
      if (difference > worst)
        (worst, at) = (difference, i);
    }

    Assert.That(worst, Is.LessThanOrEqualTo(tolerance), $"byte {at} (pixel {at / 4}, channel {at % 4}) is {worst} away");
  }

  [Test]
  [Category("Unit")]
  [TestCase("im-default", 3)]
  [TestCase("im-alpha", 3)]
  [TestCase("im-mixed", 4)]
  public void EveryPage_ComesThroughTheRegistryAsTheViewerAsksForIt(string file, int pages) {
    var info = new FileInfo(_Fixture(file + ".tif"));
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(info));
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.GetImageCount!(info), Is.EqualTo(pages));

    var all = entry.LoadAllRawImages!(info);
    Assert.That(all, Has.Count.EqualTo(pages));
    for (var page = 0; page < pages; ++page) {
      var expected = File.ReadAllBytes(_Fixture($"{file}.{page}.rgba"));
      Assert.That(entry.LoadRawImageAtIndex!(info, page)!.ToRgba32(), Has.Length.EqualTo(expected.Length), $"page {page + 1}");
      Assert.That(all[page].ToRgba32(), Has.Length.EqualTo(expected.Length), $"page {page + 1} of the one-pass read");
    }
  }
}
