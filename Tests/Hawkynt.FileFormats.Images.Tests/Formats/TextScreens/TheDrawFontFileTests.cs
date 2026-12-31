using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Png;
using FileFormat.TextMode;
using FileFormat.TheDrawFont;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TextScreens.Tests;

/// <summary>Fonts of TheDraw (.tdf), whose letters are made of characters of a text screen.</summary>
[TestFixture]
public sealed class TheDrawFontFileTests {

  private const string _Fixture = "letters.tdf";

  private static byte[] _Bytes(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", name));

  private static TheDrawFontFile _Letters() => TheDrawFontReader.FromBytes(_Bytes(_Fixture));

  /// <summary>A file with one font that has a letter for ! only.</summary>
  private static byte[] _FileOf(TheDrawFontType type, params byte[] letter) {
    var offsets = Enumerable.Repeat(TheDrawFont.TheDrawFont.NoLetter, TheDrawFont.TheDrawFont.CharacterCount).ToArray();
    offsets[0] = 0;
    return TheDrawFontWriter.ToBytes(new() { Fonts = [new() { Type = type, Offsets = offsets, Letters = letter }] });
  }

  private static (int, int, byte, byte)[] _CellsOf(TheDrawFontType type, params byte[] letter)
    => [.. TheDrawFontReader.FromBytes(_FileOf(type, letter)).Fonts[0].CellsOf(0)];

  /// <summary>A picture of text cells as the VGA shows them.</summary>
  private static RawImage _Screen(int columns, params TextCell[] cells) => new() {
    Width = columns * 8,
    Height = cells.Length / columns * 16,
    Format = PixelFormat.Rgb24,
    PixelData = TextScreenRenderer.Render(new() { ColumnCount = columns, RowCount = cells.Length / columns, Cells = cells }, BitmapFontEmbedded.IbmVga8x16).PixelData,
  };

  private static TheDrawFontFile _WrittenAndRead(RawImage image) => TheDrawFontReader.FromBytes(TheDrawFontWriter.ToBytes(TheDrawFontFile.FromRawImage(image)));

  private static void _AssertSamePicture(RawImage actual, RawImage expected) {
    Assert.That((actual.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)));
    Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
  }

  [Test]
  [Category("Integration")]
  public void GivenAFontOfEachType_WhenDrawn_ThenItLooksAsAnsiloveDrawsItsScreen([Range(0, 2)] int index)
    => _AssertSamePicture(TheDrawFontFile.ToRawImage(_Letters(), index), PngFile.ToRawImage(PngReader.FromBytes(_Bytes($"{_Fixture}.{index}.ansilove.png"))));

  [Test]
  [Category("Unit")]
  public void GivenAFileWithSeveralFonts_WhenRead_ThenEachIsAFrameWithItsNameAndType() {
    var file = _Letters();
    Assert.That(TheDrawFontFile.ImageCount(file), Is.EqualTo(3));
    Assert.That(file.Fonts.Select(static f => (f.Name, f.Type, f.Spacing)), Is.EqualTo(new[] {
      ("Outline", TheDrawFontType.Outline, (byte)1), ("Block", TheDrawFontType.Block, (byte)1), ("Color", TheDrawFontType.Color, (byte)1),
    }));
    Assert.That((file.Fonts[0].Has('Q'), file.Fonts[0].Has('R'), file.Fonts[0].Has(' '), file.Fonts[0].Has('\u007F')), Is.EqualTo((true, false, false, false)));
  }

