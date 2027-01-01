using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>What a conversion names its outputs, and when it refuses to write one.</summary>
[TestFixture]
public sealed class ConversionServiceTests {

  private static FormatEntry _Bmp() => FormatRegistry.GetEntry(ImageFormat.Bmp)!;

  [Test]
  public void ConvertBatch_TwoSourcesSharingAStem_WritesTwoFiles() {
    using var scratch = new ScratchFolder("batch-stem");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");

    // Given two pictures whose names differ only in their extension, and which are visibly
    // different sizes so the report cannot be believed without looking at what was written.
    var png = ViewerTestPictures.WritePng(source, "shot.png", 8, 4, 0, 0, 255);
    var tga = new FileInfo(Path.Combine(source.FullName, "shot.tga"));
    Assert.That(FormatRegistry.Write(ViewerTestPictures.Flat(16, 6, 255, 0, 0), ImageFormat.Tga, tga), Is.True);

    // When both are converted into one folder.
    var results = ConversionService.ConvertBatch([png, tga], _Bmp(), destination, overwrite: true);

    // Then both were written, to two different files, and both survive on disk.
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var targets = results.Select(r => r.Target).ToArray();
    Assert.That(targets[0], Is.Not.EqualTo(targets[1]));

    destination.Refresh();
    var written = destination.GetFiles().OrderBy(f => f.Name).ToArray();
    Assert.That(written, Has.Exactly(2).Items, "one source silently replaced the other");

    var sizes = written.Select(f => FormatRegistry.Read(f)!).Select(i => (i.Width, i.Height)).ToArray();
    Assert.That(sizes, Does.Contain((8, 4)));
    Assert.That(sizes, Does.Contain((16, 6)));
  }

