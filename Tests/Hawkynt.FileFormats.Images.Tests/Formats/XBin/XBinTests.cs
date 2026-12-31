using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.TextMode;
using FileFormat.XBin;

namespace FileFormat.XBin.Tests;

[TestFixture]
public sealed class XBinTests {

  private static XBinFile _BuildSimple(int cols, int rows) {
    var cells = new TextCell[cols * rows];
    for (var i = 0; i < cells.Length; ++i)
      cells[i] = new TextCell((byte)('A' + (i & 0x1F)), Foreground: (byte)(i & 0x0F), Background: 0);
    return new XBinFile {
      ColumnCount = cols, RowCount = rows, FontHeight = 16, Flags = XBinFlags.NonBlink, Cells = cells,
    };
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_Null_Throws()
    => Assert.Throws<ArgumentNullException>(() => XBinReader.FromBytes(null!));

  [Test]
  [Category("Unit")]
  public void FromBytes_TooSmall_Throws()
    => Assert.Throws<InvalidDataException>(() => XBinReader.FromBytes(new byte[5]));

  [Test]
  [Category("Unit")]
  public void FromBytes_BadMagic_Throws()
    => Assert.Throws<InvalidDataException>(() => XBinReader.FromBytes(new byte[40]));

  [Test]
  [Category("Integration")]
  public void Writer_RoundTrip_Plain_PreservesCells() {
    var original = _BuildSimple(20, 5);
    var bytes = XBinWriter.ToBytes(original);
    Assert.That(bytes[0], Is.EqualTo((byte)'X'));
    Assert.That(bytes[3], Is.EqualTo((byte)'N'));
    Assert.That(bytes[4], Is.EqualTo(0x1A));
    var loaded = XBinReader.FromBytes(bytes);
    Assert.That(loaded.ColumnCount, Is.EqualTo(20));
    Assert.That(loaded.RowCount, Is.EqualTo(5));
    Assert.That(loaded.Cells.Length, Is.EqualTo(100));
    for (var i = 0; i < 100; ++i) {
      Assert.That(loaded.Cells[i].CodePoint, Is.EqualTo(original.Cells[i].CodePoint));
      Assert.That(loaded.Cells[i].Foreground, Is.EqualTo(original.Cells[i].Foreground));
    }
  }

  [Test]
  [Category("Integration")]
  public void Reader_DecompressesRleStream() {
    // Build a tiny image (2×1) with mode-3 full-run: one (cp, attr) pair repeated 2 times.
    var hdr = new byte[] {
      (byte)'X', (byte)'B', (byte)'I', (byte)'N', 0x1A,
      0x02, 0x00,  // width = 2
      0x01, 0x00,  // height = 1
      0x10,        // font height = 16
      (byte)XBinFlags.Compressed,
    };
    // ctrl = (mode 3 << 6) | (count-1 = 1) = 0xC1; then 'X' + attr 0x07.
    var img = new byte[] { 0xC1, (byte)'X', 0x07 };
    var all = new byte[hdr.Length + img.Length];
    Array.Copy(hdr, all, hdr.Length);
    Array.Copy(img, 0, all, hdr.Length, img.Length);
    var loaded = XBinReader.FromBytes(all);
    Assert.That(loaded.Cells.Length, Is.EqualTo(2));
    Assert.That(loaded.Cells[0].CodePoint, Is.EqualTo((byte)'X'));
    Assert.That(loaded.Cells[1].CodePoint, Is.EqualTo((byte)'X'));
    Assert.That(loaded.Cells[0].Foreground, Is.EqualTo(7));
  }

  /// <summary>A file of one row, stored plainly, whose cells have the given attributes.</summary>
  private static byte[] _File(XBinFlags flags, byte fontHeight, ReadOnlySpan<byte> behindHeader, int columns)
    => [.. "XBIN"u8, 0x1A, (byte)columns, (byte)(columns >> 8), 1, 0, fontHeight, (byte)flags, .. behindHeader];

  [Test]
  [Category("Unit")]
  public void GivenEveryAttribute_WhenWrittenAnew_ThenNoByteChanges([Values(XBinFlags.None, XBinFlags.NonBlink)] XBinFlags flags) {
    var cells = Enumerable.Range(0, 256).SelectMany(static i => new[] { (byte)'A', (byte)i }).ToArray();
    var file = _File(flags, 16, cells, 256);

    Assert.That(XBinWriter.ToBytes(XBinReader.FromBytes(file)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenABrightGroundInABlinkingFile_WhenWritten_ThenItIsRefused() {
    var file = _BuildSimple(1, 1) with { Flags = XBinFlags.None, Cells = [new(0x20, 7, 12)] };

    Assert.Throws<InvalidOperationException>(() => XBinWriter.ToBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenABlinkingCellInAFileThatCannotBlink_WhenWritten_ThenItIsRefused() {
    var file = _BuildSimple(1, 1) with { Cells = [new(0x20, 7, 4, Blink: true)] };

    Assert.Throws<InvalidOperationException>(() => XBinWriter.ToBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAFontOf512Characters_WhenDrawn_ThenBit3OfTheAttributeTakesTheUpperHalf() {
    // Two rows a glyph: character 1 is lit on the left in the lower half and on the right in the upper one.
    var font = new byte[512 * 2];
    font.AsSpan(1 * 2, 2).Fill(0xF0);
    font.AsSpan((256 + 1) * 2, 2).Fill(0x0F);
    var file = _File(XBinFlags.Font | XBinFlags.Font512 | XBinFlags.NonBlink, 2, [.. font, 1, 0x07, 1, 0x0F], 2);

    var image = XBinFile.ToRawImage(XBinReader.FromBytes(file));

    Assert.That((image.Width, image.Height), Is.EqualTo((16, 2)));
    var row = image.ToRgb24().Where(static (_, i) => i % 3 == 0).Take(16).ToArray();
    Assert.That(row, Is.EqualTo(new byte[] { 0xAA, 0xAA, 0xAA, 0xAA, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void GivenNoFont_WhenDrawn_ThenItIsTheOneOfTheVga() {
    var cells = Enumerable.Range(0, 256).SelectMany(static i => new[] { (byte)i, (byte)0x0F }).ToArray();

    var pixels = XBinFile.ToRawImage(XBinReader.FromBytes(_File(XBinFlags.NonBlink, 16, cells, 256))).ToRgb24();

    var font = BitmapFontEmbedded.IbmVga8x16;
    for (var i = 0; i < 256 * 8 * 16; ++i) {
      var (y, x) = Math.DivRem(i, 256 * 8);
      Assert.That(pixels[i * 3] != 0, Is.EqualTo((font.GetGlyphRow((byte)(x / 8), y) & (0x80 >> (x % 8))) != 0), $"dot {x}, {y}");
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenARunThatEndsEarly_WhenRead_ThenItIsRefused([Values(0x01, 0x41, 0x81, 0xC1)] int control, [Values(0, 1)] int following) {
    byte[] data = [(byte)control, .. new byte[following]];

    Assert.Throws<InvalidDataException>(() => XBinReader.FromBytes(_File(XBinFlags.Compressed, 16, data, 2)));
  }

  [Test]
  [Category("Unit")]
  public void GivenMoreCellsThanCanBeDrawn_WhenRead_ThenTheyAreRefused() {
    byte[] file = [.. "XBIN"u8, 0x1A, 0x00, 0x10, 0x00, 0x10, 16, (byte)XBinFlags.Compressed, 0xFF, 0x20, 0x07];

    Assert.That(() => XBinReader.FromBytes(file), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("cells"));
  }

  [Test]
  [Category("Integration")]
  public void GivenAPictureOfTextOnEveryGround_WhenStored_ThenNoPixelChanges() {
    var cells = Enumerable.Range(0, 256).Select(static i => new TextCell((byte)('A' + i % 26), (byte)(i & 15), (byte)(i >> 4))).ToArray();
    var drawn = TextScreenRenderer.Render(new() { ColumnCount = 16, RowCount = 16, Cells = cells, Font = BitmapFont.Default });
    var image = new RawImage { Width = drawn.Width, Height = drawn.Height, Format = PixelFormat.Rgb24, PixelData = drawn.PixelData };

    var file = XBinReader.FromBytes(XBinWriter.ToBytes(XBinFile.FromRawImage(image)));

    Assert.That(XBinFile.ToRawImage(file).ToRgb24(), Is.EqualTo(drawn.PixelData));
    Assert.That(file.Font, Is.EqualTo(BitmapFont.Default.GlyphData), "the font comes along, other programs have another");
  }
}
