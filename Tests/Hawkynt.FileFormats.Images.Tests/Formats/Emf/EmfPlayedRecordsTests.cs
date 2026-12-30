using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Emf;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Emf.Tests;

/// <summary>Metafiles are played: real ones as other programs draw them, made-up ones as their records say.</summary>
[TestFixture]
public sealed class EmfPlayedRecordsTests {

  private static readonly string _FIXTURES = Path.Combine(AppContext.BaseDirectory, "EmfFixtures");

  private static byte[] _File(string name) => File.ReadAllBytes(Path.Combine(_FIXTURES, name + ".emf"));

  /// <summary>The picture, as it looks on white.</summary>
  private static (int Width, int Height, byte[] Rgb) _OnWhite(RawImage image) {
    var pixels = PixelConverter.Convert(image, PixelFormat.Rgba32).PixelData;
    var result = new byte[pixels.Length / 4 * 3];
    for (int from = 0, to = 0; from < pixels.Length; from += 4, to += 3)
      for (var i = 0; i < 3; ++i)
        result[to + i] = (byte)((pixels[from + i] * pixels[from + 3] + 255 * (255 - pixels[from + 3]) + 127) / 255);

    return (image.Width, image.Height, result);
  }

  private static RawImage _Read(string name) => EmfFile.ToRawImage(EmfReader.FromBytes(_File(name)));

  // The last number is how far the two may lie apart: smoothed edges differ by a little, text by its face.
  [TestCase("TestEmfPlusSave", "LibreOffice", 1)]
  [TestCase("TestEmfPlusSetPageTransform", "LibreOffice", 1)]
  [TestCase("TestEmfPlusFillRectsOverlap", "LibreOffice", 1)]
  [TestCase("TestEmfPlusGetDC2", "LibreOffice", 1)]
  [TestCase("TestEmfPlusBrushPathGradientMultiSurroundColor", "LibreOffice", 2)]
  [TestCase("TestEmfPlusDrawLineWithCaps", "LibreOffice", 5)]
  [TestCase("TestEmfPlusDrawPathWithMiterLimit", "LibreOffice", 2)]
  [TestCase("TestEmfPlusDrawCurve", "LibreOffice", 2)]
  [TestCase("TestEmfPlusFillClosedCurve", "LibreOffice", 2)]
  [TestCase("TestDrawImagePointsTypeBitmap", "LibreOffice", 1)]
  [TestCase("TestRestoreDC", "LibreOffice", 3)]
  [TestCase("TestPolyFillModeWinding", "LibreOffice", 4)]
  [TestCase("TestArcStartPointEqualEndPoint", "LibreOffice", 1)]
  [TestCase("TestEmfPolydraw", "LibreOffice", 3)]
  [TestCase("TestSmallTextOutAnsi", "LibreOffice", 6)]
  [TestCase("TestExtTextOutOpaqueAndClipTransform", "LibreOffice", 4)]
  [TestCase("TestExtTextOutScaleGM_COMPATIBLE", "Wine", 1)]
  [TestCase("TestFillRegion", "Wine", 1)]
  [TestCase("TestHatchedBrush", "Wine", 1)]
  [TestCase("TestHatchedPen", "Wine", 1)]
  [TestCase("TestExcludeClipRect", "Wine", 1)]
  [TestCase("TestEmfPlusDrawPathWithCustomCap", "Wine", 1)]
  [TestCase("TestSetArcDirection", "Wine", 4.5)]
  [TestCase("TestPolylinetoCloseStroke", "Wine", 4.5)]
  [TestCase("Clips", "LibreOffice", 9)]
  [TestCase("Copying", "Wine", 7)]
  [Category("Integration")]
  public void Read_LooksAsAnotherProgramDrawsIt(string name, string program, double most) {
    var (width, height, pixels) = _OnWhite(_Read(name));
    var expected = PixelConverter.Convert(PngFile.ToRawImage(PngReader.FromBytes(File.ReadAllBytes(Path.Combine(_FIXTURES, $"{name}.{program}.png")))), PixelFormat.Rgb24);

    var block = Math.Max(1, (Math.Max(width, height) + 159) / 160);
    Assert.That((width / block, height / block), Is.EqualTo((expected.Width, expected.Height)));
    double error = 0, ink = 0;
    for (var y = 0; y < expected.Height; ++y)
    for (var x = 0; x < expected.Width; ++x)
    for (var i = 0; i < 3; ++i) {
      var sum = 0;
      for (var v = 0; v < block; ++v)
      for (var h = 0; h < block; ++h)
        sum += pixels[((y * block + v) * width + x * block + h) * 3 + i];

      var want = expected.PixelData[(y * expected.Width + x) * 3 + i];
      error += Math.Pow((double)sum / (block * block) - want, 2);
      ink += Math.Pow(255 - want, 2);
    }

    error = Math.Sqrt(error / expected.PixelData.Length);
    TestContext.Out.WriteLine($"{name}: {error:0.00} from {program}");
    Assert.That(ink, Is.GreaterThan(0), "the other program drew something");
    Assert.That(error, Is.LessThanOrEqualTo(most));
  }

