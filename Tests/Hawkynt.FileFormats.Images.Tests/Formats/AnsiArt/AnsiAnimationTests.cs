using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.AnsiArt;
using FileFormat.Core;
using FileFormat.TextMode;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.AnsiArt.Tests;

[TestFixture]
public sealed class AnsiAnimationTests {

  private static byte[] _Ansi(string text) => Encoding.Latin1.GetBytes(text);

  /// <summary>An animation with the SAUCE record that says so, made here and not by the writer.</summary>
  private static byte[] _Animation(string text, int columns = 10, int rows = 3, byte fileType = 2) {
    var record = new byte[128];
    record.AsSpan(7, 83).Fill((byte)' ');
    "SAUCE00"u8.CopyTo(record);
    (record[94], record[95], record[96], record[98]) = (1, fileType, (byte)columns, (byte)rows);
    return [.. _Ansi(text + "\u001A"), .. record];
  }

  private static string[] _Pictures(AnsiArtFile file) => [.. Enumerable.Range(0, AnsiArtFile.ImageCount(file)).Select(i => {
    var cells = file.Pictures is { } pictures ? pictures[i].Cells : file.Cells;
    return string.Join('|', Enumerable.Range(0, file.RowCount).Select(r
      => Encoding.Latin1.GetString([.. cells.Skip(r * file.ColumnCount).Take(file.ColumnCount).Select(static c => c.CodePoint)]).TrimEnd()));
  })];

  [TestCase("one\u001B[2Jtwo", new[] { "one||", "two||" }, Description = "clearing ends a picture")]
  [TestCase("one\u001B[2J\u001B[2J \u001B[2Jtwo", new[] { "one||", "two||" }, Description = "a black picture is none")]
  [TestCase("one\u001B[2Jone\u001B[2Jtwo", new[] { "one||", "two||" }, Description = "the same picture again is none")]
  [TestCase("one\u000Ctwo", new[] { "one||", "two||" })]
  [TestCase("aaaaaaaaaa\u001B[Hbbbbb", new[] { "aaaaaaaaaa||", "bbbbbaaaaa||" }, Description = "the upper left behind a row of characters")]
  [TestCase("aaaa\u001B[Hbb", new[] { "bbaa||" }, Description = "the upper left behind less than a row")]
  [TestCase("aaaaaaaaaa\u001B[2;1Hb", new[] { "aaaaaaaaaa|b|" }, Description = "another place")]
  [TestCase("\u001B[1;1Ha\u001B[1;1Hb\u001B[1;1Hc", new[] { "c||" })]
  [TestCase("1\r\n2\r\n3\r\n4", new[] { "2|3|4" }, Description = "the screen does not grow")]
  [TestCase("\u001B[3;10Ha", new[] { "|         a|" }, Description = "the last place moves everything up")]
  [TestCase("\u001B[?7l\u001B[3;9Habc\u001B[?7h", new[] { "||        ac" }, Description = "the cursor stays in the last column")]
  [TestCase("\u001B[99;99H\u001B[Da", new[] { "||        a" }, Description = "moves stop at the edges")]
  [TestCase("abc\b\bd\u0000\u0007e", new[] { "ade||" })]
  [TestCase("a\u001B[MFT120CDE\u000Eb", new[] { "ab||" }, Description = "music")]
  [TestCase("a\u001B[Mb\u001B[m\u000E", new[] { "ab\u000E||" }, Description = "no music")]
  [TestCase("abcdef\u001B[3D\u001B[K", new[] { "abc||" })]
  [TestCase("abcdef\u001B[3D\u001B[1K", new[] { "    ef||" })]
  [TestCase("abcdef\u001B[2K", new[] { "||" })]
  [TestCase("abc\r\nabc\r\nabc\u001B[2;2H\u001B[J", new[] { "abc|a|" })]
  [TestCase("abc\r\nabc\r\nabc\u001B[2;2H\u001B[1J", new[] { "|  c|abc" })]
  [Category("Unit")]
  public void GivenAnAnimation_WhenRead_ThenItHasThePicturesTheScreenShowed(string text, string[] pictures) {
    var file = AnsiArtReader.FromBytes(_Animation(text));
    Assert.That((file.ColumnCount, file.RowCount), Is.EqualTo((10, 3)));
    Assert.That(_Pictures(file), Is.EqualTo(pictures));
  }

