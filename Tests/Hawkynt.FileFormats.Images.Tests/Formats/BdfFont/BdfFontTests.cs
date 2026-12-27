using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.BdfFont.Tests;

[TestFixture]
public sealed class BdfFontTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "BdfFontFixtures", name);

  private static byte[] _Bytes(string text) => Encoding.Latin1.GetBytes(text);

  /// <summary>A font of the glyphs given, each a complete <c>STARTCHAR</c> to <c>ENDCHAR</c>.</summary>
  private static string _Font(string box, params string[] glyphs)
    => $"STARTFONT 2.1\nFONT Test\nSIZE 8 72 72\nFONTBOUNDINGBOX {box}\nCHARS {glyphs.Length}\n{string.Concat(glyphs)}ENDFONT\n";

  private static string _Glyph(string box, params string[] rows)
    => $"STARTCHAR a\nENCODING 97\nSWIDTH 500 0\nDWIDTH 4 0\nBBX {box}\nBITMAP\n{string.Concat(rows.Select(r => r + "\n"))}ENDCHAR\n";

  /// <summary>One byte a pixel, one for a lit pixel.</summary>
  private static byte[] _Lit(RawImage image) {
    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24).PixelData;
    return Enumerable.Range(0, image.Width * image.Height).Select(i => (byte)(rgb[i * 3] == 0 ? 0 : 1)).ToArray();
  }

  private static string[] _Rows(RawImage image)
    => _Lit(image).Chunk(image.Width).Select(r => string.Concat(r.Select(p => p == 1 ? '#' : '.'))).ToArray();

  private static RawImage _Draw(string font) => BdfFontFile.ToRawImage(BdfFontReader.FromBytes(_Bytes(font)));

  private static RawImage _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      pixels.AsSpan(i * 3, 3).Fill((byte)((i * 7919 + i / width * 31) % 5 < 2 ? 255 : 0));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  // ------------------------------------------------------------------------------------------
  // Reading
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void NegativeOffsets_PlaceTheGlyphInItsCell() {
    // The cell runs from two left of the origin and two below the baseline to three right and three up.
    var sheet = _Draw(_Font("5 5 -2 -2", _Glyph("2 2 -1 -2", "C0", "80"), _Glyph("1 3 2 0", "80", "80", "80")));
    Assert.That(_Rows(sheet), Is.EqualTo(new[] {
      ".........#",
      ".........#",
      ".........#",
      ".##.......",
      ".#........",
    }));
  }

  [Test]
  [Category("Unit")]
  public void GlyphOutsideTheFontsBox_EnlargesTheCell() {
    var file = BdfFontReader.FromBytes(_Bytes(_Font("2 2 0 0", _Glyph("2 2 0 0", "C0", "C0"), _Glyph("1 1 -1 -1", "80"))));
    Assert.That(file.Cell, Is.EqualTo(new BdfFontBox(3, 3, -1, -1)));
    Assert.That(_Rows(BdfFontFile.ToRawImage(file)), Is.EqualTo(new[] {
      ".##...",
      ".##...",
      "...#..",
    }));
  }

  [Test]
  [Category("Unit")]
  public void GlyphsWithoutACharacter_KeepTheirPlace() {
    var unencoded = _Glyph("1 1 0 0", "80").Replace("ENCODING 97", "ENCODING -1");
    var indexed = _Glyph("1 1 0 0", "00").Replace("ENCODING 97", "ENCODING -1 300");
    var data = _Bytes(_Font("1 1 0 0", _Glyph("1 1 0 0", "00"), unencoded, indexed));
    var file = BdfFontReader.FromBytes(data);

    Assert.That(_Rows(BdfFontFile.ToRawImage(file)), Is.EqualTo(new[] { ".#." }));
    Assert.That(file.Glyphs.Select(g => (g.Encoding, g.AlternateEncoding)), Is.EqualTo(new (int, int?)[] { (97, null), (-1, null), (-1, 300) }));
    Assert.That(BdfFontWriter.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void Rows_MayBeLongShortOddOrLowerCase_AndSpareBitsAreIgnored() {
    // As in FreeType and the X server: what is missing is blank and what is over is not drawn.
    var sheet = _Draw(_Font("9 4 0 0", _Glyph("9 4 0 0", "ffff", "80", "FFFF8", "f")));
    Assert.That(_Rows(sheet), Is.EqualTo(new[] { "#########", "#........", "#########", "####....." }));
  }

  [Test]
  [Category("Unit")]
  public void GlyphsWithoutPixels_AreBlankCells() {
    var sheet = _Draw(_Font("2 1 0 0", _Glyph("0 0 0 0"), _Glyph("0 1 0 0", "00"), _Glyph("2 1 0 0", "C0")));
    Assert.That(_Rows(sheet), Is.EqualTo(new[] { "....##" }));
  }

  [TestCase("\r\n")]
  [TestCase("\r")]
  [TestCase("\n\n")]
  [TestCase(" \t\n")]
  [Category("Unit")]
  public void LineEnds_MayBeAny(string end) {
    var font = _Font("3 1 0 0", _Glyph("3 1 0 0", "A0"));
    Assert.That(_Rows(_Draw(font.Replace("\n", end))), Is.EqualTo(new[] { "#.#" }));
  }

  [Test]
  [Category("Unit")]
  public void CommentsAndProperties_SurviveBeingWritten() {
    var font = _Font("1 1 0 0", _Glyph("1 1 0 0", "80"))
      .Replace("FONT Test\n", "COMMENT  indented\nCOMMENT\nFONT Caf\u00E9 Sans\n")
      .Replace("CHARS", "STARTPROPERTIES 9\nCOPYRIGHT \"Says \"\"hello\"\" twice\"\nEMPTY \"\"\nFONT_ASCENT 7\nENDPROPERTIES\nCHARS")
      .Replace("BITMAP", "ATTRIBUTES 01AF\nCOMMENT within a glyph\nBITMAP");
    var file = BdfFontReader.FromBytes(_Bytes(font));

    Assert.That(file.Comments, Is.EqualTo(new[] { " indented", "", "within a glyph" }));
    Assert.That(file.FontName, Is.EqualTo("Caf\u00E9 Sans"));
    Assert.That(file.Glyphs[0].Attributes, Is.EqualTo(0x01AF));
    Assert.That(file.Properties, Is.EqualTo(new BdfFontProperty[] {
      new("COPYRIGHT", "Says \"hello\" twice", true), new("EMPTY", "", true), new("FONT_ASCENT", "7", false),
    }));

    var again = BdfFontReader.FromBytes(BdfFontWriter.ToBytes(file));
    _AssertSame(again, file);
  }

  [Test]
  [Category("Unit")]
  public void Version22_GlobalMeasuresAndVerticalText_SurviveBeingWritten() {
    var font = _Font("1 1 0 0", _Glyph("1 1 0 0", "80").Replace("SWIDTH 500 0\nDWIDTH 4 0\n", ""))
      .Replace("2.1", "2.2").Replace("SIZE 8", "SIZE 8.5")
      .Replace("CHARS", "CONTENTVERSION 3\nMETRICSSET 2\nSWIDTH 1000.5 0\nDWIDTH 22 0\nSWIDTH1 0 -1000\nDWIDTH1 0 -22\nVVECTOR 10 14\nCHARS");
    var file = BdfFontReader.FromBytes(_Bytes(font));

    Assert.That((file.Version, file.PointSize, file.ContentVersion, file.MetricsSet), Is.EqualTo(("2.2", 8.5, (int?)3, (int?)2)));
    Assert.That(file.Metrics, Is.EqualTo(new BdfFontMetrics(new(1000.5, 0), new(22, 0), new(0, -1000), new(0, -22), new(10, 14))));
    Assert.That(file.Glyphs[0].Metrics, Is.EqualTo(default(BdfFontMetrics)));
    Assert.That(Encoding.Latin1.GetString(BdfFontWriter.ToBytes(file)), Is.EqualTo(font));
  }

  /// <summary>FreeType loads the levels 0 1 2 3, 0 7 10 15 and 1 128 192 255 from these fonts; here they span eight bits.</summary>
  [TestCase(2, "1B", new byte[] { 0, 85, 170, 255 })]
  [TestCase(4, "07AF", new byte[] { 0, 119, 170, 255 })]
  [TestCase(8, "0180C0FF", new byte[] { 1, 128, 192, 255 })]
  [Category("Unit")]
  public void GreyFonts_AreDrawnGrey(int bits, string row, byte[] expected) {
    var data = _Bytes(_Font("4 1 0 0", _Glyph("4 1 0 0", row)).Replace("SIZE 8 72 72", $"SIZE 8 72 72 {bits}"));
    var file = BdfFontReader.FromBytes(data);
    var sheet = BdfFontFile.ToRawImage(file);

    Assert.That((sheet.Format, sheet.Width, sheet.Height), Is.EqualTo((PixelFormat.Gray8, 4, 1)));
    Assert.That(sheet.PixelData, Is.EqualTo(expected));
    Assert.That(BdfFontFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(4, 1, 8, "Grayscale", "None")));
    Assert.That(BdfFontWriter.ToBytes(file), Is.EqualTo(data));
  }

  private static IEnumerable<TestCaseData> _Broken() {
    static TestCaseData Case(string name, string font) => new TestCaseData(_Bytes(font)).SetName("{m}(" + name + ")");

    var glyph = _Glyph("8 2 0 0", "FF", "81");
    var font = _Font("8 2 0 0", glyph);
    yield return Case("empty", "");
    yield return Case("Nastran bulk data", "$ comment\nBEGIN BULK\nGRID,1,,0.,0.,0.\nENDDATA\n");
    yield return Case("only the first line", "STARTFONT 2.1\n");
    yield return Case("no FONT", font.Replace("FONT Test\n", ""));
    yield return Case("no SIZE", font.Replace("SIZE 8 72 72\n", ""));
    yield return Case("no FONTBOUNDINGBOX", font.Replace("FONTBOUNDINGBOX 8 2 0 0\n", ""));
    yield return Case("no CHARS", font.Replace("CHARS 1\n", ""));
    yield return Case("no ENCODING", font.Replace("ENCODING 97\n", ""));
    yield return Case("no BBX", font.Replace("BBX 8 2 0 0\n", ""));
    yield return Case("no BITMAP", font.Replace("BITMAP\nFF\n81\n", ""));
    yield return Case("no ENDCHAR", font.Replace("ENDCHAR\n", ""));
    yield return Case("no ENDFONT", font.Replace("ENDFONT\n", ""));
    yield return Case("no ENDPROPERTIES", font.Replace("CHARS", "STARTPROPERTIES 1\nA 1\nCHARS"));
    yield return Case("open quotation", font.Replace("CHARS", "STARTPROPERTIES 1\nA \"b\nENDPROPERTIES\nCHARS"));
    yield return Case("cut off within a glyph", font[..^20]);
    yield return Case("a row short", font.Replace("81\n", ""));
    yield return Case("a row over", font.Replace("81\n", "81\n81\n"));
    yield return Case("not hexadecimal", font.Replace("81\n", "8G\n"));
    yield return Case("unknown keyword", font.Replace("DWIDTH", "DWIDHT"));
    yield return Case("fewer glyphs than stated", font.Replace("CHARS 1", "CHARS 2"));
    yield return Case("more glyphs than stated", _Font("8 2 0 0", glyph, glyph).Replace("CHARS 2", "CHARS 1"));
    yield return Case("no glyphs", _Font("8 2 0 0"));
    yield return Case("no pixels", _Font("0 0 0 0", _Glyph("0 0 0 0")));
    yield return Case("negative size", font.Replace("BBX 8 2", "BBX -8 2"));
    yield return Case("not a number", font.Replace("BBX 8 2", "BBX 8 x"));
    yield return Case("three bits a pixel", font.Replace("72 72", "72 72 3"));
    yield return Case("METRICSSET 3", font.Replace("CHARS", "METRICSSET 3\nCHARS"));
    yield return Case("huge glyph", font.Replace("BBX 8 2", "BBX 100000 100000"));
    yield return Case("widest glyph there is", font.Replace("BBX 8 2", "BBX 2147483647 2147483647"));
    yield return Case("glyph far away", font.Replace("BBX 8 2 0 0", "BBX 8 2 60000 60000"));
    yield return Case("glyph at the end of the number range", font.Replace("BBX 8 2 0 0", "BBX 8 2 2147483647 0"));
    yield return Case("huge cell", font.Replace("FONTBOUNDINGBOX 8 2", "FONTBOUNDINGBOX 50000 50000"));
    yield return Case("many large glyphs with little to show", _Font("1 1 0 0", [.. Enumerable.Repeat(_Glyph("4000000 1 0 0", "F"), 40)]));
  }

  [TestCaseSource(nameof(_Broken))]
  [Category("Unit")]
  public void BrokenInput_IsRefused(byte[] data)
    => Assert.Throws<InvalidDataException>(() => BdfFontReader.FromBytes(data));

  [Test]
  [Category("Unit")]
  public void NullAndMissing_Throw() {
    Assert.Throws<ArgumentNullException>(() => BdfFontReader.FromBytes(null!));
    Assert.Throws<ArgumentNullException>(() => BdfFontReader.FromFile(null!));
    Assert.Throws<ArgumentNullException>(() => BdfFontFile.FromRawImage(null!));
    Assert.Throws<ArgumentNullException>(() => BdfFontFile.ToRawImage(null!));
    Assert.Throws<ArgumentNullException>(() => BdfFontWriter.ToBytes(null!));
    Assert.Throws<FileNotFoundException>(() => BdfFontReader.FromFile(new FileInfo(_Fixture("absent.bdf"))));
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header information
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void OtherFormats_AreNotClaimed() {
    using var scratch = new _Scratch();
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var data = FormatRegistry.Write(_Picture(88, 52), format)!;
      Assert.That(FormatRegistry.DetectFromFile(scratch.Write("picture.bdf", data)), Is.EqualTo(format));
      Assert.Throws<InvalidDataException>(() => BdfFontReader.FromBytes(data), format.ToString());
      Assert.That(BdfFontFile.ReadImageInfo(data), Is.Null);
    }
  }

  [TestCase("symb08.bdf")]
  [TestCase("tektite.bdf")]
  [TestCase("vertical.bdf")]
  [TestCase("spec-example.bdf")]
  [Category("Unit")]
  public void ReadImageInfo_MatchesTheDecode_FromTheWholeFileAndItsStart(string name) {
    var data = File.ReadAllBytes(_Fixture(name));
    var sheet = BdfFontFile.ToRawImage(BdfFontReader.FromBytes(data));
    var expected = new ImageInfo(sheet.Width, sheet.Height, 1, "Indexed", "None");

    Assert.That(BdfFontFile.ReadImageInfo(data), Is.EqualTo(expected));
    var start = Encoding.Latin1.GetString(data).IndexOf("STARTCHAR", StringComparison.Ordinal);
    foreach (var length in new[] { start, start + 5, start + 40, start + 100 })
      Assert.That(BdfFontFile.ReadImageInfo(data.AsSpan(0, length)), Is.EqualTo(expected), length.ToString());

    Assert.That(BdfFontFile.ReadImageInfo(data.AsSpan(0, 30)), Is.Null);
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  [TestCase(1, 1)]
  [TestCase(5, 3)]
  [TestCase(16, 1)]
  [TestCase(17, 23)]
  [TestCase(128, 128)]
  [TestCase(320, 200)]
  [TestCase(641, 5)]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain(int width, int height) {
    var picture = _Picture(width, height);
    var written = BdfFontWriter.ToBytes(BdfFontFile.FromRawImage(picture));
    var sheet = BdfFontFile.ToRawImage(BdfFontReader.FromBytes(written));

    Assert.That(FormatRegistry.DetectFromBytes(written), Is.EqualTo(ImageFormat.BdfFont));
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
    Assert.That(_Lit(sheet), Is.EqualTo(_Lit(picture)));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_CutsTheCellsOfAConsoleFont() {
    var file = BdfFontFile.FromRawImage(_Picture(128, 256));
    Assert.That(file.BoundingBox, Is.EqualTo(new BdfFontBox(8, 16, 0, 0)));
    Assert.That(file.Glyphs.Select(g => g.Encoding), Is.EqualTo(Enumerable.Range(0, 256)));
    Assert.That(file.Glyphs[1].Metrics, Is.EqualTo(new BdfFontMetrics(new(500, 0), new(8, 0))));
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatCannotHold() {
    var font = BdfFontReader.FromBytes(_Bytes(_Font("8 1 0 0", _Glyph("8 1 0 0", "FF"))));
    var glyph = font.Glyphs[0];
    foreach (var broken in new[] {
      font with { Glyphs = [] },
      font with { BitsPerPixel = 3 },
      font with { FontName = "two\nlines" },
      font with { Comments = ["\u20AC"] },
      font with { Properties = [new("A", "b\rc", true)] },
      font with { Glyphs = [glyph with { Bitmap = [] }] },
      font with { Glyphs = [glyph with { Box = new(-1, 1, 0, 0) }] },
    })
      Assert.Throws<ArgumentException>(() => BdfFontWriter.ToBytes(broken));
  }

  /// <summary>Has bdftopcf, where it is installed, compile a font written here; it uses the X server's reader.</summary>
  [Test]
  [Category("Conformance")]
  public void WrittenFont_IsCompiledByBdftopcf() {
    using var scratch = new _Scratch();
    var input = scratch.Write("written.bdf", BdfFontWriter.ToBytes(BdfFontFile.FromRawImage(_Picture(192, 384))));
    var output = Path.Combine(scratch.Folder.FullName, "written.pcf");
    using var tool = ExternalTool.StartOrIgnore("bdftopcf", $"-o \"{output}\" \"{input.FullName}\"");
    tool.WaitForExit();
    Assert.That(tool.ExitCode, Is.Zero, tool.StandardError.ReadToEnd());
    Assert.That(File.ReadAllBytes(output)[..4], Is.EqualTo(new byte[] { 1, (byte)'f', (byte)'c', (byte)'p' }));
  }

  // ------------------------------------------------------------------------------------------
  // Real fonts against Pillow and FreeType
  // ------------------------------------------------------------------------------------------

  /// <summary>What the two drew of each font; see the README beside the table.</summary>
  private static readonly Lazy<Dictionary<string, string[]>> _Sheets = new(() => File
    .ReadLines(_Fixture("bdf-sheets.tsv"))
    .Select(line => line.Split('\t'))
    .DistinctBy(columns => columns[0])
    .ToDictionary(columns => columns[0]));

  private static string _Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  private static bool _MatchesOracle(string path) {
    var data = File.ReadAllBytes(path);
    if (!_Sheets.Value.TryGetValue(_Hash(data), out var expected))
      return false;

    var file = BdfFontReader.FromBytes(data);
    Assert.That($"{file.Cell.Width} {file.Cell.Height} {file.Glyphs.Count}", Is.EqualTo(string.Join(' ', expected[2..5])), path);
    Assert.That(_Hash(_Lit(BdfFontFile.ToRawImage(file))), Is.EqualTo(expected[5]), path);
    Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(ImageFormat.BdfFont), path);
    _AssertSame(BdfFontReader.FromBytes(BdfFontWriter.ToBytes(file)), file);
    return true;
  }

  /// <summary>Compares everything two fonts hold; records compare lists only by reference.</summary>
  private static void _AssertSame(BdfFontFile actual, BdfFontFile expected) {
    Assert.That(actual.Comments, Is.EqualTo(expected.Comments));
    Assert.That(actual.Properties, Is.EqualTo(expected.Properties));
    Assert.That(actual.Glyphs, Has.Count.EqualTo(expected.Glyphs.Count));
    for (var i = 0; i < actual.Glyphs.Count; ++i) {
      var (a, e) = (actual.Glyphs[i], expected.Glyphs[i]);
      if (!a.Bitmap.AsSpan().SequenceEqual(e.Bitmap) || a with { Bitmap = e.Bitmap } != e)
        Assert.Fail($"Glyph {i}, '{e.Name}', is not the same.");
    }

    Assert.That(
      actual with { Comments = expected.Comments, Properties = expected.Properties, Glyphs = expected.Glyphs },
      Is.EqualTo(expected));
  }

  [TestCase("symb08.bdf")]
  [TestCase("tektite.bdf")]
  [TestCase("vertical.bdf")]
  [TestCase("spec-example.bdf")]
  [Category("Unit")]
  public void RealFont_MatchesPillowAndFreeType(string name) => Assert.That(_MatchesOracle(_Fixture(name)), Is.True);

  /// <summary>The fonts the table names, where BDF_SAMPLES names a folder that holds copies of them.</summary>
  [Test]
  [Category("Conformance")]
  public void SampleFonts_MatchPillowAndFreeType() {
    var folder = Environment.GetEnvironmentVariable("BDF_SAMPLES");
    if (!Directory.Exists(folder))
      Assert.Ignore("Set BDF_SAMPLES to a folder with the fonts the README beside the table names.");

    var known = Directory.EnumerateFiles(folder!, "*.bdf", SearchOption.AllDirectories).Count(_MatchesOracle);
    TestContext.Out.WriteLine($"{known} fonts compared.");
    Assert.That(known, Is.Positive, "None of the fonts in BDF_SAMPLES is in the table.");
  }

  private sealed class _Scratch : IDisposable {
    public DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory("bdf");

    public FileInfo Write(string name, byte[] data) {
      var path = Path.Combine(this.Folder.FullName, name);
      File.WriteAllBytes(path, data);
      return new(path);
    }

    public void Dispose() => this.Folder.Delete(true);
  }
}