  // Each place and colour follows from the numbers in make_fixtures.py; 0 is a place left clear.
  [TestCase("Shapes", 40, 30, 0xFFE02020, TestName = "FillEllipse")]
  [TestCase("Shapes", 110, 10, 0xFF2040D0, TestName = "DrawEllipse, its edge")]
  [TestCase("Shapes", 110, 30, 0x00000000, TestName = "DrawEllipse, its middle")]
  [TestCase("Shapes", 183, 40, 0xFF20A040, TestName = "FillPie")]
  [TestCase("Shapes", 165, 60, 0xFF2040D0, TestName = "DrawRects")]
  [TestCase("Shapes", 125, 140, 0xFFF0C020, TestName = "FillClosedCurve")]
  [TestCase("CompactPaths", 60, 50, 0xFFE02020, TestName = "FillPath of steps")]
  [TestCase("CompactPaths", 160, 20, 0xFF000000, TestName = "DrawPath of 16-bit points and runs of kinds")]
  [TestCase("CompactPaths", 160, 50, 0x00000000, TestName = "DrawPath, its middle")]
  [TestCase("CompactPaths", 50, 130, 0xFF2040D0, TestName = "FillPolygon of steps")]
  [TestCase("Pictures", 30, 14, 0xFF3C0000, TestName = "DrawImage of plain pixels")]
  [TestCase("Pictures", 104, 14, 0xFF3C0000, TestName = "DrawImage of an embedded PNG in several parts")]
  [TestCase("Pictures", 166, 18, 0xFF3C28C8, TestName = "DrawImage of a part of a PNG")]
  [TestCase("Pictures", 144, 122, 0xFFC8B4C8, TestName = "DrawImage of 24-bit pixels")]
  [TestCase("PictureSmooth", 10, 10, 0x00000000, TestName = "DrawImage with a margin")]
  [TestCase("Brushes", 151, 30, 0xFFDE2022, TestName = "Linear gradient, its beginning")]
  [TestCase("Brushes", 190, 30, 0xFF803078, TestName = "Linear gradient, its middle")]
  [TestCase("Brushes", 229, 30, 0xFF2240CE, TestName = "Linear gradient, its end")]
  [TestCase("Brushes", 128, 80, 0xFF26A13F, TestName = "Linear gradient of several colours")]
  [TestCase("Brushes", 170, 140, 0xFFFEFBFB, TestName = "Path gradient, its centre")]
  [TestCase("Brushes", 228, 140, 0xFFE12626, TestName = "Path gradient, its edge")]
  [TestCase("Pens", 120, 80, 0x00000000, TestName = "Compound line, its gap")]
  [TestCase("Pens", 120, 76, 0xFF000000, TestName = "Compound line, its first part")]
  [TestCase("Pens", 207, 156, 0xFFE02020, TestName = "Arrow at the end of a line")]
  [TestCase("Pens", 167, 120, 0x00000000, TestName = "Line inside its rectangle")]
  [TestCase("State", 15, 15, 0xFFE02020, TestName = "FillRects")]
  [TestCase("State", 15, 55, 0xFFF0C020, TestName = "Restore of the outer state")]
  [TestCase("State", 130, 70, 0xFFE02020, TestName = "BeginContainer from one box to another")]
  [TestCase("State", 15, 95, 0xFF2040D0, TestName = "BeginContainerNoParams")]
  [TestCase("State", 60, 100, 0xFF20A040, TestName = "SetPageTransform in millimetres")]
  [TestCase("State", 165, 140, 0xFF000000, TestName = "SetPageTransform in points")]
  [TestCase("Rasters", 14, 14, 0xFFDC0000, TestName = "StretchDIBits")]
  [TestCase("Rasters", 15, 75, 0xFFF0A030, TestName = "BitBlt of the pattern")]
  [TestCase("Rasters", 130, 75, 0xFF0F5FCF, TestName = "BitBlt of pattern and surface")]
  [TestCase("Areas", 12, 30, 0xFFFA0005, TestName = "GradientFill")]
  [TestCase("Areas", 50, 150, 0xFF208020, TestName = "FillRgn")]
  [TestCase("Areas", 82, 145, 0xFF208020, TestName = "FrameRgn, its edge")]
  [TestCase("Areas", 105, 145, 0x00000000, TestName = "FrameRgn, its middle")]
  [TestCase("PlainLines", 130, 60, 0xFF808080, TestName = "Rectangle inside its frame")]
  [Category("Unit")]
  public void Play_DrawsWhatTheRecordSays(string name, int x, int y, long expected) {
    var image = PixelConverter.Convert(_Read(name), PixelFormat.Rgba32);
    Assert.That((image.Width, image.Height), Is.EqualTo((240, 180)));

    var pixel = image.PixelData.AsSpan((y * image.Width + x) * 4, 4);
    if (expected >> 24 == 0) {
      Assert.That(pixel[3], Is.Zero, $"the place is clear, not {Convert.ToHexString(pixel)}");
      return;
    }

    for (var i = 0; i < 4; ++i)
      Assert.That((int)pixel[i], Is.EqualTo((int)(expected >> (i == 3 ? 24 : 16 - 8 * i)) & 0xFF).Within(3), $"channel {i} of {Convert.ToHexString(pixel)}");
  }

