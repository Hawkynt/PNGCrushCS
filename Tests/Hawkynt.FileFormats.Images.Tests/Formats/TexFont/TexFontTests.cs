using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.TexFont.Tests;

[TestFixture]
public sealed class TexFontTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TexFontFixtures", name);
  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static TexBitmapFont _Font(byte[] data)
    => data[1] == TexGenericFontReader.Version ? TexGenericFontReader.FromBytes(data).Font : TexPackedFontReader.FromBytes(data).Font;

  private static byte[] _Lit(RawImage image) {
    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24).PixelData;
    return [.. Enumerable.Range(0, image.Width * image.Height).Select(i => (byte)(rgb[i * 3] == 0 ? 0 : 1))];
  }

  private static string[] _Rows(TexFontGlyph glyph)
    => [.. Enumerable.Range(0, glyph.Box.Height).Select(y => string.Concat(
      Enumerable.Range(0, glyph.Box.Width).Select(x => (glyph.Row(y)[x >> 3] & (0x80 >> (x & 7))) != 0 ? '#' : '.')))];

  private static RawImage _Picture(int width, int height, Func<int, int, bool> isLit) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      pixels.AsSpan(i * 3, 3).Fill((byte)(isLit(i % width, i / width) ? 255 : 0));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static RawImage _Noise(int width, int height) => _Picture(width, height, (x, y) => ((y * width + x) * 7919 + y * 31) % 5 < 2);

  /// <summary>Compares everything two fonts hold but the note; records compare lists only by reference.</summary>
  private static void _AssertSame(TexBitmapFont actual, TexBitmapFont expected) {
    Assert.That(actual.Glyphs, Has.Count.EqualTo(expected.Glyphs.Count));
    for (var i = 0; i < actual.Glyphs.Count; ++i) {
      var (a, e) = (actual.Glyphs[i], expected.Glyphs[i]);
      if (!a.Bitmap.AsSpan().SequenceEqual(e.Bitmap) || !a.Specials.SequenceEqual(e.Specials) || a with { Bitmap = e.Bitmap, Specials = e.Specials } != e)
        Assert.Fail($"Glyph {i}, character {e.Code}: {a} instead of {e}.");
    }

    Assert.That(actual.Specials, Is.EqualTo(expected.Specials));
    Assert.That(actual with { Comment = "", Glyphs = [], Specials = [] }, Is.EqualTo(expected with { Comment = "", Glyphs = [], Specials = [] })
      .Using<TexBitmapFont>((a, b) => (a.DesignSize, a.Checksum, a.HorizontalPixelsPerPoint, a.VerticalPixelsPerPoint)
        == (b.DesignSize, b.Checksum, b.HorizontalPixelsPerPoint, b.VerticalPixelsPerPoint)));
  }

  // ------------------------------------------------------------------------------------------
  // Fonts of Metafont and gftopk
  // ------------------------------------------------------------------------------------------

  [TestCase("shapes")]
  [TestCase("cmr10")]
  [Category("Unit")]
  public void GenericFont_IsWrittenAsMetafontDid_AndPackedAsGftopkDoes(string name) {
    var (generic, packed) = (_Bytes(name + ".600gf"), _Bytes(name + ".600pk"));
    var font = TexGenericFontReader.FromBytes(generic);

    Assert.That(TexGenericFontWriter.ToBytes(font), Is.EqualTo(generic));
    // gftopk drops the blank in front of Metafont's note.
    var converted = TexPackedFontFile.FromGenericFont(font);
    Assert.That(TexPackedFontWriter.ToBytes(new() { Font = converted.Font with { Comment = font.Font.Comment.TrimStart() } }), Is.EqualTo(packed));
  }

  [TestCase("shapes")]
  [TestCase("cmr10")]
  [Category("Unit")]
  public void PackedFont_HoldsTheGlyphsOfItsGenericFont_AndIsWrittenAsItWas(string name) {
    var data = _Bytes(name + ".600pk");
    var packed = TexPackedFontReader.FromBytes(data);
    _AssertSame(packed.Font, TexPackedFontFile.FromGenericFont(TexGenericFontReader.FromBytes(_Bytes(name + ".600gf"))).Font);
    Assert.That(TexPackedFontWriter.ToBytes(packed), Is.EqualTo(data));
  }

  /// <summary>The values are those pktype and gftype print.</summary>
  [TestCase("shapes.600gf")]
  [TestCase("shapes.600pk")]
  [Category("Unit")]
  public void Shapes_HaveTheMeasuresMetafontWasGiven(string name) {
    var font = _Font(_Bytes(name));
    Assert.That((font.DesignSize, font.HorizontalPixelsPerPoint, font.VerticalPixelsPerPoint), Is.EqualTo((10 << 20, 544093, 544093)));
    Assert.That(font.Glyphs.Select(g => g.Code), Is.EqualTo(new[] { 0, 1, 2, 65, 833, 3, 200 }));
    Assert.That(font.Glyphs.Select(g => g.TfmWidth), Is.EqualTo(new[] { 629146, 419430, 314573, 524288, 524288, 2097152, 524288 }));
    Assert.That(font.Glyphs.Select(g => g.AdvanceX), Is.EqualTo(new[] { 50 << 16, 33 << 16, 25 << 16, 42 << 16, 42 << 16, 166 << 16, 802816 }));
    Assert.That(font.Glyphs.Select(g => g.AdvanceY), Is.EqualTo(new[] { 0, 0, 0, 0, 0, 0, -196608 }));
    Assert.That(font.Glyphs[3].Box, Is.EqualTo(new BdfFontBox(31, 31, -12, -24)));
    Assert.That(font.Glyphs[2].Box.IsEmpty, Is.True);

    Assert.That(font.Glyphs[0].Specials, Is.EqualTo(new TexFontSpecial[] { new("first"), new(null, 163840), new("second") }));
    Assert.That(font.Specials.Select(s => s.Text![..Math.Min(20, s.Text!.Length)]), Is.EqualTo(new[] { "a text of more than ", "behind the last" }));
    Assert.That(_Rows(font.Glyphs[1]), Is.EqualTo(Enumerable.Range(0, 16).Select(y => string.Concat(Enumerable.Range(0, 16).Select(x => (x + y) % 2 == 0 ? '#' : '.')))));
  }

  [Test]
  [Category("Unit")]
  public void MeasuresWithoutAGlyph_AreKept()
    => Assert.That(TexGenericFontReader.FromBytes(_Bytes("shapes.600gf")).MeasuresOnly, Is.EqualTo(new[] { new TexFontMeasures(201, 524288, 42 << 16, -196608) }));

  [TestCase("shapes.600gf", "RLE", 2184, 317)]
  [TestCase("shapes.600pk", "Packed", 2184, 317)]
  [TestCase("cmr10.600gf", "RLE", 1376, 664)]
  [TestCase("cmr10.600pk", "Packed", 1376, 664)]
  [Category("Unit")]
  public void File_IsDetected_AndItsInfoIsThatOfTheSheet(string name, string compression, int width, int height) {
    var data = _Bytes(name);
    var format = name.EndsWith("gf") ? ImageFormat.TexGenericFont : ImageFormat.TexPackedFont;
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(format));
    Assert.That(FormatRegistry.DetectFromFile(new FileInfo(_Fixture(name))), Is.EqualTo(format));

    var info = FormatRegistry.GetEntry(format)!.ReadImageInfo!(data);
    Assert.That(info, Is.EqualTo(new ImageInfo(width, height, 1, "Indexed", compression)));
    var sheet = FormatRegistry.Read(new FileInfo(_Fixture(name)))!;
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
  }

  [Test]
  [Category("Unit")]
  public void OtherPictures_AreNoFonts() {
    foreach (var start in new byte[][] { [0xFF, 0xD8, 0xFF, 0xE0], [0x89, 0x50, 0x4E, 0x47], [0x42, 0x4D, 0, 0], [0xF7, 0x02, 1, 0x83], [] }) {
      var header = new byte[64];
      start.CopyTo(header, 0);
      Assert.That(TexPackedFontFile.MatchesSignature(header), Is.False);
      Assert.That(TexGenericFontFile.MatchesSignature(header), Is.False);
    }

    Assert.That(TexPackedFontFile.MatchesSignature([0xF7, 0x59]), Is.Null);
    Assert.That(TexGenericFontFile.MatchesSignature([0xF7, 0x83, 9, 65]), Is.Null);
    // The two bytes alone are not enough: here there is no resolution.
    Assert.That(TexPackedFontFile.MatchesSignature([0xF7, 0x59, 0, .. new byte[17]]), Is.False);
  }

  // ------------------------------------------------------------------------------------------
  // What the formats allow and these programs do not write
  // ------------------------------------------------------------------------------------------

  /// <summary>The example in the definition of the format: character 4 of the font amr10.</summary>
  [Test]
  [Category("Unit")]
  public void ExampleOfTheDefinition_IsReadAndWritten() {
    byte[] glyph = [
      0x88, 0x1A, 0x04, 0x09, 0xC7, 0x1C, 0x19, 0x14, 0x1D, 0xFE, 0x1C,
      0xD9, 0xE2, 0x97, 0x2B, 0x1E, 0x22, 0x93, 0x24, 0xE3, 0x97, 0x4E, 0x22, 0x93, 0x2C, 0x5E, 0x22, 0x97, 0xD9,
    ];
    var read = TexPackedFontReader.FromBytes(_Packed(glyph));
    var letter = read.Font.Glyphs.Single();
    Assert.That((letter.Code, letter.TfmWidth, letter.AdvanceX, letter.Box), Is.EqualTo((4, 640796, 25 << 16, new BdfFontBox(20, 29, 2, 0))));

    string full = new('#', 20), ends = "##" + new string('.', 16) + "##", inner = "..##" + new string('.', 12) + "##..";
    string bar = ".." + new string('#', 16) + "..", none = new('.', 20);
    Assert.That(_Rows(letter), Is.EqualTo((string[])[
      .. Enumerable.Repeat(full, 4), .. Enumerable.Repeat(ends, 3), none, none, .. Enumerable.Repeat(inner, 3), .. Enumerable.Repeat(bar, 4),
      .. Enumerable.Repeat(inner, 3), none, none, none, .. Enumerable.Repeat(ends, 3), .. Enumerable.Repeat(full, 4),
    ]));
    Assert.That(TexPackedFontWriter.ToBytes(read), Is.EqualTo(_Packed(glyph)));
  }

  /// <summary>A packed font of these commands, for 1 pixel to the point.</summary>
  private static byte[] _Packed(params byte[] commands) {
    byte[] font = [0xF7, 0x59, 0, 0, 0xA0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, .. commands, 0xF5];
    return [.. font, .. Enumerable.Repeat((byte)0xF6, -font.Length & 3)];
  }

  [Test]
  [Category("Unit")]
  public void PackedFont_MayHavePaddingBehindItsEnd_AndNothingToDoBetweenGlyphs() {
    byte[] glyph = [0xE0, 9, 1, 0, 0, 0, 2, 2, 2, 0, 1, 0b10010000];
    var font = TexPackedFontReader.FromBytes([.. _Packed([0xF6, 0xF6, .. glyph, 0xF6]), .. new byte[200]]).Font;
    Assert.That(_Rows(font.Glyphs.Single()), Is.EqualTo(new[] { "#.", ".#" }));
  }

  /// <summary>The same row, with every number in each of the packings that hold it.</summary>
  [Test]
  [Category("Unit")]
  public void RunsOfAnyLength_AreTheSameAfterWriting([Values(1, 13, 14, 15, 16, 207, 208, 209, 464, 465, 5000, 70000)] int run) {
    var bitmap = new byte[(run + 9) / 8 * 3];
    var glyph = new TexFontGlyph { Box = new(run + 2, 3, 0, 0), Bitmap = bitmap };
    for (var y = 0; y < 3; y += 2)
      BitRow.Fill(bitmap.AsSpan(y * ((run + 9) / 8)), 1, run);

    var font = new TexBitmapFont { HorizontalPixelsPerPoint = 65536, VerticalPixelsPerPoint = 65536, Glyphs = [glyph] };
    _AssertSame(TexPackedFontReader.FromBytes(TexPackedFontWriter.ToBytes(new() { Font = font })).Font, font);
    _AssertSame(TexGenericFontReader.FromBytes(TexGenericFontWriter.ToBytes(new() { Font = font })).Font, font);
  }

  /// <summary>Everything a generic font may hold that Metafont never writes.</summary>
  [Test]
  [Category("Unit")]
  public void GenericFont_ReadsCommandsMetafontDoesNotWrite() {
    byte[] data = [
      0xF7, 0x83, 0,
      // A box of 4x3 pixels; the painted ones reach a column and a row beyond it.
      67, 0, 0, 0, 7, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFE, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 2,
      1, 0, 2, 244, 0, 0, // one dark, none lit, two dark, none lit, none dark
      239, 1, 65, 66, 0, 0, 2, // a text inside the glyph, two lit pixels
      73, 0, 0, 1, 64, 1, 65, 0, 1, // a blank row, one dark, one lit
      75, 1, // one dark, one lit
      69, 244,
      248, 0, 0, 0, 50, 0, 0xA0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, .. new byte[16],
      244, 246, 7, 3, 0, 1, 0, 0, 0, 0, 0, 3,
      249, 0, 0, 0, 0, 0x83, 0xDF, 0xDF, 0xDF, 0xDF,
    ];
    var postamble = Array.LastIndexOf(data, (byte)248);
    data[^6] = (byte)postamble;

    var font = TexGenericFontReader.FromBytes(data).Font;
    var glyph = font.Glyphs.Single();
    Assert.That(glyph.Box, Is.EqualTo(new BdfFontBox(5, 4, -2, -1)));
    Assert.That(_Rows(glyph), Is.EqualTo(new[] { "...##", ".....", ".#...", ".#..." }));
    Assert.That(glyph.Specials, Is.EqualTo(new[] { new TexFontSpecial("A") }));
    Assert.That((glyph.AdvanceX, glyph.TfmWidth), Is.EqualTo((3 << 16, 65536)));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [TestCase(1, 1)]
  [TestCase(5, 3)]
  [TestCase(16, 1)]
  [TestCase(17, 23)]
  [TestCase(128, 256)]
  [TestCase(128, 1024)]
  [TestCase(4096, 64)]
  [TestCase(5000, 20)]
  [TestCase(3, 1000)]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain(int width, int height) {
    Func<int, int, bool>[] patterns = [
      (x, y) => ((y * width + x) * 7919 + y * 31) % 5 < 2,
      (x, y) => x == width / 2 && y == height / 2, // one pixel: every glyph but one is blank
      (_, y) => y / 3 % 2 == 0,
    ];
    foreach (var picture in patterns.Select(pattern => _Picture(width, height, pattern)))
      foreach (var entry in new[] { ImageFormat.TexPackedFont, ImageFormat.TexGenericFont }.Select(format => FormatRegistry.GetEntry(format)!)) {
        var written = entry.ConvertFromRawImage!(picture);
        Assert.That(FormatRegistry.DetectFromBytes(written), Is.EqualTo(entry.Format));
        var sheet = entry.LoadRawImageFromBytes!(written)!;
        Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
        Assert.That(_Lit(sheet).AsSpan().SequenceEqual(_Lit(picture)), Is.True, entry.Name);
      }
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatsCannotHold() {
    var glyph = new TexFontGlyph { Box = new(8, 1, 0, 0), Bitmap = [0xFF] };
    foreach (var broken in new TexBitmapFont[] {
      new() { Comment = new('a', 256) },
      new() { Comment = "\u20AC" },
      new() { Specials = [new("\u20AC")] },
      new() { Glyphs = [glyph with { Bitmap = [] }] },
      new() { Glyphs = [glyph with { Box = new(-1, 1, 0, 0) }] },
      new() { Glyphs = [glyph with { Box = new(8, 1, int.MaxValue, 0) }] },
      new() { Glyphs = [glyph with { Box = new(8, 1, int.MinValue, 0) }] },
    }) {
      Assert.Throws<ArgumentException>(() => TexPackedFontWriter.ToBytes(new() { Font = broken }));
      Assert.Throws<ArgumentException>(() => TexGenericFontWriter.ToBytes(new() { Font = broken }));
    }

    // Characters 1 and 257 share their measures in a generic font.
    var two = new TexBitmapFont { Glyphs = [glyph with { Code = 1 }, glyph with { Code = 257, TfmWidth = 5 }] };
    Assert.Throws<ArgumentException>(() => TexGenericFontWriter.ToBytes(new() { Font = two }));
    Assert.Throws<ArgumentException>(() => TexPackedFontFile.FromRawImage(_Noise(32769, 1)));
  }

  // ------------------------------------------------------------------------------------------
  // Damaged files
  // ------------------------------------------------------------------------------------------

  [TestCase("shapes.600gf")]
  [TestCase("shapes.600pk")]
  [Category("Unit")]
  public void CutOffFile_IsRefused(string name) {
    var data = _Bytes(name);
    // Behind the command that ends it, a packed font has nothing but filling.
    var end = name.EndsWith("pk") ? Array.LastIndexOf(data, (byte)TexPackedFontReader.Postamble) + 1 : data.Length - (data.Length - 1 - Array.LastIndexOf(data, (byte)0x83)) + 4;
    for (var length = 0; length < end; ++length)
      Assert.Throws<InvalidDataException>(() => _Read(name, data[..length]), $"{length} bytes");
  }

  private static TexBitmapFont _Read(string name, byte[] data)
    => name.EndsWith("gf") ? TexGenericFontReader.FromBytes(data).Font : TexPackedFontReader.FromBytes(data).Font;

  [Test]
  [Category("Unit")]
  public void BrokenGlyph_IsRefused() {
    // A glyph of 2x2 pixels in packing 1, then its runs.
    static byte[] Glyph(int length, params byte[] runs) => _Packed([0x18, (byte)length, 1, 0, 0, 0, 2, 2, 2, 0, 1, .. runs]);
    Assert.DoesNotThrow(() => TexPackedFontReader.FromBytes(Glyph(10, 0x11, 0x11)));
    foreach (var (what, data) in new[] {
      ("too few pixels", Glyph(9, 0x11)),
      ("too many pixels", Glyph(10, 0x11, 0x2F)),
      ("a row repeated twice over", Glyph(10, 0xFF, 0x11)),
      ("a row repeated beyond the last", Glyph(10, 0xE2, 0x11)),
      ("a number without an end", Glyph(12, 0, 0, 0, 0)),
      ("a length shorter than the fields", Glyph(3, 0x11, 0x11)),
      ("an unknown command", _Packed(250)),
      ("a second start", _Packed(247)),
      ("a glyph of two billion pixels", _Packed(0x1F, 0, 0, 0, 29, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x10)),
      ("a glyph of a negative size", _Packed(0x1F, 0, 0, 0, 29, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x80, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0x10)),
    })
      Assert.Throws<InvalidDataException>(() => TexPackedFontReader.FromBytes(data), what);
  }

  // ------------------------------------------------------------------------------------------
  // TeX Live
  // ------------------------------------------------------------------------------------------

  /// <summary>TeX Live's programs unpack and pack what is written here, where they are installed.</summary>
  [TestCase(17, 23)]
  [TestCase(128, 256)]
  [TestCase(128, 1024)]
  [TestCase(5000, 20)]
  [Category("Conformance")]
  public void WrittenFonts_AreConvertedByTeXLiveWithTheSameGlyphs(int width, int height) {
    var folder = Directory.CreateTempSubdirectory("tex");
    try {
      string At(string name) => Path.Combine(folder.FullName, name);
      var picture = _Noise(width, height);
      var packed = TexPackedFontFile.FromRawImage(picture);
      var generic = TexGenericFontFile.FromRawImage(picture);
      File.WriteAllBytes(At("a.pk"), TexPackedFontWriter.ToBytes(packed));
      File.WriteAllBytes(At("b.gf"), TexGenericFontWriter.ToBytes(generic));
      foreach (var (tool, from, to) in new[] { ("pktogf", "a.pk", "a.gf"), ("gftopk", "b.gf", "b.pk") }) {
        using var process = ExternalTool.StartOrIgnore(tool, $"\"{At(from)}\" \"{At(to)}\"");
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, process.StandardError.ReadToEnd());
      }

      _AssertSame(TexPackedFontFile.FromGenericFont(TexGenericFontReader.FromBytes(File.ReadAllBytes(At("a.gf")))).Font, packed.Font);
      Assert.That(
        TexPackedFontWriter.ToBytes(TexPackedFontFile.FromGenericFont(generic)),
        Is.EqualTo(TexPackedFontWriter.ToBytes(new() { Font = TexPackedFontReader.FromBytes(File.ReadAllBytes(At("b.pk"))).Font with { Comment = "" } })));
    } finally {
      folder.Delete(true);
    }
  }

  /// <summary>Fonts in TEX_FONT_SAMPLES: generic ones of Metafont, each with what gftopk makes of it beside it.</summary>
  [Test]
  [Category("Conformance")]
  public void SampleFonts_AreWrittenAsTheyWere() {
    var folder = Environment.GetEnvironmentVariable("TEX_FONT_SAMPLES");
    if (!Directory.Exists(folder))
      Assert.Ignore("Set TEX_FONT_SAMPLES to a folder with fonts of Metafont, each packed by gftopk beside it.");

    var results = new ConcurrentBag<string>();
    System.Threading.Tasks.Parallel.ForEach(Directory.EnumerateFiles(folder!, "*gf", SearchOption.AllDirectories), path => {
      var data = File.ReadAllBytes(path);
      var font = TexGenericFontReader.FromBytes(data);
      var packed = TexPackedFontFile.FromGenericFont(font);
      packed = new() { Font = packed.Font with { Comment = packed.Font.Comment.TrimStart() } };
      results.Add(!TexGenericFontWriter.ToBytes(font).AsSpan().SequenceEqual(data) ? $"{path}: other than Metafont"
        : !TexPackedFontWriter.ToBytes(packed).AsSpan().SequenceEqual(File.ReadAllBytes(path[..^2] + "pk")) ? $"{path}: other than gftopk" : "");
    });
    TestContext.Out.WriteLine($"{results.Count} fonts compared.");
    Assert.That(results, Is.Not.Empty);
    Assert.That(results.Where(result => result.Length != 0).Order(), Is.Empty);
  }
}
