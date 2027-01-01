using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.BdfFont;
using FileFormat.Core;
using FileFormat.UnifontHex.Tests;

namespace FileFormat.GrubFont.Tests;

[TestFixture]
public sealed class GrubFontTests {

  private static byte[] Real => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "BootFontFixtures", "terminus-12.pf2"));

  /// <summary>Two letters of 3x3 and 9x1 pixels, one below the baseline.</summary>
  private static GrubFontFile Small => new() {
    Name = "Small",
    Glyphs = [
      new() { CodePoint = 65, Box = new(3, 3, 0, 0), AdvanceWidth = 4, Bitmap = [0b010_00000, 0b101_00000, 0b111_00000] },
      new() { CodePoint = 66, Box = new(9, 1, -1, -2), AdvanceWidth = -5, Bitmap = [0b10000000, 0b1_0000000] },
    ],
  };

  /// <summary>Where the index of <see cref="Small"/> starts: behind FILE, NAME, MAXW, MAXH and the head of CHIX.</summary>
  private const int _Index = 12 + 14 + 10 + 10 + 8;

  private const int _Data = _Index + 2 * 9 + 8;

  [Test]
  [Category("Unit")]
  public void RealFont_IsTheSheetMonobitReads_AndIsWrittenAsItWas() {
    var font = GrubFontReader.FromBytes(Real);
    var sheet = GrubFontFile.ToRawImage(font);

    Assert.That((font.Name, font.Family, font.Weight, font.Slant), Is.EqualTo(("Terminus Regular 12", "Terminus", "normal", "normal")));
    Assert.That((font.PointSize, font.Ascent, font.Descent, font.Glyphs.Count), Is.EqualTo((12, 10, 2, 910)));
    Assert.That((font.Cell, sheet.Width, sheet.Height), Is.EqualTo((new BdfFontBox(6, 12, 0, -2), 96, 684)));
    Assert.That(Convert.ToHexString(SHA256.HashData(UnifontHexTests.Lit(sheet))), Is.EqualTo("2516f5e6dae7b839d8956ec1345c5bfea23f5af6266d1a1a7aced81fecb0f409").IgnoreCase);
    Assert.That(GrubFontWriter.ToBytes(font), Is.EqualTo(Real));
    Assert.That(GrubFontFile.ReadImageInfo(Real), Is.EqualTo(new ImageInfo(96, 684, 1, "Indexed", "None")));
  }

  [Test]
  [Category("Unit")]
  public void RowsFollowEachOtherWithoutAGap_AndGlyphsStandWhereTheirOffsetsPutThem() {
    var data = GrubFontWriter.ToBytes(Small);
    Assert.That(data[_Data..], Is.EqualTo(new byte[] {
      0, 3, 0, 3, 0, 0, 0, 0, 0, 4, 0b01010111, 0b10000000,
      0, 9, 0, 1, 0xFF, 0xFF, 0xFF, 0xFE, 0xFF, 0xFB, 0b10000000, 0b10000000,
    }));

    var sheet = GrubFontFile.ToRawImage(GrubFontReader.FromBytes(data));
    var lit = UnifontHexTests.Lit(sheet);
    Assert.That(Enumerable.Range(0, sheet.Height).Select(y => string.Concat(lit.Skip(y * sheet.Width).Take(sheet.Width).Select(v => v == 0 ? '.' : '#'))), Is.EqualTo(new[] {
      "..#...............",
      ".#.#..............",
      ".###..............",
      "..................",
      ".........#.......#",
    }));
  }

  [Test]
  [Category("Unit")]
  public void JoinedFormsAndOtherSections_AreKept_AndCharactersAreSorted() {
    var glyph = Small.Glyphs[0];
    var written = GrubFontWriter.ToBytes(Small with {
      Name = "Schrift ü",
      OtherSections = [new("XTRA", [1, 2, 3])],
      Glyphs = [glyph with { CodePoint = 0x628, Joining = GrubFontJoining.Right }, glyph with { CodePoint = 0x628, Joining = GrubFontJoining.Left }, glyph with { CodePoint = 0x1F600 }, glyph with { CodePoint = 0x628 }],
    });

    var font = GrubFontReader.FromBytes(written);
    Assert.That(font.Glyphs.Select(g => (g.CodePoint, g.Joining)), Is.EqualTo(new[] {
      (0x628, GrubFontJoining.None), (0x1F600, GrubFontJoining.None), (0x628, GrubFontJoining.Left), (0x628, GrubFontJoining.Right),
    }));
    Assert.That((font.Name, font.Family, font.PointSize), Is.EqualTo(("Schrift ü", (string?)null, (int?)null)));
    Assert.That(font.OtherSections.Single().Name, Is.EqualTo("XTRA"));
    Assert.That(GrubFontWriter.ToBytes(font), Is.EqualTo(written));
  }

  [Test]
  [Category("Unit")]
  public void CutOffFont_IsRefused([Values] bool isReal) {
    var data = isReal ? Real : GrubFontWriter.ToBytes(Small);
    for (var length = 0; length < data.Length; length += isReal ? 97 : 1) {
      Assert.Throws<InvalidDataException>(() => GrubFontReader.FromBytes(data[..length]), $"{length} bytes");
      Assert.That(GrubFontFile.ReadImageInfo(data.AsSpan(0, length)), Is.Null);
    }
  }

  [TestCase(_Index + 1, 0x11, "a character beyond Unicode")]
  [TestCase(_Index + 4, 1, "a compressed glyph")]
  [TestCase(_Index + 5, 0xFF, "a glyph behind the end")]
  [TestCase(_Index + 8, 0, "a glyph in front of DATA")]
  [TestCase(_Data, 0xFF, "a glyph longer than the file")]
  [TestCase(_Index - 5, 0, "an index without its end")]
  [TestCase(_Index - 1, 0, "an empty index")]
  [TestCase(8, 0x51, "another sign at the start")]
  [Category("Unit")]
  public void BrokenFont_IsRefused(int position, int value, string what) {
    var data = GrubFontWriter.ToBytes(Small);
    data[position] = (byte)value;
    Assert.Throws<InvalidDataException>(() => GrubFontReader.FromBytes(data), what);
  }

  [Test]
  [Category("Unit")]
  public void CharactersThatShareAGlyph_MayNotMakeMoreOfTheFileThanItHolds() {
    var data = GrubFontWriter.ToBytes(Small);
    data[_Index + 9 + 8] = _Data; // the second character takes the first glyph as well
    Assert.That(GrubFontReader.FromBytes(data).Glyphs[1].Bitmap, Is.EqualTo(Small.Glyphs[0].Bitmap));
    Assert.Throws<InvalidDataException>(() => GrubFontReader.FromBytes(data[..(_Data + 12)]));
  }

  [Test]
  [Category("Unit")]
  public void SheetOutOfProportion_IsRefused() {
    var dot = new GrubFontGlyph { Box = new(1, 1, short.MinValue, short.MinValue), Bitmap = [0x80] };
    var data = GrubFontWriter.ToBytes(new() { Glyphs = [dot, dot with { CodePoint = 1, Box = new(1, 1, short.MaxValue, short.MaxValue) }] });
    Assert.Throws<InvalidDataException>(() => GrubFontReader.FromBytes(data));
  }

  [TestCase(1, 1)]
  [TestCase(7, 5)]
  [TestCase(17, 300)]
  [TestCase(128, 256)]
  [TestCase(208, 96)]
  [TestCase(3, 1000)]
  [Category("Unit")]
  public void FromRawImage_TheSheetIsThePictureAgain(int width, int height) {
    Func<int, int, bool>[] patterns = [
      (x, y) => ((y * width + x) * 7919 + y * 31) % 5 < 2,
      (x, y) => x == width / 2 && y == height / 2,
      (_, _) => false,
    ];
    foreach (var picture in patterns.Select(pattern => UnifontHexTests.Picture(width, height, pattern))) {
      var sheet = GrubFontFile.ToRawImage(GrubFontReader.FromBytes(GrubFontWriter.ToBytes(GrubFontFile.FromRawImage(picture))));
      Assert.That((sheet.Width, sheet.Height), Is.EqualTo((width, height)));
      Assert.That(UnifontHexTests.Lit(sheet), Is.EqualTo(UnifontHexTests.Lit(picture)));
    }
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_RefusesWhatTheFormatCannotHold() {
    var glyph = Small.Glyphs[0];
    foreach (var broken in new GrubFontFile[] {
      new(),
      new() { Glyphs = [glyph, glyph] },
      new() { Glyphs = [glyph with { CodePoint = -1 }] },
      new() { Glyphs = [glyph with { CodePoint = 0x110000 }] },
      new() { Glyphs = [glyph with { Joining = (GrubFontJoining)4 }] },
      new() { Glyphs = [glyph with { Bitmap = [1, 2] }] },
      new() { Glyphs = [glyph with { Box = new(65536, 0, 0, 0) }] },
      new() { Glyphs = [glyph with { Box = new(3, 3, 32768, 0) }] },
      new() { Glyphs = [glyph with { AdvanceWidth = 32768 }] },
      Small with { Name = "a\0b" },
      Small with { PointSize = 65536 },
      Small with { OtherSections = [new("DATA", [])] },
      Small with { OtherSections = [new("TOOLONG", [])] },
    })
      Assert.Throws<ArgumentException>(() => GrubFontWriter.ToBytes(broken));

    Assert.Throws<ArgumentException>(() => GrubFontFile.FromRawImage(UnifontHexTests.Picture(32769, 1, (_, _) => true)));
  }

  /// <summary>Deark takes the fonts written here; its chart is ordered by code point, so only that it reads them is checked.</summary>
  [TestCase(128, 256)]
  [TestCase(17, 300)]
  [Category("Conformance")]
  public void WrittenFont_IsReadByDeark(int width, int height)
    => UnifontHexTests.AssertDearkReads("pff2", GrubFontWriter.ToBytes(GrubFontFile.FromRawImage(UnifontHexTests.Picture(width, height, (x, y) => (x * y + x) % 3 == 0))));
}