  [Test]
  [Category("Unit")]
  public void GivenAScreenfulOfCharacters_WhenRead_ThenAPictureEnds() {
    var file = AnsiArtReader.FromBytes(_Animation(string.Concat("abc".Select(static c => "\u001B[2;1H\u001B[1A" + new string(c, 29) + "\u001B[3;1H" + c))));
    Assert.That(_Pictures(file), Is.EqualTo(new[] { "aaaaaaaaaa|aaaaaaaaaa|aaaaaaaaa", "bbbbbbbbbb|bbbbbbbbbb|bbbbbbbbb", "cccccccccc|cccccccccc|ccccccccc" }));
  }

  [Test]
  [Category("Unit")]
  public void GivenARecordWithoutASize_WhenRead_ThenTheScreenHas80ColumnsAnd25Rows() {
    var file = AnsiArtReader.FromBytes(_Animation("a", 0, 0));
    Assert.That((file.ColumnCount, file.RowCount, AnsiArtFile.ImageCount(file)), Is.EqualTo((80, 25, 1)));
  }

  [TestCase("one\u001B[2Jtwo", 2, Description = "cleared")]
  [TestCase("one\u000Ctwo", 1, Description = "0C is a character in still pictures")]
  [TestCase("one\u001B[40;1H\u001B[2Jtwo", 1, Description = "a picture of more than 25 rows")]
  [TestCase("\u001B[2Jone", 1, Description = "cleared before anything was drawn")]
  [Category("Unit")]
  public void GivenNoRecord_WhenRead_ThenClearingShowsAnAnimation(string text, int pictures)
    => Assert.That(AnsiArtFile.ImageCount(AnsiArtReader.FromBytes(_Ansi(text))), Is.EqualTo(pictures));

  [TestCase(159, 1)]
  [TestCase(160, 2)]
  [Category("Unit")]
  public void GivenNoRecord_WhenRead_ThenTwoRowsDrawnOverShowAnAnimation(int replaced, int pictures)
    => Assert.That(AnsiArtFile.ImageCount(AnsiArtReader.FromBytes(_Ansi(new string('a', 240) + "\u001B[H" + new string('b', replaced)))), Is.EqualTo(pictures));

  [Test]
  [Category("Unit")]
  public void GivenARecordOfAStillPicture_WhenRead_ThenItIsOne() {
    var file = AnsiArtReader.FromBytes(_Animation("gone\r\ntoo\u001B[2Jtwo", fileType: 1));
    Assert.That((file.Pictures, _Pictures(file)), Is.EqualTo(((IReadOnlyList<AnsiArtPicture>?)null, new[] { "two" })));
  }

  [Test]
  [Category("Unit")]
  public void GivenALongStillPicture_WhenRead_ThenItIsNoAnimation() {
    var file = AnsiArtReader.FromBytes(_Ansi(string.Concat(Enumerable.Range(0, 200).Select(static i => new string((char)('a' + i % 26), 79) + "\r\n"))));
    Assert.That((file.Pictures, file.RowCount), Is.EqualTo(((IReadOnlyList<AnsiArtPicture>?)null, 200)));
  }

  [Test]
  [Category("Integration")]
  public void GivenAFileMadeFromTheSpecification_WhenRead_ThenThePicturesAreThoseOfFFmpeg() {
    FileInfo Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", name));
    var source = Fixture("scenes.ans");
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(source))!;
    var other = FormatRegistry.Read(Fixture("scenes.ans.ffmpeg.png"))!;

