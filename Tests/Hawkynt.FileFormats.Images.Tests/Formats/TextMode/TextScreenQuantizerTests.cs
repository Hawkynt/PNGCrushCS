using System;
using System.Linq;
using FileFormat.AnsiArt;
using FileFormat.Core;
using FileFormat.Nfo;

namespace FileFormat.TextMode.Tests;

[TestFixture]
public sealed class TextScreenQuantizerTests {

  private const int _Dots = 8 * 16;

  /// <summary>Draws one cell and turns it into a cell again.</summary>
  private static TextCell _Again(TextCell cell, int groundColors = TextPalette.ColorCount) {
    var pixels = _Draw([cell]);
    return TextScreenQuantizer.FromRgb24(pixels, 8, 16, 1, 1, groundColors: groundColors).Cells[0];
  }

  private static byte[] _Draw(TextCell[] cells, BitmapFont? font = null)
    => TextScreenRenderer.Render(new() { ColumnCount = cells.Length, RowCount = 1, Cells = cells }, font).PixelData;

  [Test]
  [Category("Unit")]
  public void GivenALetterOnAGround_WhenFitted_ThenTheSameCellComesBack([Range(0, 15)] int ground, [Values(1, 7, 9, 14)] int letter) {
    if (ground == letter)
      return;

    var cell = new TextCell((byte)'A', (byte)letter, (byte)ground);

    Assert.That(_Again(cell), Is.EqualTo(cell));
  }

  [Test]
  [Category("Unit")]
  public void GivenACellOfOneColour_WhenFitted_ThenItIsABlankOnThatGround([Range(0, 15)] int color) {
    var cell = _Again(new(0xDB, (byte)color, 0));

    Assert.That((cell.CodePoint, cell.Background), Is.EqualTo(((byte)0x20, (byte)color)));
  }

  [Test]
  [Category("Unit")]
  public void GivenOnlyEightGrounds_WhenABrightOneIsNeeded_ThenItBecomesTheLetter([Range(0, 15)] int upper, [Range(0, 15)] int lower) {
    if (upper >= 8 && lower >= 8 && upper != lower)
      return; // one of two bright colours has to give way

    var cell = new TextCell(0xDF, (byte)upper, (byte)lower);
    var again = _Again(cell, 8);

    Assert.That(again.Background, Is.LessThan(8));
    Assert.That(_Draw([again]), Is.EqualTo(_Draw([cell])));
  }

  [Test]
  [Category("Unit")]
  public void GivenAThirdColour_WhenFitted_ThenItGoesToTheColourItLooksLike() {
    // Upper half white (15), lower half blue (1), and three rows above in light grey (7), whose number is nearer to that of blue.
    var pixels = new byte[_Dots * 3];
    for (var dot = 0; dot < _Dots; ++dot)
      TextPalette.DefaultEga.AsSpan((dot < 24 ? 7 : dot < 64 ? 15 : 1) * 3, 3).CopyTo(pixels.AsSpan(dot * 3));

    var cell = TextScreenQuantizer.FromRgb24(pixels, 8, 16, 1, 1).Cells[0];

    Assert.That((cell.CodePoint, cell.Foreground, cell.Background), Is.EqualTo(((byte)0xDF, (byte)15, (byte)1)).Or.EqualTo(((byte)0xDC, (byte)1, (byte)15)));
  }

  [Test]
  [Category("Integration")]
  public void GivenTextOnBlack_WhenStoredAsNfo_ThenTheCharactersStay() {
    var text = Enumerable.Range(0, 80).Select(static i => i switch { 0 => (byte)0xDB, 1 => (byte)0xDC, 2 => (byte)0xDF, < 40 => (byte)('A' + i % 26), _ => (byte)0x20 }).ToArray();

    var again = NfoFile.FromRawImage(NfoFile.ToRawImage(new() { Screen = new() { ColumnCount = 80, RowCount = 1, Cells = [.. text.Select(static c => new TextCell(c, 7, 0))] } }));

    Assert.That(again.Screen.Cells.Select(static c => c.CodePoint), Is.EqualTo(text));
  }

  [Test]
  [Category("Integration")]
  public void GivenABrightGround_WhenStoredAsAnsi_ThenNoPixelChanges() {
    var cells = Enumerable.Range(0, 80).Select(static i => new TextCell(0xDF, (byte)(i % 8), (byte)(8 + i % 8))).ToArray();
    var image = new RawImage { Width = 640, Height = 16, Format = PixelFormat.Rgb24, PixelData = _Draw(cells, BitmapFontEmbedded.IbmVga8x16) };

    var file = AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(AnsiArtFile.FromRawImage(image)));

    Assert.That(AnsiArtFile.ToRawImage(file).ToRgb24(), Is.EqualTo(image.PixelData));
  }
}
