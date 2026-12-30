using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.PcBoard;
using FileFormat.TextMode;
using FileFormat.Tundra;

namespace FileFormat.TextScreens.Tests;

/// <summary>PCBoard (.pcb) and TUNDRA Draw (.tnd): text with codes in it that say how it looks.</summary>
[TestFixture]
public sealed class TextCodeFileTests {

  private static readonly CellColor _Black = default;
  private static readonly CellColor _Red = new(200, 10, 20);
  private static readonly CellColor _Blue = new(1, 2, 250);

  private static byte[] _Pcb(string text) => Encoding.Latin1.GetBytes(text);

  private static byte[] _Tnd(params byte[][] parts) => [0x18, .. "TUNDRA24"u8, .. parts.SelectMany(static p => p)];

  /// <summary>Characters of a row, without the blanks at its end.</summary>
  private static string _Row(PcBoardFile file, int row)
    => Encoding.Latin1.GetString([.. Enumerable.Range(row * file.ColumnCount, file.ColumnCount).Select(i => file.Cells[i * 2])]).TrimEnd();

  private static byte _Attribute(PcBoardFile file, int row, int column) => file.Cells[(row * file.ColumnCount + column) * 2 + 1];

  // PCBoard

  [TestCase("@X1Fa", 0x1F)]
  [TestCase("@X1fa", 0x1F, Description = "small digits")]
  [TestCase("@XC7a", 0xC7)]
  [TestCase("a@X1F", 0x07, Description = "light grey on black before the first code")]
  [Category("Unit")]
  public void PcBoard_ColorCode_SetsGroundAndLetter(string text, int attribute) {
    var file = PcBoardReader.FromBytes(_Pcb(text));
    Assert.That((_Row(file, 0), _Attribute(file, 0, 0)), Is.EqualTo(("a", (byte)attribute)));
  }

  [TestCase("@X07a\r\nb", new[] { "a", "b" })]
  [TestCase("@X07a\nb", new[] { "a", "b" })]
  [TestCase("@X07a\tb", new[] { "a       b" })]
  [TestCase("@X07a\u001Ab", new[] { "a" })]
  [TestCase("@X07gone\r\ntoo@CLS@b", new[] { "b" })]
  [TestCase("@X07ab@POS:5@c", new[] { "ab  c" })]
  [TestCase("@X07abcdef@POS:3@g", new[] { "abcdefg" }, Description = "the cursor is beyond it already")]
  [TestCase("@X07a@POFF@@BEEP@@DELAY:10@@PAUSE@b", new[] { "ab" })]
  [TestCase("@X07@USER@ @CITY:20R@", new[] { "@USER@ @CITY:20R@" }, Description = "a file has no caller")]
  [TestCase("@X07me@here.org @ @@", new[] { "me@here.org @ @@" })]
  [TestCase("@X07@XG7@x07@CLS @", new[] { "@XG7@x07@CLS @" }, Description = "nearly codes")]
  [TestCase("@X07@POS:-3@@POS:@@POS@", new[] { "@POS:-3@@POS:@@POS@" })]
  [Category("Unit")]
  public void PcBoard_Text_StandsWhereItsCodesPutIt(string text, string[] rows) {
    var file = PcBoardReader.FromBytes(_Pcb(text));
    Assert.That(Enumerable.Range(0, file.RowCount).Select(r => _Row(file, r)), Is.EqualTo(rows));
  }

  [Test]
  [Category("Unit")]
  public void PcBoard_FullLine_WithALineBreak_IsFollowedByAnEmptyOne() {
    var file = PcBoardReader.FromBytes(_Pcb("@X07" + new string('a', 80) + "\r\nb"));
    Assert.That((file.RowCount, _Row(file, 1), _Row(file, 2)), Is.EqualTo((3, "", "b")));
  }

