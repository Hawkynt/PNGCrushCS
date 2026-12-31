using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.AnsiArt;
using FileFormat.Core;
using FileFormat.Nfo;
using FileFormat.TextMode;

namespace FileFormat.Nfo.Tests;

[TestFixture]
public sealed class NfoTests {

  [Test]
  [Category("Unit")]
  public void FromBytes_Null_Throws()
    => Assert.Throws<ArgumentNullException>(() => NfoReader.FromBytes(null!));

  [Test]
  [Category("Unit")]
  public void FromFile_Missing_Throws() {
    var missing = new FileInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".nfo"));
    Assert.Throws<FileNotFoundException>(() => NfoReader.FromFile(missing));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_Empty_ProducesEmptyFile() {
    var f = NfoReader.FromBytes([]);
    Assert.That(f.ColumnCount, Is.EqualTo(0));
    Assert.That(f.RowCount, Is.EqualTo(0));
    Assert.That(f.Screen.Cells, Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_TwoCrLfLines_ProducesTwoRowsPaddedTo80() {
    var data = Encoding.ASCII.GetBytes("hello\r\nworld\r\n");
    var f = NfoReader.FromBytes(data);
    Assert.That(f.RowCount, Is.EqualTo(2));
    Assert.That(f.ColumnCount, Is.EqualTo(80));
    Assert.That(f.Screen.Cells[0].CodePoint, Is.EqualTo((byte)'h'));
    Assert.That(f.Screen.Cells[80].CodePoint, Is.EqualTo((byte)'w'));
    // Padding past the line: spaces.
    Assert.That(f.Screen.Cells[5].CodePoint, Is.EqualTo((byte)0x20));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_StripsTrailingEofMarker() {
    var data = new byte[] { (byte)'A', (byte)'B', 0x1A };
    var f = NfoReader.FromBytes(data);
    Assert.That(f.RowCount, Is.EqualTo(1));
    Assert.That(f.Screen.Cells[0].CodePoint, Is.EqualTo((byte)'A'));
    Assert.That(f.Screen.Cells[1].CodePoint, Is.EqualTo((byte)'B'));
  }

  [Test]
  [Category("Integration")]
  public void Writer_RoundTrip_PreservesTextContent() {
    // Build a synthetic box-drawing NFO from raw CP437 bytes (skip Encoding.GetEncoding(437)
    // because .NET 8 doesn't ship CP437 without System.Text.Encoding.CodePages).
    byte[] raw = [
      0xC9, 0xCD, 0xCD, 0xBB, 0x0D, 0x0A,   // ╔══╗ CRLF
      0xBA, (byte)'O', (byte)'K', 0xBA, 0x0D, 0x0A, // ║OK║ CRLF
      0xC8, 0xCD, 0xCD, 0xBC, 0x0D, 0x0A,   // ╚══╝ CRLF
    ];
    var original = NfoReader.FromBytes(raw);
    var bytes = NfoWriter.ToBytes(original);
    var reloaded = NfoReader.FromBytes(bytes);
    Assert.That(reloaded.RowCount, Is.EqualTo(3));
    Assert.That(reloaded.Screen.Cells[0].CodePoint, Is.EqualTo(0xC9)); // ╔
    Assert.That(reloaded.Screen.Cells[3].CodePoint, Is.EqualTo(0xBB)); // ╗
    Assert.That(reloaded.Screen.Cells[80 * 2 + 0].CodePoint, Is.EqualTo(0xC8)); // ╚ on row 3
  }

  private static byte[] _Bytes(string text) => Encoding.Latin1.GetBytes(text);

  private static string[] _Rows(NfoFile file) => [.. file.Screen.Cells.Chunk(file.ColumnCount).Select(static r => Encoding.Latin1.GetString([.. r.Select(static c => c.CodePoint)]).TrimEnd())];

  /// <summary>Text with a SAUCE record behind it, made here and not by the writer.</summary>
  private static byte[] _WithSauce(string text, int columns, string comment = "", string font = "") {
    var record = new byte[128];
    record.AsSpan(7, 83).Fill((byte)' ');
    "SAUCE00"u8.CopyTo(record);
    record[94] = 1;
    BitConverter.TryWriteBytes(record.AsSpan(96), (ushort)columns);
    record[104] = (byte)(comment.Length > 0 ? 1 : 0);
    Encoding.ASCII.GetBytes(font).CopyTo(record, 106);
    return [.. _Bytes(text + "\u001A" + (comment.Length > 0 ? "COMNT" + comment.PadRight(64) : "")), .. record];
  }

  private static NfoFile _File(int columns, params TextCell[] cells) => new() { Screen = new() { ColumnCount = columns, RowCount = cells.Length / columns, Cells = cells } };

  [TestCase("a\nb\rc\r\nd", new[] { "a", "b", "c", "d" })]
  [TestCase("a\r\r\nb", new[] { "a", "b" }, Description = "text mode added a 0D to a line that had one")]
  [TestCase("a\r\n\r\nb\r\n\r\n", new[] { "a", "", "b", "" })]
  [TestCase("a\tb\r\n12345678\tc", new[] { "a       b", "12345678        c" })]
  [TestCase("a\u001Ab\r\nc", new[] { "a" }, Description = "the end-of-file byte ends the text")]
  [TestCase("\u001Ba", new[] { "\u001Ba" }, Description = "an arrow, not a code")]
  [Category("Unit")]
  public void GivenPlainText_WhenRead_ThenEveryLineIsARow(string text, string[] rows)
    => Assert.That(_Rows(NfoReader.FromBytes(_Bytes(text))), Is.EqualTo(rows));

  [Test]
  [Category("Unit")]
  public void GivenAFullLine_WhenRead_ThenNoEmptyRowFollows() {
    var full = new string('a', 80);
    Assert.That(_Rows(NfoReader.FromBytes(_Bytes($"{full}\r\n{full}\r\nb"))), Is.EqualTo(new[] { full, full, "b" }));
  }

  [TestCase(83, 83)]
  [TestCase(12, 80)]
  [TestCase(5000, 4096)]
  [Category("Unit")]
  public void GivenNoWidth_WhenRead_ThenTheLongestLineIsIt(int length, int columns)
    => Assert.That(NfoReader.FromBytes(_Bytes(new string('a', length))).ColumnCount, Is.EqualTo(columns));

  [Test]
  [Category("Unit")]
  public void GivenBlanksAtTheEndOfALine_WhenRead_ThenTheyMakeItNoLonger() {
    var file = NfoReader.FromBytes(_Bytes(new string(' ', 117) + "\r\n" + new string('a', 79) + "    \t\r\nb"));
    Assert.That((file.ColumnCount, file.RowCount), Is.EqualTo((80, 3)));
  }

  [Test]
  [Category("Unit")]
  public void GivenSauce_WhenRead_ThenItIsNotDrawnAndItsWidthCounts() {
    var file = NfoReader.FromBytes(_WithSauce("abcdefghijkl\r\nm", 10, "A comment"));
    Assert.That((file.ColumnCount, string.Join('|', _Rows(file))), Is.EqualTo((10, "abcdefghij|kl|m")));
    Assert.That(NfoFile.ToRawImage(file).Metadata!.TextEntries.Single().Text, Is.EqualTo("A comment"));
  }

  [Test]
  [Category("Unit")]
  public void GivenSauceThatStatesNoWidth_WhenRead_ThenTheLongestLineIsIt()
    => Assert.That(NfoReader.FromBytes(_WithSauce(new string('a', 90), 0)).ColumnCount, Is.EqualTo(90));

  [Test]
  [Category("Unit")]
  public void GivenCodes_WhenRead_ThenTheyColourAndMoveTheText() {
    var file = NfoReader.FromBytes(_Bytes("\u001B[1;31;44mab\u001B[3Cc\u001B[0m\r\nd"));
    Assert.That(_Rows(file), Is.EqualTo(new[] { "ab   c", "d" }));
    Assert.That((file.Screen.Cells[0], file.Screen.Cells[80]), Is.EqualTo((new TextCell((byte)'a', 12, 1), new TextCell((byte)'d', 7, 0))));
  }

  [TestCase("a\u001B[31mb\u001B[5;44mc", 0)]
  [TestCase("a\r\n\r\n   b\r\n\r\n", 0)]
  [TestCase("abcdefghijkl", 10)]
  [TestCase("\u001B[1;1mabcdefghijkl", 10)]
  [Category("Integration")]
  public void GivenAFile_WhenWrittenAnew_ThenEveryPixelAndTheWidthStay(string text, int columns) {
    var original = NfoReader.FromBytes(columns == 0 ? _Bytes(text) : _WithSauce(text, columns, "A comment"));
    var again = NfoReader.FromBytes(NfoWriter.ToBytes(original));
    Assert.That((again.ColumnCount, again.RowCount), Is.EqualTo((original.ColumnCount, original.RowCount)));
    Assert.That(NfoFile.ToRawImage(again).ToRgb24(), Is.EqualTo(NfoFile.ToRawImage(original).ToRgb24()));
    Assert.That(again.Screen.Sauce?.Comments, Is.EqualTo(original.Screen.Sauce?.Comments));
  }

  [Test]
  [Category("Unit")]
  public void GivenPlainText_WhenWritten_ThenItHasNoCodesAndNoSauce()
    => Assert.That(NfoWriter.ToBytes(NfoReader.FromBytes(_Bytes("a  \nb"))), Is.EqualTo(_Bytes("a\r\nb\r\n")));

  [TestCase(0x09)]
  [TestCase(0x0A)]
  [TestCase(0x0D)]
  [TestCase(0x1A)]
  [Category("Unit")]
  public void GivenACharacterThatDoesSomethingElse_WhenWritten_ThenItIsRefused(int character)
    => Assert.That(() => NfoWriter.ToBytes(_File(1, new TextCell((byte)character, 7, 0))), Throws.ArgumentException);

  [Test]
  [Category("Unit")]
  public void GivenAnArrowBeforeABracket_WhenWritten_ThenItStaysACharacter() {
    var file = _File(80, [.. "\u001B[31m".PadRight(80).Select(static c => new TextCell((byte)c, 7, 0))]);
    Assert.That(NfoReader.FromBytes(NfoWriter.ToBytes(file)).Screen.Cells, Is.EqualTo(file.Screen.Cells));
  }

  [TestCase(1)]
  [TestCase(40)]
  [TestCase(80)]
  [TestCase(132)]
  [Category("Integration")]
  public void GivenAPictureOfEveryCharacter_WhenStored_ThenNoPixelAndNoSizeChanges(int columns) {
    byte[] never = [0x09, 0x0A, 0x0D, 0x1A, 0x1B];
    TextCell[] cells = [.. Enumerable.Range(0, columns * (260 / columns + 2)).Select(i => new TextCell(i > 255 || never.Contains((byte)i) ? (byte)' ' : (byte)i, 7, 0))];
    var picture = NfoFile.ToRawImage(_File(columns, cells));
    var again = NfoFile.ToRawImage(NfoReader.FromBytes(NfoWriter.ToBytes(NfoFile.FromRawImage(picture))));

    Assert.That((again.Width, again.Height), Is.EqualTo((picture.Width, picture.Height)));
    Assert.That(again.ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Integration")]
  public void GivenAPictureWithTexts_WhenStored_ThenSauceKeepsThem() {
    var picture = NfoFile.ToRawImage(NfoReader.FromBytes(_WithSauce("text", 80, "A comment")));
    var again = NfoReader.FromBytes(NfoWriter.ToBytes(NfoFile.FromRawImage(picture)));
    Assert.That((again.Screen.Sauce!.Comments.Single(), _Rows(again).Single()), Is.EqualTo(("A comment", "text")));
  }

  [Test]
  [Category("Unit")]
  public void GivenAFileThatWouldFillTheMemory_WhenRead_ThenItIsRefused()
    => Assert.That(() => NfoReader.FromBytes([.. Enumerable.Repeat((byte)'a', 5000), .. Enumerable.Repeat((byte)'\n', 1_000_000)]), Throws.InstanceOf<InvalidDataException>());

  [Test]
  [Category("Integration")]
  public void GivenAFileMadeFromTheSpecification_WhenRead_ThenThePictureIsTheOneOfAnsilove([Values("lines.nfo", "colours.diz")] string name) {
    FileInfo Fixture(string file) => new(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", file));
    var picture = Hawkynt.FileFormats.Images.FormatRegistry.Read(Fixture(name))!;
    var other = Hawkynt.FileFormats.Images.FormatRegistry.Read(Fixture(name + ".ansilove.png"))!;

    Assert.That((picture.Width, picture.Height), Is.EqualTo((other.Width, other.Height)));
    Assert.That(picture.ToRgb24(), Is.EqualTo(other.ToRgb24()));
  }
}
