using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.UnifontHex.Tests;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.DosCodePageFont.Tests;

[TestFixture]
public sealed class DosCodePageFontTests {

  private const string _Sheet437 = "e7b1bf887ab2bb2911e37a05ad1a4d993e3b43479b3cec011c33d5da991394e0";
  private const string _Sheet850 = "16f054b60476791148d15129e1edb8fa0db5997ec1b9a3812caff391d4145c2e";

  /// <summary>Where the first entry of a <c>FONT</c> file starts, and its body.</summary>
  private const int _Entry = 25;

  private const int _Body = _Entry + 28;

  private static byte[] Real(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "BootFontFixtures", name));

  private static string Hash(RawImage sheet) => Convert.ToHexString(SHA256.HashData(UnifontHexTests.Lit(sheet))).ToLowerInvariant();

  private static DosCodePageFontStrike Strike(int height, int seed, ushort count = 256, byte width = 8) => new() {
    Width = width,
    Height = (byte)height,
    CharacterCount = count,
    Bitmap = [.. Enumerable.Range(0, count * height * ((width + 7) / 8)).Select(i => (byte)(i / height % 7 == seed ? 0 : i * 31 + seed))],
  };

  private static DosCodePage Page(ushort number, params int[] heights) => new() { Number = number, Strikes = [.. heights.Select(height => Strike(height, number % 5))] };

  private static DosCodePageFontFile Two => new() { CodePages = [Page(437, 16, 8), Page(850, 16, 8)], TrailingData = "\r\nCopyright nobody"u8.ToArray() };

  private static void AssertSame(DosCodePageFontFile actual, DosCodePageFontFile expected) {
    Assert.That(actual.CodePages.Select(static page => (page.Number, page.Device)), Is.EqualTo(expected.CodePages.Select(static page => (page.Number, page.Device))));
    Assert.That(actual.Strikes.Select(static strike => (strike.Width, strike.Height, strike.CharacterCount)), Is.EqualTo(expected.Strikes.Select(static strike => (strike.Width, strike.Height, strike.CharacterCount))));
    Assert.That(actual.Strikes.Select(static strike => strike.Bitmap), Is.EqualTo(expected.Strikes.Select(static strike => strike.Bitmap)));
    Assert.That((actual.LeadingData, actual.TrailingData), Is.EqualTo((expected.LeadingData, expected.TrailingData)));
  }

  [TestCase("8x16-font.cpi", DosCodePageFontVariant.Font)]
  [TestCase("8x16-fontnt.cpi", DosCodePageFontVariant.FontNt)]
  [TestCase("8x16-drfont.cpi", DosCodePageFontVariant.DrFont)]
  [Category("Unit")]
  public void RealFile_HasTheSheetsMonobitReads_AndIsWrittenAsItWas(string name, DosCodePageFontVariant variant) {
    var data = Real(name);
    var file = DosCodePageFontReader.FromBytes(data);

    Assert.That((file.Variant, DosCodePageFontFile.ImageCount(file)), Is.EqualTo((variant, 2)));
    Assert.That(file.CodePages.Select(static page => (page.Number, page.Device)), Is.EqualTo(new[] { ((ushort)437, "EGA"), ((ushort)850, "EGA") }));
    Assert.That(Hash(DosCodePageFontFile.ToRawImage(file)), Is.EqualTo(_Sheet437));
    Assert.That(Hash(DosCodePageFontFile.ToRawImage(file, 1)), Is.EqualTo(_Sheet850));
    Assert.That(DosCodePageFontFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(128, 256, 1, "Indexed", "None", 2)));
    Assert.That(DosCodePageFontWriter.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void SingleCodePage_IsReadWithoutAHead_AlsoFromGzip([Values] bool isPacked) {
    // Given a file of the Linux console, whose entry keeps the places it had in a larger file.
    var data = Real("8x16.cp");
    using var gzip = new MemoryStream();
    using (var packer = new GZipStream(gzip, CompressionLevel.Fastest, true))
      packer.Write(data);
    var stored = isPacked ? gzip.ToArray() : data;

    var file = DosCodePageFontReader.FromBytes(stored);
    Assert.That((file.Variant, file.IsCompressed, file.CodePages.Single().Number), Is.EqualTo((DosCodePageFontVariant.Single, isPacked, (ushort)437)));
    Assert.That(Hash(DosCodePageFontFile.ToRawImage(file)), Is.EqualTo(_Sheet437));
    Assert.That(file.TrailingData, Has.Length.EqualTo(data.Length - 28 - 6 - 6 - 4096));
    Assert.That(DosCodePageFontFile.MatchesSignature(stored), Is.True);

    var written = DosCodePageFontWriter.ToBytes(file);
    Assert.That((written[0], written[1]), Is.EqualTo(isPacked ? ((byte)0x1F, (byte)0x8B) : ((byte)28, (byte)0)));
    AssertSame(DosCodePageFontReader.FromBytes(written), file);
  }

  [TestCase("8x16-font.cpi", 0)]
  [TestCase("8x16-fontnt.cpi", 6)]
  [TestCase("8x16-drfont.cpi", 6)]
  [Category("Unit")]
  public void PackedFile_IsUnpacked(string name, int filter) {
    var data = Real(name);
    var packed = PackedCodePages.Pack(data, (byte)filter);
    Assert.That(packed, Has.Length.LessThan(data.Length));
    Assert.That(DosCodePageFontFile.MatchesSignature(packed.AsSpan(0, 64)), Is.True);
    AssertSame(DosCodePageFontReader.FromBytes(packed), DosCodePageFontReader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void PackedFileWithCallBytes_HasTheirTargetsRestored() {
    var bitmap = new byte[2048];
    for (var i = 0; i < bitmap.Length; ++i)
      bitmap[i] = (byte)(i % 5 == 0 ? 0xE8 + i % 2 : i * 7);
    var file = new DosCodePageFontFile { CodePages = [new() { Strikes = [new() { Width = 8, Height = 8, CharacterCount = 256, Bitmap = bitmap }] }] };
    Assert.That(DosCodePageFontReader.FromBytes(PackedCodePages.Pack(DosCodePageFontWriter.ToBytes(file), 6)).Strikes.Single().Bitmap, Is.EqualTo(bitmap));
  }

  [Test]
  [Category("Unit")]
  public void PackedFile_IsRefusedWhereItIsDamagedOrPackedInAnotherWay() {
    var data = Real("8x16-font.cpi");
    var packed = PackedCodePages.Pack(data);
    for (var i = PackedCodePages.HeadStart; i < packed.Length; i += i < 80 ? 1 : 41) {
      var damaged = packed[..];
      damaged[i] ^= 0x15;
      Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(damaged), $"byte {i}");
    }

    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(packed[..^1]));
    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(PackedCodePages.Pack(data, method: 2)));
    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(PackedCodePages.Pack(data, filter: 1)));
    var program = PackedCodePages.Pack([.. Enumerable.Range(0, 500).Select(static i => (byte)(i * 3))]);
    Assert.That(DosCodePageFontFile.MatchesSignature(program), Is.False);
    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(program));
  }

  [Test]
  [Category("Unit")]
  public void EveryForm_ReadsWhatIsWritten([Values(DosCodePageFontVariant.Font, DosCodePageFontVariant.FontNt, DosCodePageFontVariant.DrFont)] DosCodePageFontVariant variant, [Values] bool hasText) {
    var file = Two with { Variant = variant, LeadingData = hasText ? "text in front"u8.ToArray() : [], TrailingData = hasText ? Two.TrailingData : [] };
    var read = DosCodePageFontReader.FromBytes(DosCodePageFontWriter.ToBytes(file));
    Assert.That(read.Variant, Is.EqualTo(variant));
    AssertSame(read, file);
    Assert.That(Enumerable.Range(0, 4).Select(i => DosCodePageFontFile.ToRawImage(read, i).Height), Is.EqualTo(new[] { 256, 128, 256, 128 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => DosCodePageFontFile.ToRawImage(read, 4));
  }

  [Test]
  [Category("Unit")]
  public void OtherCountsAndWidths_AreDrawnAsTheyAre() {
    var file = new DosCodePageFontFile { CodePages = [new() { Strikes = [Strike(16, 1, 512), Strike(10, 2, 20, 12)] }] };
    var read = DosCodePageFontReader.FromBytes(DosCodePageFontWriter.ToBytes(file));
    AssertSame(read, file);
    var (many, wide) = (DosCodePageFontFile.ToRawImage(read), DosCodePageFontFile.ToRawImage(read, 1));
    Assert.That((many.Width, many.Height, wide.Width, wide.Height), Is.EqualTo((128, 512, 192, 20)));
  }

  [Test]
  [Category("Unit")]
  public void PlacesInSegments_AreFollowed() {
    // Given a file as an AST Concerto had it: text in front, and each place as a segment and an offset.
    var file = Two with { LeadingData = new byte[40] };
    var data = DosCodePageFontWriter.ToBytes(file);
    var entry = _Entry + 40;
    for (var i = 0; i < 2; ++i) {
      var next = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 2));
      foreach (var field in new[] { entry + 2, entry + 24 }) {
        var place = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(field));
        var segment = Math.Min(9, place / 16);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(field), segment << 16 | place - segment * 16);
      }

      entry = next;
    }

    AssertSame(DosCodePageFontReader.FromBytes(data), file);
  }

  [Test]
  [Category("Unit")]
  public void ShortEntry_HasAPlaceOf16Bits() {
    // Given an entry of 26 bytes with its body right behind it.
    var data = DosCodePageFontWriter.ToBytes(Two with { CodePages = [Page(437, 8)], TrailingData = [] });
    data = [.. data[.._Entry], 26, .. data[(_Entry + 1)..(_Entry + 24)], _Entry + 26, 0, .. data[_Body..]];
    Assert.That(DosCodePageFontReader.FromBytes(data).Strikes.Single().Bitmap, Is.EqualTo(Strike(8, 437 % 5).Bitmap));
  }

  [Test]
  [Category("Unit")]
  public void FewerEntriesThanStated_AreRead_IfTextFollows() {
    // Given the file of DOS 4.00 that states five code pages, has one and then IBM's copyright.
    var data = DosCodePageFontWriter.ToBytes(new() { CodePages = [Page(850, 16)], TrailingData = "IBM DOS Version 4.00"u8.ToArray() });
    data[23] = 5;
    Assert.That(DosCodePageFontReader.FromBytes(data).CodePages.Single().Number, Is.EqualTo(850));

    // When binary data stand there instead, then it is damaged.
    data[^19] = 0;
    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void PrinterEntries_AreKept_ButNotDrawn() {
    byte[] printer = [2, 0, 3, 0, 2, 27, 91];
    var file = Two with { CodePages = [new() { Number = 437, Device = "4201", PrinterData = printer }, Page(850, 8)] };
    var data = DosCodePageFontWriter.ToBytes(file);
    var read = DosCodePageFontReader.FromBytes(data);
    Assert.That(read.CodePages[0].PrinterData, Is.EqualTo(printer));
    Assert.That(DosCodePageFontFile.ImageCount(read), Is.EqualTo(1));
    Assert.That(DosCodePageFontWriter.ToBytes(read), Is.EqualTo(data));

    // Early files of DR DOS say that the printer is a screen.
    data[_Entry + 6] = 1;
    Assert.That(DosCodePageFontReader.FromBytes(data).CodePages[0].PrinterData, Is.EqualTo(printer));

    // A file with nothing else has no picture.
    data = DosCodePageFontWriter.ToBytes(file);
    data[23] = 1;
    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(data));
  }

  [TestCase("8x16-font.cpi")]
  [TestCase("8x16-fontnt.cpi")]
  [TestCase("8x16-drfont.cpi")]
  [Category("Unit")]
  public void CutOffFile_IsRefused(string name) {
    var data = Real(name);
    for (var length = 0; length < data.Length; length += length < 100 ? 1 : 37) {
      Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(data[..length]), $"{length} bytes");
      Assert.That(DosCodePageFontFile.ReadImageInfo(data.AsSpan(0, length)), Is.Null);
    }

    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(data[..4161]), "the first code page alone");
  }

  [TestCase(1, 'A', "another name")]
  [TestCase(16, 0, "no pointer")]
  [TestCase(18, 2, "an unknown pointer")]
  [TestCase(19, 1, "entries inside the head")]
  [TestCase(_Entry, 0, "an entry without a size")]
  [TestCase(_Entry + 6, 3, "an unknown device")]
  [TestCase(_Entry + 24, 0, "a body in front of its entry")]
  [TestCase(_Body, 2, "a form of DR DOS")]
  [TestCase(_Body + 6, 0, "a font without rows")]
  [TestCase(_Body + 7, 0, "a font without columns")]
  [TestCase(_Body + 6, 255, "a font longer than the file")]
  [Category("Unit")]
  public void BrokenFile_IsRefused(int position, int value, string what) {
    var data = Real("8x16-font.cpi");
    data[position] = (byte)value;
    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(data), what);
  }

  [Test]
  [Category("Unit")]
  public void EntriesThatShareAFont_MayNotMakeMoreOfTheFileThanItHolds() {
    var data = Real("8x16-font.cpi");
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(_Entry + 24), 4161 + 28);
    Assert.That(DosCodePageFontReader.FromBytes(data).Strikes.Select(static strike => Hash(DosCodePageFontFile.ToRawImage(new() { CodePages = [new() { Strikes = [strike] }] }))), Is.All.EqualTo(_Sheet850));

    // A chain of entries of 28 bytes that all take the same font would fill memory.
    var entries = new byte[1000 * 28];
    var body = _Entry + entries.Length;
    for (var i = 0; i < 1000; ++i) {
      data.AsSpan(_Entry, 28).CopyTo(entries.AsSpan(i * 28));
      BinaryPrimitives.WriteInt32LittleEndian(entries.AsSpan(i * 28 + 2), _Entry + (i + 1) * 28);
      BinaryPrimitives.WriteInt32LittleEndian(entries.AsSpan(i * 28 + 24), body);
    }

    byte[] many = [.. data[..23], 0xE8, 3, .. entries, .. data[_Body..]];
    Assert.Throws<InvalidDataException>(() => DosCodePageFontReader.FromBytes(many));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain([Values(1, 8, 14, 16, 19, 255)] int height) {
    var picture = UnifontHexTests.Picture(128, 16 * height, (x, y) => ((y * 128 + x) * 7919 + y * 31) % 5 < 2);
    var file = DosCodePageFontReader.FromBytes(DosCodePageFontWriter.ToBytes(DosCodePageFontFile.FromRawImage(picture)));
    var sheet = DosCodePageFontFile.ToRawImage(file);
    Assert.That((file.CodePages.Single().Number, file.Strikes.Single().Height, sheet.Width, sheet.Height), Is.EqualTo(((ushort)437, (byte)height, 128, 16 * height)));
    Assert.That(UnifontHexTests.Lit(sheet), Is.EqualTo(UnifontHexTests.Lit(picture)));
  }

  [TestCase(1, 1)]
  [TestCase(64, 128)]
  [TestCase(128, 100)]
  [TestCase(128, 4096)]
  [TestCase(300, 200)]
  [Category("Unit")]
  public void FromRawImage_ScalesOtherPicturesToCharactersOf8x16(int width, int height) {
    var file = DosCodePageFontFile.FromRawImage(UnifontHexTests.Picture(width, height, (x, _) => x >= width / 2));
    var sheet = DosCodePageFontFile.ToRawImage(DosCodePageFontReader.FromBytes(DosCodePageFontWriter.ToBytes(file)));
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((128, 256)));
    Assert.That(UnifontHexTests.Lit(sheet), Is.EqualTo(UnifontHexTests.Lit(UnifontHexTests.Picture(128, 256, (x, _) => width == 1 || x >= 64))));
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatCannotHold() {
    var page = Page(437, 16);
    foreach (var broken in new DosCodePageFontFile[] {
      new(),
      new() { CodePages = [new()] },
      new() { Variant = (DosCodePageFontVariant)9, CodePages = [page] },
      new() { Variant = DosCodePageFontVariant.Single, CodePages = [page, page] },
      new() { Variant = DosCodePageFontVariant.Single, CodePages = [page], LeadingData = [1] },
      new() { Variant = DosCodePageFontVariant.DrFont, CodePages = [page, Page(850, 8)] },
      new() { Variant = DosCodePageFontVariant.DrFont, CodePages = [page, new() { PrinterData = [1, 0, 0, 0] }] },
      new() { Variant = DosCodePageFontVariant.DrFont, CodePages = [new() { Strikes = [Strike(8, 0, 512)] }] },
      new() { Variant = DosCodePageFontVariant.DrFont, CodePages = [new() { Strikes = [Strike(8, 0, 256, 9)] }] },
      new() { CodePages = [page, new() { PrinterData = [1] }] },
      new() { CodePages = [page with { PrinterData = [1, 0, 0, 0] }, page] },
      new() { CodePages = [page with { Device = "much too long" }] },
      new() { CodePages = [page with { Device = "Ж" }] },
      new() { CodePages = [page with { Strikes = [page.Strikes[0] with { Height = 15 }] }] },
      new() { CodePages = [page with { Strikes = [new()] }] },
      new() { CodePages = [Page(437, 255, 16)] },
    })
      Assert.Throws<ArgumentException>(() => DosCodePageFontWriter.ToBytes(broken));
  }

  /// <summary>Deark takes a file apart into fonts of the Linux console, which hold the same glyphs.</summary>
  [Test]
  [Category("Conformance")]
  public void WrittenFile_HoldsTheSameGlyphsForDeark([Values(DosCodePageFontVariant.Font, DosCodePageFontVariant.FontNt, DosCodePageFontVariant.DrFont)] DosCodePageFontVariant variant) {
    var file = Two with { Variant = variant };
    var folder = Directory.CreateTempSubdirectory("font");
    try {
      var input = Path.Combine(folder.FullName, "font");
      File.WriteAllBytes(input, DosCodePageFontWriter.ToBytes(file));
      using var process = ExternalTool.StartOrIgnore("deark", $"-q -m cpi -od \"{folder.FullName}\" \"{input}\"");
      var errors = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, errors);
      var glyphs = folder.GetFiles("*.psf").OrderBy(static font => font.Name, StringComparer.Ordinal).Select(static font => PcScreenFont.PcScreenFontReader.FromFile(font).GlyphData);
      Assert.That(glyphs, Is.EqualTo(file.Strikes.Select(static strike => strike.Bitmap)), errors);
    } finally {
      folder.Delete(true);
    }
  }
}