  [TestCase("Text", 5, 5, 230, 30, TestName = "DrawString to the left")]
  [TestCase("Text", 5, 95, 110, 80, TestName = "DrawString in several lines")]
  [TestCase("Text", 128, 100, 60, 26, TestName = "DrawDriverString")]
  [TestCase("PlainText", 8, 3, 70, 20, TestName = "ExtTextOutW")]
  [Category("Unit")]
  public void Play_SetsTextIntoItsPlace(string name, int left, int top, int width, int height) {
    var image = PixelConverter.Convert(_Read(name), PixelFormat.Rgba32);
    var ink = new List<(int X, int Y)>();
    for (var y = top; y < top + height; ++y)
    for (var x = left; x < left + width; ++x)
      if (image.PixelData[(y * image.Width + x) * 4 + 3] > 128)
        ink.Add((x, y));

    Assert.That(ink, Has.Count.GreaterThan(100));
  }

  [Test]
  [Category("Unit")]
  public void Read_TextThatDoesNotFit_GoesOnSeveralLines() {
    var image = PixelConverter.Convert(_Read("Text"), PixelFormat.Rgba32);
    var rows = Enumerable.Range(95, 80).Select(y => Enumerable.Range(0, 118).Any(x => image.PixelData[(y * image.Width + x) * 4 + 3] > 128)).ToArray();
    var lines = Enumerable.Range(1, rows.Length - 1).Count(i => rows[i] && !rows[i - 1]);

    Assert.That(lines, Is.GreaterThanOrEqualTo(3));
  }

  [Test]
  [Category("Unit")]
  public void Read_DualFile_ShowsTheEmfPlusRecordsAndWithoutThemThePlainOnes() {
    // Given a file whose EMF+ records show a half clear red picture and whose plain ones a blue one.
    byte[] red = [255, 0, 0, 128, 255, 0, 0, 128];
    var file = EmfWriter.ToBytes(EmfFile.FromRawImage(new() { Width = 2, Height = 1, Format = PixelFormat.Rgba32, PixelData = red }));
    var plain = file.Length - 20 - 8;
    foreach (var at in new[] { plain, plain + 3 })
      (file[at], file[at + 1], file[at + 2]) = (255, 0, 0);

    // When it is read, then the red one is shown.
    Assert.That(EmfReader.FromBytes(file).PixelData, Is.EqualTo(red));

    // And when the EMF+ records are not marked as such, then the blue one is.
    file[file.AsSpan().IndexOf("EMF+"u8)] = (byte)'X';
    Assert.That(EmfReader.FromBytes(file).PixelData, Is.EqualTo(new byte[] { 0, 0, 255, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Read_BitmapRecordOfEarlierVersions_IsStillRead() {
    // Given a file as this package used to write it, whose offsets came eight bytes too late.
    byte[] pixels = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120];
    var file = EmfWriter.Assemble(pixels, 2, 2);
    var record = file.AsSpan(88, 80);
    record[48..72].ToArray().CopyTo(record[56..]);
    record[48..56].Clear();

    Assert.That(EmfReader.FromBytes(file).PixelData, Is.EqualTo(pixels));
  }

  [TestCase(1, 1)]
  [TestCase(7, 3)]
  [TestCase(300, 1)]
  [TestCase(1, 300)]
  [Category("Integration")]
  public void Write_PictureWithClearPlaces_KeepsEveryPixel(int width, int height) {
    var pixels = new byte[width * height * 4];
    new Random(width).NextBytes(pixels);
    var file = EmfFile.FromRawImage(new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels });
    pixels = file.PixelData;

    var back = EmfReader.FromBytes(EmfWriter.ToBytes(file));

    Assert.That((back.Width, back.Height, back.HasAlpha), Is.EqualTo((width, height, file.HasAlpha)));
    Assert.That(back.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void Detect_KnowsAnEmfPlusFile() {
    Assert.That(FormatRegistry.DetectFromFile(new(Path.Combine(_FIXTURES, "Shapes.emf"))), Is.EqualTo(ImageFormat.Emf));
  }

  /// <summary>Where the first EMF+ record of a kind begins.</summary>
  private static int _Plus(byte[] file, ushort type) {
    var at = file.AsSpan().IndexOf("EMF+"u8) + 4;
    while (BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)) != type)
      at += BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4));

    return at;
  }

