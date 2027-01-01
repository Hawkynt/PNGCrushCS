using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Fonts of GNU Unifont, GRUB and DOS in the viewer.</summary>
[TestFixture]
public sealed class BootFontConversionTests {

  [Test]
  public void HexFile_IsListedOnlyIfItIsAFont() {
    using var scratch = new ScratchFolder("hex");
    var file = new FileInfo(Path.Combine(scratch.Sub("chip").FullName, "chip.hex"));
    File.WriteAllText(file.FullName, ":10010000214601360121470136007EFE09D2190140\n:00000001FF\n");
    Assert.That(FolderModel.IsReadable(file), Is.False);
    Assert.That(FolderModel.ReadableExtensions, Does.Contain(".hex"));
  }

  [TestCase(ImageFormat.UnifontHex, "excerpt.hex")]
  [TestCase(ImageFormat.GrubFont, "terminus-12.pf2")]
  [TestCase(ImageFormat.DosCodePageFont, "8x16.cp")]
  public void ConvertBatch_FontToAndFromPngTiffAndJpeg(ImageFormat kind, string name) {
    using var scratch = new ScratchFolder("batch-" + kind);
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a real font, which is listed and opens as the sheet of its glyphs.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(font), Is.True);
    var sheet = FormatRegistry.Read(font)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture is the sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to a font, then the font draws the same sheet.
      var fonts = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([picture], entry, fonts, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fonts.GetFiles("*" + entry.PrimaryExtension).Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(kind));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }
  }
}