  [Test]
  [Category("Unit")]
  public void PcBoard_ClearToTheEndOfTheLine_LeavesTheCursor() {
    var file = PcBoardReader.FromBytes(_Pcb("@X07ab@X1F@CLREOL@c"));
    Assert.That((_Row(file, 0), file.RowCount), Is.EqualTo(("abc", 1)));
    Assert.That((_Attribute(file, 0, 1), _Attribute(file, 0, 3), _Attribute(file, 0, 79)), Is.EqualTo(((byte)0x07, (byte)0x1F, (byte)0x1F)));
  }

  [Test]
  [Category("Unit")]
  public void PcBoard_Ground8ToF_BlinksUnlessSauceSaysGround() {
    byte First(SauceRecord? sauce) => PcBoardFile.ToRawImage(PcBoardReader.FromBytes(_Pcb("@X90 a")) with { Sauce = sauce }).PixelData[0];
    Assert.That((First(null), First(new() { Flags = SauceFlags.NonBlink })), Is.EqualTo(((byte)1, (byte)9)));
  }

  [Test]
  [Category("Unit")]
  public void PcBoard_Written_HasALineBreakOnlyWhereTheLineIsNotFull() {
    byte[] row = [.. Enumerable.Repeat(new byte[] { (byte)'a', 0x07 }, 80).SelectMany(static c => c)];
    byte[] blank = [.. Enumerable.Repeat(new byte[] { (byte)' ', 0x07 }, 80).SelectMany(static c => c)];
    var written = PcBoardWriter.ToBytes(new() { ColumnCount = 80, Cells = [.. row, .. blank, (byte)'b', 0x1F, .. blank[2..], .. blank] });

    Assert.That(Encoding.Latin1.GetString(written), Is.EqualTo("@X07" + new string('a', 80) + "\r\n@X1Fb\r\n@X07 "));
    Assert.That(PcBoardReader.FromBytes(written).RowCount, Is.EqualTo(4));
  }

  [TestCase("@X07@@X07X1Fa", "@X1Fa", Description = "an @ before what would make it a code")]
  [TestCase("@X07@@X07CLS@", "@CLS@")]
  [Category("Unit")]
  public void PcBoard_CharactersThatLookLikeACode_StayCharacters(string file, string shown) {
    var read = PcBoardReader.FromBytes(_Pcb(file));
    Assert.That(_Row(read, 0), Is.EqualTo(shown));
    Assert.That(PcBoardReader.FromBytes(PcBoardWriter.ToBytes(read)).Cells, Is.EqualTo(read.Cells));
  }

  [Test]
  [Category("Unit")]
  public void PcBoard_ScreenOfArrows_IsReadAgain() {
    byte[] cells = [.. Enumerable.Repeat(new byte[] { 0x10, 0x0F }, 80 * 25).SelectMany(static c => c)];
    Assert.That(PcBoardReader.FromBytes(PcBoardWriter.ToBytes(new() { ColumnCount = 80, Cells = cells })).Cells, Is.EqualTo(cells));
  }

  [TestCase(0x09)]
  [TestCase(0x0A)]
  [TestCase(0x0D)]
  [TestCase(0x1A)]
  [Category("Unit")]
  public void PcBoard_CharacterThatDoesSomethingElse_IsNotWritten(int character)
    => Assert.That(() => PcBoardWriter.ToBytes(new() { ColumnCount = 1, Cells = [(byte)character, 7] }), Throws.ArgumentException);

  [TestCase("no code at all")]
  [TestCase("@X07 \u001B[1;31mANSI")]
  [TestCase("@X07\r\n\r\n", Description = "nothing to see")]
  [TestCase("PCB FILE 6 VERSION 2.70\r\nCOMP\r\n@X0", Description = "a circuit board")]
  [TestCase("")]
  [Category("Unit")]
  public void PcBoard_OtherText_IsRefused(string text)
    => Assert.That(() => PcBoardReader.FromBytes(_Pcb(text)), Throws.InstanceOf<InvalidDataException>());