  [Test]
  public void Convert_TransparentPictureToAvifAndBack_KeepsEveryPixel() {
    using var scratch = new ScratchFolder("avif-alpha");
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "in.png"));
    var picture = ViewerTestPictures.Flat(9, 5, 10, 200, 30, 77);
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, source), Is.True);
    var avif = new FileInfo(Path.Combine(scratch.Directory.FullName, "out.avif"));
    var png = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.png"));

    var there = ConversionService.Convert(source, FormatRegistry.GetEntry(ImageFormat.Avif)!, avif, overwrite: false);
    avif.Refresh();
    var back = ConversionService.Convert(avif, FormatRegistry.GetEntry(ImageFormat.Png)!, png, overwrite: false);

    png.Refresh();
    Assert.That((there.Succeeded, back.Succeeded), Is.EqualTo((true, true)), there.Message + back.Message);
    Assert.That(
      FormatRegistry.Read(png)!.EnsureFormat(PixelFormat.Rgba32).PixelData,
      Is.EqualTo(FormatRegistry.Read(source)!.EnsureFormat(PixelFormat.Rgba32).PixelData));
  }

  [Test]
  public void Convert_H266PictureToPng_KeepsEveryPixel() {
    using var scratch = new ScratchFolder("vvic");
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "vvc.vvic"));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "out.png"));

    var result = ConversionService.Convert(source, FormatRegistry.GetEntry(ImageFormat.Png)!, target, overwrite: false);

    target.Refresh();
    Assert.That(result.Succeeded, Is.True, result.Message);
    var picture = FormatRegistry.Read(target)!;
    Assert.That((picture.Width, picture.Height), Is.EqualTo((32, 24)));
    Assert.That(
      picture.EnsureFormat(PixelFormat.Rgb24).PixelData,
      Is.EqualTo(FormatRegistry.Read(source)!.EnsureFormat(PixelFormat.Rgb24).PixelData));
  }

  [Test]
  public void ConvertBatch_ThreeSourcesSharingAStem_FallsBackToANumberedName() {
    using var scratch = new ScratchFolder("batch-three");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");

    var first = ViewerTestPictures.WritePng(source, "shot.png", 4, 4, 0, 0, 255);
    var second = new FileInfo(Path.Combine(source.FullName, "shot.tga"));
    Assert.That(FormatRegistry.Write(ViewerTestPictures.Flat(4, 4, 255, 0, 0), ImageFormat.Tga, second), Is.True);
    var third = new FileInfo(Path.Combine(source.FullName, "shot.pcx"));
    Assert.That(FormatRegistry.Write(ViewerTestPictures.Flat(4, 4, 0, 255, 0), ImageFormat.Pcx, third), Is.True);

    var results = ConversionService.ConvertBatch([first, second, third], _Bmp(), destination, overwrite: true);

    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    Assert.That(results.Select(r => r.Target).Distinct(), Has.Exactly(3).Items);
    destination.Refresh();
    Assert.That(destination.GetFiles(), Has.Length.EqualTo(3));
  }

  [Test]
  public void Convert_DestinationCreatedAfterTheFileInfoWas_IsStillRefusedWithoutOverwrite() {
    using var scratch = new ScratchFolder("stale-exists");
    var source = ViewerTestPictures.WritePng(scratch.Directory, "source.png", 4, 4, 10, 20, 30);

    // Given a destination handle taken while nothing was there — and asked, so the answer is cached.
    var destination = new FileInfo(Path.Combine(scratch.Directory.FullName, "target.bmp"));
    Assert.That(destination.Exists, Is.False);

    // And given something has since been written there.
    File.WriteAllBytes(destination.FullName, [0x42, 0x4D, 0x00, 0x00]);
    var before = File.ReadAllBytes(destination.FullName);

    // When a conversion that may not overwrite is pointed at that handle.
    var result = ConversionService.Convert(source, _Bmp(), destination, overwrite: false);

    // Then it refuses, and what was there is untouched.
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Message, Does.Contain("already there"));
    Assert.That(File.ReadAllBytes(destination.FullName), Is.EqualTo(before));
  }

  [Test]
  public void Convert_DestinationIsThereAndOverwritingIsAllowed_WritesOverIt() {
    using var scratch = new ScratchFolder("overwrite");
    var source = ViewerTestPictures.WritePng(scratch.Directory, "source.png", 6, 3, 10, 20, 30);
    var destination = new FileInfo(Path.Combine(scratch.Directory.FullName, "target.bmp"));
    File.WriteAllBytes(destination.FullName, [0x42, 0x4D, 0x00, 0x00]);

    var result = ConversionService.Convert(source, _Bmp(), destination, overwrite: true);

    Assert.That(result.Succeeded, Is.True, result.Message);
    destination.Refresh();
    var written = FormatRegistry.Read(destination);
    Assert.That(written, Is.Not.Null);
    Assert.That((written!.Width, written.Height), Is.EqualTo((6, 3)));
  }

  [Test]
  public void ConvertBatch_OneSourceIsNotAPicture_ReportsItAndKeepsGoing() {
    using var scratch = new ScratchFolder("batch-broken");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");

    var good = ViewerTestPictures.WritePng(source, "a-good.png", 5, 5, 1, 2, 3);
    var broken = new FileInfo(Path.Combine(source.FullName, "b-broken.png"));
    File.WriteAllBytes(broken.FullName, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00]);
    var alsoGood = ViewerTestPictures.WritePng(source, "c-good.png", 7, 2, 4, 5, 6);

    var results = ConversionService.ConvertBatch([good, broken, alsoGood], _Bmp(), destination, overwrite: true);

    Assert.That(results, Has.Exactly(3).Items, "the batch stopped at the file it could not read");
    Assert.That(results[0].Succeeded, Is.True, results[0].Message);
    Assert.That(results[1].Succeeded, Is.False);
    Assert.That(results[2].Succeeded, Is.True, results[2].Message);
  }

  [Test]
  public void ConvertBatch_ReportsProgressOncePerFileAndOnceAtTheEnd() {
    using var scratch = new ScratchFolder("batch-progress");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");
    var files = new[] {
      ViewerTestPictures.WritePng(source, "a.png", 2, 2, 0, 0, 0),
      ViewerTestPictures.WritePng(source, "b.png", 2, 2, 0, 0, 0),
    };

    var seen = new System.Collections.Generic.List<(int Done, int Total)>();
    ConversionService.ConvertBatch(files, _Bmp(), destination, overwrite: true, progress: (done, total) => seen.Add((done, total)));

    Assert.That(seen, Is.EqualTo(new[] { (0, 2), (1, 2), (2, 2) }));
  }

  [Test]
  public void ConvertBatch_PngToPwcAndBack_KeepsEveryPixel() {
    using var scratch = new ScratchFolder("batch-pwc");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("pwc");
    var destination = scratch.Sub("out");

    // A palette picture is what PWC is for: five colours in blocks, which it stores losslessly.
    var picture = ViewerTestPictures.Flat(23, 11, 0, 0, 0);
    for (var y = 0; y < picture.Height; ++y)
    for (var x = 0; x < picture.Width; ++x) {
      var at = (y * picture.Width + x) * 4;
      var shade = (byte)((x / 5 + y / 4) % 5 * 60);
      picture.PixelData[at] = shade;
      picture.PixelData[at + 1] = (byte)(255 - shade);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "blocks.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toPwc = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.Pwc)!, middle, overwrite: true);
    Assert.That(toPwc.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var pwc = middle.GetFiles("*.pwc").Single();

    var toPng = ConversionService.ConvertBatch([pwc], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);

    var expected = picture.ToRgb24();
    Assert.That(FormatRegistry.Read(pwc)!.ToRgb24(), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(), Is.EqualTo(expected));
  }

  [Test]
  public void ConvertBatch_PngToBasisAndBack_KeepsThePictureWithinBlockCompression() {
    using var scratch = new ScratchFolder("batch-basis");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("basis");
    var destination = scratch.Sub("out");

    // An odd-sized gradient with alpha: partial UASTC blocks at both edges and a fourth channel to carry.
    var picture = ViewerTestPictures.Flat(23, 11, 0, 0, 0);
    for (var y = 0; y < picture.Height; ++y)
    for (var x = 0; x < picture.Width; ++x) {
      var at = (y * picture.Width + x) * 4;
      picture.PixelData[at] = (byte)(x * 11);
      picture.PixelData[at + 1] = (byte)(y * 23);
      picture.PixelData[at + 3] = (byte)(255 - x * 5);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "gradient.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toBasis = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.Basis)!, middle, overwrite: true);
    Assert.That(toBasis.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var basis = middle.GetFiles("*.basis").Single();

    var toPng = ConversionService.ConvertBatch([basis], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);

    // UASTC is lossy, so the picture comes back close rather than exact; what was decoded from the
    // .basis and what the PNG written from it holds must agree exactly.
    var decoded = FormatRegistry.Read(basis)!.ToRgba32();
    var expected = picture.ToRgba32();
    Assert.That(decoded.Zip(expected, (a, b) => System.Math.Abs(a - b)).Average(), Is.LessThan(6));
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgba32(), Is.EqualTo(decoded));
  }

  [Test]
  public void ConvertBatch_PngToDstAndBackThroughTiffAndJpeg_KeepsTheEmbroideredPicture() {
    using var scratch = new ScratchFolder("batch-dst");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("dst");
    var destination = scratch.Sub("out");

    // Six colours in blocks: few enough that the DST header names each thread exactly, so every
    // pixel is sewn in its own colour and the embroidery draws back as the picture.
    var picture = ViewerTestPictures.Flat(29, 13, 0, 0, 0);
    for (var y = 0; y < picture.Height; ++y)
    for (var x = 0; x < picture.Width; ++x) {
      var at = (y * picture.Width + x) * 4;
      var shade = (byte)((x / 4 + y / 3) % 6 * 45);
      picture.PixelData[at] = shade;
      picture.PixelData[at + 2] = (byte)(255 - shade);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "patch.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Dst));

    var toDst = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.Dst)!, middle, overwrite: true);
    Assert.That(toDst.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var dst = middle.GetFiles("*.dst").Single();

    var folder = new FolderModel();
    folder.Open(middle);
    Assert.That(folder.Files.Select(f => f.Name), Is.EqualTo(new[] { "patch.dst" }), "the folder lists the embroidery");

    var expected = picture.ToRgb24();
    Assert.That(FormatRegistry.Read(dst)!.ToRgb24(), Is.EqualTo(expected));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff }) {
      var outFolder = scratch.Sub(format.ToString());
      var back = ConversionService.ConvertBatch([dst], FormatRegistry.GetEntry(format)!, outFolder, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
      Assert.That(FormatRegistry.Read(outFolder.GetFiles().Single())!.ToRgb24(), Is.EqualTo(expected), format.ToString());
    }

    // JPEG is lossy on its own account; what has to arrive is the picture's size.
    var jpegFolder = scratch.Sub("jpeg");
    var toJpeg = ConversionService.ConvertBatch([dst], FormatRegistry.GetEntry(ImageFormat.Jpeg)!, jpegFolder, overwrite: true);
    Assert.That(toJpeg.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var jpeg = FormatRegistry.Read(jpegFolder.GetFiles().Single())!;
    Assert.That((jpeg.Width, jpeg.Height), Is.EqualTo((29, 13)));

    var fromJpeg = ConversionService.ConvertBatch([jpegFolder.GetFiles().Single()], FormatRegistry.GetEntry(ImageFormat.Dst)!, destination, overwrite: true);
    Assert.That(fromJpeg.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var again = FormatRegistry.Read(destination.GetFiles("*.dst").Single())!;
    Assert.That((again.Width, again.Height), Is.EqualTo((29, 13)));
  }

  [TestCase(ImageFormat.Pec, ".pec", false)]
  [TestCase(ImageFormat.Jef, ".jef", false)]
  [TestCase(ImageFormat.Exp, ".exp", false)]
  [TestCase(ImageFormat.Vp3, ".vp3", true)]
  public void ConvertBatch_PngToEmbroideryAndBackThroughPngTiffAndJpeg(ImageFormat embroidery, string extension, bool exactColors) {
    using var scratch = new ScratchFolder("batch-" + extension.TrimStart('.'));
    var source = scratch.Sub("in");
    var middle = scratch.Sub("sewn");

    var picture = ViewerTestPictures.Flat(23, 11, 255, 255, 255);
    for (var y = 0; y < picture.Height; ++y)
    for (var x = 0; x < picture.Width; ++x) {
      var at = (y * picture.Width + x) * 4;
      var shade = (byte)((x / 4 + y / 3) % 5 * 50);
      picture.PixelData[at] = shade;
      picture.PixelData[at + 1] = (byte)(200 - shade / 2);
      picture.PixelData[at + 2] = (byte)(255 - shade);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "patch.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(embroidery));

    var sewn = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(embroidery)!, middle, overwrite: true);
    Assert.That(sewn.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var file = middle.GetFiles("*" + extension).Single();

    var folder = new FolderModel();
    folder.Open(middle);
    Assert.That(folder.Files.Select(f => f.Name), Is.EqualTo(new[] { "patch" + extension }), "the folder lists the embroidery");

    // A thread chart or a format without threads draws other colours, but always the same picture size.
    var drawn = FormatRegistry.Read(file)!;
    Assert.That((drawn.Width, drawn.Height), Is.EqualTo((23, 11)));
    if (exactColors)
      Assert.That(drawn.ToRgb24(), Is.EqualTo(picture.ToRgb24()));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      var outFolder = scratch.Sub(format.ToString());
      var back = ConversionService.ConvertBatch([file], FormatRegistry.GetEntry(format)!, outFolder, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var converted = FormatRegistry.Read(outFolder.GetFiles().Single())!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((23, 11)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(drawn.ToRgb24()), format.ToString());
    }
  }

  /// <summary>
  /// Singer XXX names its threads in a palette, so a few-colour picture survives exactly; Barudan U01
  /// names needles, so its shapes survive and its colours become the needle palette.
  /// </summary>
  [TestCase(ImageFormat.Xxx, ".xxx", true)]
  [TestCase(ImageFormat.U01, ".u01", false)]
  public void ConvertBatch_PngToStitchFormatAndBackToPngAndTiff(ImageFormat stitchFormat, string extension, bool keepsColours) {
    using var scratch = new ScratchFolder("batch-" + extension[1..]);
    var source = scratch.Sub("in");
    var middle = scratch.Sub("stitches");

    var picture = ViewerTestPictures.Flat(29, 13, 0, 0, 0);
    for (var y = 0; y < picture.Height; ++y)
    for (var x = 0; x < picture.Width; ++x) {
      var at = (y * picture.Width + x) * 4;
      var shade = (byte)((x / 4 + y / 3) % 6 * 45);
      picture.PixelData[at] = shade;
      picture.PixelData[at + 2] = (byte)(255 - shade);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "patch.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(stitchFormat));

    var converted = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(stitchFormat)!, middle, overwrite: true);
    Assert.That(converted.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var stitches = middle.GetFiles("*" + extension).Single();

    var folder = new FolderModel();
    folder.Open(middle);
    Assert.That(folder.Files.Select(f => f.Name), Is.EqualTo(new[] { "patch" + extension }), "the folder lists the embroidery");

    var drawn = FormatRegistry.Read(stitches)!;
    Assert.That((drawn.Width, drawn.Height), Is.EqualTo((29, 13)));
    if (keepsColours)
      Assert.That(drawn.ToRgb24(), Is.EqualTo(picture.ToRgb24()));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff }) {
      var outFolder = scratch.Sub(format.ToString());
      var back = ConversionService.ConvertBatch([stitches], FormatRegistry.GetEntry(format)!, outFolder, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
      Assert.That(FormatRegistry.Read(outFolder.GetFiles().Single())!.ToRgb24(), Is.EqualTo(drawn.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_OpenTypeCffFontToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-otf");
    var source = scratch.Sub("in");
    var fonts = scratch.Sub("otf");
    var destination = scratch.Sub("out");

    var otfEntry = FormatRegistry.GetEntry(ImageFormat.OpenTypeCff)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(otfEntry));

    // A real font opens as the sheet of its glyphs, and converts to PNG and TIFF pixel for pixel.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "hints-flex-seac.otf"));
    var sheet = FormatRegistry.Read(font)!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((7 * 48, 48)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var converted = FormatRegistry.Read(target.GetFiles().Single())!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((sheet.Width, sheet.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }

    // A picture saved as a font is traced into a glyph; the font opens as that glyph's sheet, and
    // converting the font back to PNG keeps every pixel of it.
    var picture = ViewerTestPictures.Flat(12, 9, 255, 255, 255);
    for (var y = 2; y < 7; ++y)
    for (var x = 3; x < 9; ++x)
      picture.PixelData[(y * picture.Width + x) * 4] = picture.PixelData[(y * picture.Width + x) * 4 + 1] = picture.PixelData[(y * picture.Width + x) * 4 + 2] = 0;

    var png = new FileInfo(Path.Combine(source.FullName, "glyph.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toOtf = ConversionService.ConvertBatch([png], otfEntry, fonts, overwrite: true);
    Assert.That(toOtf.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var written = fonts.GetFiles("*.otf").Single();
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(written.FullName)), Is.EqualTo(ImageFormat.OpenTypeCff));

    var glyphSheet = FormatRegistry.Read(written)!;
    var toPng = ConversionService.ConvertBatch([written], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(), Is.EqualTo(glyphSheet.ToRgb24()));
  }

  [Test]
  public void ConvertBatch_BdfFontToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-bdf");
    var bdfEntry = FormatRegistry.GetEntry(ImageFormat.BdfFont)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(bdfEntry));

    // Given a real X11 font, which opens as the sheet of its glyphs.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "symb08.bdf"));
    var sheet = FormatRegistry.Read(font)!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((16 * 9, 12 * 11)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture is the sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var converted = FormatRegistry.Read(picture)!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((sheet.Width, sheet.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to a font, then the font draws the same sheet.
      var fonts = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], bdfEntry, fonts, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fonts.GetFiles("*.bdf").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.BdfFont));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_PcfFontToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-pcf");
    var pcfEntry = FormatRegistry.GetEntry(ImageFormat.PcfFont)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(pcfEntry));

    // Given a real X11 font, which opens as the sheet of its glyphs.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "symb08.pcf"));
    var sheet = FormatRegistry.Read(font)!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((16 * 9, 12 * 11)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture is the sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var converted = FormatRegistry.Read(picture)!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((sheet.Width, sheet.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to a font, then the font draws the same sheet.
      var fonts = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], pcfEntry, fonts, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fonts.GetFiles("*.pcf").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.PcfFont));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_PixelEnumerationToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-magick-text");
    var entry = FormatRegistry.GetEntry(ImageFormat.MagickText)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a file of ImageMagick, which is listed, and a text of the same kind of name, which is not.
    var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "modes.txt"));
    Assert.That(FolderModel.IsReadable(file), Is.True);
    var letter = new FileInfo(Path.Combine(scratch.Directory.FullName, "letter.txt"));
    File.WriteAllText(letter.FullName, "# ImageMagick is mentioned here, but this is a letter.");
    Assert.That(FolderModel.IsReadable(letter), Is.False);
    Assert.That(FormatRegistry.GetEntry(ImageFormat.MagickText)!.LoadAllRawImages!(file), Has.Count.EqualTo(9));
    var picture = FormatRegistry.Read(file)!;
    Assert.That((picture.Width, picture.Height), Is.EqualTo((3, 2)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture and back, then no pixel has changed beyond what the picture format does.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([file], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var middle = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var back = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([middle], entry, back, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());

      var written = back.GetFiles("*.txt").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.MagickText));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(FormatRegistry.Read(middle)!.ToRgb24()), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(picture.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_SngToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-sng");
    var entry = FormatRegistry.GetEntry(ImageFormat.Sng)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a picture with a palette and transparency, decompiled by sng.
    var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "basn3p08-trns.sng"));
    Assert.That(FolderModel.IsReadable(file), Is.True);
    var expected = FormatRegistry.Read(file)!;
    Assert.That((expected.Width, expected.Height), Is.EqualTo((32, 32)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to another format, then the picture is the same.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([file], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var converted = FormatRegistry.Read(picture)!;
      if (format == ImageFormat.Png)
        Assert.That(converted.ToRgba32(), Is.EqualTo(expected.ToRgba32()));

      // And when that is converted to SNG, then it is still that picture.
      var texts = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, texts, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = texts.GetFiles("*.sng").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Sng));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32(), Is.EqualTo(converted.ToRgba32()), format.ToString());
    }
  }

  [TestCase(ImageFormat.TexPackedFont, "cmr10.600pk")]
  [TestCase(ImageFormat.TexGenericFont, "cmr10.600gf")]
  public void ConvertBatch_TexFontToAndFromPngTiffAndJpeg(ImageFormat kind, string name) {
    using var scratch = new ScratchFolder("batch-tex");
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a real TeX font, whose name ends in its resolution, which is listed and opens as the sheet of its glyphs.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(font), Is.True);
    var sheet = FormatRegistry.Read(font)!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((16 * 86, 8 * 83)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture is the sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var converted = FormatRegistry.Read(picture)!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((sheet.Width, sheet.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to a font, then the font draws the same sheet.
      var fonts = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, fonts, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fonts.GetFiles("*" + entry.PrimaryExtension).Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(kind));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }
  }

  [TestCase(ImageFormat.FontCollection, "shared.ttc", 28)]
  [TestCase(ImageFormat.Woff, "outlines.woff", 28)]
  [TestCase(ImageFormat.Woff2, "shared.woff2", 28)]
  [TestCase(ImageFormat.Type1Font, "plain.pfb", 11)]
  [TestCase(ImageFormat.Type1Font, "plain.pfa", 11)]
  public void ConvertBatch_FontContainersToAndFromPngTiffAndJpeg(ImageFormat container, string name, int glyphs) {
    using var scratch = new ScratchFolder("batch-fonts");
    var entry = FormatRegistry.GetEntry(container)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a font in its container, which opens as the sheet of its glyphs, sixteen to a row.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", name));
    var sheet = FormatRegistry.Read(font)!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((Math.Min(glyphs, 16) * 48, (glyphs + 15) / 16 * 48)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture is the sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().First();
      var converted = FormatRegistry.Read(picture)!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((sheet.Width, sheet.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to the container, then it holds the font the TrueType writer makes of it.
      var fonts = scratch.Sub("from-" + format);
      foreach (var written in new[] { entry, FormatRegistry.GetEntry(ImageFormat.TrueType)! }) {
        var back = ConversionService.ConvertBatch([picture], written, fonts, overwrite: true);
        Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      }

      var file = fonts.GetFiles("*" + entry.PrimaryExtension).Single();
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(container));
      Assert.That(FormatRegistry.Read(file)!.ToRgb24(), Is.EqualTo(FormatRegistry.Read(fonts.GetFiles("*.ttf").Single())!.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_WindowsFontToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-fnt");
    var fontEntry = FormatRegistry.GetEntry(ImageFormat.WindowsFont)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(fontEntry));

    // Given a real Windows font library, which opens as the sheet of its glyphs.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sserife.fon"));
    var sheet = FormatRegistry.Read(font)!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((16 * 11, 14 * 13)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture is the sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var converted = FormatRegistry.Read(picture)!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((sheet.Width, sheet.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to a font, then the font draws the same sheet.
      var fonts = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], fontEntry, fonts, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fonts.GetFiles("*.fnt").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.WindowsFont));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_PcScreenFontToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-psf");
    var psfEntry = FormatRegistry.GetEntry(ImageFormat.PcScreenFont)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(psfEntry));

    // Given a real console font, which opens as the sheet of its glyphs.
    var font = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "4x6.psfu"));
    var sheet = FormatRegistry.Read(font)!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((16 * 4, 60 * 6)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture is the sheet.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([font], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var converted = FormatRegistry.Read(picture)!;
      Assert.That((converted.Width, converted.Height), Is.EqualTo((sheet.Width, sheet.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());

      // And when that picture is converted to a font, then the font draws the same sheet.
      var fonts = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], psfEntry, fonts, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fonts.GetFiles("*.psf").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.PcScreenFont));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(sheet.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_DtedToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-dted");
    var cellEntry = FormatRegistry.GetEntry(ImageFormat.Dted)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(cellEntry));

    // Given a real cell, which opens as a grey picture of its heights.
    var cell = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "n43.dt0"));
    var heights = FormatRegistry.Read(cell)!;
    Assert.That((heights.Width, heights.Height), Is.EqualTo((121, 121)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the cell.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([cell], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(heights.ToRgb24()), format.ToString());

      // And when that picture is converted to a cell, then the cell draws the same picture.
      var cells = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], cellEntry, cells, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = cells.GetFiles("*.dt0").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Dted));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((121, 121)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(heights.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_GimpBrushPipeToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-gih");
    var pipeEntry = FormatRegistry.GetEntry(ImageFormat.GimpBrushPipe)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(pipeEntry));

    // Given three coloured brushes that GIMP wrote.
    var pipe = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "gimp-color.gih"));
    Assert.That(FormatRegistry.DetectFromFile(pipe), Is.EqualTo(ImageFormat.GimpBrushPipe));
    var brush = FormatRegistry.Read(pipe)!;
    Assert.That((brush.Width, brush.Height), Is.EqualTo((7, 5)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When they are converted to pictures, then the first shows the first brush.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([pipe], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var shown = FormatRegistry.Read(picture)!;
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgba32(), Is.EqualTo(brush.ToRgba32()), format.ToString());

      // And when that picture is converted to a brush, then the brush shows what the picture did.
      var pipes = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], pipeEntry, pipes, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = pipes.GetFiles().Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.GimpBrushPipe));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32(), Is.EqualTo(shown.ToRgba32()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_YanagisawaPicToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-pic");
    var picEntry = FormatRegistry.GetEntry(ImageFormat.YanagisawaPic)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(picEntry));

    // Given a picture of an MSX.
    var pic = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "msx-15.pic"));
    Assert.That(FormatRegistry.DetectFromFile(pic), Is.EqualTo(ImageFormat.YanagisawaPic));
    var picture = FormatRegistry.Read(pic)!;
    Assert.That((picture.Width, picture.Height), Is.EqualTo((256, 212)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted, then it looks the same.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([pic], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var converted = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(converted)!.ToRgba32(), Is.EqualTo(picture.ToRgba32()), format.ToString());

      // And when that is converted back, then nothing is lost but what JPEG had changed already.
      var back = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([converted], picEntry, back, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = back.GetFiles().Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.YanagisawaPic));
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(written)!.ToRgba32(), Is.EqualTo(picture.ToRgba32()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_MacResourcesToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-rsrc");
    var forkEntry = FormatRegistry.GetEntry(ImageFormat.MacResource)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(forkEntry));

    // Given a resource fork whose first picture is an icon with a mask.
    var fork = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "colour.rsrc"));
    Assert.That(FormatRegistry.DetectFromFile(fork), Is.EqualTo(ImageFormat.MacResource));
    var icon = FormatRegistry.Read(fork)!;
    Assert.That((icon.Width, icon.Height), Is.EqualTo((32, 32)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the first shows that icon.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([fork], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var shown = FormatRegistry.Read(picture)!;
      if (format != ImageFormat.Jpeg)
        Assert.That(_Visible(shown), Is.EqualTo(_Visible(icon)), format.ToString());

      // And when that picture is converted to a resource fork, then the fork shows what the picture did.
      var forks = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], forkEntry, forks, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = forks.GetFiles().Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.MacResource));
      Assert.That(_Visible(FormatRegistry.Read(written)!), Is.EqualTo(_Visible(shown)), format.ToString());
    }

    static byte[] _Visible(FileFormat.Core.RawImage picture) {
      var result = picture.ToRgba32().ToArray();
      for (var i = 0; i < result.Length; i += 4)
        if (result[i + 3] == 0)
          result.AsSpan(i, 3).Clear();

      return result;
    }
  }

  [Test]
  public void ConvertBatch_PhotoshopBrushToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-abr");
    var brushEntry = FormatRegistry.GetEntry(ImageFormat.PhotoshopBrush)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(brushEntry));

    // Given a set of two brushes.
    var set = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "version-6-1.abr"));
    Assert.That(FormatRegistry.DetectFromFile(set), Is.EqualTo(ImageFormat.PhotoshopBrush));
    var brush = FormatRegistry.Read(set)!;
    Assert.That((brush.Width, brush.Height), Is.EqualTo((5, 6)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When they are converted to pictures, then the first shows the first brush.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([set], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var shown = FormatRegistry.Read(picture)!;
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgba32(), Is.EqualTo(brush.ToRgba32()), format.ToString());

      // And when that picture is converted to a brush, then the brush shows what the picture did.
      var sets = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], brushEntry, sets, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = sets.GetFiles().Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.PhotoshopBrush));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32(), Is.EqualTo(shown.ToRgba32()), format.ToString());
    }
  }

  [TestCase(ImageFormat.CupsRaster, "gs-cmyk1-banded.cups")]
  [TestCase(ImageFormat.PwgRaster, "gs-srgb8.pwg")]
  public void ConvertBatch_PrinterRasterToAndFromPngTiffAndJpeg(ImageFormat kind, string name) {
    using var scratch = new ScratchFolder("batch-" + kind);
    var rasterEntry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(rasterEntry));

    // Given two pages that Ghostscript printed.
    var raster = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var page = FormatRegistry.Read(raster)!;
    Assert.That((page.Width, page.Height), Is.EqualTo((17, 9)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When they are converted to a picture, then it shows the page.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([raster], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().First();
      var shown = FormatRegistry.Read(picture)!;
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgb24(), Is.EqualTo(page.ToRgb24()), format.ToString());

      // And when that picture is converted to a raster, then the raster shows what the picture did.
      var rasters = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], rasterEntry, rasters, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = rasters.GetFiles().Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(kind));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(shown.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_EsriRasterToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-ehdr");
    var rasterEntry = FormatRegistry.GetEntry(ImageFormat.EsriRaster)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(rasterEntry));

    // Given a raster of fractions, which opens as a grey picture by its data as well as by its header.
    var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "EsriRaster");
    var raster = new FileInfo(Path.Combine(fixtures, "float32.bil"));
    var values = FormatRegistry.Read(raster)!;
    Assert.That((values.Width, values.Height), Is.EqualTo((20, 20)));
    Assert.That(FormatRegistry.Read(new FileInfo(Path.Combine(fixtures, "float32.hdr")))!.PixelData, Is.EqualTo(values.PixelData));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the raster.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([raster], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());

      // And when that picture is converted to a raster, then it has its header beside it and draws the same picture.
      var rasters = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], rasterEntry, rasters, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      Assert.That(rasters.GetFiles("*.hdr"), Has.Length.EqualTo(1), format.ToString());
      var written = rasters.GetFiles("*.bil").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.EsriRaster));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((20, 20)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_Isis3CubeToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-isis3");
    var cubeEntry = FormatRegistry.GetEntry(ImageFormat.Isis3)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(cubeEntry));

    // Given a cube whose label names the file with the samples.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Isis3", "isis3_detached.lbl"));
    var values = FormatRegistry.Read(source)!;
    Assert.That((values.Width, values.Height), Is.EqualTo((317, 30)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the cube.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());

      // And when that picture is converted to a cube, then the cube draws the same picture.
      var cubes = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], cubeEntry, cubes, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = cubes.GetFiles("*.cub").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Isis3));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((317, 30)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());
    }
  }

  [TestCase("version1.lif", 6)]
  [TestCase("project/Whole.xlef", 23)]
  public void ConvertBatch_LeicaFilesToAndFromPngTiffAndJpeg(string name, int pages) {
    using var scratch = new ScratchFolder("batch-leica");
    var entry = FormatRegistry.GetEntry(ImageFormat.LeicaLif)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a file with several planes, whole or with its samples in other files.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LeicaLif", name));
    Assert.That(entry.LoadAllRawImages!(source), Has.Count.EqualTo(pages));
    var first = FormatRegistry.Read(source)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to pictures, then the first shows the first plane.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());

      // And when that picture is converted back, then the file draws the same picture.
      var files = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, files, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = files.GetFiles("*.lif").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.LeicaLif));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((first.Width, first.Height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_Pds4ProductToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-pds4");
    var productEntry = FormatRegistry.GetEntry(ImageFormat.Pds4)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(productEntry));

    // Given a product whose label names the file with the data.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Pds4", "byte_pds4_cart_1g00_1950.xml"));
    var values = FormatRegistry.Read(source)!;
    Assert.That((values.Width, values.Height), Is.EqualTo((20, 20)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the array.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());

      // And when that picture is converted to a product, then the product draws the same picture.
      var products = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], productEntry, products, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = products.GetFiles("*.xml").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Pds4));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((20, 20)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_Hdf5ToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-hdf5");
    var entry = FormatRegistry.GetEntry(ImageFormat.Hdf5)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a file with an image in full colour and one with a palette.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ex_image2.h5"));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((227, 149)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to pictures, then the first shows the first image.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());

      // And when that picture is converted back, then the file draws the same picture.
      var files = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, files, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = files.GetFiles("*.h5").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Hdf5));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((227, 149)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());
    }
  }

  [TestCase("minc1_1_scale.mnc", 20, 20)]
  [TestCase("v2-vector.mnc", 7, 5)]
  public void ConvertBatch_MincToAndFromPngTiffAndJpeg(string name, int width, int height) {
    using var scratch = new ScratchFolder("batch-minc");
    var entry = FormatRegistry.GetEntry(ImageFormat.Minc)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a volume of several slices, in grey or in colour.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((width, height)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to pictures, then the first shows the first slice.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());

      // And when that picture is converted back, then the volume draws the same picture.
      var volumes = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, volumes, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = volumes.GetFiles("*.mnc").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Minc));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((width, height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());
    }
  }

  [TestCase("two_images_jp2.ntf", 20, 20)]
  [TestCase("i_3034f.ntf", 35, 18)]
  public void ConvertBatch_NitfToAndFromPngTiffAndJpeg(string name, int width, int height) {
    using var scratch = new ScratchFolder("batch-nitf");
    var entry = FormatRegistry.GetEntry(ImageFormat.Nitf)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a file with two images, or one with colours of a palette and a block that is not there.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((width, height)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to pictures, then the first shows the first image.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());

      // And when that picture is converted back, then the image draws the same picture.
      var images = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, images, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = images.GetFiles("*.ntf").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Nitf));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((width, height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());
    }
  }

  [TestCase("jrc.ecw", 400, 400, 2)]
  [TestCase("stefan_full_rgba_ecwv3_meta.ecw", 162, 150, 3)]
  public void ConvertBatch_EcwToAndFromPngTiffAndJpeg(string name, int width, int height, byte version) {
    using var scratch = new ScratchFolder("batch-ecw");
    var entry = FormatRegistry.GetEntry(ImageFormat.Ecw)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a real picture with colours, or with opacity as well.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((width, height)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted, then the other format shows the same picture.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var shown = FormatRegistry.Read(picture)!;
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgba32(), Is.EqualTo(first.ToRgba32()), format.ToString());

      // And when that is converted back, then every sample is the same within a few steps.
      var pictures = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, pictures, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = pictures.GetFiles("*.ecw").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Ecw));
      if (format != ImageFormat.Jpeg)
        Assert.That(File.ReadAllBytes(written.FullName)[version == 2 ? 1 : 15], Is.EqualTo(version));

      var expected = shown.ToRgba32();
      var actual = FormatRegistry.Read(written)!.ToRgba32();
      Assert.That(actual, Has.Length.EqualTo(expected.Length));
      Assert.That(actual.Zip(expected, (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(5), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_AnimationsToAndFromPngAndJpeg() {
    using var scratch = new ScratchFolder("batch-lottie");
    var entry = FormatRegistry.GetEntry(ImageFormat.Lottie)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a package of two animations, each of 150 frames.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "multi_anim_theme.lottie"));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height, entry.GetImageCount!(source)), Is.EqualTo((512, 512, 300)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows its first frame.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      if (format == ImageFormat.Png)
        Assert.That(FormatRegistry.Read(picture)!.ToRgba32().AsSpan().SequenceEqual(first.ToRgba32()), Is.True);

      // And when that picture is converted back, then the animation has it as its frame.
      var animations = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, animations, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = animations.GetFiles("*.lottie").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Lottie));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32().AsSpan().SequenceEqual(FormatRegistry.Read(picture)!.ToRgba32()), Is.True, format.ToString());
    }
  }

  [TestCase("iso-high444-rct-12.jxsc", 75, 41)]
  [TestCase("iso-main422-10.jxsc", 96, 50)]
  public void ConvertBatch_JpegXsToPngTiffAndJpeg_ButNotBack(string name, int width, int height) {
    using var scratch = new ScratchFolder("batch-jpegxs");
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Not.Contain(FormatRegistry.GetEntry(ImageFormat.JpegXs)!));

    // Given a codestream.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((width, height)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows the same.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format == ImageFormat.Png)
        Assert.That(FormatRegistry.Read(picture)!.ToRgba32().AsSpan().SequenceEqual(first.ToRgba32()), Is.True);
    }
  }

  [Test]
  public void ConvertBatch_PaintingsToAndFromPngAndJpeg() {
    using var scratch = new ScratchFolder("batch-procreate");
    var entry = FormatRegistry.GetEntry(ImageFormat.Procreate)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a painting.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Mask_Test_File.procreate"));
    var painting = FormatRegistry.Read(source)!;
    Assert.That((painting.Width, painting.Height), Is.EqualTo((2048, 2048)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows the painting.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format == ImageFormat.Png)
        Assert.That(FormatRegistry.Read(picture)!.ToRgba32().AsSpan().SequenceEqual(painting.ToRgba32()), Is.True);

      // And when that picture is converted back, then the painting has it as its layer.
      var paintings = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, paintings, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = paintings.GetFiles("*.procreate").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Procreate));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32().AsSpan().SequenceEqual(FormatRegistry.Read(picture)!.ToRgba32()), Is.True, format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_ClipStudioDocumentsToAndFromPngAndJpeg() {
    using var scratch = new ScratchFolder("batch-clip-studio");
    var entry = FormatRegistry.GetEntry(ImageFormat.ClipStudio)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a document of several layers.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "layers.clip"));
    var document = FormatRegistry.Read(source)!;
    Assert.That((document.Width, document.Height), Is.EqualTo((300, 260)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows the document.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format == ImageFormat.Png)
        Assert.That(FormatRegistry.Read(picture)!.ToRgba32().AsSpan().SequenceEqual(document.ToRgba32()), Is.True);

      // And when that picture is converted back, then the document has it as its layer.
      var documents = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, documents, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = documents.GetFiles("*.clip").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.ClipStudio));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32().AsSpan().SequenceEqual(FormatRegistry.Read(picture)!.ToRgba32()), Is.True, format.ToString());
    }
  }

  [TestCase(ImageFormat.Sai)]
  [TestCase(ImageFormat.Sai2)]
  public void ConvertBatch_SaiDocumentsToAndFromPngAndJpeg(ImageFormat kind) {
    using var scratch = new ScratchFolder("batch-" + kind);
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a picture that is clear in places.
    var pixels = new byte[90 * 70 * 4];
    for (var i = 0; i < pixels.Length; i += 4)
      if (i / 4 % 90 > 20)
        (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(i / 4 % 90), (byte)(i / 360), 200, (byte)(i / 4 % 90 > 50 ? 255 : 90));
    var source = new FileInfo(Path.Combine(scratch.Sub("source").FullName, "picture.png"));
    source.Directory!.Create();
    File.WriteAllBytes(source.FullName, FileFormat.Png.PngWriter.ToBytes(FileFormat.Png.PngFile.FromRawImage(new FileFormat.Core.RawImage { Width = 90, Height = 70, Format = FileFormat.Core.PixelFormat.Rgba32, PixelData = pixels })));

    // When it is converted to a document, then that is known by its content and shows the same.
    var documents = scratch.Sub("documents");
    var results = ConversionService.ConvertBatch([source], entry, documents, overwrite: true);
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var document = documents.GetFiles("*" + entry.PrimaryExtension).Single();
    Assert.That(FormatRegistry.DetectFromFile(document), Is.EqualTo(kind));
    Assert.That(FormatRegistry.Read(document)!.ToRgba32(), Is.EqualTo(pixels));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg }) {
      // And when the document is converted to a picture, then that shows it too.
      var target = scratch.Sub("to-" + format);
      var back = ConversionService.ConvertBatch([document], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      if (format == ImageFormat.Png)
        Assert.That(FormatRegistry.Read(target.GetFiles().Single())!.ToRgba32(), Is.EqualTo(pixels));
    }
  }

  [TestCase("TwoPages.odg", 2)]
  [TestCase("StarOffice.sxd", 1)]
  public void ConvertBatch_DrawingsToAndFromPngTiffAndJpeg(string name, int pages) {
    using var scratch = new ScratchFolder("batch-odg");
    var entry = FormatRegistry.GetEntry(ImageFormat.OpenDocumentDrawing)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a drawing of 20 by 20 cm.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(entry.GetImageCount!(source), Is.EqualTo(pages));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((756, 756)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows the first page.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgba32(), Is.EqualTo(first.ToRgba32()), format.ToString());

      // And when that picture is converted back, then the drawing has it as its page.
      var drawings = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, drawings, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = drawings.GetFiles("*.odg").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.OpenDocumentDrawing));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32(), Is.EqualTo(FormatRegistry.Read(picture)!.ToRgba32()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_AnsiAnimationToAndFromPng() {
    using var scratch = new ScratchFolder("batch-ansimation");
    var entry = FormatRegistry.GetEntry(ImageFormat.AnsiArt)!;

    // Given an animation of three pictures.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scenes.ans"));
    Assert.That(PageService.PageCount(source, entry), Is.EqualTo(3));

    // When its pictures are stored one by one, then each is a file of its own.
    var target = scratch.Sub("pages");
    var results = PageService.ExtractPages(source, entry, FormatRegistry.GetEntry(ImageFormat.Png)!, target, overwrite: true);
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var pages = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
    Assert.That(pages, Has.Length.EqualTo(3));

    for (var i = 0; i < pages.Length; ++i) {
      var page = FormatRegistry.Read(pages[i])!.ToRgb24();
      Assert.That(page, Is.EqualTo(PageService.LoadPage(source, entry, i)!.ToRgb24()), $"picture {i}");

      // And when one is converted back, then it is a still picture that looks the same.
      var back = ConversionService.ConvertBatch([pages[i]], entry, scratch.Sub("back-" + i), overwrite: true).Single();
      Assert.That(back.Succeeded, Is.True, back.Message);
      var written = scratch.Sub("back-" + i).GetFiles("*.ans").Single();
      Assert.That((PageService.PageCount(written, entry), FormatRegistry.Read(written)!.Width), Is.EqualTo((1, 640)));
      if (i == 0)
        Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(page));
    }
  }

  [TestCase("colours.ans", ImageFormat.AnsiArt)]
  [TestCase("lines.nfo", ImageFormat.Nfo)]
  [TestCase("colours.adf", ImageFormat.Artworx)]
  [TestCase("runs.idf", ImageFormat.IceDraw)]
  [TestCase("plain.bin", ImageFormat.BinaryText)]
  [TestCase("codes.pcb", ImageFormat.PcBoard)]
  [TestCase("colours.tnd", ImageFormat.Tundra)]
  [TestCase("letters.tdf", ImageFormat.TheDrawFont)]
  [TestCase("letters.tlf", ImageFormat.FigletFont)]
  public void ConvertBatch_TextScreenToAndFromPngTiffAndJpeg(string name, ImageFormat screen) {
    using var scratch = new ScratchFolder("batch-text-screen");
    var entry = FormatRegistry.GetEntry(screen)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows the screen.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      Assert.That((FormatRegistry.Read(picture)!.Width, FormatRegistry.Read(picture)!.Height), Is.EqualTo((first.Width, first.Height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());

      // And when that picture is converted back, then the screen shows it again, exactly unless it went through JPEG.
      var screens = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, screens, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = screens.GetFiles("*" + entry.PrimaryExtension).Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(screen));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((first.Width, first.Height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());
    }
  }

  [TestCase("cropped-pictures.vsdx")]
  [TestCase("Visio5TextFieldsWithUnits.vsd")]
  public void ConvertBatch_VisioToAndFromPngTiffAndJpeg(string name) {
    using var scratch = new ScratchFolder("batch-visio");
    var entry = FormatRegistry.GetEntry(ImageFormat.Visio)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    Assert.That(first.Width * first.Height, Is.GreaterThan(1));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows the first page.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgba32(), Is.EqualTo(first.ToRgba32()), format.ToString());

      // And when that picture is converted back, then the drawing has it as its page.
      var drawings = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, drawings, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = drawings.GetFiles("*.vsdx").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Visio));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32(), Is.EqualTo(FormatRegistry.Read(picture)!.ToRgba32()), format.ToString());
    }
  }

  [TestCase("Brushes.emf", 240, 180)]
  [TestCase("TestEmfPlusFillClosedCurve.emf", 968, 484)]
  public void ConvertBatch_EmfPlusToAndFromPngTiffAndJpeg(string name, int width, int height) {
    using var scratch = new ScratchFolder("batch-emf");
    var entry = FormatRegistry.GetEntry(ImageFormat.Emf)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a drawing made of EMF+ records.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((width, height)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then that shows the drawing.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgba32(), Is.EqualTo(first.ToRgba32()), format.ToString());

      // And when that picture is converted back, then the metafile shows the same, clear places included.
      var drawings = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, drawings, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = drawings.GetFiles("*.emf").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Emf));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((width, height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgba32(), Is.EqualTo(first.ToRgba32()), format.ToString());
    }
  }

  [TestCase("ecc-regular_latlon_surface.grib1", 16, 31)]
  [TestCase("gdal-two_bands_with_bitmap.grib2", 20, 20)]
  public void ConvertBatch_GribToAndFromPngTiffAndJpeg(string name, int width, int height) {
    using var scratch = new ScratchFolder("batch-grib");
    var entry = FormatRegistry.GetEntry(ImageFormat.Grib)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a file of one of the editions, with one field or with several.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    var first = FormatRegistry.Read(source)!;
    Assert.That((first.Width, first.Height), Is.EqualTo((width, height)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to pictures, then the first shows the first field.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());

      // And when that picture is converted back, then the field draws the same picture.
      var fields = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], entry, fields, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = fields.GetFiles("*.grib").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.Grib));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((width, height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(first.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_NetCdfToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-netcdf");
    var netCdf = FormatRegistry.GetEntry(ImageFormat.NetCdf)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(netCdf));

    // Given a file of two variables, which opens as the picture of the first.
    var source = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "two_vars_scale_offset.nc"));
    var values = FormatRegistry.Read(source)!;
    Assert.That((values.Width, values.Height), Is.EqualTo((21, 21)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to pictures, then the first one shows the first variable.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());

      // And when that picture is converted to netCDF, then the file draws the same picture.
      var files = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], netCdf, files, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = files.GetFiles("*.nc").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.NetCdf));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((21, 21)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_ArcInfoAsciiGridToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-aaigrid");
    var gridEntry = FormatRegistry.GetEntry(ImageFormat.ArcInfoAsciiGrid)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(gridEntry));

    // Given a real grid of whole numbers, which opens as a grey picture of them.
    var grid = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "byte.tif.grd"));
    var heights = FormatRegistry.Read(grid)!;
    Assert.That((heights.Width, heights.Height), Is.EqualTo((20, 20)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the grid.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([grid], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var converted = FormatRegistry.Read(picture)!;
      if (format != ImageFormat.Jpeg)
        Assert.That(converted.ToRgb24(), Is.EqualTo(heights.ToRgb24()), format.ToString());

      // And when that picture is converted to a grid, then the grid draws the same picture.
      var grids = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], gridEntry, grids, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = grids.GetFiles("*.asc").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.ArcInfoAsciiGrid));
      Assert.That((FormatRegistry.Read(written)!.Width, FormatRegistry.Read(written)!.Height), Is.EqualTo((20, 20)));
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(heights.ToRgb24()), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_PngToErdasImagineAndBack_KeepsEveryPixel() {
    using var scratch = new ScratchFolder("batch-hfa");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("img");
    var destination = scratch.Sub("out");

    var picture = ViewerTestPictures.Flat(71, 66, 0, 0, 0);
    for (var y = 0; y < picture.Height; ++y)
    for (var x = 0; x < picture.Width; ++x) {
      var at = (y * picture.Width + x) * 4;
      picture.PixelData[at] = (byte)(x * 3);
      picture.PixelData[at + 1] = (byte)(y * 3);
      picture.PixelData[at + 2] = (byte)(x ^ y);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "scene.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toImg = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.ErdasImagine)!, middle, overwrite: true);
    Assert.That(toImg.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var img = middle.GetFiles("*.img").Single();
    Assert.That(FormatRegistry.DetectFromFile(img), Is.EqualTo(ImageFormat.ErdasImagine));

    var toPng = ConversionService.ConvertBatch([img], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);

    var expected = picture.ToRgb24();
    Assert.That(FormatRegistry.Read(img)!.ToRgb24(), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(), Is.EqualTo(expected));
  }

  [Test]
  public void ConvertBatch_SrtmTileToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-srtm");
    var tileEntry = FormatRegistry.GetEntry(ImageFormat.SrtmHgt)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(tileEntry));

    // Given a tile with heights below the sea and posts without data.
    var tile = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "S01E006.hgt.gz"));
    var heights = FormatRegistry.Read(tile)!;
    Assert.That((heights.Width, heights.Height, heights.HasAlpha), Is.EqualTo((1201, 1201, true)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the tile.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([tile], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      if (format != ImageFormat.Jpeg)
        Assert.That(FormatRegistry.Read(picture)!.ToRgb24().AsSpan().SequenceEqual(heights.ToRgb24()), Is.True, format.ToString());

      // And when that picture is converted to a tile, then the tile opens at the same size.
      var tiles = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], tileEntry, tiles, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = tiles.GetFiles("*.hgt").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.SrtmHgt));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((1201, 1201)));

      // A PNG carries the range of the heights along, so nothing is lost on the way.
      if (format == ImageFormat.Png)
        Assert.That(again.PixelData.AsSpan().SequenceEqual(heights.PixelData), Is.True);
    }
  }

  [Test]
  public void ConvertBatch_FreeSurferVolumeToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-mgh");
    var volumeEntry = FormatRegistry.GetEntry(ImageFormat.FreeSurferMgh)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(volumeEntry));

    // Given a volume of two frames of three slices with numbers below zero.
    var volume = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "short.mgz"));
    Assert.That(volumeEntry.GetImageCount!(volume), Is.EqualTo(6));
    Assert.That(ThumbnailDecoder.Decode(volume, 96), Is.Not.Null);
    var slice = FormatRegistry.Read(volume)!;
    Assert.That((slice.Width, slice.Height), Is.EqualTo((7, 5)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows its first slice.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([volume], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var shown = FormatRegistry.Read(picture)!;
      Assert.That((shown.Width, shown.Height), Is.EqualTo((7, 5)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgb24(), Is.EqualTo(slice.ToRgb24()), format.ToString());

      // And when that picture is converted to a volume, then the volume opens at the same size.
      var volumes = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], volumeEntry, volumes, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = volumes.GetFiles("*.mgh").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.FreeSurferMgh));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((7, 5)));

      // A PNG carries the range of the volume along, so the numbers themselves come back.
      if (format == ImageFormat.Png)
        Assert.That(FileFormat.FreeSurferMgh.FreeSurferMghReader.FromFile(written).Voxels,
          Is.EqualTo(FileFormat.FreeSurferMgh.FreeSurferMghReader.FromFile(volume).Voxels[..(7 * 5 * 2)]));
    }
  }

  [TestCase("short.gipl", ImageFormat.Gipl, ".gipl", 7, 5, 3)]
  [TestCase("uint16le-negative.mif", ImageFormat.MrTrix, ".mif", 7, 5, 3)]
  [TestCase("short-binary.vtk", ImageFormat.VtkImage, ".vti", 7, 5, 3)]
  [TestCase("short-neurological.v", ImageFormat.Ecat, ".v", 4, 3, 4)]
  [TestCase("phantom_EPI_asc_CLEAR_2_1.PAR", ImageFormat.ParRec, ".par", 64, 64, 27)]
  public void ConvertBatch_ScientificVolumeToAndFromPngTiffAndJpeg(string name, ImageFormat volumeFormat, string extension, int width, int height, int slices) {
    using var scratch = new ScratchFolder("batch-" + volumeFormat);
    var volumeEntry = FormatRegistry.GetEntry(volumeFormat)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(volumeEntry));

    // Given a volume of several slices.
    var volume = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FormatRegistry.DetectFromFile(volume), Is.EqualTo(volumeFormat));
    Assert.That(volumeEntry.GetImageCount!(volume), Is.EqualTo(slices));
    Assert.That(ThumbnailDecoder.Decode(volume, 96), Is.Not.Null);
    var slice = FormatRegistry.Read(volume)!;
    Assert.That((slice.Width, slice.Height), Is.EqualTo((width, height)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows its first slice.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([volume], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var shown = FormatRegistry.Read(picture)!;
      Assert.That((shown.Width, shown.Height), Is.EqualTo((width, height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgb24(), Is.EqualTo(slice.ToRgb24()), format.ToString());

      // And when that picture is converted to a volume, then the volume opens at the same size.
      var volumes = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], volumeEntry, volumes, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = volumes.GetFiles("*" + extension).Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(volumeFormat), format.ToString());
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((width, height)), format.ToString());
    }
  }

  [Test]
  public void SrtmTileThatOpensLikeAJpeg_StillGetsAThumbnail() {
    using var scratch = new ScratchFolder("srtm-thumb");
    var posts = Enumerable.Range(0, 1201 * 1201).Select(static i => (short)(i % 1201)).ToArray();
    ((short[])[-40, -40, -39, -39]).CopyTo(posts, 0);
    var file = new FileInfo(Path.Combine(scratch.Sub("tile").FullName, "N01E001.hgt"));
    file.Directory!.Create();
    File.WriteAllBytes(file.FullName, FileFormat.SrtmHgt.SrtmHgtWriter.ToBytes(FileFormat.SrtmHgt.SrtmHgtFile.Create(1201, 1201, posts)));
    Assert.That(ThumbnailDecoder.Decode(file, 96), Is.Not.Null);
  }

  [TestCase(false)]
  [TestCase(true)]
  public void ConvertBatch_PngToKroAndBackThroughPngAndTiff_KeepsEveryPixel(bool alpha) {
    using var scratch = new ScratchFolder("batch-kro");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("kro");
    var destination = scratch.Sub("out");

    var picture = ViewerTestPictures.Flat(37, 23, 0, 0, 0);
    for (var y = 0; y < picture.Height; ++y)
    for (var x = 0; x < picture.Width; ++x) {
      var at = (y * picture.Width + x) * 4;
      picture.PixelData[at] = (byte)(x * 7);
      picture.PixelData[at + 1] = (byte)(y * 11);
      picture.PixelData[at + 2] = (byte)(x ^ y);
      picture.PixelData[at + 3] = alpha ? (byte)(255 - x - y) : (byte)255;
    }

    var png = new FileInfo(Path.Combine(source.FullName, "scene.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toKro = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.Kro)!, middle, overwrite: true);
    Assert.That(toKro.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var kro = middle.GetFiles("*.kro").Single();
    Assert.That(FormatRegistry.DetectFromFile(kro), Is.EqualTo(ImageFormat.Kro));

    foreach (var target in new[] { ImageFormat.Png, ImageFormat.Tiff }) {
      var results = ConversionService.ConvertBatch([kro], FormatRegistry.GetEntry(target)!, destination, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    }

    var expected = picture.ToRgba32();
    Assert.That(FormatRegistry.Read(kro)!.ToRgba32(), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgba32(), Is.EqualTo(expected));

    // The registry's TIFF writer keeps no alpha, so TIFF is held to what it keeps of the original picture.
    var direct = FormatRegistry.Read(FormatRegistry.Write(picture, ImageFormat.Tiff)!)!.ToRgba32();
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.tif*").Single())!.ToRgba32(), Is.EqualTo(direct));
  }

  [Test]
  public void ConvertBatch_KodakDcsTiffToPng_DevelopsTheSensorNotTheTiff() {
    using var scratch = new ScratchFolder("batch-kodak");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");

    // A DCS 460-style file: TIFF magic, one eight-bit mosaic strip, two masked columns each side.
    const int width = 24, height = 16;
    var entries = new List<(ushort Tag, ushort Type, int Count, int Value)>();
    var tail = new List<byte>();
    const int directory = 8;
    var make = "Kodak\0"u8.ToArray();
    var model = "DCS460D\0"u8.ToArray();
    var valuesAt = directory + 2 + 12 * 10 + 4;
    int Place(byte[] bytes) { var at = valuesAt + tail.Count; tail.AddRange(bytes); return at; }
    var makeAt = Place(make);
    var modelAt = Place(model);
    var mosaic = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      mosaic[y * width + x] = (byte)(20 + x * 8 + y * 3);
    var stripAt = Place(mosaic);
    entries.AddRange([
      (256, 4, 1, width), (257, 4, 1, height), (258, 3, 1, 8), (259, 3, 1, 1), (262, 3, 1, 1),
      (271, 2, make.Length, makeAt), (272, 2, model.Length, modelAt), (273, 4, 1, stripAt), (277, 3, 1, 1), (279, 4, 1, mosaic.Length),
    ]);
    var bytes = new byte[valuesAt + tail.Count];
    "II"u8.CopyTo(bytes);
    bytes[2] = 42;
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), directory);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(directory), (ushort)entries.Count);
    for (var i = 0; i < entries.Count; ++i) {
      var at = directory + 2 + 12 * i;
      System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), entries[i].Tag);
      System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 2), entries[i].Type);
      System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 4), entries[i].Count);
      System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 8), entries[i].Value);
    }
    tail.CopyTo(bytes, valuesAt);
    var raw = new FileInfo(Path.Combine(source.FullName, "capture.tif"));
    File.WriteAllBytes(raw.FullName, bytes);

    Assert.That(FormatRegistry.DetectFromFile(raw), Is.EqualTo(ImageFormat.CameraRaw));
    var results = ConversionService.ConvertBatch([raw], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);

    var developed = FormatRegistry.Read(raw)!;
    var png = FormatRegistry.Read(destination.GetFiles("*.png").Single())!;
    Assert.That((png.Width, png.Height), Is.EqualTo((width - 4, height)));
    Assert.That(png.ToRgb24(), Is.EqualTo(developed.ToRgb24()));
  }

  [Test]
  public void ConvertBatch_PngToTealPaintAndBack_KeepsEveryPaletteColour() {
    using var scratch = new ScratchFolder("batch-tealpaint");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("pdb");
    var destination = scratch.Sub("out");

    // Colours of the Palm 256-colour palette TealPaint stores, over more than one 160 × 160 tile.
    var picture = ViewerTestPictures.Flat(203, 171, 0, 0, 0);
    var palette = FileFormat.TealPaint.TealPaintPalette.Rgb;
    for (var p = 0; p < picture.Width * picture.Height; ++p) {
      var index = (p * 7 + p / picture.Width) % 230;
      picture.PixelData[p * 4] = palette[index * 3 + 2];
      picture.PixelData[p * 4 + 1] = palette[index * 3 + 1];
      picture.PixelData[p * 4 + 2] = palette[index * 3];
    }

    var png = new FileInfo(Path.Combine(source.FullName, "scene.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toPdb = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.TealPaint)!, middle, overwrite: true);
    Assert.That(toPdb.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var pdb = middle.GetFiles("*.pdb").Single();
    Assert.That(FormatRegistry.DetectFromFile(pdb), Is.EqualTo(ImageFormat.TealPaint));

    var toPng = ConversionService.ConvertBatch([pdb], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  public void ConvertBatch_PngToSpriteMasterAndBack_KeepsEveryColourThroughItsPalette() {
    using var scratch = new ScratchFolder("batch-spritemaster");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("spr");
    var destination = scratch.Sub("out");

    // Bands of six-bit VGA colours, so the run-length coding has runs to find and the .ARY palette has to carry them.
    var picture = ViewerTestPictures.Flat(97, 43, 0, 0, 0);
    for (var p = 0; p < picture.Width * picture.Height; ++p) {
      var band = p / picture.Width / 4 + p % picture.Width / 20;
      picture.PixelData[p * 4] = (byte)(band * 4 % 64 * 4);
      picture.PixelData[p * 4 + 1] = (byte)(band * 9 % 64 * 4);
      picture.PixelData[p * 4 + 2] = (byte)(252 - band * 4);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "sprite.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toSpr = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.SpriteMaster)!, middle, overwrite: true);
    Assert.That(toSpr.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var spr = middle.GetFiles("*.spr").Single();
    Assert.That(middle.GetFiles("*.ary"), Has.Length.EqualTo(1));
    Assert.That(FormatRegistry.DetectFromFile(spr), Is.EqualTo(ImageFormat.SpriteMaster));
    Assert.That(File.ReadAllBytes(spr.FullName)[0], Is.Not.Zero, "banded art is written compressed");

    var toPng = ConversionService.ConvertBatch([spr], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var restored = FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24();
    var expected = picture.ToRgb24();
    for (var i = 0; i < expected.Length; ++i)
      expected[i] = (byte)((expected[i] & 0xFC) | (expected[i] >> 6));
    Assert.That(restored, Is.EqualTo(expected));
  }

  [TestCase(ImageFormat.StosPp1, "*.pp1", 16)]
  [TestCase(ImageFormat.StosPp3, "*.pp3", 2)]
  [TestCase(ImageFormat.StosDaj, "*.daj", 4)]
  public void ConvertBatch_PngToPicturePackerAndBack_KeepsEveryPixel(ImageFormat format, string pattern, int colors) {
    using var scratch = new ScratchFolder("batch-stos-pp");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("pp");
    var destination = scratch.Sub("out");

    // Colours on the ST's 512-colour grid, as many as the layout holds, over a full 320 × 200 screen.
    ReadOnlySpan<byte> levels = [0, 36, 73, 109, 146, 182, 219, 255];
    var picture = ViewerTestPictures.Flat(320, 200, 0, 0, 0);
    for (var p = 0; p < 320 * 200; ++p) {
      var c = (p % 320 / 9 + p / 320 / 7) % colors;
      var grey = colors == 2;
      picture.PixelData[p * 4] = grey ? (byte)(c * 255) : levels[c * 5 % 8];
      picture.PixelData[p * 4 + 1] = grey ? (byte)(c * 255) : levels[c * 3 % 8];
      picture.PixelData[p * 4 + 2] = grey ? (byte)(c * 255) : levels[c / 2 % 8];
    }

    var png = new FileInfo(Path.Combine(source.FullName, "screen.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toPp = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(format)!, middle, overwrite: true);
    Assert.That(toPp.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var packed = middle.GetFiles(pattern).Single();
    Assert.That(FormatRegistry.DetectFromFile(packed), Is.EqualTo(format));

    var toPng = ConversionService.ConvertBatch([packed], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  public void ConvertBatch_PngToStosSpriteBankAndBack_KeepsColoursAndTransparency() {
    using var scratch = new ScratchFolder("batch-stos-mbk");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("mbk");
    var destination = scratch.Sub("out");

    ReadOnlySpan<byte> levels = [0, 36, 73, 109, 146, 182, 219, 255];
    var picture = ViewerTestPictures.Flat(48, 30, 0, 0, 0);
    for (var p = 0; p < 48 * 30; ++p) {
      // Four reds by four greens: the sixteen colours a low-resolution sprite bank holds.
      picture.PixelData[p * 4] = levels[p % 48 / 12 * 2];
      picture.PixelData[p * 4 + 1] = levels[p / 48 / 8 * 2 + 1];
      picture.PixelData[p * 4 + 3] = (byte)((p % 48 + p / 48) % 5 == 0 ? 0 : 255);
    }

    var png = new FileInfo(Path.Combine(source.FullName, "sprite.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var toMbk = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.StosBank)!, middle, overwrite: true);
    Assert.That(toMbk.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var mbk = middle.GetFiles("*.mbk").Single();
    Assert.That(FormatRegistry.DetectFromFile(mbk), Is.EqualTo(ImageFormat.StosBank));

    var toPng = ConversionService.ConvertBatch([mbk], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var restored = FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgba32();
    var expected = picture.ToRgba32();
    for (var p = 0; p < 48 * 30; ++p) {
      Assert.That(restored[p * 4 + 3], Is.EqualTo(expected[p * 4 + 3]), $"alpha of pixel {p}");
      if (expected[p * 4 + 3] != 0)
        Assert.That(restored.AsSpan(p * 4, 3).ToArray(), Is.EqualTo(expected.AsSpan(p * 4, 3).ToArray()), $"colour of pixel {p}");
    }
  }

  [Test]
  public void ConvertBatch_FlirThermalFrameToPng_KeepsTheSensorCounts() {
    using var scratch = new ScratchFolder("batch-flir");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");

    // One FFF frame: header, a directory of one raw data record, the record (byte-order mark 2, 5×3, counts).
    const int width = 5, height = 3;
    var file = new byte[0x40 + 0x20 + 0x20 + width * height * 2];
    "FFF\0"u8.CopyTo(file);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x14), 100);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x18), 0x40);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x1C), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x40), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x42), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x4C), 0x60);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x50), 0x20 + width * height * 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x60), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x62), width);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x64), height);
    for (var i = 0; i < width * height; ++i)
      System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x80 + 2 * i), (ushort)(15000 + 97 * i));
    var thermal = new FileInfo(Path.Combine(source.FullName, "frame.fff"));
    File.WriteAllBytes(thermal.FullName, file);

    Assert.That(FormatRegistry.DetectFromFile(thermal), Is.EqualTo(ImageFormat.Flir));
    var results = ConversionService.ConvertBatch([thermal], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);

    var png = FormatRegistry.Read(destination.GetFiles("*.png").Single())!;
    Assert.That((png.Width, png.Height, png.Format), Is.EqualTo((width, height, FileFormat.Core.PixelFormat.Gray16)));
    var counts = Enumerable.Range(0, width * height).Select(i => (png.PixelData[2 * i] << 8) | png.PixelData[2 * i + 1]);
    Assert.That(counts, Is.EqualTo(Enumerable.Range(0, width * height).Select(i => 15000 + 97 * i)));
  }

  [Test]
  public void ConvertBatch_SensorMosaicToRawDngAndOnToPng_DevelopsTheSamePicture() {
    using var scratch = new ScratchFolder("batch-dng");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");

    // A 12-bit Bayer mosaic in a ramp, saved as a raw DNG the way a camera writes one.
    const int width = 24, height = 16;
    var pixels = new byte[width * height * 2];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan((y * width + x) * 2), (ushort)(256 + x * 150 + y * 40));

    var mosaic = new FileFormat.Core.RawImage {
      Width = width, Height = height, Format = FileFormat.Core.PixelFormat.Cfa16, PixelData = pixels,
      CfaInfo = new(FileFormat.Core.RawCfaPattern.Rggb, 12),
    };
    var dng = new FileInfo(Path.Combine(source.FullName, "mosaic.dng"));
    Assert.That(FormatRegistry.Write(mosaic, ImageFormat.Dng, dng), Is.True);

    var results = ConversionService.ConvertBatch([dng], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);

    var developed = FormatRegistry.Read(dng)!;
    var png = FormatRegistry.Read(destination.GetFiles("*.png").Single())!;
    Assert.That((png.Width, png.Height), Is.EqualTo((width, height)));
    Assert.That(png.ToRgb24(), Is.EqualTo(developed.ToRgb24()));
  }

  [Test]
  public void ConvertBatch_CasioBayCaptureToPngAndBack_UsesTheActiveSensorArea() {
    using var scratch = new ScratchFolder("batch-bay");
    var source = scratch.Sub("in");
    var destination = scratch.Sub("out");

    // QV-2000UX: one byte per photosite, with the top two and bottom one rows masked.
    var data = new byte[1976352];
    for (var y = 0; y < 1211; ++y)
      for (var x = 0; x < 1632; ++x)
        data[y * 1632 + x] = (byte)(18 + (x + y) % 200);
    var bay = new FileInfo(Path.Combine(source.FullName, "capture.bay"));
    File.WriteAllBytes(bay.FullName, data);

    var folder = new FolderModel();
    folder.Open(source);
    Assert.That(folder.Files.Select(f => f.Name), Does.Contain("capture.bay"));

    var expected = FileFormat.CasioBay.CasioBayFile.ToRawImage(FileFormat.CasioBay.CasioBayFile.FromSpan(data));
    var results = ConversionService.ConvertBatch([bay], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var pngFile = destination.GetFiles("*.png").Single();
    var converted = FormatRegistry.Read(pngFile)!;
    Assert.That((converted.Width, converted.Height), Is.EqualTo((1632, 1208)));
    Assert.That(converted.ToRgb24(), Is.EqualTo(expected.ToRgb24()));

    var reencoded = scratch.Sub("reencoded");
    var bayResults = ConversionService.ConvertBatch([pngFile], FormatRegistry.GetEntry(ImageFormat.CasioBay)!, reencoded, overwrite: true);
    Assert.That(bayResults.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var written = reencoded.GetFiles("*.bay").Single();
    Assert.That(written.Length, Is.EqualTo(data.Length));
    Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.CasioBay));
    var capture = FileFormat.CasioBay.CasioBayFile.FromSpan(File.ReadAllBytes(written.FullName));
    Assert.That((capture.Model, capture.Width, capture.Height), Is.EqualTo(("QV-2000UX", converted.Width, converted.Height)));
  }

  [TestCase(0, 1, ".png", "picture.01.png")]
  [TestCase(9, 10, ".png", "picture.10.png")]
  [TestCase(0, 100, ".bmp", "picture.001.bmp")]
  [TestCase(99, 1000, ".bmp", "picture.0100.bmp")]
  public void PageFile_NumbersAPageSoItSortsBackIntoOrder(int page, int pageCount, string extension, string expected) {
    using var scratch = new ScratchFolder("page-name");

    var file = ConversionService.PageFile(scratch.Directory, "picture", page, pageCount, extension);

    Assert.That(file.Name, Is.EqualTo(expected));
  }

  [TestCase(ImageFormat.Png, ".png")]
  [TestCase(ImageFormat.Tiff, ".tiff")]
  [TestCase(ImageFormat.Jpeg, ".jpg")]
  public void Convert_QuickTakeSensorToOrdinaryImage(ImageFormat targetFormat, string extension) {
    using var scratch = new ScratchFolder("quicktake-conversion");
    const int width = 320, height = 240, offset = 736;
    var bytes = new byte[offset + width * height * 3 / 8];
    "qktk"u8.CopyTo(bytes);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(544), height);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(546), width);
    bytes.AsSpan(offset).Fill(0xff);
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "photo.qtk"));
    File.WriteAllBytes(source.FullName, bytes);

    Assert.That(FormatRegistry.DetectFromFile(source), Is.EqualTo(ImageFormat.QuickTake));
    var expected = FormatRegistry.Read(source);
    Assert.That(expected, Is.Not.Null);
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "photo" + extension));
    var result = ConversionService.Convert(source, FormatRegistry.GetEntry(targetFormat)!, target, overwrite: true);
    Assert.That(result.Succeeded, Is.True, result.Message);
    target.Refresh();
    var actual = FormatRegistry.Read(target);
    Assert.That(actual, Is.Not.Null);
    Assert.That((actual!.Width, actual.Height), Is.EqualTo((width, height)));
    if (targetFormat != ImageFormat.Jpeg)
      Assert.That(actual.ToRgb24(), Is.EqualTo(expected!.ToRgb24()));
  }

  /// <summary>The numbers of the first section of a stack, as the format's own reader has them.</summary>
  private static byte[] _FirstSection(ImageFormat format, FileInfo file) => format switch {
    ImageFormat.DeltaVision => FileFormat.DeltaVision.DeltaVisionReader.FromFile(file) is var dv ? dv.Voxels[..(dv.Width * dv.Height * 2)] : [],
    ImageFormat.PrincetonSpe => FileFormat.PrincetonSpe.PrincetonSpeReader.FromFile(file) is var spe ? spe.Data[..(spe.Width * spe.Height * 2)] : [],
    ImageFormat.ImagicStack => FileFormat.ImagicStack.ImagicStackReader.FromFile(file) is var imagic ? imagic.Voxels[..(imagic.Width * imagic.Height * 2)] : [],
    _ => [],
  };

  [TestCase(ImageFormat.Spider, "stack-of-5.spi", 5)]
  [TestCase(ImageFormat.DeltaVision, "wzt-int16.dv", 6)]
  [TestCase(ImageFormat.PrincetonSpe, "spe2-int16.spe", 2)]
  [TestCase(ImageFormat.ImagicStack, "stack-intg.hed", 3)]
  public void ConvertBatch_MicroscopeStackToAndFromPngTiffAndJpeg(ImageFormat stackFormat, string name, int sections) {
    using var scratch = new ScratchFolder("batch-" + stackFormat);
    var stackEntry = FormatRegistry.GetEntry(stackFormat)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(stackEntry));

    // Given a stack of sections whose numbers are measurements.
    var stack = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FormatRegistry.DetectFromFile(stack), Is.EqualTo(stackFormat));
    Assert.That(stackEntry.GetImageCount!(stack), Is.EqualTo(sections));
    Assert.That(ThumbnailDecoder.Decode(stack, 96), Is.Not.Null);
    var slice = FormatRegistry.Read(stack)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows its first section.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([stack], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var shown = FormatRegistry.Read(picture)!;
      Assert.That((shown.Width, shown.Height), Is.EqualTo((slice.Width, slice.Height)), format.ToString());
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgb24(), Is.EqualTo(slice.ToRgb24()), format.ToString());

      // And when that picture is converted back, then the stack opens at the same size.
      var stacks = scratch.Sub("from-" + format);
      var back = ConversionService.ConvertBatch([picture], stackEntry, stacks, overwrite: true);
      Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = stacks.GetFiles("*" + stackEntry.PrimaryExtension).Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(stackFormat), format.ToString());
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((slice.Width, slice.Height)), format.ToString());

      // A PNG carries the type and range along, so whole numbers come back as they were.
      if (format == ImageFormat.Png)
        Assert.That(_FirstSection(stackFormat, written), Is.EqualTo(_FirstSection(stackFormat, stack)), format.ToString());
    }
  }

  [Test]
  public void ConvertBatch_TiaSeriesToPng_ShowsEveryElementsSize() {
    using var scratch = new ScratchFolder("batch-ser");
    var series = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "images-210_1.ser"));
    Assert.That(FormatRegistry.DetectFromFile(series), Is.EqualTo(ImageFormat.TiaSeries));
    Assert.That(FormatRegistry.GetEntry(ImageFormat.TiaSeries)!.GetImageCount!(series), Is.EqualTo(3));
    Assert.That(ThumbnailDecoder.Decode(series, 96), Is.Not.Null);
    var results = ConversionService.ConvertBatch([series], FormatRegistry.GetEntry(ImageFormat.Png)!, scratch.Sub("png"), overwrite: true);
    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var shown = FormatRegistry.Read(scratch.Sub("png").GetFiles().Single())!;
    Assert.That((shown.Width, shown.Height), Is.EqualTo((9, 6)));
  }

  [TestCase(ImageFormat.LabEyeIm, "*.im")]
  [TestCase(ImageFormat.Gould, "*.gould")]
  [TestCase(ImageFormat.Hips, "*.hips")]
  [TestCase(ImageFormat.Vista, "*.v")]
  [TestCase(ImageFormat.Kontron, "*.img")]
  public void ConvertBatch_PngToScientificGreyFormatAndBack_KeepsEveryPixel(ImageFormat format, string pattern) {
    using var scratch = new ScratchFolder("batch-" + format);
    var source = scratch.Sub("in");
    var middle = scratch.Sub("middle");
    var destination = scratch.Sub("out");

    var picture = ViewerTestPictures.Flat(23, 17, 0, 0, 0);
    for (var i = 0; i < picture.Width * picture.Height; ++i)
      picture.PixelData[i * 4] = picture.PixelData[i * 4 + 1] = picture.PixelData[i * 4 + 2] = (byte)(i * 7);

    var png = new FileInfo(Path.Combine(source.FullName, "scan.png"));
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Png, png), Is.True);

    var there = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(format)!, middle, overwrite: true);
    Assert.That(there.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var written = middle.GetFiles(pattern).Single();
    Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(format));

    var back = ConversionService.ConvertBatch([written], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(back.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);

    var expected = picture.ToRgb24();
    Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(), Is.EqualTo(expected));
  }
}
