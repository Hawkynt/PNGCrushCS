using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Fonts of AmigaOS in the viewer, which keep their sizes in a folder beside them.</summary>
[TestFixture]
public sealed class AmigaFontConversionTests {

  private static FileInfo Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "Fixtures", "AmigaFont", name));

  [TestCase("Jubilee.font", 2)]
  [TestCase("Jubilee-colour", 1)]
  public void ConvertBatch_FontToAndFromPngAndTiff(string name, int pictures) {
    using var scratch = new ScratchFolder("batch-amiga-font");
    var entry = FormatRegistry.GetEntry(ImageFormat.AmigaFont)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a real font, which opens as the sheets of its sizes.
    var font = Fixture(name);
    Assert.That(entry.GetImageCount!(font), Is.EqualTo(pictures));
    var sheet = FormatRegistry.Read(font)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff }) {
      // When it is converted to a picture, then the picture is the first sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(file => file.Name, StringComparer.Ordinal).First();
      Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to a font, then it gets its folder and draws the same sheet.
      var fonts = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([picture], entry, fonts, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fonts.GetFiles("*.font").Single();
      Assert.That(fonts.GetDirectories().Single().GetFiles(), Has.Length.EqualTo(1));
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.AmigaFont));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ContentsFile_IsListed() => Assert.That(FolderModel.IsReadable(Fixture("Jubilee.font")), Is.True);
}