  [Test]
  [Category("Unit")]
  public void Read_EffectOnAPicture_IsRefusedByName() {
    var file = _File("Shapes");
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(_Plus(file, 0x400E)), 0x4038);

    var error = Assert.Throws<NotSupportedException>(() => EmfReader.FromBytes(file));
    Assert.That(error!.Message, Does.Contain("effect").IgnoreCase);
  }

  [Test]
  [Category("Unit")]
  public void Read_HugePictureInARecord_IsRefused() {
    var file = _File("Pictures");
    var picture = _Plus(file, 0x4008) + 12 + 8;
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(picture), 1 << 30);
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(picture + 4), 1 << 30);

    Assert.Throws<InvalidDataException>(() => EmfReader.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void Read_HugeFrame_IsDrawnSmaller() {
    var file = _File("Shapes");
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(32), int.MaxValue / 4);
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(36), int.MaxValue / 4);

    try {
      var image = EmfReader.FromBytes(file);
      Assert.That((long)image.Width * image.Height, Is.LessThanOrEqualTo(EmfPlayer.MaximumPixels));
    } catch (InvalidDataException) {
      // Nothing is left of the picture at that size, which may be said instead.
    }
  }

  [Test]
  [Category("Unit")]
  public void Read_CommentTooShortForItsName_IsPassedOver() {
    var file = _File("PlainLines");
    var comment = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(comment, 70);
    BinaryPrimitives.WriteUInt32LittleEndian(comment.AsSpan(4), 16);
    "EMF+"u8.CopyTo(comment.AsSpan(12));

    var changed = EmfReader.FromBytes([.. file[..108], .. comment, .. file[108..]]);

    Assert.That(changed.PixelData, Is.EqualTo(EmfReader.FromBytes(file).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Read_BitmapOfAnUnknownCompression_IsRefused() {
    var file = EmfWriter.Assemble([1, 2, 3], 1, 1);
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(88 + 80 + 16), 9);

    Assert.Throws<InvalidDataException>(() => EmfReader.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void Read_FrameOfASingleEndlessRow_IsDrawnSmaller() {
    var file = _File("Shapes");
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(32), 300_000_000);

    var image = EmfReader.FromBytes(file);

    Assert.That(Math.Max(image.Width, image.Height), Is.LessThanOrEqualTo(EmfPlayer.MaximumSide));
  }

  private static IEnumerable<string> _Samples() => ["Shapes", "CompactPaths", "Pictures", "State", "Clips", "Brushes", "Pens", "Text", "Rasters", "Areas", "PlainText", "PlainLines", "TestEmfPlusSave", "TestEmfPlusGetDC2"];

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void Read_FileCutShort_IsRefused(string name) {
    var file = _File(name);
    for (var length = 0; length < file.Length - 1; length += 7)
      Assert.Throws<InvalidDataException>(() => EmfReader.FromSpan(file.AsSpan(0, length)), $"{length} of {file.Length} bytes");
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void Read_BrokenFile_IsReadOrRefused(string name) {
    var random = new Random(887);
    for (var round = 0; round < 60; ++round) {
      var file = _File(name);
      for (var i = 0; i <= round % 4; ++i) {
        var at = random.Next(88, file.Length - 4);
        switch (round % 3) {
          case 0: file[at] = (byte)random.Next(256); break;
          case 1: file.AsSpan(at & ~3, 4).Fill(0xFF); break;
          default: BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at & ~3), random.Next()); break;
        }
      }

      try {
        _ = EmfReader.FromBytes(file);
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        // Said so, which is all that can be asked.
      }
    }
  }
}
