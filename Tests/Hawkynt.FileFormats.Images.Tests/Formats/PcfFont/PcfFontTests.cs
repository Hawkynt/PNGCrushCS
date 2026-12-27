using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.BdfFont;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.PcfFont.Tests;

[TestFixture]
public sealed class PcfFontTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "PcfFontFixtures", name);

  private static byte[] _Symbols() => File.ReadAllBytes(_Fixture("symb08.pcf"));

  private static string _Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  /// <summary>One byte a pixel, one for a lit pixel.</summary>
  private static byte[] _Lit(RawImage image) {
    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24).PixelData;
    return Enumerable.Range(0, image.Width * image.Height).Select(i => (byte)(rgb[i * 3] == 0 ? 0 : 1)).ToArray();
  }

  private static string[] _Rows(RawImage image)
    => _Lit(image).Chunk(image.Width).Select(r => string.Concat(r.Select(p => p == 1 ? '#' : '.'))).ToArray();

  private static RawImage _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      pixels.AsSpan(i * 3, 3).Fill((byte)((i * 7919 + i / width * 31) % 5 < 2 ? 255 : 0));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static byte[] _Gzip(byte[] data) {
    using var output = new MemoryStream();
    using (var gzip = new GZipStream(output, CompressionLevel.Fastest, true))
      gzip.Write(data);

    return output.ToArray();
  }

  private static byte[] _Gunzip(byte[] data) {
    using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
    using var output = new MemoryStream();
    gzip.CopyTo(output);
    return output.ToArray();
  }

  private static PcfFontGlyph _Glyph(BdfFontBox box, params byte[] bitmap) => new() { Box = box, Bitmap = bitmap, Advance = 4 };

  /// <summary>Compares everything two fonts hold; records compare lists only by reference.</summary>
  private static void _AssertSame(PcfFontFile actual, PcfFontFile expected) {
    Assert.That(actual.Properties, Is.EqualTo(expected.Properties));
    Assert.That(actual.Characters, Is.EqualTo(expected.Characters));
    Assert.That(actual.Glyphs, Has.Count.EqualTo(expected.Glyphs.Count));
    for (var i = 0; i < actual.Glyphs.Count; ++i) {
      var (a, e) = (actual.Glyphs[i], expected.Glyphs[i]);
      if (!a.Bitmap.AsSpan().SequenceEqual(e.Bitmap) || a with { Bitmap = e.Bitmap } != e)
        Assert.Fail($"Glyph {i}, '{e.Name}', is not the same.");
    }

    Assert.That(
      actual with { Properties = expected.Properties, Characters = expected.Characters, Glyphs = expected.Glyphs },
      Is.EqualTo(expected));
  }

  // ------------------------------------------------------------------------------------------
  // Reading
  // ------------------------------------------------------------------------------------------

  /// <summary>The font was compiled from the BDF fixture, so everything bdftopcf keeps has to be the same.</summary>
  [Test]
  [Category("Unit")]
  public void CompiledFont_HoldsWhatItsSourceHolds() {
    var font = PcfFontReader.FromBytes(_Symbols());
    var source = BdfFontReader.FromFile(new(Path.Combine(AppContext.BaseDirectory, "BdfFontFixtures", "symb08.bdf")));

    Assert.That(font.Layout, Is.EqualTo(PcfFontLayout.Default));
    Assert.That(font.Glyphs, Has.Count.EqualTo(source.Glyphs.Count));
    for (var i = 0; i < source.Glyphs.Count; ++i) {
      var (compiled, original) = (font.Glyphs[i], source.Glyphs[i]);
      Assert.That((compiled.Name, compiled.Box), Is.EqualTo((original.Name, original.Box)));
      Assert.That((compiled.ScalableWidth, compiled.Advance), Is.EqualTo(((int?)original.Metrics.ScalableWidth!.Value.X, (short)original.Metrics.DeviceWidth!.Value.X)));
      Assert.That(compiled.Bitmap, Is.EqualTo(original.Bitmap));
    }

    Assert.That(
      font.Characters.OrderBy(c => c.Glyph).Select(c => (int)c.Code),
      Is.EqualTo(source.Glyphs.Where(g => g.Encoding >= 0).Select(g => g.Encoding)));

    string Stated(string name) => source.Properties!.Single(p => p.Name == name).Value;
    Assert.That((font.Ascent, font.Descent), Is.EqualTo((int.Parse(Stated("FONT_ASCENT")), int.Parse(Stated("FONT_DESCENT")))));
    Assert.That(font.Properties, Is.SupersetOf(source.Properties!.Where(p => p.Name is not ("FONT_ASCENT" or "FONT_DESCENT" or "DEFAULT_CHAR"))));
    Assert.That((int)font.DefaultCharacter, Is.EqualTo(int.Parse(Stated("DEFAULT_CHAR"))));
    Assert.That(font.Properties, Does.Contain(new BdfFontProperty("FONT", source.FontName, true)));
  }

  private static IEnumerable<string> _LayoutNames() => File.ReadLines(_Fixture("symb08-layouts.tsv")).Select(line => line.Split('\t')[1]);

  [TestCaseSource(nameof(_LayoutNames))]
  [Category("Unit")]
  public void EveryLayout_IsWhatBdftopcfWrites_AndReadsTheSame(string name) {
    var expected = File.ReadLines(_Fixture("symb08-layouts.tsv")).Select(line => line.Split('\t')).Single(c => c[1] == name)[0];
    var font = PcfFontReader.FromBytes(_Symbols()) with { Layout = new(name[1] == 'M', name[0] == 'm', name[2] - '0', name[3] - '0') };
    var written = PcfFontWriter.ToBytes(font);

    Assert.That(_Hash(written), Is.EqualTo(expected));
    _AssertSame(PcfFontReader.FromBytes(written), font);
  }

  [Test]
  [Category("Unit")]
  public void GlyphsOfAnySizeAndPlace_AreDrawnWhereTheyBelong() {
    var font = new PcfFontFile {
      Glyphs = [_Glyph(new(2, 2, -1, -2), 0xC0, 0x80), _Glyph(new(0, 3, 9, 9)), _Glyph(new(1, 3, 2, 0), 0x80, 0x80, 0x80)],
      Characters = [new(0x3021, 2)],
    };
    var read = PcfFontReader.FromBytes(PcfFontWriter.ToBytes(font));

    _AssertSame(read, font);
    Assert.That(read.Cell, Is.EqualTo(new BdfFontBox(4, 5, -1, -2)));
    Assert.That(_Rows(PcfFontFile.ToRawImage(read)), Is.EqualTo(new[] {
      "...........#",
      "...........#",
      "...........#",
      "##..........",
      "#...........",
    }));
  }

  [Test]
  [Category("Unit")]
  public void WideGlyphsAttributesAndSharedGlyphs_SurviveBeingWritten() {
    var font = new PcfFontFile {
      Properties = [new("COPYRIGHT", "Caf\u00E9", true), new("LOW", "-2147483648", false), new("EMPTY", "", true)],
      Ascent = 300,
      Descent = -7,
      DefaultCharacter = 0x2121,
      Glyphs = [
        _Glyph(new(200, 1, -300, 0), Enumerable.Repeat((byte)0xA5, 25).ToArray()) with { Attributes = 0x01AF, Advance = -300, Name = "wide" },
        _Glyph(new(1, 1, 0, 0), 0x80),
      ],
      Characters = [new(0x2121, 1), new(0x2122, 0), new(0x7E7E, 1)],
      IsCompressed = true,
    };

    var read = PcfFontReader.FromBytes(PcfFontWriter.ToBytes(font));
    Assert.That(read.Glyphs[1].Name, Is.Empty, "Once one glyph has a name the others have an empty one.");
    _AssertSame(read, font with { Glyphs = [font.Glyphs[0], font.Glyphs[1] with { Name = "" }] });
  }

  [Test]
  [Category("Unit")]
  public void SpareBits_AreNotDrawn() {
    var font = new PcfFontFile { Glyphs = [_Glyph(new(3, 1, 0, 0), 0xFF)] };
    Assert.That(PcfFontReader.FromBytes(PcfFontWriter.ToBytes(font)).Glyphs[0].Bitmap, Is.EqualTo(new byte[] { 0xE0 }));
  }

  // ------------------------------------------------------------------------------------------
  // Broken files
  // ------------------------------------------------------------------------------------------

  /// <summary>Where the table of contents has the entry of a table, and where the table starts.</summary>
  private static (int Entry, int Table) _Find(byte[] font, uint type) {
    for (var entry = 8;; entry += 16)
      if (BinaryPrimitives.ReadUInt32LittleEndian(font.AsSpan(entry)) == type)
        return (entry, BinaryPrimitives.ReadInt32LittleEndian(font.AsSpan(entry + 12)));
  }

  private static byte[] _Put(byte[] font, int offset, int value) {
    BinaryPrimitives.WriteInt32BigEndian(font.AsSpan(offset), value);
    return font;
  }

  private static IEnumerable<TestCaseData> _Broken() {
    const uint properties = 1, accelerators = 256, metrics = 4, bitmaps = 8, encodings = 32, widths = 64, names = 128;
    static TestCaseData Case(string name, Func<byte[], byte[]> damage) => new TestCaseData(damage).SetName("{m}(" + name + ")");
    static TestCaseData Table(string name, uint type, int offset, int value) => Case(name, d => _Put(d, _Find(d, type).Table + offset, value));
    static Func<byte[], byte[]> Without(uint type) => d => _Put(d, _Find(d, type).Entry, 0);

    yield return Case("empty", _ => []);
    yield return Case("only the signature", d => d[..4]);
    yield return Case("cut off in the table of contents", d => d[..60]);
    yield return Case("more tables than bytes", d => _Put(d, 4, -1));
    yield return Case("cut off in the accelerators", d => d[..^9]);
    yield return Case("gzip cut off", d => _Gzip(d)[..500]);
    yield return Case("a table past the end", d => _Put(d, _Find(d, bitmaps).Entry + 12, -1));
    foreach (var (name, type) in new[] { ("metrics", metrics), ("bitmaps", bitmaps), ("encodings", encodings) })
      yield return Case("no " + name, Without(type));
    foreach (var (name, type) in new[] { ("properties", properties), ("metrics", metrics), ("bitmaps", bitmaps), ("encodings", encodings), ("widths", widths), ("names", names), ("accelerators", accelerators) }) {
      yield return Table(name + " of an unknown format", type, 0, 0x0E050000);
      yield return Case("cut off in the " + name, d => d[..(_Find(d, type).Table + 7)]);
    }

    yield return Table("no glyphs", metrics, 4, 0);
    yield return Table("bitmaps for other glyphs", bitmaps, 4, 188);
    yield return Table("widths for other glyphs", widths, 4, 188);
    yield return Table("names for other glyphs", names, 4, 190);
    yield return Table("a negative width", metrics, 6, unchecked((int)0x90807080));
    yield return Table("a bitmap before the others", bitmaps, 12, -4);
    yield return Table("a bitmap behind the others", bitmaps, 12, 1 << 20);
    yield return Table("a negative number of bitmap bytes", bitmaps, 8 + 189 * 4 + 8, -1);
    yield return Table("a name behind the others", names, 8, 1 << 20);
    yield return Table("a negative number of properties", properties, 4, -1);
    yield return Table("a property name before the others", properties, 8, -1);
    yield return Table("characters that run backwards", encodings, 4, 0x00FF0020);
    yield return Table("characters in more than 256 rows", encodings, 8, 0x0000FFFF);
    yield return Table("a character without a glyph", encodings, 14, 0x00BD00BD);
  }

  [TestCaseSource(nameof(_Broken))]
  [Category("Unit")]
  public void BrokenInput_IsRefused(Func<byte[], byte[]> damage) {
    var data = damage(_Symbols());
    Assert.Throws<InvalidDataException>(() => PcfFontReader.FromBytes(data));
    Assert.DoesNotThrow(() => PcfFontFile.ReadImageInfo(data));
  }

  [Test]
  [Category("Unit")]
  public void MoreThanTheFileCanDescribe_IsRefused() {
    // One huge glyph makes every cell as large, and one bitmap may stand for many glyphs.
    var blank = _Glyph(new(1, 1, 0, 0), 0);
    var huge = _Glyph(new(32000, 8, 0, 0), new byte[32000]);
    var far = new PcfFontFile { Glyphs = [.. Enumerable.Repeat(blank, 5000), blank with { Box = new(1, 1, 32000, 32000) }] };
    Assert.Throws<InvalidDataException>(() => PcfFontReader.FromBytes(PcfFontWriter.ToBytes(far)));

    var data = PcfFontWriter.ToBytes(new() { Glyphs = [.. Enumerable.Repeat(huge, 4)] });
    var bitmaps = _Find(data, 8).Table;
    foreach (var glyph in Enumerable.Range(0, 4))
      _Put(data, bitmaps + 8 + glyph * 4, 0);
    Assert.DoesNotThrow(() => PcfFontReader.FromBytes(data), "Sharing a bitmap is allowed as such.");
  }

  [Test]
  [Category("Unit")]
  public void NullAndMissing_Throw() {
    Assert.Throws<ArgumentNullException>(() => PcfFontReader.FromBytes(null!));
    Assert.Throws<ArgumentNullException>(() => PcfFontReader.FromFile(null!));
    Assert.Throws<ArgumentNullException>(() => PcfFontFile.FromRawImage(null!));
    Assert.Throws<ArgumentNullException>(() => PcfFontFile.ToRawImage(null!));
    Assert.Throws<ArgumentNullException>(() => PcfFontWriter.ToBytes(null!));
    Assert.Throws<FileNotFoundException>(() => PcfFontReader.FromFile(new FileInfo(_Fixture("absent.pcf"))));
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header information
  // ------------------------------------------------------------------------------------------

  [TestCase("picture.pcf")]
  [TestCase("picture.pcf.gz")]
  [Category("Unit")]
  public void OtherFormats_AreNotClaimed(string name) {
    using var scratch = new _Scratch();
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var data = FormatRegistry.Write(_Picture(88, 52), format)!;
      Assert.That(FormatRegistry.DetectFromFile(scratch.Write(name, data)), Is.EqualTo(format));
      Assert.That(PcfFontFile.MatchesSignature(data), Is.False);
      Assert.Throws<InvalidDataException>(() => PcfFontReader.FromBytes(data), format.ToString());
      Assert.That(PcfFontFile.ReadImageInfo(data), Is.Null);
    }
  }

  /// <summary>PhotoChrome screens of the Atari Falcon have the same extension and no signature.</summary>
  [Test]
  [Category("Unit")]
  public void TheExtensionSharedWithPhotoChrome_IsToldApart() {
    using var scratch = new _Scratch();
    var screen = FormatRegistry.Write(_Picture(320, 240), ImageFormat.PhotoChrome)!;
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("a.pcf", screen)), Is.EqualTo(ImageFormat.PhotoChrome));
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("b.pcf", _Symbols())), Is.EqualTo(ImageFormat.PcfFont));
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("c.pcf.gz", _Gzip(_Symbols()))), Is.EqualTo(ImageFormat.PcfFont));
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_MatchesTheDecode_FromTheWholeFileAndItsStart() {
    foreach (var name in new[] { "symb08.pcf", "cursor.pcf.gz" }) {
      var data = File.ReadAllBytes(_Fixture(name));
      var sheet = PcfFontFile.ToRawImage(PcfFontReader.FromBytes(data));
      Assert.That(PcfFontFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(sheet.Width, sheet.Height, 1, "Indexed", name.EndsWith("gz") ? "GZip" : "None")));
    }

    var font = _Symbols();
    var bitmaps = _Find(font, 8).Table;
    Assert.That(PcfFontFile.ReadImageInfo(font.AsSpan(0, bitmaps)), Is.EqualTo(PcfFontFile.ReadImageInfo(font)));
    Assert.That(PcfFontFile.ReadImageInfo(font.AsSpan(0, bitmaps - 8)), Is.Null);
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  /// <summary>The hashes are of what bdftopcf compiles from the BDF font written of the same picture.</summary>
  [TestCase(1, 1, "88bad0c038064c52d0a1c02a5c13465a3d92ee8930e9231bf12a6ba928fed8bc")]
  [TestCase(5, 3, "5945df073e2159d6f92272a62007a23afa06a46d34329db55c76f66555841d08")]
  [TestCase(16, 1, "8b5fc9c7286d017c536dc93588d87e499fd12288fc2cdc077c2e17aba7f550af")]
  [TestCase(17, 23, "4ac53ebfebc6d37e51a022440f2bf88c169cb176d786052634ce8c0f2e95d1e2")]
  [TestCase(128, 128, "ad82073af2999aa7b54917643ef462bf4a6ee6c056da68698de5a5835ea63c90")]
  [TestCase(192, 384, "f52c0aee772d7af2d6aad26ec23d5f454b36a4ea11f8c4b834e53d507f458c1b")]
  [TestCase(320, 200, "293e4ed4f4d1914014e949c4c18e0393410263ab7b523f9c75fee71cade40952")]
  [TestCase(641, 5, "8cfa569b61fa117ca306315eb727d83a21ec43e47c83a0359401acf4b956d56c")]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain_AndTheFontIsWhatBdftopcfMakes(int width, int height, string expected) {
    var picture = _Picture(width, height);
    var written = PcfFontWriter.ToBytes(PcfFontFile.FromRawImage(picture));
    var sheet = PcfFontFile.ToRawImage(PcfFontReader.FromBytes(written));

    Assert.That(FormatRegistry.DetectFromBytes(written), Is.EqualTo(ImageFormat.PcfFont));
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
    Assert.That(_Lit(sheet), Is.EqualTo(_Lit(picture)));
    Assert.That(_Hash(written), Is.EqualTo(expected));
  }

  /// <summary>Compiles the same picture with bdftopcf where it is installed.</summary>
  [TestCase(1, 1)]
  [TestCase(5, 3)]
  [TestCase(16, 1)]
  [TestCase(17, 23)]
  [TestCase(128, 128)]
  [TestCase(192, 384)]
  [TestCase(320, 200)]
  [TestCase(641, 5)]
  [Category("Conformance")]
  public void WrittenFont_IsTheOneBdftopcfCompiles(int width, int height) {
    using var scratch = new _Scratch();
    var picture = _Picture(width, height);
    var input = scratch.Write("written.bdf", BdfFontWriter.ToBytes(BdfFontFile.FromRawImage(picture)));
    var output = Path.Combine(scratch.Folder.FullName, "written.pcf");
    using var tool = ExternalTool.StartOrIgnore("bdftopcf", $"-o \"{output}\" \"{input.FullName}\"");
    tool.WaitForExit();
    Assert.That(tool.ExitCode, Is.Zero, tool.StandardError.ReadToEnd());

    var expected = File.ReadAllBytes(output);
    TestContext.Out.WriteLine($"HASH {width} {height} {_Hash(expected)}");
    Assert.That(PcfFontWriter.ToBytes(PcfFontFile.FromRawImage(picture)), Is.EqualTo(expected));
  }

  /// <summary>Characters have sixteen bits; a sheet may have more glyphs than that.</summary>
  [Test]
  [Category("Unit")]
  public void MoreGlyphsThanCharacters_AreStillAllDrawn() {
    var picture = _Picture(16, 9000);
    var font = PcfFontReader.FromBytes(PcfFontWriter.ToBytes(PcfFontFile.FromRawImage(picture)));
    Assert.That((font.Glyphs.Count, font.Characters.Count), Is.EqualTo((72000, 65535)));
    Assert.That(_Lit(PcfFontFile.ToRawImage(font)), Is.EqualTo(_Lit(picture)));
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatCannotHold() {
    var glyph = _Glyph(new(8, 1, 0, 0), 0xFF);
    var font = new PcfFontFile { Glyphs = [glyph] };
    foreach (var broken in new[] {
      font with { Glyphs = [] },
      font with { Layout = new(true, true, 3, 1) },
      font with { Layout = new(true, true, 4, 0) },
      font with { Properties = [new("A", "many", false)] },
      font with { Properties = [new("A\0", "1", false)] },
      font with { Properties = [new("A", "\u20AC", true)] },
      font with { Characters = [new(1, 1)] },
      font with { Characters = [new(1, 0), new(1, 0)] },
      font with { Glyphs = [glyph with { Bitmap = [] }] },
      font with { Glyphs = [glyph with { Box = new(-1, 1, 0, 0) }] },
      font with { Glyphs = [glyph with { Box = new(8, 1, 32767, 0) }] },
      font with { Glyphs = [glyph with { Box = new(8, 1, 0, -32768) }] },
    })
      Assert.Throws<ArgumentException>(() => PcfFontWriter.ToBytes(broken));

    Assert.Throws<ArgumentException>(() => PcfFontFile.FromRawImage(_Picture(32769, 1)));
  }

  // ------------------------------------------------------------------------------------------
  // Real fonts against FreeType
  // ------------------------------------------------------------------------------------------

  /// <summary>What FreeType drew of each font; see the README beside the table.</summary>
  private static readonly Lazy<Dictionary<string, string[]>> _Sheets = new(() => File
    .ReadLines(_Fixture("pcf-sheets.tsv"))
    .Select(line => line.Split('\t'))
    .DistinctBy(columns => columns[0])
    .ToDictionary(columns => columns[0]));

  /// <summary>Says what differs, or returns an empty string; <c>null</c> stands for a font not in the table.</summary>
  private static string? _Compare(string path) {
    var data = File.ReadAllBytes(path);
    if (!_Sheets.Value.TryGetValue(_Hash(data), out var expected))
      return null;

    var file = PcfFontReader.FromBytes(data);
    var name = Path.GetFileName(path);
    if ($"{file.Cell.Width} {file.Cell.Height} {file.Glyphs.Count}" != string.Join(' ', expected[2..5]))
      return $"{name}: cell of {file.Cell}, {file.Glyphs.Count} glyphs";

    var sheet = PcfFontFile.ToRawImage(file);
    if (_Hash(_Lit(sheet)) != expected[5])
      return $"{name}: other pixels";
    if (FormatRegistry.DetectFromFile(new FileInfo(path)) != ImageFormat.PcfFont)
      return $"{name}: not detected";
    if (PcfFontFile.ReadImageInfo(data) is not { } info || (info.Width, info.Height) != (sheet.Width, sheet.Height))
      return $"{name}: other header information";

    // bdftopcf made all of these fonts, so writing one gives the same bytes again.
    var font = file.IsCompressed ? _Gunzip(data) : data;
    return PcfFontWriter.ToBytes(file with { IsCompressed = false }).AsSpan().SequenceEqual(font) ? "" : $"{name}: written differently";
  }

  [TestCase("symb08.pcf")]
  [TestCase("cursor.pcf.gz")]
  [Category("Unit")]
  public void RealFont_MatchesFreeType_AndIsWrittenAsItWas(string name) => Assert.That(_Compare(_Fixture(name)), Is.Empty);

  /// <summary>The fonts the table names, where PCF_SAMPLES names a folder that holds copies of them.</summary>
  [Test]
  [Category("Conformance")]
  public void SampleFonts_MatchFreeType_AndAreWrittenAsTheyWere() {
    var folder = Environment.GetEnvironmentVariable("PCF_SAMPLES");
    if (!Directory.Exists(folder))
      Assert.Ignore("Set PCF_SAMPLES to a folder with the fonts the README beside the table names.");

    var results = new ConcurrentBag<string>();
    System.Threading.Tasks.Parallel.ForEach(Directory.EnumerateFiles(folder!, "*.pcf*", SearchOption.AllDirectories), path => {
      if (_Compare(path) is { } result)
        results.Add(result);
    });
    TestContext.Out.WriteLine($"{results.Count} fonts compared.");
    Assert.That(results, Is.Not.Empty, "None of the fonts in PCF_SAMPLES is in the table.");
    Assert.That(results.Where(result => result.Length != 0).Order(), Is.Empty);
  }

  private sealed class _Scratch : IDisposable {
    public DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory("pcf");

    public FileInfo Write(string name, byte[] data) {
      var path = Path.Combine(this.Folder.FullName, name);
      File.WriteAllBytes(path, data);
      return new(path);
    }

    public void Dispose() => this.Folder.Delete(true);
  }
}