    Assert.That((entry.Format, entry.GetImageCount!(source), other.Height), Is.EqualTo((ImageFormat.AnsiArt, 3, 1200)));
    Assert.That((byte[])[.. entry.LoadAllRawImages!(source)!.SelectMany(static p => p.ToRgb24())], Is.EqualTo(other.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void GivenOneOf256Colours_WhenRead_ThenItIsThatOfTheCube() {
    var file = AnsiArtReader.FromBytes(_Ansi("\u001B[38;5;202;48;5;12ma\u001B[38;5;255;48;5;3mb\u001B[38;2;5;31;5mc"));
    Assert.That(file.TrueColors![..3], Is.EqualTo(new AnsiArtColors[] {
      new(new(255, 95, 0), new(0x55, 0x55, 0xFF)), new(new(238, 238, 238), new(0xAA, 0x55, 0)), new(new(238, 238, 238), new(0xAA, 0x55, 0)),
    }));
    Assert.That(file.Cells[2], Is.EqualTo(new TextCell((byte)'c', 7, 0)), "numbers of a colour are not codes");
  }

  private static RawImage _Noise(int seed, int columns, int rows) {
    Random random = new(seed);
    byte[] never = [0x00, 0x07, 0x08, 0x09, 0x0A, 0x0C, 0x0D, 0x1A, 0x1B];
    return AnsiArtFile.ToRawImage(new() {
      ColumnCount = columns,
      RowCount = rows,
      Cells = [.. Enumerable.Range(0, columns * rows).Select(_ => (byte)random.Next(256)).Select(c => new TextCell(never.Contains(c) ? (byte)'x' : c, (byte)random.Next(16), (byte)random.Next(16)))],
    });
  }

  [TestCase(80, 25)]
  [TestCase(1, 1)]
  [TestCase(1, 2)]
  [TestCase(7, 1)]
  [TestCase(132, 60)]
  [Category("Integration")]
  public void GivenPictures_WhenStored_ThenNoPixelChanges(int columns, int rows) {
    RawImage[] pictures = [.. Enumerable.Range(1, 4).Select(i => _Noise(i, columns, rows))];
    var file = AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(AnsiArtFile.FromRawImages(pictures)));

    Assert.That((file.ColumnCount, file.RowCount, AnsiArtFile.ImageCount(file)), Is.EqualTo((columns, rows, 4)));
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(AnsiArtFile.ToRawImage(file, i).ToRgb24(), Is.EqualTo(pictures[i].ToRgb24()), $"picture {i}");
  }

  [Test]
  [Category("Integration")]
  public void GivenAnAnimation_WhenWrittenAnew_ThenPicturesBlinkingAndTheRecordStay() {
    var file = AnsiArtReader.FromBytes(_Animation("\u001B[5;1;33;44mone\u001B[0m\u001B[2J\u001B[1;200;10;20ttwo\u001B[3;9H\u001B[46m\u001B[K"));
    var again = AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(file));

    Assert.That(_Pictures(again), Is.EqualTo(_Pictures(file)));
    Assert.That(again.Pictures![0].Cells[0], Is.EqualTo(new TextCell((byte)'o', 14, 1, true)));
    Assert.That((again.Sauce!.FileType, again.Sauce.TInfo1, again.Sauce.TInfo2), Is.EqualTo(((byte)2, (ushort)10, (ushort)3)));
    for (var i = 0; i < 2; ++i)
      Assert.That(AnsiArtFile.ToRawImage(again, i).ToRgb24(), Is.EqualTo(AnsiArtFile.ToRawImage(file, i).ToRgb24()), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void GivenAStillPictureThatLooksLikeAnAnimation_WhenWritten_ThenTheRecordSaysThatItIsNone() {
    var text = string.Concat(Enumerable.Range(0, 30).Select(static i => new string((char)('a' + i % 26), 79) + "\u0008\b\b\u0008" + "\r\n"));
    var file = AnsiArtReader.FromBytes(_Animation(text + new string('\u0008', 80) + new string('z', 400), 80, 0, fileType: 1)) with { Sauce = null };
    var again = AnsiArtReader.FromBytes(AnsiArtWriter.ToBytes(file));
    Assert.That((again.Pictures, again.RowCount), Is.EqualTo(((IReadOnlyList<AnsiArtPicture>?)null, file.RowCount)));
    Assert.That(AnsiArtFile.ToRawImage(again).ToRgb24(), Is.EqualTo(AnsiArtFile.ToRawImage(file).ToRgb24()));
  }

  [TestCase(1)]
  [TestCase(2)]
  [Category("Integration")]
  public void GivenAWrittenAnimation_WhenFFmpegPlaysIt_ThenItShowsTheSamePictures(int count) {
    // A blank in the last place: FFmpeg does not know how to keep the cursor there.
    TextCell[] Cells(int seed) => [.. Enumerable.Range(0, 2000).Select(i => new TextCell(i == 1999 ? (byte)' ' : (byte)(0xB0 + (i * seed + i / 80) % 0x30), (byte)((i + seed) % 16), (byte)(i == 1999 ? 0 : i / 80 * seed % 16)))];
    AnsiArtPicture[] pictures = [new(Cells(3)), new(Cells(5))];
    var file = new AnsiArtFile { ColumnCount = 80, RowCount = 25, Cells = pictures[0].Cells, Pictures = pictures };
    var data = AnsiArtWriter.ToBytes(file);
    ReadOnlySpan<byte> text = data.AsSpan(0, data.Length - 129);
    var home = text.LastIndexOf("\e[H"u8);

    var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"ansimation-{Guid.NewGuid():N}.ans");
    File.WriteAllBytes(path, (count == 1 ? text[..home] : text).ToArray());
    try {
      using var process = ExternalTool.StartOrIgnore("ffmpeg", $"-v error -f tty -video_size 640x400 -chars_per_frame 999999 -i \"{path}\" -pix_fmt rgb24 -f rawvideo -");
      var errors = process.StandardError.ReadToEndAsync();
      using MemoryStream output = new();
      process.StandardOutput.BaseStream.CopyTo(output);
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, errors.Result);
      Assert.That(output.ToArray(), Is.EqualTo(AnsiArtFile.ToRawImage(AnsiArtReader.FromBytes(data), count - 1).ToRgb24()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenPicturesThatCannotBeWritten_WhenStored_ThenTheyAreRefused() {
    Assert.Multiple(() => {
      Assert.That(() => AnsiArtFile.FromRawImages([]), Throws.ArgumentException);
      Assert.That(() => AnsiArtFile.FromRawImages([_Noise(1, 2, 2), _Noise(1, 2, 3)]), Throws.ArgumentException, "two sizes");
      Assert.That(() => AnsiArtFile.FromRawImages([_Noise(1, 200, 100)]), Throws.ArgumentException, "too large for a screen");
      Assert.That(() => AnsiArtFile.ToRawImage(AnsiArtReader.FromBytes(_Ansi("a")), 1), Throws.InstanceOf<ArgumentOutOfRangeException>());
      foreach (var character in new byte[] { 0x00, 0x07, 0x08, 0x0C, 0x0A })
        Assert.That(() => AnsiArtWriter.ToBytes(new() { ColumnCount = 1, RowCount = 1, Cells = [new(character, 7, 0)], Pictures = [new([new(character, 7, 0)])] }), Throws.ArgumentException, $"{character:X2}");
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedAnimations_WhenRead_ThenTheyEnd() {
    foreach (var text in new[] { "\u001B[?7l\u001B[1;18Ha\ta", "\u001B[999999999B\u001B[99999999999999C", "a\u001B[", "a\u001B[M", "\u001B[38;5", "\u001B[u\u001B[999A" })
      Assert.That(() => AnsiArtReader.FromBytes(_Animation(text, 18)), Throws.Nothing, text);
    Assert.That(() => AnsiArtReader.FromBytes(_Animation(string.Concat(Enumerable.Repeat("a\u001B[2Jb\u001B[2J", 2000)), 200, 80)), Throws.InstanceOf<InvalidDataException>(), "more pictures than fit the memory");
  }
}
