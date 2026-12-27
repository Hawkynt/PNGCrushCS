using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.PcScreenFont.Tests;

[TestFixture]
public sealed class PcScreenFontTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "PcScreenFontFixtures", name);

  private static byte[] _Gzip(byte[] data) {
    using var packed = new MemoryStream();
    using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, true))
      gzip.Write(data);

    return packed.ToArray();
  }

  private static byte[] _Gunzip(byte[] data) {
    if (data[0] != 0x1F)
      return data;

    using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
    using var plain = new MemoryStream();
    gzip.CopyTo(plain);
    return plain.ToArray();
  }

  private static byte[] _Glyphs(int bytes) => Enumerable.Range(0, bytes).Select(i => (byte)(i * 37 + i / 251)).ToArray();

  private static byte[] _Version1(byte mode, byte height, params byte[] table)
    => [0x36, 0x04, mode, height, .. _Glyphs(((mode & 1) != 0 ? 512 : 256) * height), .. table];

  private static byte[] _Version2(
    uint width, uint height, uint count, uint flags = 0, uint version = 0, uint headerSize = 32, uint? bytesPerGlyph = null, byte[]? table = null) {
    var perGlyph = bytesPerGlyph ?? (width + 7) / 8 * height;
    var words = new[] { version, headerSize, flags, count, perGlyph, height, width };
    return [
      0x72, 0xB5, 0x4A, 0x86, .. words.SelectMany(BitConverter.GetBytes),
      .. new byte[Math.Max(0, (int)headerSize - 32)], .. _Glyphs((int)((width + 7) / 8 * height * count)), .. table ?? [],
    ];
  }

  /// <summary>One byte a pixel, one for a lit pixel.</summary>
  private static byte[] _Lit(RawImage image) {
    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24).PixelData;
    return Enumerable.Range(0, image.Width * image.Height).Select(i => (byte)(rgb[i * 3] == 0 ? 0 : 1)).ToArray();
  }

  private static RawImage _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      pixels.AsSpan(i * 3, 3).Fill((byte)((i * 7919 + i / width * 31) % 5 < 2 ? 255 : 0));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  // ------------------------------------------------------------------------------------------
  // Reading
  // ------------------------------------------------------------------------------------------

  [TestCase((byte)0, 256, 16 * 14)]
  [TestCase((byte)1, 512, 32 * 14)]
  [Category("Unit")]
  public void Version1_DrawsEveryGlyphSixteenToARow(byte mode, int count, int height) {
    var file = PcScreenFontReader.FromBytes(_Version1(mode, 14));
    var sheet = PcScreenFontFile.ToRawImage(file);

    Assert.That((file.Version, file.GlyphWidth, file.GlyphHeight, file.GlyphCount), Is.EqualTo((1, 8, 14, count)));
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((128, height)));
    Assert.That(file.UnicodeTable, Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Version2_OddWidth_PlacesEveryBit() {
    // Two glyphs of 12x2: rows are padded to two bytes and the four spare bits are not drawn.
    var data = _Version2(12, 2, 2);
    new byte[] { 0x80, 0x1F, 0x00, 0x20, 0xFF, 0xFF, 0x01, 0x80 }.CopyTo(data, 32);
    var sheet = PcScreenFontFile.ToRawImage(PcScreenFontReader.FromBytes(data));

    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((24, 2)));
    var rows = _Lit(sheet).Chunk(24).Select(r => string.Concat(r.Select(p => p == 1 ? '#' : '.')));
    Assert.That(rows, Is.EqualTo(new[] {
      "#..........#############",
      "..........#........##...",
    }));
  }

  [Test]
  [Category("Unit")]
  public void Version2_12x24_IsRead() {
    var file = PcScreenFontReader.FromBytes(_Version2(12, 24, 256));
    var sheet = PcScreenFontFile.ToRawImage(file);
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((192, 384)));
  }

  [Test]
  [Category("Unit")]
  public void Version2_LongerHeader_IsSteppedOverAndKept() {
    var data = _Version2(8, 8, 3, headerSize: 40);
    data[35] = 0x5A;
    var file = PcScreenFontReader.FromBytes(data);
    Assert.That(file.GlyphData, Is.EqualTo(_Glyphs(24)));
    Assert.That(PcScreenFontWriter.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void UnicodeTables_AreParsedAndLeaveTheSheetAlone() {
    // The first glyph is A or a, or the two together; the others have empty entries.
    byte[] first = [0x41, 0, 0x61, 0, 0xFE, 0xFF, 0x41, 0, 0x01, 0x03, 0xFF, 0xFF];
    var one = _Version1(6, 8, [.. first, .. Enumerable.Repeat((byte)0xFF, 255 * 2)]);
    var two = _Version2(8, 8, 2, flags: 1, table: [0x41, 0x61, 0xFE, 0x41, 0xCC, 0x81, 0xFF, 0xFF]);

    foreach (var (data, plain) in new[] { (one, _Version1(0, 8)), (two, _Version2(8, 8, 2)) }) {
      var file = PcScreenFontReader.FromBytes(data);
      Assert.That(file.UnicodeTable, Has.Count.EqualTo(file.GlyphCount));
      Assert.That(file.UnicodeTable![0].CodePoints, Is.EqualTo(new[] { 0x41, 0x61 }));
      Assert.That(file.UnicodeTable[0].Sequences.Single(), Is.EqualTo(new[] { 0x41, 0x301 }));
      Assert.That(file.UnicodeTable[1].CodePoints, Is.Empty);
      Assert.That(
        PcScreenFontFile.ToRawImage(file).PixelData,
        Is.EqualTo(PcScreenFontFile.ToRawImage(PcScreenFontReader.FromBytes(plain)).PixelData));
      Assert.That(PcScreenFontWriter.ToBytes(file), Is.EqualTo(data));
    }
  }

  private static IEnumerable<TestCaseData> _Broken() {
    static TestCaseData Case(string name, byte[] data) => new TestCaseData(data).SetName("{m}(" + name + ")");

    yield return Case("empty", []);
    yield return Case("one byte", [0x36]);
    yield return Case("headerless 8x16 dump", new byte[4096]);
    yield return Case("code page file", [0xFF, (byte)'F', (byte)'O', (byte)'N', (byte)'T', .. new byte[100]]);
    yield return Case("PSF1 header cut off", [0x36, 0x04, 0]);
    yield return Case("PSF1 unknown mode", _Version1(8, 8));
    yield return Case("PSF1 without height", _Version1(0, 0));
    yield return Case("PSF1 glyphs cut off", _Version1(0, 8)[..^1]);
    yield return Case("PSF1 table missing", _Version1(2, 8));
    yield return Case("PSF1 table one entry short", _Version1(2, 8, [.. Enumerable.Repeat((byte)0xFF, 255 * 2)]));
    yield return Case("PSF2 header cut off", _Version2(8, 8, 1)[..31]);
    yield return Case("PSF2 later version", _Version2(8, 8, 1, version: 1));
    yield return Case("PSF2 header size below its own", _Version2(8, 8, 1, headerSize: 31));
    yield return Case("PSF2 header past the end", [.. _Version2(8, 8, 1)[..8], 0xFF, 0xFF, 0xFF, 0x7F, .. _Version2(8, 8, 1)[12..]]);
    yield return Case("PSF2 no glyphs", _Version2(8, 8, 0));
    yield return Case("PSF2 no width", _Version2(0, 8, 1));
    yield return Case("PSF2 no height", _Version2(8, 0, 1));
    yield return Case("PSF2 glyph size disagrees", _Version2(8, 8, 1, bytesPerGlyph: 16));
    yield return Case("PSF2 glyphs cut off", _Version2(12, 24, 256)[..^1]);
    yield return Case("PSF2 table cut off", _Version2(8, 8, 2, flags: 1, table: [0x41, 0xFF, 0x42]));
    yield return Case("PSF2 table not UTF-8", _Version2(8, 8, 1, flags: 1, table: [0xC3, 0x28, 0xFF]));
    yield return Case("gzip cut off", _Gzip(_Version2(12, 24, 256))[..200]);
    yield return Case("gzip of something else", _Gzip(new byte[4096]));

    var huge = _Version2(8, 8, 1);
    BitConverter.GetBytes(0x40000000u).CopyTo(huge, 16);
    yield return Case("PSF2 a billion glyphs", huge);
    var wide = _Version2(8, 8, 1);
    BitConverter.GetBytes(0xFFFFFFF9u).CopyTo(wide, 28);
    BitConverter.GetBytes(0u).CopyTo(wide, 20);
    yield return Case("PSF2 width that wraps", wide);
  }

  [TestCaseSource(nameof(_Broken))]
  [Category("Unit")]
  public void BrokenInput_IsRefused(byte[] data)
    => Assert.Throws<InvalidDataException>(() => PcScreenFontReader.FromBytes(data));

  [Test]
  [Category("Unit")]
  public void NullAndMissing_Throw() {
    Assert.Throws<ArgumentNullException>(() => PcScreenFontReader.FromBytes(null!));
    Assert.Throws<ArgumentNullException>(() => PcScreenFontReader.FromFile(null!));
    Assert.Throws<ArgumentNullException>(() => PcScreenFontFile.FromRawImage(null!));
    Assert.Throws<FileNotFoundException>(() => PcScreenFontReader.FromFile(new FileInfo(_Fixture("absent.psf"))));
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header information
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Fonts_AreDetectedByContentUnderEveryExtension() {
    using var scratch = new _Scratch();
    var plain = File.ReadAllBytes(_Fixture("4x6.psfu"));
    foreach (var data in new[] { plain, _Version1(0, 16), _Version2(12, 24, 256) }) {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.PcScreenFont));
      foreach (var extension in new[] { ".psf", ".psfu" })
        Assert.That(FormatRegistry.DetectFromFile(scratch.Write("font" + extension, data)), Is.EqualTo(ImageFormat.PcScreenFont), extension);
      foreach (var extension in new[] { ".psf.gz", ".psfu.gz" }) {
        var file = scratch.Write("font" + extension, _Gzip(data));
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.PcScreenFont), extension);
        Assert.That(FormatRegistry.Read(file), Is.Not.Null, extension);
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void OtherFormats_AreNotClaimed() {
    using var scratch = new _Scratch();
    var picture = _Picture(88, 52);
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp, ImageFormat.PhotoStudio, ImageFormat.PrintShopIcon }) {
      var data = FormatRegistry.Write(picture, format)!;
      Assert.Throws<InvalidDataException>(() => PcScreenFontReader.FromBytes(data), format.ToString());
      foreach (var extension in new[] { ".psf", ".psfu", ".psf.gz", ".psfu.gz" }) {
        // Print Shop graphics have no signature, so only their own extension can name them.
        if (format == ImageFormat.PrintShopIcon && extension != ".psf")
          continue;

        // A PNG four bytes in is what FunPhotor looks for, so only .psf names this as PhotoStudio.
        var detected = FormatRegistry.DetectFromFile(scratch.Write("picture" + extension, data));
        if (format == ImageFormat.PhotoStudio && extension != ".psf")
          Assert.That(detected, Is.Not.EqualTo(ImageFormat.PcScreenFont), format + extension);
        else
          Assert.That(detected, Is.EqualTo(format), format + extension);
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_MatchesTheDecode() {
    foreach (var data in new[] { _Version1(1, 16), _Version2(12, 24, 256), _Version2(5, 7, 3), _Version2(9, 9, 17), _Gzip(_Version2(12, 24, 256)) }) {
      var sheet = PcScreenFontFile.ToRawImage(PcScreenFontReader.FromBytes(data));
      var info = PcScreenFontFile.ReadImageInfo(data);
      Assert.That(info, Is.EqualTo(new ImageInfo(sheet.Width, sheet.Height, 1, "Indexed", data[0] == 0x1F ? "GZip" : "None")));
    }

    Assert.That(PcScreenFontFile.ReadImageInfo(new byte[64]), Is.Null);
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  [TestCase(1, 1)]
  [TestCase(5, 3)]
  [TestCase(16, 1)]
  [TestCase(17, 23)]
  [TestCase(48, 7)]
  [TestCase(128, 128)]
  [TestCase(320, 200)]
  [TestCase(641, 5)]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain(int width, int height) {
    var picture = _Picture(width, height);
    var written = PcScreenFontWriter.ToBytes(PcScreenFontFile.FromRawImage(picture));
    var sheet = PcScreenFontFile.ToRawImage(PcScreenFontReader.FromBytes(written));

    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
    Assert.That(_Lit(sheet), Is.EqualTo(_Lit(picture)));
  }

  [TestCase(128, 256, 8, 16, 256)]
  [TestCase(128, 512, 8, 16, 512)]
  [TestCase(128, 128, 8, 8, 256)]
  [TestCase(192, 384, 12, 24, 256)]
  [TestCase(100, 40, 100, 40, 1)]
  [Category("Unit")]
  public void FromRawImage_PrefersACellTheConsoleLoads(int width, int height, int cellWidth, int cellHeight, int count) {
    var file = PcScreenFontFile.FromRawImage(_Picture(width, height));
    Assert.That((file.GlyphWidth, file.GlyphHeight, file.GlyphCount), Is.EqualTo((cellWidth, cellHeight, count)));
    Assert.That((file.Version, file.UnicodeTable), Is.EqualTo((2, (IReadOnlyList<PcScreenFontCharacters>?)null)));
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_KeepsEverythingTheFileHeld() {
    byte[] entries = [.. Enumerable.Repeat((byte)0xFF, 512 * 2)];
    foreach (var data in new[] {
      _Version1(0, 14), _Version1(1, 8), _Version1(3, 16, entries), _Version1(5, 16, entries), _Version1(7, 16, entries),
      _Version2(12, 24, 256, flags: 0x80), [.. _Version2(8, 8, 2), 1, 2, 3],
    }) {
      Assert.That(PcScreenFontWriter.ToBytes(PcScreenFontReader.FromBytes(data)), Is.EqualTo(data));

      var packed = PcScreenFontWriter.ToBytes(PcScreenFontReader.FromBytes(_Gzip(data)));
      Assert.That(packed[..2], Is.EqualTo(new byte[] { 0x1F, 0x8B }));
      Assert.That(_Gunzip(packed), Is.EqualTo(data));
    }
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheVersionCannotHold() {
    var font = PcScreenFontReader.FromBytes(_Version1(0, 8));
    var beyond = new PcScreenFontCharacters([0x1F600], []);
    Assert.Throws<ArgumentException>(() => PcScreenFontWriter.ToBytes(default));
    Assert.Throws<ArgumentException>(() => PcScreenFontWriter.ToBytes(font with { Version = 3 }));
    Assert.Throws<ArgumentException>(() => PcScreenFontWriter.ToBytes(font with { GlyphCount = 128 }));
    Assert.Throws<ArgumentException>(() => PcScreenFontWriter.ToBytes(font with { GlyphData = [] }));
    Assert.Throws<ArgumentException>(() => PcScreenFontWriter.ToBytes(font with { UnicodeTable = [beyond] }));
    Assert.Throws<ArgumentException>(() => PcScreenFontWriter.ToBytes(font with { UnicodeTable = [.. Enumerable.Repeat(beyond, 256)] }));
    Assert.DoesNotThrow(() => PcScreenFontWriter.ToBytes(font with { Version = 2, UnicodeTable = [.. Enumerable.Repeat(beyond, 256)] }));
  }

  // ------------------------------------------------------------------------------------------
  // Real fonts against Deark
  // ------------------------------------------------------------------------------------------

  /// <summary>What Deark drew of each font; see the README beside the table.</summary>
  private static readonly Lazy<Dictionary<string, string[]>> _DearkSheets = new(() => File
    .ReadLines(_Fixture("deark-sheets.tsv"))
    .Select(line => line.Split('\t'))
    .ToDictionary(columns => columns[0]));

  private static string _Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  private static void _AssertMatchesDeark(string path) {
    var data = File.ReadAllBytes(path);
    var plain = _Gunzip(data);
    if (!_DearkSheets.Value.TryGetValue(_Hash(plain), out var expected))
      Assert.Fail($"{path} is not among the fonts Deark was asked about.");

    var file = PcScreenFontReader.FromBytes(data);
    Assert.That($"{file.GlyphWidth} {file.GlyphHeight} {file.GlyphCount}", Is.EqualTo(string.Join(' ', expected![2..5])), path);
    Assert.That(_Hash(_Lit(PcScreenFontFile.ToRawImage(file))), Is.EqualTo(expected[5]), path);
    Assert.That(_Gunzip(PcScreenFontWriter.ToBytes(file)), Is.EqualTo(plain), path);
    Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(ImageFormat.PcScreenFont), path);
  }

  [TestCase("4x6.psf")]
  [TestCase("4x6.psfu")]
  [Category("Unit")]
  public void RealFont_MatchesDeark(string name) => _AssertMatchesDeark(_Fixture(name));

  /// <summary>The fonts of the kbd package, where it is installed or PSF_SAMPLES names a copy.</summary>
  [Test]
  [Category("Conformance")]
  public void KbdFonts_MatchDeark() {
    var folder = Environment.GetEnvironmentVariable("PSF_SAMPLES") ?? "/usr/share/kbd/consolefonts";
    if (!Directory.Exists(folder))
      Assert.Ignore("Install kbd or set PSF_SAMPLES to a folder of console fonts.");

    var known = 0;
    Assert.Multiple(() => {
      foreach (var path in Directory.EnumerateFiles(folder).Where(p => p.EndsWith(".gz", StringComparison.Ordinal))) {
        var plain = _Gunzip(File.ReadAllBytes(path));
        if (_DearkSheets.Value.ContainsKey(_Hash(plain))) {
          _AssertMatchesDeark(path);
          ++known;
        } else if (!path.Contains(".psf", StringComparison.Ordinal))
          Assert.Throws<InvalidDataException>(() => PcScreenFontReader.FromBytes(plain), path);
      }
    });

    if (known == 0)
      Assert.Ignore($"{folder} holds none of the fonts Deark was asked about.");
  }

  /// <summary>Has Deark, where it is installed, draw a font written here.</summary>
  [Test]
  [Category("Conformance")]
  public void WrittenFont_IsDrawnByDeark() {
    using var scratch = new _Scratch();
    var picture = _Picture(192, 384);
    var input = scratch.Write("written.psf", PcScreenFontWriter.ToBytes(PcScreenFontFile.FromRawImage(picture)));
    using (var deark = ExternalTool.StartOrIgnore("deark", $"-m psf -opt font:tounicode=0 -opt font:charsperrow=16 -od \"{scratch.Folder.FullName}\" \"{input.FullName}\"")) {
      deark.WaitForExit();
      Assert.That(deark.ExitCode, Is.Zero, deark.StandardError.ReadToEnd());
    }

    // Deark puts one line between the glyphs and labels to the left and above; it draws ink black.
    var drawn = FormatRegistry.Read(scratch.Folder.GetFiles("*.png").Single())!;
    var rgb = PixelConverter.Convert(drawn, PixelFormat.Rgb24).PixelData;
    var (left, top) = (drawn.Width - 16 * 13, drawn.Height - 16 * 25);
    var lit = new byte[192 * 384];
    for (var y = 0; y < 384; ++y)
    for (var x = 0; x < 192; ++x)
      lit[y * 192 + x] = (byte)(rgb[((top + y / 24 * 25 + y % 24) * drawn.Width + left + x / 12 * 13 + x % 12) * 3] == 0 ? 1 : 0);

    Assert.That(lit, Is.EqualTo(_Lit(picture)));
  }

  private sealed class _Scratch : IDisposable {
    public DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory("psf");

    public FileInfo Write(string name, byte[] data) {
      var path = Path.Combine(this.Folder.FullName, name);
      File.WriteAllBytes(path, data);
      return new(path);
    }

    public void Dispose() => this.Folder.Delete(true);
  }
}