  [Test]
  [Category("Unit")]
  public void PcBoard_FilesThatWouldFillTheMemory_AreRefused() {
    Assert.That(() => PcBoardReader.FromBytes(_Pcb("@X07" + new string('\n', 20_000) + "a")), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => PcBoardReader.FromBytes(_Pcb("@X07" + new string('\n', 5_000_000) + "a")), Throws.InstanceOf<InvalidDataException>());

    var wide = PcBoardWriter.ToBytes(new() { ColumnCount = 4096, Cells = [.. Enumerable.Repeat((byte)' ', 8192)] })[^129..];
    byte[] cleared = [.. _Pcb("@X07" + string.Concat(Enumerable.Repeat("@CLREOL@", 20_000))), .. wide];
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => PcBoardReader.FromBytes(cleared), Throws.InstanceOf<InvalidDataException>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(256L << 20));
  }

  // TUNDRA Draw

  [Test]
  [Category("Unit")]
  public void Tundra_Commands_SetColoursAndDraw() {
    var file = TundraReader.FromBytes(_Tnd(
      [(byte)'a'],
      [2, (byte)'b', 0, 200, 10, 20],
      [4, (byte)'c', 255, 1, 2, 250],
      [(byte)'d'],
      [6, (byte)'e', 0, 0, 0, 0, 0, 200, 10, 20]));

    Assert.That((file.ColumnCount, file.RowCount), Is.EqualTo((80, 1)));
    Assert.That(file.Cells[..6], Is.EqualTo(new TrueColorCell[] {
      new((byte)'a', _Black, _Black), new((byte)'b', _Red, _Black), new((byte)'c', _Red, _Blue), new((byte)'d', _Red, _Blue), new((byte)'e', _Black, _Red), default,
    }));
  }

  [Test]
  [Category("Unit")]
  public void Tundra_Move_IsRowThenColumn() {
    var file = TundraReader.FromBytes(_Tnd([1, 0, 0, 0, 2, 0, 0, 0, 79, (byte)'a', (byte)'b'], [1, 0, 0, 0, 1, 0, 0, 0, 3, (byte)'c']));

    Assert.That(file.RowCount, Is.EqualTo(4));
    Assert.That((file.Cells[2 * 80 + 79].Character, file.Cells[3 * 80].Character, file.Cells[80 + 3].Character), Is.EqualTo(((byte)'a', (byte)'b', (byte)'c')));
  }

  [Test]
  [Category("Unit")]
  public void Tundra_CharactersThatLookLikeCommands_StandBehindOne() {
    TundraFile file = new() { ColumnCount = 8, Cells = [.. Enumerable.Range(0, 8).Select(static i => new TrueColorCell((byte)i, _Red, _Black))] };
    var written = TundraWriter.ToBytes(file);

    Assert.That(written[9..22], Is.EqualTo(new byte[] { 2, 0, 0, 200, 10, 20, 2, 1, 0, 200, 10, 20, 2 }));
    Assert.That(TundraReader.FromBytes(written).Cells, Is.EqualTo(file.Cells));
  }

  [Test]
  [Category("Unit")]
  public void Tundra_BytesBehindTheLengthSauceStates_AreNotDrawn() {
    var data = TundraWriter.ToBytes(new() { ColumnCount = 40, Cells = new TrueColorCell[40] });
    Assert.That(TundraReader.FromBytes([.. data[..^128], 0, 0, 0, .. data[^128..]]).RowCount, Is.EqualTo(1));
  }

  private static IEnumerable<TestCaseData> _BrokenTundra() {
    TestCaseData Case(string name, params byte[] rest) => new TestCaseData(_Tnd(rest)).SetArgDisplayNames(name);
    yield return Case("nothing");
    yield return Case("only a move", 1, 0, 0, 0, 0, 0, 0, 0, 0);
    yield return Case("half a move", 1, 0, 0, 0);
    yield return Case("half a colour", 2, 65, 0, 1);
    yield return Case("one colour of two", 6, 65, 0, 1, 2, 3);
    yield return Case("command 3", 3, 65, 0, 1, 2, 3);
    yield return Case("command 5", 5, 65, 0, 1, 2, 3);
    yield return Case("column 80 of 80", 1, 0, 0, 0, 0, 0, 0, 0, 80, 65);
    yield return Case("row of four thousand million", 1, 255, 255, 255, 255, 0, 0, 0, 0, 65);
    yield return Case("far down", 1, 0, 0, 0x10, 0, 0, 0, 0, 0, 65);
    yield return new TestCaseData("\u0018TUNDRA25A"u8.ToArray()).SetArgDisplayNames("another version");
  }

  [TestCaseSource(nameof(_BrokenTundra))]
  [Category("Unit")]
  public void Tundra_Broken_IsRefused(byte[] data) => Assert.That(() => TundraReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());

  // Both, from and to pictures

  /// <summary>A screen of all characters but some, in many colours.</summary>
  private static TrueColorCell[] _AllCharacters(byte[] without) {
    Random random = new(7);
    return [.. Enumerable.Range(0, 320).Select(i => new TrueColorCell(
      without.Contains((byte)i) ? (byte)'x' : (byte)i,
      new((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)),
      new((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256))))];
  }

  [Test]
  [Category("Integration")]
  public void Tundra_PictureItDrew_ComesBackAsItWas() {
    var picture = TundraFile.ToRawImage(new() { ColumnCount = 40, Cells = _AllCharacters([]) });
    var made = TundraFile.FromRawImage(picture);

    Assert.That(TundraFile.ToRawImage(TundraReader.FromBytes(TundraWriter.ToBytes(made))).ToRgb24(), Is.EqualTo(picture.ToRgb24()));
    Assert.That((made.Sauce!.FileType, made.Sauce.TInfo1, made.Sauce.TInfo2), Is.EqualTo(((byte)8, (ushort)40, (ushort)8)));
  }

  [TestCase(80)]
  [TestCase(1)]
  [TestCase(132)]
  [Category("Integration")]
  public void PcBoard_PictureItDrew_ComesBackAsItWas(int columns) {
    Random random = new(columns);
    byte[] never = [0x09, 0x0A, 0x0D, 0x1A, 0x1B];
    byte[] cells = [.. Enumerable.Range(0, columns * 5).SelectMany(i => new[] { never.Contains((byte)(i * 7)) ? (byte)'x' : (byte)(i * 7), (byte)random.Next(256) })];
    var picture = PcBoardFile.ToRawImage(new() { ColumnCount = columns, Cells = cells, Sauce = new() { Flags = SauceFlags.NonBlink } });

    Assert.That(PcBoardFile.ToRawImage(PcBoardReader.FromBytes(PcBoardWriter.ToBytes(PcBoardFile.FromRawImage(picture)))).ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  private static RawImage _Photograph(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(127 + 127 * Math.Sin(i / 3 % width / (9.0 + i % 3 * 7) + i / 3 / width / 23.0));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [Test]
  [Category("Integration")]
  public void Tundra_OfAPhotograph_StaysNear() {
    var picture = _Photograph(320, 160);
    var back = TundraFile.ToRawImage(TundraFile.FromRawImage(picture)).ToRgb24();
    var error = Math.Sqrt(picture.PixelData.Zip(back, static (a, b) => (double)(a - b) * (a - b)).Average());
    Assert.That(error, Is.LessThan(30));
  }

  [Test]
  [Category("Integration")]
  public void PictureThatDoesNotFit_GetsNoCharacterThatOthersShowDifferently() {
    var picture = _Photograph(640, 160);
    byte[] different = [.. VgaTextFont.DifferentElsewhere];
    Assert.That(TundraFile.FromRawImage(picture).Cells.Select(static c => c.Character).Intersect((byte[])[.. different, 1, 2, 3, 4, 5, 6]), Is.Empty);
    Assert.That(PcBoardFile.FromRawImage(picture).Cells.Where(static (_, i) => i % 2 == 0).Intersect((byte[])[.. different, 0x09, 0x0A, 0x0D, 0x1A, 0x1B, 0x40]), Is.Empty);
  }
}
