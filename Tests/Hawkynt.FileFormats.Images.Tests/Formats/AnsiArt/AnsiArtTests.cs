using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.AnsiArt;
using FileFormat.Core;
using FileFormat.TextMode;
using Hawkynt.FileFormats.Images;

namespace FileFormat.AnsiArt.Tests;

[TestFixture]
public sealed class AnsiArtTests {

  [Test]
  [Category("Unit")]
  public void FromBytes_Null_Throws()
    => Assert.Throws<ArgumentNullException>(() => AnsiArtReader.FromBytes(null!));

  [Test]
  [Category("Unit")]
  public void FromBytes_PlainText_ProducesCellGrid() {
    var data = Encoding.ASCII.GetBytes("Hi");
    var f = AnsiArtReader.FromBytes(data);
    Assert.That(f.Cells[0].CodePoint, Is.EqualTo((byte)'H'));
    Assert.That(f.Cells[1].CodePoint, Is.EqualTo((byte)'i'));
    Assert.That(f.Cells[0].Foreground, Is.EqualTo(7));
    Assert.That(f.Cells[0].Background, Is.EqualTo(0));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_SgrSetsForeground() {
    // ESC[31m sets red FG (CGA index 4).
    var data = Encoding.ASCII.GetBytes("\x1B[31mR");
    var f = AnsiArtReader.FromBytes(data);
    Assert.That(f.Cells[0].CodePoint, Is.EqualTo((byte)'R'));
    Assert.That(f.Cells[0].Foreground, Is.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_SgrBoldUpgradesForegroundToBright() {
    // ESC[1;33m: bold + yellow (which in CGA is brown index 6 → bright = 14 yellow).
    var data = Encoding.ASCII.GetBytes("\x1B[1;33mY");
    var f = AnsiArtReader.FromBytes(data);
    Assert.That(f.Cells[0].Foreground, Is.EqualTo(14));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_RecognisesSauce() {
    var artBytes = Encoding.ASCII.GetBytes("ART\r\n");
    var sauce = new byte[128];
    Encoding.ASCII.GetBytes("SAUCE00").CopyTo(sauce.AsSpan(0));
    var full = new byte[artBytes.Length + 1 + 128];
    Array.Copy(artBytes, full, artBytes.Length);
    full[artBytes.Length] = 0x1A;
    Array.Copy(sauce, 0, full, artBytes.Length + 1, 128);
    var f = AnsiArtReader.FromBytes(full);
    Assert.That(f.Sauce, Is.Not.Null);
    Assert.That(f.Cells[0].CodePoint, Is.EqualTo((byte)'A'));
  }

  [Test]
  [Category("Integration")]
  public void Writer_RoundTrip_PreservesColoursAndText() {
    var data = Encoding.ASCII.GetBytes("\x1B[31;44mRB\x1B[32;40mG");
    var original = AnsiArtReader.FromBytes(data);
    var bytes = AnsiArtWriter.ToBytes(original);
    var reloaded = AnsiArtReader.FromBytes(bytes);
    Assert.That(reloaded.Cells[0].CodePoint, Is.EqualTo((byte)'R'));
    Assert.That(reloaded.Cells[0].Foreground, Is.EqualTo(4));
    Assert.That(reloaded.Cells[0].Background, Is.EqualTo(1));
    Assert.That(reloaded.Cells[1].CodePoint, Is.EqualTo((byte)'B'));
    Assert.That(reloaded.Cells[2].CodePoint, Is.EqualTo((byte)'G'));
    Assert.That(reloaded.Cells[2].Foreground, Is.EqualTo(2));
  }

  private static byte[] _Ansi(string text) => Encoding.Latin1.GetBytes(text);

  /// <summary>Text with a SAUCE record behind it, made here and not by the writer.</summary>
  private static byte[] _WithSauce(string text, int columns, SauceFlags flags = 0, string font = "", params string[] comments) {
    var record = new byte[128];
    record.AsSpan(7, 83).Fill((byte)' ');
    "SAUCE00"u8.CopyTo(record);
    record[94] = record[95] = 1;
    BitConverter.TryWriteBytes(record.AsSpan(96), (ushort)columns);
    record[104] = (byte)comments.Length;
    record[105] = (byte)flags;
    Encoding.ASCII.GetBytes(font).CopyTo(record, 106);
    var block = comments.Length == 0 ? "" : "COMNT" + string.Concat(comments.Select(static c => c.PadRight(64)));
    return [.. _Ansi(text + "\u001A" + block), .. record];
  }

  private static string _Row(AnsiArtFile file, int row)
    => Encoding.Latin1.GetString([.. file.Cells.Skip(row * file.ColumnCount).Take(file.ColumnCount).Select(static c => c.CodePoint)]).TrimEnd();

  private static string[] _Rows(AnsiArtFile file) => [.. Enumerable.Range(0, file.RowCount).Select(r => _Row(file, r))];

  [TestCase("a\r\nb", new[] { "a", "b" })]
  [TestCase("a\nb", new[] { "a", "b" })]
  [TestCase("abc\rd", new[] { "dbc" })]
  [TestCase("a\tb", new[] { "a       b" })]
  [TestCase("a\u001Ab", new[] { "a" }, Description = "the end-of-file byte ends the text")]
  [TestCase("gone\r\ntoo\u001B[2Jb", new[] { "b" })]
  [TestCase("abc\u001B[2D\u001B[1Cd", new[] { "abd" })]
  [TestCase("a\r\nb\u001B[Ac\u001B[2Bd", new[] { "ac", "b", "  d" })]
  [TestCase("\u001B[2;3Ha\u001B[;2Hb", new[] { " b", "  a" })]
  [TestCase("a\u001B[sb\u001B[3;1Hc\u001B[ud", new[] { "ad", "", "c" })]
  [TestCase("\u001B[?7h\u001B[=3ha\u001B[1 qb", new[] { "ab" }, Description = "codes that change nothing here")]
  [TestCase("\u001Ba\u001B", new[] { "\u001Ba\u001B" }, Description = "an arrow, not a code")]
  [TestCase("a\u001B[31", new[] { "a" }, Description = "cut off")]
  [Category("Unit")]
  public void GivenCodes_WhenRead_ThenTheTextStandsWhereTheyPutIt(string text, string[] rows)
    => Assert.That(_Rows(AnsiArtReader.FromBytes(_Ansi(text))), Is.EqualTo(rows));

  [Test]
  [Category("Unit")]
  public void GivenAFullLineWithALineBreak_WhenRead_ThenAnEmptyLineFollows()
    => Assert.That(_Rows(AnsiArtReader.FromBytes(_Ansi(new string('a', 80) + "\r\nb"))), Is.EqualTo(new[] { new string('a', 80), "", "b" }));

  [Test]
  [Category("Unit")]
  public void GivenAMoveBeyondTheLastColumn_WhenRead_ThenTheCursorStopsThere()
    => Assert.That(_Row(AnsiArtReader.FromBytes(_Ansi("\u001B[200Ca")), 0), Is.EqualTo(new string(' ', 79) + "a"));

  [TestCase("0;5;44", 7, 1, true)]
  [TestCase("1;5;44;25;22", 7, 1, false)]
  [TestCase("1;31;44;7", 9, 4, false, Description = "swapped, bright stays with the letter")]
  [TestCase("7;31;44", 1, 4, false, Description = "swapped before the colours are set")]
  [TestCase("31;44;7;7", 1, 4, false, Description = "swapped twice is swapped")]
  [TestCase("31;44;7;27", 4, 1, false)]
  [TestCase("31;44;39;49", 7, 0, false)]
  [TestCase("1;31;", 7, 0, false, Description = "nothing is 0")]
  [Category("Unit")]
  public void GivenColourNumbers_WhenRead_ThenTheCellHasThem(string numbers, int letter, int ground, bool blink)
    => Assert.That(AnsiArtReader.FromBytes(_Ansi($"\u001B[{numbers}ma")).Cells[0], Is.EqualTo(new TextCell((byte)'a', (byte)letter, (byte)ground, blink)));

  [Test]
  [Category("Unit")]
  public void GivenClearToTheEndOfTheLine_WhenRead_ThenTheGroundFillsItAndTheCursorStays() {
    var file = AnsiArtReader.FromBytes(_Ansi("ab\u001B[44m\u001B[Kc"));
    Assert.That((_Row(file, 0), file.RowCount), Is.EqualTo(("abc", 1)));
    Assert.That((file.Cells[1].Background, file.Cells[2].Background, file.Cells[79].Background), Is.EqualTo(((byte)0, (byte)1, (byte)1)));
  }

  [Test]
  [Category("Unit")]
  public void GivenSauce_WhenRead_ThenWidthAndCommentsAreThoseItStates() {
    var file = AnsiArtReader.FromBytes(_WithSauce(new string('a', 161), 160, 0, "", "First", "Second"));

    Assert.That((file.ColumnCount, file.RowCount, _Row(file, 1)), Is.EqualTo((160, 2, "a")));
    Assert.That(file.Sauce!.Comments, Is.EqualTo(new[] { "First", "Second" }));
    Assert.That(AnsiArtFile.ToRawImage(file).Metadata!.TextEntries.Single().Text, Is.EqualTo("First\nSecond"));
  }

  [Test]
  [Category("Unit")]
  public void GivenSauceWithoutBlinking_WhenRead_ThenBlinkingIsABrightGround() {
    const string text = "\u001B[5;44ma\u001B[7mb";
    Assert.That(AnsiArtReader.FromBytes(_WithSauce(text, 80, SauceFlags.NonBlink)).Cells[..2], Is.EqualTo(new TextCell[] { new((byte)'a', 7, 9), new((byte)'b', 1, 15) }));
    Assert.That(AnsiArtReader.FromBytes(_WithSauce(text, 80)).Cells[0], Is.EqualTo(new TextCell((byte)'a', 7, 1, true)));
  }

  [TestCase("", SauceFlags.None, 640, 16)]
  [TestCase("IBM VGA", SauceFlags.NineDots, 720, 16)]
  [TestCase("IBM VGA50", SauceFlags.EightDots, 640, 8)]
  [TestCase("IBM EGA", SauceFlags.None, 640, 14)]
  [TestCase("Amiga Topaz 1+", SauceFlags.None, 640, 16, Description = "not here, so the font of the VGA")]
  [Category("Unit")]
  public void GivenSauceWithAFont_WhenDrawn_ThenTheCellsHaveItsSize(string font, SauceFlags flags, int width, int height) {
    var picture = AnsiArtFile.ToRawImage(AnsiArtReader.FromBytes(_WithSauce("a", 80, flags, font)));
    Assert.That((picture.Width, picture.Height), Is.EqualTo((width, height)));
  }

  [Test]
  [Category("Integration")]
  public void GivenAFileMadeFromTheSpecification_WhenRead_ThenThePictureIsTheOneOfAnsilove() {
    FileInfo Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", name));
    var picture = FormatRegistry.Read(Fixture("colours.ans"))!;
    var other = FormatRegistry.Read(Fixture("colours.ans.ansilove.png"))!;

    Assert.That((picture.Width, picture.Height), Is.EqualTo((other.Width, other.Height)));
    Assert.That(picture.ToRgb24(), Is.EqualTo(other.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void GivenLettersBeyondAscii_WhenDrawn_ThenTheyHaveTheShapesOfTheVga() {
    var pixels = AnsiArtFile.ToRawImage(AnsiArtReader.FromBytes([0x01, 0x81])).ToRgb24();
    var font = BitmapFontEmbedded.IbmVga8x16;
    for (var i = 0; i < 256; ++i) {
      var (row, dot) = Math.DivRem(i, 16);
      Assert.That(pixels[(row * 640 + dot) * 3] != 0, Is.EqualTo((font.GetGlyphRow(dot < 8 ? (byte)0x01 : (byte)0x81, row) & (0x80 >> dot % 8)) != 0), $"row {row}, dot {dot}");
    }
  }

  [Test]
  [Category("Integration")]
  public void GivenColoursOf24Bits_WhenReadAndWritten_ThenTheyLastUntilTheNextOfTheirKind() {
    var file = AnsiArtReader.FromBytes(_Ansi("\u001B[1;200;10;20t\u001B[0;1;2;250t\u00DBa\u001B[32m\u00DB \u001B[0m "));
    var picture = AnsiArtFile.ToRawImage(file);
    byte[] Dot(RawImage image, int cell) => image.ToRgb24()[(cell * 24)..(cell * 24 + 3)];

    Assert.That(new[] { Dot(picture, 0), Dot(picture, 1), Dot(picture, 2), Dot(picture, 3), Dot(picture, 4) }, Is.EqualTo(new[] {
      new byte[] { 200, 10, 20 }, [1, 2, 250], [0, 0xAA, 0], [1, 2, 250], [0, 0, 0],
    }));
    Assert.That(AnsiArtFile.ToRawImage(AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(file))).ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void GivenFullAndShortLines_WhenWritten_ThenOnlyTheShortOnesHaveALineBreak() {
    TextCell blank = new((byte)' ', 7, 0);
    var row = Enumerable.Repeat(new TextCell((byte)'a', 7, 0), 80);
    var file = new AnsiArtFile { ColumnCount = 80, RowCount = 4, Cells = [.. row, .. Enumerable.Repeat(blank, 80), new((byte)'b', 7, 0), .. Enumerable.Repeat(blank, 159)] };
    var written = AnsiArtWriter.ToBytes(file);

    Assert.That(Encoding.Latin1.GetString(written), Is.EqualTo("\u001B[0m" + new string('a', 80) + "\r\nb\r\n "));
    Assert.That(AnsiArtReader.FromBytes(written).Cells, Is.EqualTo(file.Cells));
  }

  [Test]
  [Category("Integration")]
  public void GivenAWideFileWithBrightGrounds_WhenWrittenAnew_ThenEveryCellAndTheSauceStay() {
    var original = AnsiArtReader.FromBytes(_WithSauce("\u001B[5;1;33;44m" + new string('a', 200), 132, SauceFlags.NonBlink, "IBM VGA", "Comment"));
    var again = AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(original));

    Assert.That((again.ColumnCount, again.RowCount), Is.EqualTo((132, 2)));
    Assert.That(again.Cells, Is.EqualTo(original.Cells));
    Assert.That((again.Sauce!.Comments[0], again.Sauce.Flags, again.Sauce.FontName), Is.EqualTo(("Comment", SauceFlags.NonBlink, "IBM VGA")));
  }

  [Test]
  [Category("Unit")]
  public void GivenAnArrowBeforeABracket_WhenWritten_ThenItStaysACharacter() {
    var file = new AnsiArtFile { ColumnCount = 80, RowCount = 1, Cells = [.. "\u001B[31m".Select(static c => new TextCell((byte)c, 7, 0)), .. Enumerable.Repeat(new TextCell((byte)' ', 7, 0), 75)] };
    Assert.That(AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(file)).Cells, Is.EqualTo(file.Cells));
  }

  [TestCase(0x09)]
  [TestCase(0x0A)]
  [TestCase(0x0D)]
  [TestCase(0x1A)]
  [Category("Unit")]
  public void GivenACharacterThatDoesSomethingElse_WhenWritten_ThenItIsRefused(int character)
    => Assert.That(() => AnsiArtWriter.ToBytes(new() { ColumnCount = 1, RowCount = 1, Cells = [new((byte)character, 7, 0)] }), Throws.ArgumentException);

  [Test]
  [Category("Unit")]
  public void GivenBlinkingAndABrightGround_WhenWritten_ThenItIsRefused()
    => Assert.That(() => AnsiArtWriter.ToBytes(new() { ColumnCount = 2, RowCount = 1, Cells = [new((byte)'a', 7, 1, true), new((byte)'a', 7, 9)] }), Throws.ArgumentException);

  [TestCase(80)]
  [TestCase(1)]
  [TestCase(132)]
  [Category("Integration")]
  public void GivenAPictureItDrew_WhenStored_ThenNoPixelChanges(int columns) {
    Random random = new(columns);
    byte[] never = [0x09, 0x0A, 0x0D, 0x1A, 0x1B];
    TextCell[] cells = [.. Enumerable.Range(0, columns * 5).Select(i => new TextCell(never.Contains((byte)(i * 7)) ? (byte)'x' : (byte)(i * 7), (byte)random.Next(16), (byte)random.Next(16)))];
    var picture = AnsiArtFile.ToRawImage(new() { ColumnCount = columns, RowCount = 5, Cells = cells });

    Assert.That(AnsiArtFile.ToRawImage(AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(AnsiArtFile.FromRawImage(picture)))).ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Integration")]
  public void GivenAPhotograph_WhenStored_ThenNoCharacterDoesSomethingElseOrLooksDifferentElsewhere() {
    var pixels = new byte[640 * 160 * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(127 + 127 * Math.Sin(i / 3 % 640 / (9.0 + i % 3 * 7) + i / 1920 / 23.0));

    var file = AnsiArtFile.FromRawImage(new() { Width = 640, Height = 160, Format = PixelFormat.Rgb24, PixelData = pixels });
    Assert.That(file.Cells.Select(static c => c.CodePoint).Intersect((byte[])[.. VgaTextFont.DifferentElsewhere, 0x09, 0x0A, 0x0D, 0x1A, 0x1B]), Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void GivenFilesThatWouldFillTheMemory_WhenRead_ThenTheyAreRefused() {
    foreach (var text in new[] { "\u001B[999999999Ba", "\u001B[4294967295;1Ha", "\u001B[99999999999999999999Ba", "\u001B[20000Ba", new string('\n', 5_000_000) + "a", "\u001B[1;1;1;1ta\u001B[9999Ba" })
      Assert.That(() => AnsiArtReader.FromBytes(_Ansi(text)), Throws.InstanceOf<InvalidDataException>(), text[..Math.Min(20, text.Length)]);
  }
}