  [Test]
  [Category("Unit")]
  public void GivenAFile_WhenWrittenAgain_ThenNoByteChanges() {
    var data = _Bytes(_Fixture);
    Assert.That(TheDrawFontWriter.ToBytes(TheDrawFontReader.FromBytes(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void GivenAFile_WhenOnlyMeasured_ThenTheInfoIsThatOfThePicture() {
    var info = TheDrawFontFile.ReadImageInfo(_Bytes(_Fixture))!.Value;
    var picture = TheDrawFontFile.ToRawImage(_Letters());
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((picture.Width, picture.Height, 3)));
    Assert.That(TheDrawFontFile.ReadImageInfo(_Bytes("plain.bin")), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void GivenARecordBehindTheFonts_WhenDrawn_ThenThePictureCarriesItsTexts()
    => Assert.That(TheDrawFontFile.ToRawImage(_Letters()).Metadata!.TextEntries.Select(static e => (e.Keyword, e.Text)), Does.Contain(("Title", "Letters")).And.Contain(("Author", "Somebody")));

  [Test]
  [Category("Unit")]
  public void GivenAnAmpersand_WhenItEndsARow_ThenItIsASignAndElsewhereACharacter() {
    Assert.That(_CellsOf(TheDrawFontType.Color, 2, 1, 0x26, 0x0A, 0x26, 0x0D, 0x41, 0x0B, 0x26, 0x00), Is.EqualTo(new[] { (0, 0, (byte)'&', (byte)0x0A), (0, 1, (byte)'A', (byte)0x0B) }));
    Assert.That(_CellsOf(TheDrawFontType.Block, 2, 1, 0x26, 0x41, 0x26, 0x00), Is.EqualTo(new[] { (0, 0, (byte)'&', (byte)7), (1, 0, (byte)'A', (byte)7) }));
  }

  [Test]
  [Category("Unit")]
  public void GivenRowsBelowTheBaseLine_WhenDrawn_ThenTheSheetHasRoomForThem() {
    var file = TheDrawFontReader.FromBytes(_FileOf(TheDrawFontType.Block, 1, 1, 0xDB, 0x0D, 0xDB, 0xDB, 0x26, 0x00));
    Assert.That((TheDrawFontFile.ToRawImage(file).Width, TheDrawFontFile.ToRawImage(file).Height), Is.EqualTo((16, 32)));
  }

  [Test]
  [Category("Unit")]
  public void GivenBlinkingCharacters_WhenDrawn_ThenTheirGroundIsDark() {
    byte[] Draw(byte attribute) => TheDrawFontFile.ToRawImage(TheDrawFontReader.FromBytes(_FileOf(TheDrawFontType.Color, 1, 1, 0xB1, attribute, 0))).ToRgb24();
    Assert.That(Draw(0x9E), Is.EqualTo(Draw(0x1E)));
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedFiles_WhenRead_ThenTheyAreRefused() {
    var good = _Bytes(_Fixture);
    byte[] With(int at, byte value) {
      var copy = (byte[])good.Clone();
      copy[at] = value;
      return copy;
    }

    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(good[..20]), "no font");
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(good[..200]), "cut in the header");
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(good[..240]), "cut in the letters");
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(With(1, (byte)'t')), "signature");
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(With(24, 13)), "name too long");
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(With(41, 3)), "unknown type");
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(With(46, 0x7F)), "letter outside");
      Assert.Throws<InvalidDataException>(() => TheDrawFontFile.ToRawImage(TheDrawFontReader.FromBytes(_FileOf(TheDrawFontType.Color, 1, 1, 0xDB))), "no colour");
      Assert.Throws<InvalidDataException>(() => TheDrawFontFile.ToRawImage(TheDrawFontReader.FromBytes(_FileOf(TheDrawFontType.Block, 255, 255, 0))), "too large");
    });
  }

  [Test]
  [Category("Integration")]
  public void GivenTheSheetOfAFont_WhenMadeAFontAgain_ThenNoPixelChanges([Range(0, 2)] int index) {
    var sheet = TheDrawFontFile.ToRawImage(_Letters(), index);
    var again = _WrittenAndRead(sheet);
    _AssertSamePicture(TheDrawFontFile.ToRawImage(again), sheet);
    Assert.That(again.Fonts.Single().Type, Is.EqualTo(index == 2 ? TheDrawFontType.Color : TheDrawFontType.Block));
  }

  [Test]
  [Category("Unit")]
  public void GivenFullAndHalfBlocks_WhenMadeAFont_ThenTheyStandOnBlackAndNotAsBlanksOnAGround() {
    var file = _WrittenAndRead(_Screen(4, new(0xDB, 7, 0), new(0xDC, 7, 0), new(0xDF, 7, 0), new(0xDD, 7, 0)));
    Assert.That(file.Fonts[0].Type, Is.EqualTo(TheDrawFontType.Block));
    Assert.That(file.Fonts[0].CellsOf(0).Select(static c => c.Character), Is.EqualTo(new byte[] { 0xDB, 0xDC, 0xDF, 0xDD }));
  }

  [TestCase(1, 1)]
  [TestCase(30, 12)]
  [TestCase(16, 1)]
  [TestCase(16 * 30, 5 * 12)]
  [TestCase(16 * 3, 4 * 7)]
  [TestCase(7 * 11, 9)]
  [Category("Integration")]
  public void GivenAScreenOfAnySizeAFontCanHave_WhenMadeAFont_ThenNoPixelChanges(int columns, int rows) {
    var cells = Enumerable.Range(0, columns * rows).Select(static i => new TextCell((byte)(0xB0 + i % 3), (byte)(1 + i % 15), (byte)(i % 7 == i % 15 + 1 ? 0 : i % 7))).ToArray();
    var image = _Screen(columns, cells);
    _AssertSamePicture(TheDrawFontFile.ToRawImage(_WrittenAndRead(image)), image);
  }

  [TestCase((byte)0x0D, Description = "a colour that reads as the end of the row")]
  [TestCase((byte)0x07)]
  [Category("Unit")]
  public void GivenAPictureOfAnAmpersand_WhenMadeAFont_ThenItIsNeverTakenForASign(byte color) {
    var file = _WrittenAndRead(_Screen(1, new TextCell((byte)'&', color, 0)));
    var cell = file.Fonts[0].CellsOf(0).Single();
    Assert.That((cell.Character, cell.Attribute), Is.Not.EqualTo(((byte)TheDrawFont.TheDrawFont.Blank, color)).And.Not.EqualTo(((byte)'&', (byte)0x0D)));

    // With room behind it an & without colour stays one.
    var wide = _Screen(2, new TextCell((byte)'&', 7, 0), new TextCell(0x20, 7, 0));
    _AssertSamePicture(TheDrawFontFile.ToRawImage(_WrittenAndRead(wide)), wide);
  }

  [TestCase(8 * 31, 16)]
  [TestCase(8, 16 * 13)]
  [TestCase(12, 16)]
  [TestCase(8, 20)]
  [TestCase(16 * 31 * 8, 16)]
  [Category("Unit")]
  public void GivenAPictureThatIsNoSheet_WhenMadeAFont_ThenItIsRefused(int width, int height)
    => Assert.Throws<ArgumentException>(() => TheDrawFontFile.FromRawImage(new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = new byte[width * height * 3] }));

  [Test]
  [Category("Unit")]
  public void GivenAFontFile_WhenDetected_ThenItIsOneAndOtherPicturesAreNot() {
    Assert.That(FormatRegistry.DetectFromBytes(_Bytes(_Fixture)), Is.EqualTo(ImageFormat.TheDrawFont));
    foreach (var other in (byte[][])[[0xFF, 0xD8, 0xFF, 0xE0], [0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10], [0x42, 0x4D, 0, 0]])
      Assert.Throws<InvalidDataException>(() => TheDrawFontReader.FromBytes(other));
  }
}
