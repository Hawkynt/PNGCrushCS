using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.FontCollection;
using FileFormat.FontCollection.Tests;
using FileFormat.TrueType;

namespace FileFormat.Woff2.Tests;

/// <summary>
/// WOFF2 files made by Google's woff2 and by fontTools, held to what Google's decoder makes of them, see
/// Fixtures/FontCollection/PROVENANCE.txt.
/// </summary>
[TestFixture]
public sealed class Woff2Tests {

  private static Woff2File _Read(string name) => Woff2Reader.FromBytes(FontFixtures.Bytes(name));

  [TestCase("outlines.woff2")]
  [TestCase("outlines-hmtx.woff2", Description = "with the side bearings left out")]
  [TestCase("cff.woff2", Description = "with charstrings, which are not taken apart")]
  [TestCase("shared.woff2", Description = "a collection")]
  [TestCase("TestWOFF2.woff2")]
  [Category("Unit")]
  public void FromBytes_EveryTableIsTheOneGoogleUnpacks(string name)
    => Assert.That(FontFixtures.Rows(_Read(name).Fonts), Is.EqualTo(FontFixtures.Expected(name)));

  [Test]
  [Category("Unit")]
  public void FromBytes_ReadsMetadataPrivateDataAndVersion() {
    var file = _Read("outlines-hmtx.woff2");
    Assert.That((file.MajorVersion, file.MinorVersion, file.CollectionVersion), Is.EqualTo((3, 7, 0)));
    Assert.That(Encoding.UTF8.GetString(file.Metadata.Span), Does.StartWith("<?xml").And.Contains("Prüffont für WOFF"));
    Assert.That(file.PrivateData.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7 }));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void ToRawImage_EachFontOfACollectionIsASheetOfItsOwn(int index) {
    var file = _Read("shared.woff2");
    Assert.That((Woff2File.ImageCount(file), file.CollectionVersion), Is.EqualTo((3, 1)));
    FontFixtures.AssertDrawnAs(Woff2File.ToRawImage(file, index), $"shared.{index}.sheet.png");
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_IsTheSheetOfTheFontBeforeItWasPacked()
    => Assert.That(
      Woff2File.ToRawImage(_Read("outlines.woff2")).PixelData,
      Is.EqualTo(TrueTypeFile.ToRawImage(TrueTypeReader.FromBytes(FontFixtures.Bytes("outlines.ttf"))).PixelData)
    );

  [TestCase("outlines.woff2")]
  [TestCase("outlines-hmtx.woff2")]
  [TestCase("cff.woff2")]
  [TestCase("shared.woff2")]
  [TestCase("TestWOFF2.woff2")]
  [Category("Unit")]
  public void ToBytes_KeepsEverythingOfAFileThatWasRead(string name) {
    var file = _Read(name);
    var again = Woff2Reader.FromBytes(Woff2Writer.ToBytes(file));
    var expected = FontFixtures.Expected(name);
    if (name.StartsWith("Test", StringComparison.Ordinal))
      // This one has a head table that does not say the font was converted, as the recommendation asks for.
      Assert.That(FontFixtures.Rows(again.Fonts).Where(static r => !r.Contains("\thead\t")), Is.EqualTo(expected.Where(static r => !r.Contains("\thead\t"))));
    else
      Assert.That(FontFixtures.Rows(again.Fonts), Is.EqualTo(expected));

    Assert.That(again.CollectionVersion, Is.EqualTo(file.CollectionVersion));
    Assert.That(again.Metadata.ToArray(), Is.EqualTo(file.Metadata.ToArray()));
    Assert.That(again.PrivateData.ToArray(), Is.EqualTo(file.PrivateData.ToArray()));
    Assert.That((again.MajorVersion, again.MinorVersion), Is.EqualTo((file.MajorVersion, file.MinorVersion)));
  }

  [TestCase("outlines.ttf", "outlines.woff2")]
  [TestCase("shared.ttc", "shared.woff2")]
  [Category("Unit")]
  public void ToBytes_AFontComesOutAsItDoesOfGooglesFile(string font, string google) {
    var source = FontFixtures.Bytes(font);
    var file = font.EndsWith(".ttc", StringComparison.Ordinal)
      ? new Woff2File { Fonts = FontCollectionReader.FromBytes(source).Fonts, CollectionVersion = 1 }
      : new Woff2File { Fonts = [SfntFont.FromBytes(source)] };
    var written = Woff2Writer.ToBytes(file);

    Assert.That(FontFixtures.Rows(Woff2Reader.FromBytes(written).Fonts), Is.EqualTo(FontFixtures.Expected(google)));
    Assert.That(written.Length, Is.LessThan(FontFixtures.Bytes(google).Length * 1.01), "Google's encoder tells Brotli that this is a font, which cannot be done here");
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_DropsTheSignatureAndNotesTheConversion() {
    var font = SfntFont.FromBytes(FontFixtures.Bytes("outlines.ttf"));
    font = font with { Tables = [.. font.Tables, new("DSIG", new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 })] };
    var again = Woff2Reader.FromBytes(Woff2Writer.ToBytes(new() { Fonts = [font] })).Fonts[0];
    Assert.That(again.Find("DSIG"), Is.Null);
    Assert.That(again.Find("head")!.Value.Span[16] & 0x08, Is.EqualTo(0x08));
  }

  /// <summary>A line of two points, which takes 17 bytes.</summary>
  private static readonly byte[] _Line = [0, 1, 0, 0, 0, 0, 0, 10, 0, 0, 0, 1, 0, 0, 0x31, 0x33, 10];

  /// <summary>A font of many times the same glyph, at even places as short offsets have it.</summary>
  private static SfntFont _Repeated(int count, byte[] glyph) {
    var stride = (glyph.Length + 1) & ~1;
    var glyf = new byte[count * stride];
    var loca = new byte[(count + 1) * 2];
    for (var i = 0; i <= count; ++i) {
      BinaryPrimitives.WriteUInt16BigEndian(loca.AsSpan(i * 2), checked((ushort)(i * stride / 2)));
      if (i < count)
        glyph.CopyTo(glyf, i * stride);
    }

    var font = SfntFont.FromBytes(FontFixtures.Bytes("outlines.ttf"));
    return font with {
      Tables = [.. font.Tables.Select(table => {
        var data = table.Data.ToArray();
        switch (table.Tag) {
          case "glyf": data = glyf; break;
          case "loca": data = loca; break;
          case "hmtx": data = new byte[4 + (count - 1) * 2]; break;
          case "maxp": BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), (ushort)count); break;
          case "hhea": BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(34), 1); break;
          case "head": data[51] = 0; break;
        }

        return new SfntTable(table.Tag, data);
      })],
    };
  }

  private static SfntFont _Again(SfntFont font) => Woff2Reader.FromBytes(Woff2Writer.ToBytes(new() { Fonts = [font] })).Fonts[0];

  [Test]
  [Category("Unit")]
  public void ToBytes_TakesLongOffsetsWhereThePaddingOutgrowsShortOnes() {
    // Given glyphs that short offsets just reach at 18 bytes each, and not at the 20 they are padded to.
    const int count = 7000;
    var font = _Repeated(count, _Line);
    Assert.That(font.Find("glyf")!.Value.Length, Is.EqualTo(count * 18).And.LessThan(ushort.MaxValue * 2));

    var again = _Again(font);
    Assert.That(again.Find("head")!.Value.Span[51], Is.EqualTo(1));
    Assert.That(again.Find("glyf")!.Value.Length, Is.EqualTo(count * 20));
    Assert.That(again.Find("loca")!.Value.Length, Is.EqualTo((count + 1) * 4));
    Assert.That(again.Find("hmtx")!.Value.ToArray(), Is.EqualTo(font.Find("hmtx")!.Value.ToArray()));
    Assert.That(TrueTypeReader.FromBytes(again.ToBytes()).Glyphs[count - 1].Contours[0], Is.EqualTo(new TrueTypePoint[] { new(0, 0, true), new(10, 0, true) }));
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_StoresOutlinesThatDoNotFollowTheRulesAsTheyAre() {
    // An empty glyph with a bounding box, which the packed form has no place for.
    var font = _Repeated(3, [0, 0, 0, 0, 0, 0, 0, 10, 0, 20]);
    var again = _Again(font);
    foreach (var tag in new[] { "glyf", "loca", "hmtx" })
      Assert.That(again.Find(tag)!.Value.ToArray(), Is.EqualTo(font.Find(tag)!.Value.ToArray()), tag);
  }

  [TestCase(4, 0x74746366u, Description = "a collection without its directory")]
  [TestCase(8, 0x7FFFFFFFu, Description = "cut off")]
  [TestCase(12, 0u, Description = "no tables")]
  [TestCase(20, 0x7FFFFFFFu, Description = "font data past the end")]
  [TestCase(20, 16u, Description = "font data cut short")]
  [TestCase(40, 0x7FFFFFFFu, Description = "private data past the end")]
  [Category("Unit")]
  public void FromBytes_RefusesWhatDoesNotHoldTogether(int offset, uint value) {
    var file = FontFixtures.Bytes("outlines.woff2");
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(offset), value);
    Assert.Throws<InvalidDataException>(() => Woff2Reader.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_RefusesAFileThatClaimsToUnpackToFarMoreThanItIs() {
    // Given a directory of one table that says it is one gigabyte.
    var directory = new List<byte> { 0 };
    directory.Base128(1 << 30);
    byte[] file = [.. FontFixtures.Bytes("outlines.woff2").AsSpan(0, 48), .. directory];
    BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8), file.Length);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(12), 1);

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => Woff2Reader.FromBytes(file));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1_000_000));
  }

  [TestCase("outlines-hmtx.woff2")]
  [TestCase("shared.woff2")]
  [Category("Unit")]
  public void FromBytes_DamagedFilesAreReadOrRefused(string name)
    => FontFixtures.AssertDamageIsRefusedOrRead(FontFixtures.Bytes(name), static data => {
      var file = Woff2Reader.FromBytes(data);
      for (var i = 0; i < file.Fonts.Count; ++i)
        _ = Woff2File.ToRawImage(file, i);
    });

  [Test]
  [Category("Unit")]
  public void Unpack_DamagedOutlinesAreReadOrRefused() {
    // The compression hides the outlines from the test above, so here they are damaged after it.
    var font = SfntFont.FromBytes(FontFixtures.Bytes("outlines.ttf"));
    var count = font.GlyphCount;
    var longOffsets = font.Find("head")!.Value.Span[51] != 0;
    var packed = Woff2GlyfPacker.Pack(font.Find("glyf")!.Value.Span, font.Find("loca")!.Value.Span, count, longOffsets, longOffsets);
    FontFixtures.AssertDamageIsRefusedOrRead(packed, data => _ = Woff2GlyfUnpacker.Unpack(data, (uint)(count + 1) * (longOffsets ? 4u : 2u)));
  }

  [Test]
  [Category("Unit")]
  public void Numbers_EveryLengthOfThemIsReadAsItWasWritten() {
    uint[] long128 = [0, 1, 63, 127, 128, 16383, 16384, (1 << 21) - 1, 1 << 21, (1 << 28) - 1, 1 << 28, uint.MaxValue];
    var bytes = new List<byte>();
    foreach (var value in long128)
      bytes.Base128(value);
    for (var value = 0; value <= ushort.MaxValue; ++value)
      bytes.Short255(value);

    var cursor = new Woff2Cursor(bytes.ToArray());
    foreach (var value in long128)
      Assert.That(cursor.Base128(), Is.EqualTo(value));
    for (var value = 0; value <= ushort.MaxValue; ++value)
      if (cursor.Short255() is var read && read != value)
        Assert.Fail($"{value} came back as {read}");

    Assert.That(cursor.Rest.IsEmpty);
  }

  [TestCase(new byte[] { 0x80, 0x01 }, Description = "leading zeros")]
  [TestCase(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x7F }, Description = "more than 32 bits")]
  [TestCase(new byte[] { 0x81, 0x80, 0x80, 0x80, 0x80, 0x00 }, Description = "more than five bytes")]
  [Category("Unit")]
  public void Numbers_RefusesWhatTheFormatRulesOut(byte[] bytes)
    => Assert.Throws<InvalidDataException>(() => new Woff2Cursor(bytes).Base128());

  [Test]
  [Category("Unit")]
  public void Hmtx_LeavesOutOnlyRunsThatFollowFromTheOutlines() {
    short[] edges = [5, 0, -3, 7];
    static byte[] Table(params int[] values) {
      var result = new List<byte>();
      foreach (var value in values)
        result.U16(value);
      return [.. result];
    }

    // Two glyphs with an advance of their own, then two bearings alone.
    var both = Table(600, 5, 500, 0, -3, 7);
    var first = Table(600, 5, 500, 0, -3, 8);
    var second = Table(600, 4, 500, 0, -3, 7);
    foreach (var (table, flags) in new[] { (both, 3), (first, 1), (second, 2) }) {
      var packed = Woff2Hmtx.Pack(table, 2, edges)!;
      Assert.That(packed[0], Is.EqualTo(flags));
      Assert.That(Woff2Hmtx.Unpack(packed, 2, edges), Is.EqualTo(table));
    }

    Assert.That(Woff2Hmtx.Pack(Table(600, 4, 500, 0, -3, 8), 2, edges), Is.Null);
    Assert.Throws<InvalidDataException>(() => Woff2Hmtx.Unpack([0, 1, 2], 2, edges));
    Assert.Throws<InvalidDataException>(() => Woff2Hmtx.Unpack([4, 1, 2], 2, edges));
  }

  [TestCase("outlines.woff2")]
  [TestCase("shared.woff2")]
  [Category("Unit")]
  public void ReadImageInfo_SaysWhatADecodeGives(string name) {
    var file = _Read(name);
    var sheet = Woff2File.ToRawImage(file);
    var info = Woff2File.ReadImageInfo(FontFixtures.Bytes(name))!.Value;
    Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((sheet.Width, sheet.Height, RawImage.BitsPerPixel(sheet.Format))));
    Assert.That(info.FrameCount, Is.EqualTo(file.Fonts.Count));
    Assert.That(Woff2File.ReadImageInfo(FontFixtures.Bytes(name).AsSpan(0, 100)), Is.Null);
  }

  [TestCase(1, 1)]
  [TestCase(7, 5)]
  [TestCase(48, 33)]
  [Category("Unit")]
  public void FromRawImage_DrawsTheSameSheetAfterItWasWritten(int width, int height) {
    var picture = FontFixtures.Picture(width, height);
    var written = Woff2Reader.FromBytes(Woff2Writer.ToBytes(Woff2File.FromRawImage(picture)));
    var expected = TrueTypeFile.ToRawImage(TrueTypeFile.FromRawImage(picture));
    Assert.That(Woff2File.ToRawImage(written).PixelData, Is.EqualTo(expected.PixelData));
  }
}
