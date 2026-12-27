using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.PcScreenFont;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.WindowsFont.Tests;

[TestFixture]
public sealed class WindowsFontTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "WindowsFontFixtures", name);

  private static byte[] _Terminal() => File.ReadAllBytes(_Fixture("vt100w-100.fnt"));

  private static byte[] _SansSerif() => File.ReadAllBytes(_Fixture("sserife.fon"));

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

  private static WindowsFontFile _Alone(WindowsFontStrike strike) => new() { Strikes = [strike] };

  private static WindowsFontGlyph _Glyph(ushort width, params byte[] bitmap) => new() { Width = width, Bitmap = bitmap };

  /// <summary>Compares everything two files hold; records compare lists only by reference.</summary>
  private static void _AssertSame(WindowsFontFile actual, WindowsFontFile expected) {
    Assert.That(actual.Container, Is.EqualTo(expected.Container));
    Assert.That(actual.Strikes, Has.Count.EqualTo(expected.Strikes.Count));
    for (var i = 0; i < expected.Strikes.Count; ++i) {
      var (a, e) = (actual.Strikes[i], expected.Strikes[i]);
      Assert.That(a with { Glyphs = [] }, Is.EqualTo(e with { Glyphs = [] }));
      Assert.That(a.Glyphs.Select(g => g.Width), Is.EqualTo(e.Glyphs.Select(g => g.Width)));
      Assert.That(a.Glyphs.SelectMany(g => g.Bitmap), Is.EqualTo(e.Glyphs.SelectMany(g => g.Bitmap)));
      Assert.That(a.Glyphs.Select(g => g.Strokes.Count), Is.EqualTo(e.Glyphs.Select(g => g.Strokes.Count)));
      Assert.That(a.Glyphs.SelectMany(g => g.Strokes), Is.EqualTo(e.Glyphs.SelectMany(g => g.Strokes)));
    }
  }

  // ------------------------------------------------------------------------------------------
  // Reading
  // ------------------------------------------------------------------------------------------

  /// <summary>Wine names the sizes and the typeface; the file is read as its three fonts.</summary>
  [Test]
  [Category("Unit")]
  public void Library_HoldsOneFontForEverySize() {
    var file = WindowsFontReader.FromBytes(_SansSerif());

    Assert.That(file.Container, Is.EqualTo(WindowsFontContainer.NewExecutable));
    Assert.That(WindowsFontFile.ImageCount(file), Is.EqualTo(3));
    Assert.That(file.Strikes.Select(s => (s.Points, s.PixelHeight)), Is.EqualTo(new (ushort, ushort)[] { (8, 13), (10, 16), (12, 20) }));
    Assert.That(file.Strikes.Select(s => s.FaceName), Is.All.EqualTo("MS Sans Serif"));
    Assert.That(file.Strikes.Select(s => (s.Version, s.FirstCharacter, s.Glyphs.Count)), Is.All.EqualTo(((ushort)0x300, (byte)32, 224)));
    Assert.Throws<ArgumentOutOfRangeException>(() => WindowsFontFile.ToRawImage(file, 3));
    Assert.Throws<ArgumentOutOfRangeException>(() => WindowsFontFile.ToRawImage(file, -1));
  }

  /// <summary>The character Microsoft's document shows, with the bytes it gives for it.</summary>
  [Test]
  [Category("Unit")]
  public void DocumentedCharacter_IsStoredAndDrawnAsDocumented() {
    byte[] stored = [
      0x00, 0x06, 0x09, 0x10, 0x20, 0x20, 0x20, 0x3F, 0x20, 0x20, 0x20, 0x00, 0x00, 0x00,
      0x00, 0x00, 0x00, 0x80, 0x40, 0x40, 0x40, 0xC0, 0x40, 0x40, 0x40, 0x00, 0x00, 0x00,
    ];
    var bitmap = Enumerable.Range(0, 14).SelectMany(y => new[] { stored[y], stored[y + 14] }).ToArray();
    var written = WindowsFontWriter.ToBytes(_Alone(new() { PixelHeight = 14, PixelWidth = 12, FirstCharacter = (byte)'A', Glyphs = [_Glyph(12, bitmap)] }));

    var bits = BinaryPrimitives.ReadInt32LittleEndian(written.AsSpan(113));
    Assert.That(written.AsSpan(bits, 28).ToArray(), Is.EqualTo(stored));
    Assert.That(_Rows(WindowsFontFile.ToRawImage(WindowsFontReader.FromBytes(written))), Is.EqualTo(new[] {
      "............",
      ".....##.....",
      "....#..#....",
      "...#....#...",
      "..#......#..",
      "..#......#..",
      "..#......#..",
      "..########..",
      "..#......#..",
      "..#......#..",
      "..#......#..",
      "............",
      "............",
      "............",
    }));
  }

  /// <summary>The strokes the Device Driver Kit gives for an exclamation mark.</summary>
  private static readonly sbyte[] _Exclamation = [
    -128, 5, 4, -1, 2, 1, 12, 1, -12, -1, -2, -128, 0, 2, 0, 6, -128, 0, 11, -1, 1, 1, 1, 1, -1, -1, -1,
  ];

  private static WindowsFontStrike _Strokes(ushort version = 0x100) => new() {
    Version = version,
    IsVector = true,
    PixelHeight = 24,
    MaximumWidth = 10,
    FaceName = "Strokes",
    Glyphs = [
      new() {
        Width = 10,
        Strokes = [
          new(true, 5, 4), new(false, -1, 2), new(false, 1, 12), new(false, 1, -12), new(false, -1, -2), new(true, 0, 2), new(false, 0, 6),
          new(true, 0, 11), new(false, -1, 1), new(false, 1, 1), new(false, 1, -1), new(false, -1, -1),
        ],
      },
      new() { Width = 6 },
      new() { Width = 4, Strokes = [new(false, -2, 0), new(true, 3, 25), new(false, 0, 0)] },
    ],
  };

  [Test]
  [Category("Unit")]
  public void DocumentedStrokes_AreStoredAndDrawnAsDocumented() {
    var strike = _Strokes() with { Glyphs = [_Strokes().Glyphs[0]] };
    var written = WindowsFontWriter.ToBytes(_Alone(strike));
    var bits = BinaryPrimitives.ReadInt32LittleEndian(written.AsSpan(113));
    Assert.That(written.AsSpan(bits, _Exclamation.Length).ToArray(), Is.EqualTo(_Exclamation.Select(v => (byte)v)));

    var rows = _Rows(WindowsFontFile.ToRawImage(WindowsFontReader.FromBytes(written)));
    // The dot reaches row 25, one below the 24 of the character: strokes are not cut off.
    Assert.That(rows, Has.Length.EqualTo(26));
    Assert.That(rows[..4], Is.All.EqualTo(".........."));
    Assert.That((rows[4], rows[6], rows[18], rows[19]), Is.EqualTo((".....#....", "....###...", ".....#....", "..........")));
    Assert.That(rows[22..], Is.EqualTo(new[] { "..........", ".....#....", "....#.#...", ".....#...." }));
  }

  /// <summary>A stroke that leaves its character makes all cells larger, as the tail of a j does.</summary>
  [TestCase((ushort)0x100)]
  [TestCase((ushort)0x200)]
  [TestCase((ushort)0x300)]
  [Category("Unit")]
  public void StrokesOutsideTheirCharacter_EnlargeTheCells(ushort version) {
    var font = _Alone(_Strokes(version));
    var read = WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(font));

    _AssertSame(read, font);
    var rows = _Rows(WindowsFontFile.ToRawImage(read));
    Assert.That((rows[0].Length, rows.Length), Is.EqualTo((3 * 12, 26)));
    Assert.That(rows[0][24..], Is.EqualTo("###........."));
    Assert.That(rows[25][24..], Is.EqualTo("...#........"));
  }

  [Test]
  [Category("Unit")]
  public void FixedWidthStrokes_SurviveBeingWritten() {
    var font = _Alone(_Strokes() with { PixelWidth = 10, Glyphs = [.. _Strokes().Glyphs.Select(g => g with { Width = 10 })] });
    _AssertSame(WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(font)), font);
  }

  /// <summary>Every field of the header has to come back, in each version that has it.</summary>
  [TestCase((ushort)0x100, (ushort)0)]
  [TestCase((ushort)0x100, (ushort)9)]
  [TestCase((ushort)0x200, (ushort)0)]
  [TestCase((ushort)0x300, (ushort)0)]
  [Category("Unit")]
  public void EveryField_SurvivesBeingWritten(ushort version, ushort pixelWidth) {
    var widths = pixelWidth != 0 ? new ushort[] { 9, 9, 9 } : [3, 0, 17];
    var strike = new WindowsFontStrike {
      Version = version, Copyright = "\u00A9 " + new string('x', 58), TypeFlags = 0x80, Points = 1, VerticalResolution = 2,
      HorizontalResolution = 3, Ascent = 4, InternalLeading = 5, ExternalLeading = 6, IsItalic = true, IsUnderlined = true,
      IsStruckOut = true, Weight = 700, CharacterSet = 204, PixelWidth = pixelWidth, PixelHeight = 2, PitchAndFamily = 0x21,
      AverageWidth = 8, MaximumWidth = 17, FirstCharacter = 253, DefaultCharacter = 1, BreakCharacter = 2, DeviceName = "Plotter",
      FaceName = "Caf\u00E9", Glyphs = [.. widths.Select(w => _Glyph(w, [.. Enumerable.Range(0, (w + 7) / 8 * 2).Select(i => (byte)(i % ((w + 7) / 8) == (w - 1) / 8 ? 0x80 : 0xA5))]))],
    };
    if (version != 0x100)
      strike = strike with { AbsoluteSpaceWidth = 5 };
    if (version == 0x300)
      strike = strike with { Flags = 0x12, SpaceBefore = 7, SpaceWithin = 8, SpaceAfter = 9 };

    var font = _Alone(strike);
    _AssertSame(WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(font)), font);
  }

  [TestCase("vt100w-100.fnt")]
  [TestCase("sserife.fon")]
  [Category("Unit")]
  public void RealFont_IsTheSameAfterBeingWritten_InEveryVersion(string name) {
    var file = WindowsFontReader.FromFile(new(_Fixture(name)));
    _AssertSame(WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(file)), file);

    foreach (var version in new ushort[] { 0x100, 0x200, 0x300 }) {
      var other = file with { Strikes = [.. file.Strikes.Select(s => s with { Version = version, PixelWidth = 0, Flags = 0, AbsoluteSpaceWidth = (ushort)(version == 0x100 ? 0 : 4) })] };
      _AssertSame(WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(other)), other);
    }
  }

  [Test]
  [Category("Unit")]
  public void SpareBits_AreNotDrawn() {
    var written = WindowsFontWriter.ToBytes(_Alone(new() { PixelHeight = 1, Glyphs = [_Glyph(3, 0xFF)] }));
    Assert.That(WindowsFontReader.FromBytes(written).Strikes[0].Glyphs[0].Bitmap, Is.EqualTo(new byte[] { 0xE0 }));
  }

  /// <summary>Puts the fonts of the 16-bit library into the resources of a 32-bit or 64-bit one.</summary>
  private static byte[] _Portable(bool is64Bit, byte[][] fonts) {
    using var output = new MemoryStream();
    void Words(params int[] values) { foreach (var value in values) output.Write(BitConverter.GetBytes((ushort)value)); }
    void Longs(params int[] values) { foreach (var value in values) output.Write(BitConverter.GetBytes(value)); }
    const int root = 0x200, address = 0x3000;
    var optional = is64Bit ? 240 : 224;
    output.Write("MZ"u8);
    output.SetLength(0x3C);
    output.Position = 0x3C;
    Longs(0x40);
    output.Write("PE\0\0"u8);
    Words(is64Bit ? 0x8664 : 0x14C, 1, 0, 0, 0, 0, 0, 0, optional, 0x2102);
    var start = (int)output.Position;
    Words(is64Bit ? 0x20B : 0x10B);
    output.SetLength(start + optional);
    output.Position = start + (is64Bit ? 108 : 92);
    Longs(16, 0, 0, 0, 0, address, 0x100000);
    output.Position = start + optional;
    output.Write(".rsrc\0\0\0"u8);
    Longs(0x100000, address, 0x100000, root, 0, 0, 0, 0);
    output.SetLength(root);
    output.Position = root;

    // Two types, of which the first is not that of fonts; a directory of languages and a leaf for every font.
    void Directory(params (int Name, int Target)[] entries) {
      Longs(0, 0, 0);
      Words(0, entries.Length);
      foreach (var (name, target) in entries)
        Longs(name, target);
    }

    const int folder = unchecked((int)0x80000000);
    var names = 16 + 2 * 8;
    var languages = names + 16 + fonts.Length * 8;
    var leaves = languages + fonts.Length * 24;
    var data = leaves + fonts.Length * 16;
    Directory((7, folder | names), (8, folder | names));
    Directory([.. fonts.Select((_, i) => (i + 1, folder | (languages + i * 24)))]);
    for (var i = 0; i < fonts.Length; ++i)
      Directory((0x409, leaves + i * 16));
    foreach (var font in fonts) {
      Longs(address + data, font.Length, 0, 0);
      data += font.Length;
    }

    foreach (var font in fonts)
      output.Write(font);
    return output.ToArray();
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void PortableLibrary_IsReadLikeThe16BitOne(bool is64Bit) {
    var file = WindowsFontReader.FromBytes(_SansSerif());
    var library = _Portable(is64Bit, [.. file.Strikes.Select(s => WindowsFontWriter.ToBytes(_Alone(s)))]);
    var read = WindowsFontReader.FromBytes(library);

    _AssertSame(read, file with { Container = WindowsFontContainer.PortableExecutable });
    Assert.That(WindowsFontFile.MatchesSignature(library), Is.True);
    _AssertSame(WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(read)), file);

    // With an icon in place of the font directory it is a library like any other.
    using var scratch = new _Scratch();
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("a.fon", library)), Is.EqualTo(ImageFormat.WindowsFont));
    library[0x200 + 16] = 3;
    Assert.That(WindowsFontFile.MatchesSignature(library), Is.False);
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("a.dll", library)), Is.EqualTo(ImageFormat.PeResource));
  }

  // ------------------------------------------------------------------------------------------
  // Broken files
  // ------------------------------------------------------------------------------------------

  private static Func<byte[], byte[]> _Put(int offset, params byte[] values) => data => {
    values.CopyTo(data, offset);
    return data;
  };

  private static IEnumerable<TestCaseData> _Broken() {
    static TestCaseData Case(string name, Func<byte[]> font, Func<byte[], byte[]> damage) => new TestCaseData(font, damage).SetName("{m}(" + name + ")");
    static byte[] Vector() => WindowsFontWriter.ToBytes(_Alone(_Strokes()));
    static byte[] First() => WindowsFontWriter.ToBytes(_Alone(new() { Version = 0x100, PixelHeight = 2, Glyphs = [_Glyph(3, 0, 0), _Glyph(3, 0, 0)] }));

    yield return Case("empty", _Terminal, _ => []);
    yield return Case("only the version", _Terminal, d => d[..2]);
    yield return Case("cut off in the header", _Terminal, d => d[..100]);
    yield return Case("cut off in the table", _Terminal, d => d[..400]);
    yield return Case("cut off in the glyphs", _Terminal, d => d[..^40]);
    yield return Case("unknown version", _Terminal, _Put(1, 4));
    yield return Case("an implausible size", _Terminal, _Put(5, 1));
    yield return Case("no height", _Terminal, _Put(88, 0));
    yield return Case("characters that run backwards", _Terminal, _Put(95, 9, 8));
    yield return Case("glyphs in memory", _Terminal, _Put(66, 4));
    yield return Case("a name outside the font", _Terminal, _Put(105, 0xFF, 0xFF));
    yield return Case("a glyph outside the font", _Terminal, _Put(118 + 2, 0xFF, 0xFF));
    yield return Case("a glyph too wide", _Terminal, _Put(118, 0xFF, 0xFF));
    yield return Case("no width at all", First, _Put(117, 0, 0, 0, 0, 0, 0));
    yield return Case("version 1 out of order", First, _Put(119, 9));
    yield return Case("version 1 wider than its picture", First, _Put(121, 40));
    yield return Case("version 1 with rows past the end", First, _Put(99, 0xFF));
    yield return Case("a font for two-byte strokes", Vector, _Put(88, 129));
    yield return Case("strokes outside the font", Vector, _Put(121, 0xFF, 0xFF));
    yield return Case("strokes out of order", Vector, _Put(125, 1));
    yield return Case("half a stroke", Vector, _Put(121, 26));

    // The library has its header at 80h and the table of resources where that says.
    static int Table(byte[] d) => 0x80 + d[0x80 + 0x24];
    yield return Case("library cut off in its first header", _SansSerif, d => d[..40]);
    yield return Case("library cut off in its table", _SansSerif, d => d[..(Table(d) + 30)]);
    yield return Case("library cut off in its last font", _SansSerif, d => d[..^3000]);
    yield return Case("a program for MS-DOS", _SansSerif, _Put(0x80, 0));
    yield return Case("resources aligned beyond reason", _SansSerif, d => _Put(Table(d), 17)(d));
    yield return Case("a library without fonts", _SansSerif, d => {
      for (var at = Table(d) + 2; d[at] != 0 || d[at + 1] != 0; at += 8 + 12 * d[at + 2])
        d[at] = 9;
      return d;
    });
    yield return Case("a library with countless fonts", _SansSerif, d => {
      var at = Table(d) + 2;
      while (d[at] != 8)
        at += 8 + 12 * d[at + 2];
      return _Put(at + 2, 0xFF, 0x0F)(d);
    });
    foreach (var flags in new byte[] { 0x04, 0x08, 0x20, 0x40, 0x80 })
      yield return Case($"glyphs of kind {flags:X}", _SansSerif, d => {
        // The library's fonts start on multiples of sixteen with their version and length.
        var font = Enumerable.Range(0, d.Length / 16).Select(i => i * 16).First(o => o > 0x100 && d[o + 1] == 3 && d[o] == 0 && WindowsFontFile.MatchesSignature(d.AsSpan(o)) == true);
        return _Put(font + 118, flags)(d);
      });
  }

  [TestCaseSource(nameof(_Broken))]
  [Category("Unit")]
  public void BrokenInput_IsRefused(Func<byte[]> font, Func<byte[], byte[]> damage) {
    Assert.DoesNotThrow(() => WindowsFontReader.FromBytes(font()));
    var data = damage(font());
    Assert.Throws<InvalidDataException>(() => WindowsFontReader.FromBytes(data));
    Assert.DoesNotThrow(() => WindowsFontFile.ReadImageInfo(data));
    Assert.DoesNotThrow(() => FormatRegistry.DetectFromBytes(data));
  }

  /// <summary>All characters may share one bitmap, so a short file could otherwise ask for a huge sheet.</summary>
  [Test]
  [Category("Unit")]
  public void MoreThanTheFileCanDescribe_IsRefused() {
    var data = WindowsFontWriter.ToBytes(_Alone(new() { PixelHeight = 50, Version = 0x300, Glyphs = [.. Enumerable.Repeat(_Glyph(400, new byte[2500]), 256)] }));
    Assert.DoesNotThrow(() => WindowsFontReader.FromBytes(data));
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(88), 2000);
    for (var i = 0; i < 257; ++i) {
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(148 + i * 6), 1000);
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(150 + i * 6), 1690);
    }

    Assert.Throws<InvalidDataException>(() => WindowsFontReader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void NullAndMissing_Throw() {
    Assert.Throws<ArgumentNullException>(() => WindowsFontReader.FromBytes(null!));
    Assert.Throws<ArgumentNullException>(() => WindowsFontReader.FromFile(null!));
    Assert.Throws<ArgumentNullException>(() => WindowsFontFile.FromRawImage(null!));
    Assert.Throws<ArgumentNullException>(() => WindowsFontFile.ToRawImage(null!));
    Assert.Throws<ArgumentNullException>(() => WindowsFontFile.ImageCount(null!));
    Assert.Throws<ArgumentNullException>(() => WindowsFontWriter.ToBytes(null!));
    Assert.Throws<FileNotFoundException>(() => WindowsFontReader.FromFile(new FileInfo(_Fixture("absent.fnt"))));
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header information
  // ------------------------------------------------------------------------------------------

  [TestCase("picture.fnt")]
  [TestCase("picture.fon")]
  [Category("Unit")]
  public void OtherFormats_AreNotClaimed(string name) {
    using var scratch = new _Scratch();
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var data = FormatRegistry.Write(_Picture(88, 52), format)!;
      Assert.That(FormatRegistry.DetectFromFile(scratch.Write(name, data)), Is.EqualTo(format));
      Assert.That(WindowsFontFile.MatchesSignature(data), Is.False);
      Assert.Throws<InvalidDataException>(() => WindowsFontReader.FromBytes(data), format.ToString());
      Assert.That(WindowsFontFile.ReadImageInfo(data), Is.Null);
    }
  }

  /// <summary>MSX fonts have the same extension, 2048 bytes and no signature.</summary>
  [Test]
  [Category("Unit")]
  public void TheExtensionSharedWithMsxFonts_IsToldApart() {
    using var scratch = new _Scratch();
    var msx = FormatRegistry.Write(_Picture(128, 128), ImageFormat.MsxFont)!;
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("a.fnt", msx)), Is.EqualTo(ImageFormat.MsxFont));
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("blank.fnt", new byte[2048])), Is.EqualTo(ImageFormat.MsxFont));
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("b.fnt", _Terminal())), Is.EqualTo(ImageFormat.WindowsFont));
    Assert.That(FormatRegistry.DetectFromFile(scratch.Write("c.fon", _SansSerif())), Is.EqualTo(ImageFormat.WindowsFont));
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_MatchesTheDecode_FromTheWholeFileAndItsStart() {
    foreach (var (data, count, start) in new[] { (_Terminal(), 1, 1146), (_SansSerif(), 3, 4000), (WindowsFontWriter.ToBytes(_Alone(_Strokes())), 1, -1) }) {
      var sheet = WindowsFontFile.ToRawImage(WindowsFontReader.FromBytes(data));
      var expected = new ImageInfo(sheet.Width, sheet.Height, 1, "Indexed", "None", count);
      Assert.That(WindowsFontFile.ReadImageInfo(data), Is.EqualTo(expected));
      if (start > 0)
        Assert.That(WindowsFontFile.ReadImageInfo(data.AsSpan(0, start)), Is.EqualTo(expected));
      Assert.That(WindowsFontFile.ReadImageInfo(data.AsSpan(0, 130)), Is.Null);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  [TestCase(1, 1, 0x200, 1)]
  [TestCase(5, 3, 0x200, 1)]
  [TestCase(16, 1, 0x200, 16)]
  [TestCase(17, 23, 0x200, 1)]
  [TestCase(128, 128, 0x200, 256)]
  [TestCase(192, 384, 0x200, 256)]
  [TestCase(128, 512, 0x200, 256)]
  [TestCase(320, 200, 0x200, 80)]
  [TestCase(1024, 768, 0x300, 256)]
  [TestCase(16, 9001, 0x300, 16)]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain(int width, int height, int version, int count) {
    var picture = _Picture(width, height);
    var written = WindowsFontWriter.ToBytes(WindowsFontFile.FromRawImage(picture));
    var font = WindowsFontReader.FromBytes(written);
    var sheet = WindowsFontFile.ToRawImage(font);

    Assert.That(FormatRegistry.DetectFromBytes(written), Is.EqualTo(ImageFormat.WindowsFont));
    Assert.That(((int)font.Strikes[0].Version, font.Strikes[0].Glyphs.Count), Is.EqualTo((version, count)));
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
    Assert.That(_Lit(sheet), Is.EqualTo(_Lit(picture)));
  }

  /// <summary>Offsets in a library count in units of 16 bytes until that no longer reaches the last font.</summary>
  [Test]
  [Category("Unit")]
  public void LargeLibrary_AlignsItsFontsFurtherApart() {
    var large = WindowsFontFile.FromRawImage(_Picture(4096, 4096)).Strikes[0];
    var file = new WindowsFontFile { Container = WindowsFontContainer.NewExecutable, Strikes = [large, large with { Weight = 700 }] };
    _AssertSame(WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(file)), file);
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatCannotHold() {
    var glyph = _Glyph(8, 0xFF);
    var strike = new WindowsFontStrike { PixelHeight = 1, Glyphs = [glyph] };
    var strokes = _Strokes();
    foreach (var broken in new[] {
      strike with { Glyphs = [] },
      strike with { Glyphs = [.. Enumerable.Repeat(glyph, 257)] },
      strike with { FirstCharacter = 255, Glyphs = [glyph, glyph] },
      strike with { Version = 0x400 },
      strike with { PixelHeight = 0 },
      strike with { TypeFlags = 1 },
      strike with { TypeFlags = 4 },
      strike with { Flags = 0x20 },
      strike with { Copyright = new('x', 61) },
      strike with { FaceName = "\u20AC" },
      strike with { DeviceName = "a\0b" },
      strike with { Glyphs = [glyph with { Bitmap = [] }] },
      strike with { Glyphs = [glyph with { Strokes = [new(false, 1, 1)] }] },
      strike with { Version = 0x100, PixelWidth = 9 },
      strike with { PixelHeight = 60000, Glyphs = [_Glyph(8, new byte[60000]), _Glyph(8, new byte[60000])] },
      strokes with { PixelHeight = 129 },
      strokes with { PixelWidth = 9 },
      strokes with { Glyphs = [new() { Strokes = [new(false, -128, 0)] }] },
    })
      Assert.Throws<ArgumentException>(() => WindowsFontWriter.ToBytes(_Alone(broken)));

    Assert.Throws<ArgumentException>(() => WindowsFontWriter.ToBytes(new()));
    Assert.Throws<ArgumentException>(() => WindowsFontWriter.ToBytes(new() { Strikes = [strike, strike] }));
    Assert.Throws<ArgumentException>(() => WindowsFontFile.FromRawImage(_Picture(65537, 1)));
  }

  // ------------------------------------------------------------------------------------------
  // Real fonts against FreeType and Deark
  // ------------------------------------------------------------------------------------------

  /// <summary>What other tools drew of each font; see the README beside the table.</summary>
  private static readonly Lazy<ILookup<string, string[]>> _Sheets = new(() => File
    .ReadLines(_Fixture("fnt-sheets.tsv"))
    .Select(line => line.Split('\t'))
    .ToLookup(columns => columns[0]));

  /// <summary>Says what differs, or returns an empty string; <c>null</c> stands for a file not in the table.</summary>
  private static string? _Compare(string path) {
    var data = File.ReadAllBytes(path);
    var expected = _Sheets.Value[_Hash(data)].DistinctBy(columns => columns[2]).ToArray();
    if (expected.Length == 0)
      return null;

    var file = WindowsFontReader.FromBytes(data);
    var name = Path.GetFileName(path);
    if (file.Strikes.Count != expected.Length)
      return $"{name}: {file.Strikes.Count} fonts";

    var again = WindowsFontReader.FromBytes(WindowsFontWriter.ToBytes(file));
    foreach (var columns in expected) {
      var index = int.Parse(columns[2]);
      var (width, height, count) = (int.Parse(columns[3]), int.Parse(columns[4]), int.Parse(columns[5]));
      var sheet = WindowsFontFile.ToRawImage(file, index);
      if ((sheet.Width, sheet.Height, file.Strikes[index].Glyphs.Count) != (Math.Min(count, 16) * width, (count + 15) / 16 * height, count))
        return $"{name}, font {index}: sheet of {sheet.Width}x{sheet.Height}, {file.Strikes[index].Glyphs.Count} characters";
      if (_Hash(_Lit(sheet)) != columns[6])
        return $"{name}, font {index}: other pixels than {columns[7]}";
      if (_Hash(_Lit(WindowsFontFile.ToRawImage(again, index))) != columns[6])
        return $"{name}, font {index}: other pixels once written";
      if (index == 0 && WindowsFontFile.ReadImageInfo(data) != new ImageInfo(sheet.Width, sheet.Height, 1, "Indexed", "None", expected.Length))
        return $"{name}: other header information";
    }

    return FormatRegistry.DetectFromFile(new FileInfo(path)) == ImageFormat.WindowsFont ? "" : $"{name}: not detected";
  }

  [TestCase("vt100w-100.fnt")]
  [TestCase("sserife.fon")]
  [Category("Unit")]
  public void RealFont_MatchesFreeType(string name) => Assert.That(_Compare(_Fixture(name)), Is.Empty);

  /// <summary>The fonts the table names, where Wine is installed or FNT_SAMPLES names a folder that holds copies of them.</summary>
  [Test]
  [Category("Conformance")]
  public void SampleFonts_MatchFreeTypeAndDeark() {
    var folder = Environment.GetEnvironmentVariable("FNT_SAMPLES") ?? "/usr/share/wine/fonts";
    if (!Directory.Exists(folder))
      Assert.Ignore("Install Wine or set FNT_SAMPLES to a folder with the fonts the README beside the table names.");

    var results = new ConcurrentBag<string>();
    System.Threading.Tasks.Parallel.ForEach(
      Directory.EnumerateFiles(folder).Where(path => Path.GetExtension(path).ToLowerInvariant() is ".fnt" or ".fon"),
      path => {
        if (_Compare(path) is { } result)
          results.Add(result);
      });
    TestContext.Out.WriteLine($"{results.Count} files compared.");
    if (results.IsEmpty)
      Assert.Ignore($"None of the fonts in {folder} is in the table.");

    Assert.That(results.Where(result => result.Length != 0).Order(), Is.Empty);
  }

  /// <summary>Has Deark, where it is installed, draw fonts of every version written here.</summary>
  [TestCase((ushort)0x100)]
  [TestCase((ushort)0x200)]
  [TestCase((ushort)0x300)]
  [Category("Conformance")]
  public void WrittenFont_IsDrawnByDeark(ushort version) {
    using var scratch = new _Scratch();
    var picture = _Picture(192, 384);
    var strike = WindowsFontFile.FromRawImage(picture).Strikes[0];
    if (version == 0x100)
      strike = strike with { AbsoluteSpaceWidth = 0 };
    var input = scratch.Write("written.fnt", WindowsFontWriter.ToBytes(_Alone(strike with { Version = version })));
    using (var deark = ExternalTool.StartOrIgnore("deark", $"-m fnt -opt font:tounicode=0 -opt font:charsperrow=16 -od \"{scratch.Folder.FullName}\" \"{input.FullName}\"")) {
      deark.WaitForExit();
      Assert.That(deark.ExitCode, Is.Zero, deark.StandardError.ReadToEnd());
    }

    // Deark puts one line between the glyphs and labels to the left and above; it draws ink black. It also
    // shows the blank after the last character of versions 2 and 3, in a row of its own.
    var drawn = FormatRegistry.Read(scratch.Folder.GetFiles("*.png").Single())!;
    var rgb = PixelConverter.Convert(drawn, PixelFormat.Rgb24).PixelData;
    var (left, top) = (drawn.Width - 16 * 13, drawn.Height - (version == 0x100 ? 16 : 17) * 25);
    var lit = new byte[192 * 384];
    for (var y = 0; y < 384; ++y)
    for (var x = 0; x < 192; ++x)
      lit[y * 192 + x] = (byte)(rgb[((top + y / 24 * 25 + y % 24) * drawn.Width + left + x / 12 * 13 + x % 12) * 3] == 0 ? 1 : 0);

    Assert.That(lit, Is.EqualTo(_Lit(picture)));
  }

  /// <summary>Leaves fonts written here in the folder FNT_WRITTEN names, for other programs to open.</summary>
  [Test]
  [Category("Conformance")]
  public void WrittenFonts_CanBeKeptForOtherPrograms() {
    if (Environment.GetEnvironmentVariable("FNT_WRITTEN") is not { Length: > 0 } folder) {
      Assert.Ignore("Set FNT_WRITTEN to a folder to keep written fonts.");
      return;
    }

    void Keep(string name, WindowsFontFile file) {
      File.WriteAllBytes(Path.Combine(folder, name), WindowsFontWriter.ToBytes(file));
      for (var i = 0; i < file.Strikes.Count; ++i)
        File.AppendAllText(Path.Combine(folder, "written.tsv"), $"{name}\t{i}\t{_Hash(_Lit(WindowsFontFile.ToRawImage(file, i)))}\n");
    }

    foreach (var (width, height) in new[] { (1, 1), (17, 23), (128, 128), (320, 200), (1024, 768) }) {
      var file = WindowsFontFile.FromRawImage(_Picture(width, height));
      Keep($"{width}x{height}.fnt", file);
      Keep($"{width}x{height}.fon", file with { Container = WindowsFontContainer.NewExecutable });
    }

    Keep("library.fon", WindowsFontReader.FromBytes(_SansSerif()));
    var large = WindowsFontFile.FromRawImage(_Picture(4096, 2048)).Strikes[0];
    Keep("large.fon", new() { Container = WindowsFontContainer.NewExecutable, Strikes = [large, large] });
  }

  private sealed class _Scratch : IDisposable {
    public DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory("fnt");

    public FileInfo Write(string name, byte[] data) {
      var path = Path.Combine(this.Folder.FullName, name);
      File.WriteAllBytes(path, data);
      return new(path);
    }

    public void Dispose() => this.Folder.Delete(true);
  }
}
