using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.FigletFont;
using FileFormat.TextMode;
using FileFormat.TurboRascal;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TextScreens.Tests;

/// <summary>Fonts of FIGlet (.flf) and TOIlet (.tlf), whose letters are made of characters.</summary>
[TestFixture]
public sealed class FigletFontFileTests {

  private const string _Standard = "standard.flf";
  private const string _Letters = "letters.tlf";
  private const string _German = "ÄÖÜäöüß";

  /// <summary>The letters fixture.py had the programs print, one below the other.</summary>
  private static readonly int[] _Printed = [.. Enumerable.Range('!', 94), .. _German.Select(static c => (int)c)];
  private static readonly int[] _Tagged = [0xA2, 0xA3, 0x20AC, 0xFF21];

  private static byte[] _Bytes(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", name));

  private static FigletFontFile _Read(string name) => FigletFontReader.FromBytes(_Bytes(name));

  /// <summary>A font of one row in which every letter is itself, but for some.</summary>
  private static string _Font(string header = "flf2a$ 1 1 9 -1 0", string behind = "", params (char Letter, string Line)[] others)
    => header + "\n" + string.Concat(Enumerable.Range(' ', 95).Select(static c => (char)c).Concat(_German).Select(c => {
      var other = Array.Find(others, o => o.Letter == c);
      return (other.Line ?? (c == '@' ? "@##" : $"{c}@@")) + "\n";
    })) + behind;

  private static FigletFontFile _Parse(string text) => FigletFontReader.FromBytes(Encoding.UTF8.GetBytes(text));

  private static (int, int, int, byte)[] _CellsOf(string line)
    => [.. _Parse(_Font(others: ('!', line))).Letters[1].CellsWith(new('$')).Select(static c => (c.Column, c.Row, c.Character.Value, c.Attribute))];

  /// <summary>The rows of a letter as a terminal shows them.</summary>
  private static string[] _RowsOf(FigletFontFile font, int code) {
    var rows = Enumerable.Repeat("", font.Header.Height).ToArray();
    foreach (var cell in font.Letters.Last(l => l.Code == code).CellsWith(font.Header.HardBlank))
      rows[cell.Row] += cell.Character.ToString();

    return [.. rows.Select(static r => r.TrimEnd())];
  }

  private static string _WithoutColors(string text) => System.Text.RegularExpressions.Regex.Replace(text, "\u001B\\[[0-9;]*m", "");

  /// <summary>A picture of text as unscii-16 has it, light grey on black.</summary>
  private static RawImage _Screen(int columns, params string[] rows) {
    var pixels = new byte[columns * 8 * rows.Length * 16 * 3];
    for (var i = 0; i < columns * rows.Length * 128; ++i) {
      var (cell, dot) = (i / 128, i % 128);
      if ((UnsciiFont.DotsOf(new(rows[cell / columns].PadRight(columns)[cell % columns]))[dot / 8] & 0x80 >> dot % 8) != 0)
        pixels.AsSpan(((cell / columns * 16 + dot / 8) * columns * 8 + cell % columns * 8 + dot % 8) * 3, 3).Fill(0xAA);
    }

    return new() { Width = columns * 8, Height = rows.Length * 16, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static FigletFontFile _WrittenAndRead(RawImage image) => FigletFontReader.FromBytes(FigletFontWriter.ToBytes(FigletFontFile.FromRawImage(image)));

  private static void _AssertSamePicture(RawImage actual, RawImage expected) {
    Assert.That((actual.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)));
    Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
  }

  [TestCase(_Standard, "figlet")]
  [TestCase(_Letters, "figlet")]
  [TestCase(_Letters, "toilet")]
  [Category("Integration")]
  public void GivenAFont_WhenItsLettersAreRead_ThenTheyAreThoseTheProgramPrints(string name, string program) {
    // figlet knows no colours. toilet cuts rows that are longer than the first one, reads octal tags as decimal, takes the first letter of
    // a number for the last, and loses count behind a negative one.
    var codes = _Printed.Where(c => name != _Letters || c != (program == "figlet" ? 'A' : 'ß')).Concat(name != _Letters ? [] : program == "figlet" ? _Tagged : [0x20AC]).ToArray();
    var printed = _WithoutColors(Encoding.UTF8.GetString(_Bytes($"{name}.{program}.txt"))).Split('\n');
    var font = _Read(name);
    var height = font.Header.Height;
    Assert.That(printed, Has.Length.EqualTo(codes.Length * height + 1));
    Assert.Multiple(() => {
      for (var i = 0; i < codes.Length; ++i)
        Assert.That(_RowsOf(font, codes[i]), Is.EqualTo(printed.Skip(i * height).Take(height).Select(static r => r.TrimEnd())), $"letter {codes[i]:X}");
    });
  }

  [Test]
  [Category("Integration")]
  public void GivenTheStandardFont_WhenDrawn_ThenTheSheetShowsWhatFigletPrints() {
    var printed = Encoding.UTF8.GetString(_Bytes($"{_Standard}.figlet.txt")).Split('\n');
    var font = _Read(_Standard);
    var picture = FigletFontFile.ToRawImage(font);
    const int height = 6;
    var columns = picture.Width / 8 / 16;
    var rows = Enumerable.Range(0, 7 * height).Select(row => string.Concat(Enumerable.Range(0, 16).Select(across => {
      var index = row / height * 16 + across;
      return (index is 0 or > 101 ? "" : printed[(index - 1) * height + row % height]).PadRight(columns);
    }))).ToArray();
    _AssertSamePicture(picture, _Screen(columns * 16, rows));
  }

  [Test]
  [Category("Unit")]
  public void GivenAFontWithMoreLetters_WhenRead_ThenTheyAreFurtherFramesWithTheirNumbers() {
    var font = _Read(_Letters);
    Assert.That(font.Letters.Skip(102).Select(static l => l.Code), Is.EqualTo(new[] { 0xA2, 0xA3, 0x20AC, -0x10, 0xFF21, 0xA2 }));
    Assert.That(font.Letters[103].Tag, Is.EqualTo("0243 octal, POUND SIGN"));
    Assert.That((FigletFontFile.ImageCount(font), FigletFontFile.ImageCount(_Read(_Standard))), Is.EqualTo((2, 2)));
    var second = FigletFontFile.ToRawImage(font, 1);
    Assert.That((second.Width, second.Height), Is.EqualTo((6 * 4 * 8, 3 * 16)));
  }

  [Test]
  [Category("Unit")]
  public void GivenAHeader_WhenRead_ThenItsNumbersAreThere() {
    var header = _Read(_Standard).Header;
    Assert.That((header.HardBlank.Value, header.Height, header.Baseline, header.MaxLength, header.OldLayout, header.IsRightToLeft, header.FullLayout), Is.EqualTo(((int)'$', 6, 5, 16, 15, false, (int?)24463)));
    Assert.That(_Parse(_Font()).Header.FullLayout, Is.Null);
    Assert.That(_Parse(_Font("flf2a$ 1 1 9 -1 0 1")).Header.IsRightToLeft, Is.True);
  }

  [TestCase(_Standard)]
  [TestCase(_Letters)]
  [Category("Unit")]
  public void GivenAFont_WhenWrittenAgain_ThenNoByteChanges(string name) {
    var data = _Bytes(name);
    Assert.That(FigletFontWriter.ToBytes(FigletFontReader.FromBytes(data)), Is.EqualTo(data));
  }

  [TestCase(_Standard)]
  [TestCase(_Letters)]
  [Category("Unit")]
  public void GivenAFont_WhenOnlyMeasured_ThenTheInfoIsThatOfThePicture(string name) {
    var info = FigletFontFile.ReadImageInfo(_Bytes(name))!.Value;
    var picture = FigletFontFile.ToRawImage(_Read(name));
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((picture.Width, picture.Height, 2)));
    Assert.That(FigletFontFile.ReadImageInfo(_Bytes("plain.bin")), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void GivenColours_WhenRead_ThenTheyAreThoseToiletPrints() {
    byte[] Of(string line) => [.. _CellsOf(line).Select(static c => c.Item4)];
    Assert.Multiple(() => {
      Assert.That(Of("\u001B[1;31mr\u001B[0m.@@"), Is.EqualTo(new byte[] { 0x0C, 0x07 }));
      Assert.That(Of("\u001B[0;34;102mo@@"), Is.EqualTo(new byte[] { 0xA1 }));
      Assert.That(Of("\u001B[7;33;44mn\u001B[27m.@@"), Is.EqualTo(new byte[] { 0x61, 0x16 }));
      Assert.That(Of("\u001B[1ma\u001B[22mb\u001B[47m_\u001B[39;49mc@@"), Is.EqualTo(new byte[] { 0x0F, 0x07, 0x77, 0x07 }));
      Assert.That(Of("\u001B[41;8mx\u001B[28my@@"), Is.EqualTo(new byte[] { 0x44, 0x47 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenSignsAtTheEndOfALine_WhenRead_ThenAllOfThemGoAndHardBlanksAreBlank() {
    Assert.That(_CellsOf("a$###  "), Is.EqualTo(new[] { (0, 0, (int)'a', (byte)7), (1, 0, (int)' ', (byte)7) }));
    Assert.That(_CellsOf("   "), Is.Empty);
    Assert.That(_CellsOf("Ａb@"), Is.EqualTo(new[] { (0, 0, 0xFF21, (byte)7), (2, 0, (int)'b', (byte)7) }), "two cells wide");
  }

  [Test]
  [Category("Unit")]
  public void GivenAFontOfOneByteACharacter_WhenRead_ThenItIsLatinOrTheIbmPcAndWrittenAsItWas() {
    var latin = Encoding.Latin1.GetBytes(_Font());
    var file = FigletFontReader.FromBytes(latin);
    Assert.That((file.Encoding, _RowsOf(file, 'ß')[0]), Is.EqualTo((FigletEncoding.Latin1, "ß")));
    Assert.That(FigletFontWriter.ToBytes(file), Is.EqualTo(latin));

    var ibm = Encoding.Latin1.GetBytes(_Font(others: [('!', new string('\u00DB', 110) + "\u00B0@@")]));
    file = FigletFontReader.FromBytes(ibm);
    Assert.That((file.Encoding, _RowsOf(file, '!')[0][108..]), Is.EqualTo((FigletEncoding.Cp437, "██░")));
    Assert.That(FigletFontWriter.ToBytes(file), Is.EqualTo(ibm));
  }

  [TestCase("\r\n", true)]
  [TestCase("\r", true)]
  [TestCase("\n", false)]
  [Category("Unit")]
  public void GivenOtherLineEnds_WhenRead_ThenTheLettersAreTheSame(string end, bool isEnded) {
    var text = _Font(behind: "\n161 name\nx@@\n");
    var other = (isEnded ? text : text[..^1]).Replace("\n", end);
    var file = _Parse(other);
    Assert.That(file.Letters.SelectMany(static l => l.Rows), Is.EqualTo(_Parse(text).Letters.SelectMany(static l => l.Rows)));
    Assert.That(Encoding.UTF8.GetString(FigletFontWriter.ToBytes(file)), Is.EqualTo(other.Replace($"{end}{end}161", $"{end}161")), "only blank lines between letters go");
  }

  [Test]
  [Category("Unit")]
  public void GivenAPackedFont_WhenReadAndDetected_ThenItIsTheFontInIt() {
    var data = _Bytes(_Standard);
    using var zip = new MemoryStream();
    using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true)) {
      using var entry = archive.CreateEntry("-").Open();
      entry.Write(data);
    }

    using var gzip = new MemoryStream();
    using (var stream = new GZipStream(gzip, CompressionMode.Compress, true))
      stream.Write(data);

    foreach (var packed in (byte[][])[zip.ToArray(), gzip.ToArray()]) {
      Assert.That(FormatRegistry.DetectFromBytes(packed), Is.EqualTo(ImageFormat.FigletFont));
      Assert.That(FigletFontWriter.ToBytes(FigletFontReader.FromBytes(packed)), Is.EqualTo(data));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenAnOldFontWithoutGermanLetters_WhenRead_ThenItHasNinetyFive() {
    var text = string.Join('\n', _Font().Split('\n')[..96]) + "\n";
    Assert.That(_Parse(text).Letters, Has.Count.EqualTo(95));
  }

  [Test]
  [Category("Unit")]
  public void GivenAComment_WhenDrawnAndWrittenAgain_ThenItIsStillThere() {
    var picture = FigletFontFile.ToRawImage(_Read(_Letters));
    Assert.That(picture.Metadata!.TextEntries.Single().Text, Does.EndWith("\nÄÖÜ in the comment"));
    Assert.That(_WrittenAndRead(picture).Comments, Is.EqualTo(_Read(_Letters).Comments));
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedFiles_WhenRead_ThenTheyAreRefused() {
    var good = _Font();
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => _Parse("flf1a$ 1 1 9 -1 0\n"), "signature");
      Assert.Throws<InvalidDataException>(() => _Parse("flf2a"), "no hard blank");
      Assert.Throws<InvalidDataException>(() => _Parse(_Font("flf2a$ 1 1 9 -1")), "too few numbers");
      Assert.Throws<InvalidDataException>(() => _Parse(_Font("flf2a$ 0 1 9 -1 0")), "no rows");
      Assert.Throws<InvalidDataException>(() => _Parse(_Font("flf2a$ 1 1 9 -1 5000")), "nothing but comment");
      Assert.Throws<InvalidDataException>(() => _Parse(_Font("flf2a$ 2000000000 1 9 -1 0")), "letters larger than the file");
      Assert.Throws<InvalidDataException>(() => _Parse(good[..100]), "cut off");
      Assert.Throws<InvalidDataException>(() => _Parse(_Font(behind: "161 name\n")), "cut off behind a tag");
      Assert.Throws<InvalidDataException>(() => _Parse(_Font(behind: "name\nx@@\n")), "no number");
      Assert.Throws<InvalidDataException>(() => _Parse(_Font(behind: "0x1FFFFFFFF\nx@@\n")), "number too large");
      Assert.Throws<InvalidDataException>(() => _CellsOf("\u001B[2Jx@@"), "clears the screen");
      Assert.Throws<InvalidDataException>(() => _CellsOf("\u001B[38;5;200mx@@"), "256 colours");
      Assert.Throws<InvalidDataException>(() => FigletFontFile.ToRawImage(_Parse(_Font(others: ('!', new string('x', 1 << 20) + "@@")))), "too large");
      Assert.Throws<InvalidDataException>(() => FigletFontReader.FromBytes("PK\u0003\u0004 something else that is packed"u8.ToArray()), "archive");
    });
  }

  [TestCase(_Standard)]
  [TestCase(_Letters)]
  [Category("Integration")]
  public void GivenTheSheetOfAFont_WhenMadeAFontAgain_ThenNoPixelChanges(string name) {
    var sheet = FigletFontFile.ToRawImage(_Read(name));
    var again = FigletFontFile.FromRawImage(sheet);
    _AssertSamePicture(FigletFontFile.ToRawImage(FigletFontReader.FromBytes(FigletFontWriter.ToBytes(again))), sheet);
    Assert.That(again.Header.Line[..5], Is.EqualTo(name == _Standard ? "flf2a" : "tlf2a"), "only TOIlet knows colours");
  }

  [TestCase(1, 1)]
  [TestCase(80, 50)]
  [TestCase(15, 3)]
  [TestCase(16 * 80, 7)]
  [TestCase(16 * 3, 6 * 4)]
  [TestCase(7 * 11, 9)]
  [Category("Integration")]
  public void GivenAScreenOfAnySizeAFontCanHave_WhenMadeAFont_ThenNoPixelChanges(int columns, int rows) {
    const string characters = "█▄▌░#@$ %Aß━▚⠿ ";
    var image = _Screen(columns, [.. Enumerable.Range(0, rows).Select(row => string.Concat(Enumerable.Range(0, columns).Select(column => characters[(column * 7 + row * 3) % characters.Length])))]);
    _AssertSamePicture(FigletFontFile.ToRawImage(_WrittenAndRead(image)), image);
  }

  [Test]
  [Category("Unit")]
  public void GivenABlackPicture_WhenMadeAFont_ThenItKeepsItsSize([Values(1, 5, 16, 32)] int columns, [Values(1, 6, 7)] int rows) {
    var image = _Screen(columns, [.. Enumerable.Repeat("", rows)]);
    _AssertSamePicture(FigletFontFile.ToRawImage(_WrittenAndRead(image)), image);
  }

  [Test]
  [Category("Unit")]
  public void GivenAnyColours_WhenMadeAFont_ThenBlocksOfThemComeBack() {
    var pixels = new byte[256 * 8 * 16 * 3];
    for (var i = 0; i < pixels.Length; ++i) {
      var (x, y) = (i / 3 % (256 * 8), i / 3 / (256 * 8));
      pixels[i] = TextPalette.DefaultEga[(y < 8 ? x / 8 % 16 : x / 8 / 16) * 3 + i % 3];
    }

    var image = new RawImage { Width = 256 * 8, Height = 16, Format = PixelFormat.Rgb24, PixelData = pixels };
    _AssertSamePicture(FigletFontFile.ToRawImage(_WrittenAndRead(image)), image);
  }

  [TestCase(8 * 83, 16)]
  [TestCase(8, 16 * 51)]
  [TestCase(12, 16)]
  [TestCase(8, 20)]
  [TestCase(16 * 81 * 8, 16)]
  [TestCase(16 * 8, 16 * 53)]
  [Category("Unit")]
  public void GivenAPictureThatIsNoSheet_WhenMadeAFont_ThenItIsRefused(int width, int height)
    => Assert.Throws<ArgumentException>(() => FigletFontFile.FromRawImage(new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = new byte[width * height * 3] }));

  [Test]
  [Category("Unit")]
  public void GivenAFont_WhenDetected_ThenItIsOneAndTurboRascalStaysWhatItIs() {
    Assert.That(FormatRegistry.DetectFromBytes(_Bytes(_Standard)), Is.EqualTo(ImageFormat.FigletFont));
    Assert.That(FormatRegistry.DetectFromBytes(_Bytes(_Letters)), Is.EqualTo(ImageFormat.FigletFont));

    var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.flf");
    try {
      File.WriteAllBytes(path, _Bytes(_Standard));
      Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.FigletFont));
      File.WriteAllBytes(path, TurboRascalWriter.ToBytes(new() { PixelData = new byte[TurboRascalFile.PixelDataSize], Palette = new byte[768] }));
      Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.TurboRascal));
    } finally {
      File.Delete(path);
    }

    foreach (var other in (byte[][])[[0xFF, 0xD8, 0xFF, 0xE0], [0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10], [0x42, 0x4D, 0, 0]])
      Assert.Throws<InvalidDataException>(() => FigletFontReader.FromBytes(other));
  }

  /// <summary>Has figlet or toilet print letters with a font written here. FIGLET and TOILET name the programs where they are not on the path.</summary>
  [TestCase("figlet", _Standard)]
  [TestCase("toilet", _Standard)]
  [TestCase("toilet", _Letters)]
  [Category("Conformance")]
  public void GivenAFontWrittenHere_WhenTheProgramPrintsWithIt_ThenTheLettersAreThoseOfTheSheet(string program, string name) {
    const string text = "!#$%&()*+,.0123456789:;<=>?@ABCXYZ[]^_abcxyz{|}~";
    var sheet = FigletFontFile.ToRawImage(_Read(name));
    var font = FigletFontFile.FromRawImage(sheet);
    var folder = Directory.CreateTempSubdirectory("figlet-font");
    try {
      File.WriteAllBytes(Path.Combine(folder.FullName, "x.flf"), FigletFontWriter.ToBytes(font));
      var start = new ProcessStartInfo(Environment.GetEnvironmentVariable(program.ToUpperInvariant()) ?? program) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
      foreach (var argument in (string[])["-d", folder.FullName, "-f", "x", "-W", "-w", "20000", .. program == "toilet" ? (string[])["-E", "utf8"] : [], text])
        start.ArgumentList.Add(argument);
      start.Environment["LC_ALL"] = "C.UTF-8";

      Process? process = null;
      try {
        process = Process.Start(start);
      } catch (System.ComponentModel.Win32Exception) {
        Assert.Ignore($"no {program} on this machine to ask");
      }

      using (process) {
        var errors = process!.StandardError.ReadToEndAsync();
        var printed = _WithoutColors(process.StandardOutput.ReadToEnd()).Replace('\u00A0', ' ').Split('\n');
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, errors.Result);
        for (var row = 0; row < font.Header.Height; ++row)
          Assert.That(printed[row].TrimEnd(), Is.EqualTo(_WithoutColors(string.Concat(text.Select(c => font.Letters[c - ' '].Rows.ElementAt(row)))).Replace((char)font.Header.HardBlank.Value, ' ').TrimEnd()), $"row {row}");
      }
    } finally {
      folder.Delete(true);
    }
  }
}
