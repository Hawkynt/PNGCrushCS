using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.AmigaFont.Tests;

[TestFixture]
public sealed class AmigaFontTests {

  /// <summary>What monobit reads from the fixtures, drawn as sheets with a byte for each pixel.</summary>
  private const string _Sheet13 = "c681e3c462a46048e23ab1b5595591755b8d02b0dbd2528ee131b698d71281d3";
  private const string _Sheet14 = "6ef6c8e9c8bbf61daf2aff76f1f233b87b88b4a639e3010b228780c9a92823e1";
  private const string _ColourSheet = "1dc424f342906cd1ad8f06e55c2d56df69e102405a7f1c315c99882f4fd5762b";

  /// <summary>Where the structures start in a size file.</summary>
  private const int _Hunk = 32;

  private const int _Font = _Hunk + 78;

  private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "AmigaFontFixtures", name);

  private static byte[] Real(string name) => File.ReadAllBytes(Fixture(name));

  private static byte[] Indices(RawImage image)
    => image.Format == PixelFormat.Indexed8
      ? image.PixelData
      : [.. Enumerable.Range(0, image.Width * image.Height).Select(i => (byte)(image.PixelData[i >> 3] >> (7 - (i & 7)) & 1))];

  private static string Hash(RawImage sheet) => Convert.ToHexString(SHA256.HashData(Indices(sheet))).ToLowerInvariant();

  private static AmigaFontSize Read(byte[] data) => AmigaFontReader.FromBytes(data).Sizes.Single();

  private static byte[] Write(AmigaFontSize size) => AmigaFontWriter.ToBytes(new() { IsSizeFile = true, Sizes = [size] });

  /// <summary>Three characters from A and the glyph for missing ones, 3, 5, 0 and 2 pixels wide.</summary>
  private static AmigaFontSize Small => new() {
    Name = "Small",
    Revision = 3,
    Height = 2,
    Styles = AmigaFontStyles.Italic,
    Traits = AmigaFontTraits.Proportional | AmigaFontTraits.Designed,
    NominalWidth = 4,
    Baseline = 1,
    BoldSmear = 1,
    FirstCharacter = (byte)'A',
    LastCharacter = (byte)'C',
    BytesPerRow = 2,
    Planes = [[0b10111111, 0b11000000, 0b01010001, 0b01000000]],
    Places = [new(0, 3), new(3, 5), new(8, 0), new(8, 2)],
    Spacing = [4, 6, 3, 3],
    Kerning = [0, -1, 0, 1],
  };

  private static AmigaFontSize Coloured => Small with {
    Styles = AmigaFontStyles.Color,
    Planes = [Small.Planes[0], [0, 255, 255, 0], [255, 0, 255, 0]],
    Colors = new() { HighestColor = 7, ColorTable = [0x000, 0xF00, 0x0F0, 0x00F, 0x888, 0x123, 0xFFF, 0xABC] },
  };

  private static void AssertSame(AmigaFontSize actual, AmigaFontSize expected) {
    static AmigaFontSize Plain(AmigaFontSize size) => size with { Tags = [], Planes = [], Places = [], Spacing = null, Kerning = null, Colors = null };
    Assert.That(Plain(actual), Is.EqualTo(Plain(expected)).UsingPropertiesComparer());
    Assert.That(actual.Tags, Is.EqualTo(expected.Tags));
    Assert.That(actual.Planes, Is.EqualTo(expected.Planes));
    Assert.That(actual.Places, Is.EqualTo(expected.Places));
    Assert.That(actual.Spacing, Is.EqualTo(expected.Spacing));
    Assert.That(actual.Kerning, Is.EqualTo(expected.Kerning));
    Assert.That(actual.Colors?.ColorTable, Is.EqualTo(expected.Colors?.ColorTable));
    Assert.That(actual.Colors is { } a ? (a.Kinds, a.ForegroundColor, a.LowestColor, a.HighestColor, a.PlanePick, a.PlaneOnOff) : default,
      Is.EqualTo(expected.Colors is { } b ? (b.Kinds, b.ForegroundColor, b.LowestColor, b.HighestColor, b.PlanePick, b.PlaneOnOff) : default));
  }

  private static void InFolder(Action<DirectoryInfo> check) {
    var folder = Directory.CreateTempSubdirectory("font");
    try {
      check(folder);
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void RealFont_HasTheSheetsMonobitReads() {
    // Given a font of seven sizes, of which two are beside the contents file.
    var font = AmigaFontReader.FromFile(new(Fixture("Jubilee.font")));

    Assert.That((font.IsSizeFile, AmigaFontFile.ImageCount(font)), Is.EqualTo((false, 2)));
    Assert.That(font.Sizes.Select(static size => size.Height), Is.EqualTo(new[] { 14, 13 }));
    Assert.That(font.SkippedFiles, Has.Count.EqualTo(5));
    var (first, second) = (AmigaFontFile.ToRawImage(font), AmigaFontFile.ToRawImage(font, 1));
    Assert.That((first.Width, first.Height, second.Width, second.Height), Is.EqualTo((224, 210, 208, 195)));
    Assert.That((Hash(first), Hash(second)), Is.EqualTo((_Sheet14, _Sheet13)));
    Assert.Throws<ArgumentOutOfRangeException>(() => AmigaFontFile.ToRawImage(font, 2));
  }

  [Test]
  [Category("Unit")]
  public void SizeFile_IsReadAlone() {
    var data = Real("Jubilee/13");
    var font = AmigaFontReader.FromBytes(data);
    Assert.That((font.IsSizeFile, font.Sizes.Single().FirstCharacter, font.Sizes.Single().LastCharacter), Is.EqualTo((true, (byte)32, (byte)255)));
    Assert.That(Hash(AmigaFontFile.ToRawImage(font)), Is.EqualTo(_Sheet13));
    Assert.That(AmigaFontFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(208, 195, 1, "Indexed", "None")));
    AssertSame(Read(AmigaFontWriter.ToBytes(font)), font.Sizes.Single());
  }

  [Test]
  [Category("Unit")]
  public void ColourFontOfMonobit_HasItsSheetAndColours() {
    var data = Real("Jubilee-colour");
    var font = AmigaFontReader.FromBytes(data);
    var sheet = AmigaFontFile.ToRawImage(font);
    Assert.That((sheet.Width, sheet.Height, Hash(sheet)), Is.EqualTo((160, 26, _ColourSheet)));
    Assert.That(sheet.Palette, Is.EqualTo(new byte[] { 0, 0, 0, 255, 0, 0, 0, 255, 0, 255, 255, 0, 0x88, 0x88, 0x88, 255, 0, 255, 0, 255, 255, 255, 255, 255 }));
    Assert.That(AmigaFontFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(160, 26, 8, "Indexed", "None")));
    AssertSame(Read(AmigaFontWriter.ToBytes(font)), font.Sizes.Single());
  }

  [Test]
  [Category("Unit")]
  public void Glyphs_StandInTheirCellsAsTheirKerningSays() {
    // Cells reach from one pixel in front of the pen to three behind it.
    var sheet = AmigaFontFile.ToRawImage(AmigaFontReader.FromBytes(Write(Small)));
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((20, 2)));
    Assert.That(string.Concat(Indices(sheet)), Is.EqualTo("01010" + "11111" + "00000" + "00110" + "00100" + "10001" + "00000" + "00010"));
  }

  [Test]
  [Category("Unit")]
  public void EverySize_ReadsAsItWasWritten([Values] bool isColoured, [Values] bool hasTables, [Values] bool hasDefault) {
    var size = isColoured ? Coloured : Small;
    if (!hasTables)
      size = size with { Spacing = null, Kerning = null };
    if (!hasDefault)
      size = size with { Places = [.. size.Places.Take(3)], Spacing = size.Spacing?.Take(3).ToArray(), Kerning = size.Kerning?.Take(3).ToArray() };

    // Without an entry for missing characters the tables follow each other, or the hunk ends.
    AssertSame(Read(Write(size)), size);
  }

  [Test]
  [Category("Unit")]
  public void WrittenHunk_NamesEveryPointer([Values] bool isColoured) {
    // The system adds the address of the hunk to each pointer that is listed; one left out would crash it.
    var data = Write(isColoured ? Coloured : Small);
    var words = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(28));
    var tail = data.AsSpan(_Hunk + 4 * words).ToArray().Chunk(4).Select(static word => BinaryPrimitives.ReadInt32BigEndian(word)).ToArray();
    int[] pointers = [14, 68, 92, 98, 102, 106];
    if (isColoured)
      pointers = [.. pointers, 118, 122, 126, 130, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(_Hunk + 118)) + 4];

    Assert.That(BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)), Is.EqualTo(words));
    Assert.That(tail, Is.EqualTo((int[])[0x3EC, pointers.Length, 0, .. pointers, 0, 0x3F2]));
    Assert.That(pointers.Select(pointer => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(_Hunk + pointer))), Is.All.InRange(26, 4 * words - 1));
  }

  [Test]
  [Category("Unit")]
  public void MissingEntryOfAnotherTable_IsNotTakenForAGlyph() {
    // Given a font like Dina: no entry for missing characters, filled up with an instruction behind the kerning.
    var size = Small with { Places = [.. Small.Places.Take(3)], Spacing = [4, 6, 3], Kerning = [0, -1, 0] };
    var data = Write(size);
    var words = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(28));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(_Hunk + 4 * words - 2), 0x4E71);
    AssertSame(Read(data), size);
  }

  [Test]
  [Category("Unit")]
  public void KerningThatEndsTooEarly_IsZeroThere() {
    // Given 217 numbers for 218 characters, as in Artdeco: cut one word off a font whose kerning ends with the hunk.
    var size = Small with { Places = [.. Small.Places.Take(3)], Spacing = null, Kerning = [0, -1, 5], LastCharacter = (byte)'C' };
    var data = Write(size);
    var pointer = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(_Hunk + 106));
    var words = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(28));
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(_Hunk + 106), 4 * words - 4);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(_Hunk + 4 * words - 4), 1 << 16 | 0xFFFF);
    Assert.That(pointer, Is.LessThan(4 * words - 4));
    Assert.That(Read(data).Kerning, Is.EqualTo(new short[] { 1, -1, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void GlyphOverTheEdge_IsClearThere() {
    var size = Small with { Places = [new(14, 4), new(0, 3), default] };
    var sheet = AmigaFontFile.ToRawImage(AmigaFontReader.FromBytes(Write(size with { Spacing = null, Kerning = null, Planes = [[0, 3, 0xFF, 0xFF]] })));
    Assert.That(string.Concat(Indices(sheet)), Is.EqualTo("110000000000" + "110011100000"));
  }

  [TestCase(0xFF, 0x00, "0123", TestName = "Planes_InOrder")]
  [TestCase(0x05, 0x02, "2367", TestName = "Planes_PickedAndFilled")]
  [Category("Unit")]
  public void Planes_GoWhereTheFontSends(int pick, int fill, string expected) {
    var size = Coloured with {
      FirstCharacter = 65, LastCharacter = 65, Height = 1, Spacing = null, Kerning = null,
      Places = [new(0, 4), default],
      Planes = [[0b01010000, 0], [0b00110000, 0]],
    };
    size = size with { Colors = size.Colors! with { PlanePick = (byte)pick, PlaneOnOff = (byte)fill } };
    Assert.That(string.Concat(Indices(AmigaFontFile.ToRawImage(AmigaFontReader.FromBytes(Write(size))))), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void ColourFontWithoutColours_IsGrey() {
    var size = Coloured with { Colors = new() { Kinds = AmigaFontColorKinds.Greys, HighestColor = 5 } };
    var read = AmigaFontReader.FromBytes(Write(size));
    Assert.That(AmigaFontFile.ToRawImage(read).Palette!.Where(static (_, i) => i % 3 == 1).Take(7), Is.EqualTo(new byte[] { 0, 51, 102, 153, 204, 255, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void ContentsFile_IsWrittenWithItsSizes([Values] bool isTagged) => InFolder(folder => {
    var large = Coloured with { FileName = "small/16.8C" };
    var file = new AmigaFontFile { Sizes = [Small with { FileName = "small/2", Tags = isTagged ? [new(AmigaFontTag.DeviceDpi, 75 << 16 | 50), new(7, 8)] : [] }, large] };
    var target = new FileInfo(Path.Combine(folder.FullName, "any.font"));
    File.WriteAllBytes(target.FullName, AmigaFontWriter.ToBytes(file));
    AmigaFontWriter.WriteSizes(file, target);

    Assert.That(target.Length, Is.EqualTo(4 + 2 * 260));
    Assert.That(File.ReadAllBytes(target.FullName)[..4], Is.EqualTo(new byte[] { 15, (byte)(isTagged ? 2 : 0), 0, 2 }));
    var read = AmigaFontReader.FromFile(target);
    Assert.That((read.SkippedFiles.Count, read.Sizes.Count), Is.EqualTo((0, 2)));
    AssertSame(read.Sizes[0], file.Sizes[0]);
    AssertSame(read.Sizes[1], large);
  });

  [TestCase("SMALL/2")]
  [TestCase("any/2")]
  [TestCase("2")]
  [Category("Unit")]
  public void SizeFile_IsFoundInOtherCaseAndPlace(string place) => InFolder(folder => {
    var target = new FileInfo(Path.Combine(folder.FullName, "any.font"));
    File.WriteAllBytes(target.FullName, AmigaFontWriter.ToBytes(new() { Sizes = [Small with { FileName = "small/2" }] }));
    var file = new FileInfo(Path.Combine(folder.FullName, place));
    file.Directory!.Create();
    File.WriteAllBytes(file.FullName, Write(Small));
    Assert.That(AmigaFontReader.FromFile(target).Sizes.Single().Name, Is.EqualTo("Small"));
  });

  [Test]
  [Category("Unit")]
  public void ContentsFile_IsReadAsFarAsItsSizesAreThere() => InFolder(folder => {
    // Given a size without any pixels, one that is missing, and a last entry that is cut off behind its path.
    var target = new FileInfo(Path.Combine(folder.FullName, "small.font"));
    var file = new AmigaFontFile { Sizes = [Small with { FileName = "small/1" }, Small with { FileName = "small/9" }, Small with { FileName = "small/2" }] };
    AmigaFontWriter.WriteSizes(file with { Sizes = [file.Sizes[0], file.Sizes[2]] }, target);
    var blank = Write(Small);
    blank.AsSpan(_Font, 2).Clear();
    File.WriteAllBytes(Path.Combine(folder.FullName, "small", "1"), blank);
    var contents = AmigaFontWriter.ToBytes(file);
    File.WriteAllBytes(target.FullName, contents[..^30]);

    var read = AmigaFontReader.FromFile(target);
    Assert.That(read.SkippedFiles, Is.EqualTo(new[] { "small/1", "small/9" }));
    Assert.That(read.Sizes.Single().FileName, Is.EqualTo("small/2"));

    // When an entry ends within its path, then the file is damaged.
    File.WriteAllBytes(target.FullName, contents[..^256]);
    Assert.Throws<InvalidDataException>(() => AmigaFontReader.FromFile(target));

    // When no size is left, then there is no font.
    File.WriteAllBytes(target.FullName, AmigaFontWriter.ToBytes(new() { Sizes = [file.Sizes[1]] }));
    Assert.Throws<FileNotFoundException>(() => AmigaFontReader.FromFile(target));
  });

  [TestCase("../outside")]
  [TestCase("small/../../outside")]
  [TestCase("/outside")]
  [TestCase("DF0:outside")]
  [Category("Unit")]
  public void PathOutOfTheFolder_IsNotFollowed(string path) => InFolder(folder => {
    File.WriteAllBytes(Path.Combine(folder.FullName, "outside"), Write(Small));
    var target = new FileInfo(Path.Combine(folder.CreateSubdirectory("fonts").FullName, "any.font"));
    var contents = AmigaFontWriter.ToBytes(new() { Sizes = [Small with { FileName = "small/2" }] });
    contents.AsSpan(4, 256).Clear();
    System.Text.Encoding.ASCII.GetBytes(path).CopyTo(contents, 4);
    File.WriteAllBytes(target.FullName, contents);
    Assert.Throws<FileNotFoundException>(() => AmigaFontReader.FromFile(target));
    Assert.Throws<ArgumentException>(() => AmigaFontWriter.ToBytes(new() { Sizes = [Small with { FileName = path }] }));
    Assert.Throws<ArgumentException>(() => AmigaFontWriter.WriteSizes(new() { Sizes = [Small with { FileName = path }] }, target));
  });

  [Test]
  [Category("Unit")]
  public void ContentsWithoutAPath_AndOutlineFonts_AreRefused() => InFolder(folder => {
    var contents = Real("Jubilee.font");
    Assert.Throws<InvalidDataException>(() => AmigaFontReader.FromBytes(contents));
    Assert.That(AmigaFontFile.ReadImageInfo(contents), Is.Null);

    var target = new FileInfo(Path.Combine(folder.FullName, "any.font"));
    foreach (var data in new byte[][] { [15, 3, 0, 0], [15, 0, 0], [15, 0, 0, 1], [15, 2, 0, 1, .. "a/1"u8, .. new byte[251], 0, 64, 0, 0, 0, 0] }) {
      File.WriteAllBytes(target.FullName, data);
      File.WriteAllBytes(Path.Combine(folder.FullName, "1"), Write(Small));
      Assert.Throws<InvalidDataException>(() => AmigaFontReader.FromFile(target), Convert.ToHexString(data.AsSpan(0, 3)));
    }
  });

  [Test]
  [Category("Unit")]
  public void Signature_KnowsBothFiles() {
    var (contents, size) = (Real("Jubilee.font"), Real("Jubilee/13"));
    Assert.That(AmigaFontFile.MatchesSignature(contents.AsSpan(0, 64)), Is.True);
    Assert.That(AmigaFontFile.MatchesSignature(size.AsSpan(0, 64)), Is.True);
    Assert.That(AmigaFontFile.MatchesSignature(contents.AsSpan(0, 8)), Is.Null);
    Assert.That(AmigaFontFile.MatchesSignature(size.AsSpan(0, 16)), Is.Null);

    size[_Hunk + 18] = 0;
    foreach (var other in new byte[][] { size, [15, 0, 0, 0, .. "a/1\0"u8], [15, 0, 0, 1, 1, 2, 3], [15, 0, 0, 1, .. "abc\0"u8], [15, 1, 0, 1, .. "a/1\0"u8], [] })
      Assert.That(AmigaFontFile.MatchesSignature(other.AsSpan(0, Math.Min(64, other.Length))), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void CutOffFile_IsRefused([Values("Jubilee/13", "Jubilee-colour")] string name) {
    var data = Real(name);
    var end = _Hunk + 4 * BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(28));
    for (var length = 0; length < end; length += length < 200 ? 1 : 97) {
      Assert.Throws<InvalidDataException>(() => AmigaFontReader.FromBytes(data[..length]), $"{length} bytes");
      Assert.That(AmigaFontFile.ReadImageInfo(data.AsSpan(0, length)), Is.Null);
    }

    Assert.That(AmigaFontReader.FromBytes(data[..end]).Sizes, Has.Count.EqualTo(1), "what follows the hunk is not needed");
  }

  [TestCase(3, 0, "another kind of file")]
  [TestCase(7, 1, "libraries")]
  [TestCase(11, 2, "two hunks")]
  [TestCase(19, 1, "another last hunk")]
  [TestCase(27, 0, "no code")]
  [TestCase(29, 1, "a hunk longer than the file")]
  [TestCase(31, 20, "a hunk shorter than the head")]
  [TestCase(_Hunk + 18, 0, "a program")]
  [TestCase(_Font + 1, 0, "no rows")]
  [TestCase(_Font, 255, "more rows than the bitmap has")]
  [TestCase(_Font + 13, 1, "a last character in front of the first")]
  [TestCase(_Font + 14, 255, "a bitmap outside")]
  [TestCase(_Font + 20, 255, "places outside")]
  [TestCase(_Font + 24, 255, "spacing outside")]
  [TestCase(_Font + 28, 255, "kerning outside")]
  [Category("Unit")]
  public void BrokenFile_IsRefused(int position, int value, string what) {
    var data = Real("Jubilee/13");
    data[position] = (byte)value;
    Assert.Throws<InvalidDataException>(() => AmigaFontReader.FromBytes(data), what);
  }

  [TestCase(112, 0, "no planes")]
  [TestCase(112, 9, "nine planes")]
  [TestCase(118, 255, "colours outside")]
  [TestCase(126, 255, "a plane outside")]
  [Category("Unit")]
  public void BrokenColourFont_IsRefused(int position, int value, string what) {
    var data = Write(Coloured);
    data[_Hunk + position] = (byte)value;
    Assert.Throws<InvalidDataException>(() => AmigaFontReader.FromBytes(data), what);
  }

  [Test]
  [Category("Unit")]
  public void GlyphsFarApart_MayNotFillMemory() {
    // Two glyphs of a small file that stand 65000 pixels apart in cells 16384 rows high.
    var size = Small with {
      FirstCharacter = 0, LastCharacter = 1, Height = 16384, Spacing = null, Kerning = [-32500, 32500],
      Planes = [new byte[2 * 16384]], Places = [new(0, 1), new(0, 1)],
    };
    Assert.Throws<InvalidDataException>(() => AmigaFontReader.FromBytes(Write(size)));
  }

  private static RawImage Picture(int width, int height, Func<int, int, (int R, int G, int B)> colorAt) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      (pixels[3 * i], pixels[3 * i + 1], pixels[3 * i + 2]) = colorAt(i % width, i / width) is var (r, g, b) ? ((byte)r, (byte)g, (byte)b) : default;

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [TestCase(128, 256, 0, 255)]
  [TestCase(128, 56, 32, 95)]
  [TestCase(160, 26, 32, 47)]
  [TestCase(4096, 32, 32, 47)]
  [TestCase(37, 11, 32, 32)]
  [TestCase(1, 1, 32, 32)]
  [TestCase(4095, 3, 32, 32)]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain(int width, int height, int first, int last) {
    foreach (var steps in new[] { 2, 4, 16 }) {
      var picture = Picture(width, height, (x, y) => ((x * 7 + y * 13) % steps * 255 / (steps - 1), steps == 2 ? (x * 7 + y * 13) % 2 * 255 : x % steps * 255 / (steps - 1), steps == 2 ? (x * 7 + y * 13) % 2 * 255 : 0));
      var font = AmigaFontReader.FromBytes(AmigaFontWriter.ToBytes(AmigaFontFile.FromRawImage(picture)));
      var size = font.Sizes.Single();
      var sheet = AmigaFontFile.ToRawImage(font);
      Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
      Assert.That(PixelConverter.Convert(sheet, PixelFormat.Rgb24).PixelData, Is.EqualTo(picture.PixelData), $"{steps} steps");
      Assert.That(size.Colors == null, Is.EqualTo(steps == 2 || width == 1), $"{steps} steps");
      if (width != 4096)
        Assert.That((size.FirstCharacter, size.LastCharacter), Is.EqualTo(((byte)first, (byte)last)));
    }
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_ReducesMoreColoursThanFit() {
    var picture = Picture(64, 64, static (x, y) => (x * 4, y * 4, (x + y) * 2));
    var font = AmigaFontReader.FromBytes(AmigaFontWriter.ToBytes(AmigaFontFile.FromRawImage(picture)));
    var (actual, colors) = (PixelConverter.Convert(AmigaFontFile.ToRawImage(font), PixelFormat.Rgb24).PixelData, font.Sizes.Single().Colors!);
    Assert.That(colors.ColorTable, Has.Count.InRange(64, 256));
    Assert.That(actual.Zip(picture.PixelData, static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(12));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_RefusesWhatHasNoRoom()
    => Assert.Throws<ArgumentException>(() => AmigaFontFile.FromRawImage(new() { Width = 65536, Height = 1, Format = PixelFormat.Gray8, PixelData = new byte[65536] }));

  [TestCase("letters.font", "letters/20")]
  [TestCase("a name that is much longer than an Amiga allows.font", "a name that is much longer than/20")]
  [TestCase("Ж.font", "_/20")]
  [Category("Unit")]
  public void NamedFile_GetsAFolderForItsSize(string name, string path) => InFolder(folder => {
    var target = new FileInfo(Path.Combine(folder.FullName, name));
    var picture = Picture(128, 40, static (x, y) => (x ^ y) % 3 == 0 ? (255, 255, 255) : default);
    FormatIO.WriteToFile<AmigaFontFile>(picture, target);

    Assert.That(File.Exists(Path.Combine([folder.FullName, .. path.Split('/')])), Is.True);
    var font = AmigaFontReader.FromFile(target);
    Assert.That((font.IsSizeFile, font.SkippedFiles.Count), Is.EqualTo((false, 0)));
    Assert.That(PixelConverter.Convert(AmigaFontFile.ToRawImage(font), PixelFormat.Rgb24).PixelData, Is.EqualTo(picture.PixelData));
  });

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatCannotHold() {
    foreach (var broken in new[] {
      Small with { FirstCharacter = 70 },
      Small with { Places = [.. Small.Places, default] },
      Small with { Places = [.. Small.Places.Take(2)] },
      Small with { Spacing = [1] },
      Small with { Kerning = [1] },
      Small with { Name = new('a', 33) },
      Small with { Name = "Ж" },
      Small with { BytesPerRow = 1, Planes = [[1, 2]] },
      Small with { Height = 3 },
      Small with { Planes = [] },
      Small with { Planes = Coloured.Planes },
      Small with { Places = new AmigaFontPlace[4] },
      Coloured with { Planes = [.. Enumerable.Repeat(Small.Planes[0], 9)] },
      Coloured with { Colors = new() { ColorTable = new ushort[257] } },
    })
      Assert.Throws<ArgumentException>(() => Write(broken));

    var named = Small with { FileName = "small/2" };
    foreach (var broken in new AmigaFontFile[] {
      new(),
      new() { IsSizeFile = true },
      new() { IsSizeFile = true, Sizes = [Small, Small] },
      new() { Sizes = [Small] },
      new() { Sizes = [named, named with { FileName = "SMALL/2" }] },
      new() { Sizes = [named with { FileName = new('a', 300) }] },
      new() { Sizes = [named with { Tags = new AmigaFontTag[31] }] },
    })
      Assert.Throws<ArgumentException>(() => AmigaFontWriter.ToBytes(broken));
  }
}
