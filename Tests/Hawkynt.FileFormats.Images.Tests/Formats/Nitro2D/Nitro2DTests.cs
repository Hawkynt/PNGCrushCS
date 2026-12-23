using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Nitro2D.Tests;

/// <summary>The NITRO-System 2D files: NCLR palettes, NCGR characters, NSCR screens and NCER cells.</summary>
/// <remarks>
/// The layouts follow NitroPaint (BSD-2-Clause) and nitrogfx (MIT). The NCGR/NCLR byte layouts were
/// checked against files nitrogfx wrote from PNGs, which this package decodes to the same pixels.
/// </remarks>
[TestFixture]
public sealed class Nitro2DTests {

  private static byte[] _Header(string magic, int sections, int size) {
    var header = new byte[16];
    var stored = magic.Reverse().Select(c => (byte)c).ToArray();
    stored.CopyTo(header, 0);
    header[4] = 0xFF;
    header[5] = 0xFE;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 0x0100);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)size);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)sections);
    return header;
  }

  private static byte[] _File(string magic, params (string Name, byte[] Body)[] sections) {
    var parts = sections.SelectMany(s => {
      var head = new byte[8];
      s.Name.Reverse().Select(c => (byte)c).ToArray().CopyTo(head, 0);
      BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)(s.Body.Length + 8));
      return head.Concat(s.Body);
    }).ToArray();
    return _Header(magic, sections.Length, 16 + parts.Length).Concat(parts).ToArray();
  }

  /// <summary>A PLTT body: 4-bit, the given BGR555 colours.</summary>
  private static byte[] _Pltt(int depthCode, params ushort[] colors) {
    var body = new byte[16 + colors.Length * 2];
    BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)depthCode);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)(colors.Length * 2));
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), 16);
    for (var i = 0; i < colors.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(16 + i * 2), colors[i]);

    return body;
  }

  /// <summary>A CHAR body of 4-bit tiles.</summary>
  private static byte[] _Char(int tilesX, int tilesY, uint mapping, byte[] data, int depthCode = 3, uint characterFormat = 0) {
    var body = new byte[0x18 + data.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)tilesY);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)tilesX);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)depthCode);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), mapping);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), characterFormat);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16), (uint)data.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(20), 0x18);
    data.CopyTo(body, 0x18);
    return body;
  }

  private static byte[] _Rgba(RawImage image, int x, int y) => image.PixelData.AsSpan((y * image.Width + x) * 4, 4).ToArray();

  // ---- colours and container

  [Test]
  [Category("Unit")]
  public void Bgr555_WidensRoundedAndNarrowsBack() {
    Assert.Multiple(() => {
      Assert.That(NitroG2d.ToRgb(0x7FFF), Is.EqualTo(((byte)255, (byte)255, (byte)255)));
      Assert.That(NitroG2d.ToRgb(0x001F), Is.EqualTo(((byte)255, (byte)0, (byte)0)));
      // NitroPaint's table: 3 widens to 25, 1 to 8.
      Assert.That(NitroG2d.ToRgb(3 | 1 << 5), Is.EqualTo(((byte)25, (byte)8, (byte)0)));
      for (var v = 0; v < 32; ++v) {
        var (r, _, _) = NitroG2d.ToRgb((ushort)v);
        Assert.That(NitroG2d.FromRgb(r, 0, 0), Is.EqualTo((ushort)v));
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void Lz10_And_Lz11_Unpack() {
    // LZ10: literals "ab", then a reference of length 4 at distance 2 -> "ababab".
    byte[] lz10 = [0x10, 6, 0, 0, 0b0010_0000, (byte)'a', (byte)'b', 0x10, 0x01];
    // LZ11: the same reference in the short form (nibble = length - 1 = 3).
    byte[] lz11 = [0x11, 6, 0, 0, 0b0010_0000, (byte)'a', (byte)'b', 0x30, 0x01];
    Assert.Multiple(() => {
      Assert.That(Lz.Decompress(lz10, 1 << 20), Is.EqualTo("ababab"u8.ToArray()));
      Assert.That(Lz.Decompress(lz11, 1 << 20), Is.EqualTo("ababab"u8.ToArray()));
      Assert.Throws<InvalidDataException>(() => Lz.Decompress(lz10[..^1], 1 << 20));
      Assert.Throws<InvalidDataException>(() => Lz.Decompress([0x10, 6, 0, 0, 0x80, 0x10, 0x05], 1 << 20));
    });
  }

  [Test]
  [Category("Unit")]
  public void Lz10_Compress_RoundTrips() {
    var data = Enumerable.Range(0, 3000).Select(i => (byte)(i % 37 * (i / 500))).ToArray();
    var packed = Lz.Compress10(data);
    Assert.Multiple(() => {
      Assert.That(packed.Length, Is.LessThan(data.Length));
      Assert.That(Lz.Decompress(packed, 1 << 20), Is.EqualTo(data));
    });
  }

  [TestCase(5, 4)]
  [TestCase(0x11, 0)]
  [TestCase(0x111, 1)]
  [TestCase(0x10110, 1)]
  [Category("Unit")]
  public void Lz11_Compress_UsesAllReferenceForms(int length, int prefix) {
    var data = Enumerable.Range(0, length + 2).Select(i => (byte)(i & 1)).ToArray();
    var packed = Lz.Compress11(data);
    Assert.Multiple(() => {
      Assert.That(packed[4], Is.EqualTo(0x20));
      Assert.That(packed[7] >> 4, Is.EqualTo(prefix));
      Assert.That(Lz.Decompress(packed, NitroG2d.MaxUnpackedSize), Is.EqualTo(data));
    });
  }

  [Test]
  [Category("Unit")]
  public void Lz_HugeClaim_IsRefusedBeforeAllocating() {
    byte[] lz = [0x11, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0x7F, 0x00, 0x41];
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => Lz.Decompress(lz, NitroG2d.MaxUnpackedSize));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  // ---- NCLR

  [Test]
  [Category("Unit")]
  public void Nclr_ReadsColoursAndDepth() {
    var file = NclrReader.FromSpan(_File("NCLR", ("PLTT", _Pltt(3, 0x0000, 0x001F, 0x03E0, 0x7C00))));
    var swatch = NclrFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.BitDepth, Is.EqualTo(4));
      Assert.That(file.Colors, Is.EqualTo(new ushort[] { 0, 0x1F, 0x3E0, 0x7C00 }));
      Assert.That(swatch.Width, Is.EqualTo(16));
      Assert.That(swatch.Height, Is.EqualTo(1));
      Assert.That(_Rgba(swatch, 2, 0), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
      Assert.That(_Rgba(swatch, 3, 0), Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
      Assert.That(_Rgba(swatch, 4, 0)[3], Is.EqualTo(0));
    });
  }

  [Test]
  [Category("Unit")]
  public void Nclr_InvertedSize_UsesTheSectionLength() {
    var pltt = _Pltt(3, 1, 2, 3, 4);
    BinaryPrimitives.WriteUInt32LittleEndian(pltt.AsSpan(8), 0x200 - 8);
    Assert.That(NclrReader.FromSpan(_File("NCLR", ("PLTT", pltt))).Colors, Is.EqualTo(new ushort[] { 1, 2, 3, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void Nclr_Pcmp_PlacesPalettesAtTheirNumbers_AndRoundTrips() {
    var colors = Enumerable.Range(1, 32).Select(i => (ushort)i).ToArray();
    var pcmp = new byte[12];
    BinaryPrimitives.WriteUInt16LittleEndian(pcmp, 2);
    BinaryPrimitives.WriteUInt16LittleEndian(pcmp.AsSpan(2), 0xBEEF);
    BinaryPrimitives.WriteUInt32LittleEndian(pcmp.AsSpan(4), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(pcmp.AsSpan(8), 3);
    BinaryPrimitives.WriteUInt16LittleEndian(pcmp.AsSpan(10), 5);
    var file = NclrReader.FromSpan(_File("NCLR", ("PLTT", _Pltt(3, colors)), ("PCMP", pcmp)));
    var again = NclrReader.FromSpan(NclrWriter.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(file.Colors, Has.Length.EqualTo(256));
      Assert.That(file.Colors[3 * 16], Is.EqualTo(1));
      Assert.That(file.Colors[5 * 16 + 15], Is.EqualTo(32));
      Assert.That(file.PaletteIds, Is.EqualTo(new ushort[] { 3, 5 }));
      Assert.That(again.Colors, Is.EqualTo(file.Colors));
      Assert.That(again.PaletteIds, Is.EqualTo(file.PaletteIds));
    });
  }

  [Test]
  [Category("Unit")]
  public void Nclr_FromRawImage_RoundTripsBgr555Colours() {
    var image = new RawImage { Width = 16, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16 * 2 * 4] };
    for (var i = 0; i < 32; ++i) {
      var (r, g, b) = NitroG2d.ToRgb((ushort)(i * 997 & 0x7FFF));
      (image.PixelData[i * 4], image.PixelData[i * 4 + 1], image.PixelData[i * 4 + 2], image.PixelData[i * 4 + 3]) = (r, g, b, 255);
    }

    var back = NclrFile.ToRawImage(NclrReader.FromSpan(NclrWriter.ToBytes(NclrFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
  }

  // ---- NCGR

  [Test]
  [Category("Unit")]
  public void Ncgr_4Bit_UnpacksLowNibbleFirst_In2DLayout() {
    var data = new byte[64];
    data[0] = 0x21;        // tile 0: pixel (0,0)=1, (1,0)=2
    data[32 + 4] = 0x03;   // tile 1: pixel (0,1)=3
    var file = NcgrReader.FromSpan(_File("NCGR", ("CHAR", _Char(2, 1, NcgrFile.Mapping2D, data))));
    var raw = NcgrFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.BitDepth, Is.EqualTo(4));
      Assert.That((file.TilesX, file.TilesY), Is.EqualTo((2, 1)));
      Assert.That(raw.Width, Is.EqualTo(16));
      Assert.That(raw.PixelData[0], Is.EqualTo(1));
      Assert.That(raw.PixelData[1], Is.EqualTo(2));
      Assert.That(raw.PixelData[16 + 8], Is.EqualTo(3));
      Assert.That(raw.AlphaTable![0], Is.EqualTo(0));
      Assert.That(raw.Palette![2 * 3], Is.EqualTo(34), "grey ramp without a palette");
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_1DMapping_GuessesTheSheetWidthAsNitroPaint() {
    var file = NcgrReader.FromSpan(_File("NCGR", ("CHAR", _Char(0xFFFF, 0xFFFF, NcgrFile.Mapping1D32K, new byte[64 * 32], 4))));
    var odd = NcgrReader.FromSpan(_File("NCGR", ("CHAR", _Char(0xFFFF, 0xFFFF, NcgrFile.Mapping1D32K, new byte[32 * 6]))));
    Assert.Multiple(() => {
      Assert.That(file.BitDepth, Is.EqualTo(8));
      Assert.That((file.TilesX, file.TilesY), Is.EqualTo((32, 1)));
      Assert.That((odd.TilesX, odd.TilesY), Is.EqualTo((3, 2)));
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_Bitmap_IsReadRowByRow_AndWrittenBack() {
    var data = new byte[64 * 2];
    data[8] = 7;            // 8-bit bitmap 16 wide: pixel (8,0) lies in tile 1
    data[16 * 7 + 15] = 9;  // pixel (15,7)
    var bytes = _File("NCGR", ("CHAR", _Char(2, 1, NcgrFile.Mapping2D, data, 4, 1)));
    var file = NcgrReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Bitmap, Is.True);
      Assert.That(file.Tiles[64], Is.EqualTo(7));
      Assert.That(file.Tiles[64 + 63], Is.EqualTo(9));
      Assert.That(NcgrWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_LzCompressed_IsRead() {
    var bytes = _File("NCGR", ("CHAR", _Char(1, 1, NcgrFile.Mapping2D, Enumerable.Repeat((byte)0x11, 32).ToArray())));
    var file = NcgrReader.FromSpan(Lz.Compress10(bytes));
    Assert.That(file.Tiles, Is.All.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_RoundTrip_KeepsColoursAndTransparency() {
    var image = new RawImage { Width = 12, Height = 9, Format = PixelFormat.Rgba32, PixelData = new byte[12 * 9 * 4] };
    for (var i = 0; i < 12 * 9; ++i) {
      var (r, g, b) = NitroG2d.ToRgb((ushort)(i % 5 * 0x1234 & 0x7FFF));
      (image.PixelData[i * 4], image.PixelData[i * 4 + 1], image.PixelData[i * 4 + 2]) = (r, g, b);
      image.PixelData[i * 4 + 3] = (byte)(i % 7 == 0 ? 0 : 255);
    }

    var file = NcgrFile.FromRawImage(image);
    var read = NcgrReader.FromSpan(NcgrWriter.ToBytes(file)) with { Palette = NclrReader.FromSpan(NclrWriter.ToBytes(file.Palette!)) };
    var back = PixelConverter.Convert(NcgrFile.ToRawImage(read), PixelFormat.Rgba32);
    Assert.Multiple(() => {
      Assert.That(file.BitDepth, Is.EqualTo(4));
      Assert.That((back.Width, back.Height), Is.EqualTo((16, 16)));
      for (var y = 0; y < 9; ++y)
      for (var x = 0; x < 12; ++x) {
        var expected = image.PixelData.AsSpan((y * 12 + x) * 4, 4).ToArray();
        var actual = _Rgba(back, x, y);
        if (expected[3] == 0)
          Assert.That(actual[3], Is.EqualTo(0), $"({x},{y})");
        else
          Assert.That(actual, Is.EqualTo(expected), $"({x},{y})");
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_ManyColours_Become8Bit() {
    var image = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Rgba32, PixelData = new byte[16 * 16 * 4] };
    for (var i = 0; i < 256; ++i)
      (image.PixelData[i * 4], image.PixelData[i * 4 + 1], image.PixelData[i * 4 + 2], image.PixelData[i * 4 + 3]) = ((byte)(i * 8), (byte)(i / 32 * 32), 0, 255);

    var file = NcgrFile.FromRawImage(image);
    Assert.Multiple(() => {
      Assert.That(file.BitDepth, Is.EqualTo(8));
      Assert.That(file.Tiles.Max(), Is.LessThanOrEqualTo(255));
      Assert.That(file.Palette!.Colors, Has.Length.EqualTo(256));
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_FromFile_UsesTheNclrBeside() {
    var directory = Directory.CreateTempSubdirectory("ncgr");
    try {
      File.WriteAllBytes(Path.Combine(directory.FullName, "a.ncgr"), _File("NCGR", ("CHAR", _Char(1, 1, NcgrFile.Mapping2D, Enumerable.Repeat((byte)0x11, 32).ToArray()))));
      File.WriteAllBytes(Path.Combine(directory.FullName, "a.nclr"), _File("NCLR", ("PLTT", _Pltt(3, 0, 0x03E0))));
      var raw = PixelConverter.Convert(NcgrFile.ToRawImage(NcgrReader.FromFile(new FileInfo(Path.Combine(directory.FullName, "a.ncgr")))), PixelFormat.Rgba32);
      Assert.That(_Rgba(raw, 3, 3), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_Truncated_Foreign_AndBadDepth_AreRefused() {
    var bytes = _File("NCGR", ("CHAR", _Char(1, 1, NcgrFile.Mapping2D, new byte[32])));
    var badDepth = bytes.ToArray();
    badDepth[0x18 + 4] = 5;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => NcgrReader.FromSpan(bytes[..^1]));
      Assert.Throws<InvalidDataException>(() => NcgrReader.FromSpan(badDepth));
      Assert.Throws<InvalidDataException>(() => NcgrReader.FromSpan(_File("NCLR", ("PLTT", _Pltt(3, 1)))));
      Assert.Throws<InvalidDataException>(() => NcgrReader.FromSpan("\x89PNG\r\n\x1a\n0000000000000000"u8));
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncgr_AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = _File("NCGR", ("CHAR", _Char(1, 1, NcgrFile.Mapping2D, new byte[32])));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x18 + 16), 0x7FFFFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => NcgrReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  // ---- NSCR

  private static byte[] _Scrn(int width, int height, int colorMode, int format, ushort[] entries) {
    var entrySize = format == 1 ? 1 : 2;
    var body = new byte[12 + entries.Length * entrySize];
    BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), (ushort)colorMode);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6), (ushort)format);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)(entries.Length * entrySize));
    for (var i = 0; i < entries.Length; ++i)
      if (entrySize == 1)
        body[12 + i] = (byte)entries[i];
      else
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12 + i * 2), entries[i]);

    return body;
  }

  [Test]
  [Category("Unit")]
  public void Nscr_DrawsTilesWithFlipsAndPalettes() {
    var tile = new byte[32];
    tile[0] = 0x01;                          // (0,0) = 1
    var chars = NcgrReader.FromSpan(_File("NCGR", ("CHAR", _Char(1, 1, NcgrFile.Mapping2D, tile))));
    var colors = new ushort[32];
    colors[1] = 0x001F;                      // palette 0, entry 1: red
    colors[16 + 1] = 0x7C00;                 // palette 1, entry 1: blue
    var palette = NclrFile.FromColors(colors);
    // Entry 0: tile 0; entry 1: tile 0 mirrored and flipped with palette 1.
    var screen = NscrReader.FromSpan(_File("NSCR", ("SCRN", _Scrn(16, 8, 0, 0, [0x0000, 0x1C00])))) with { Character = chars, Palette = palette };
    var raw = NscrFile.ToRawImage(screen);
    Assert.Multiple(() => {
      Assert.That(_Rgba(raw, 0, 0), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(_Rgba(raw, 1, 0)[3], Is.EqualTo(0));
      Assert.That(_Rgba(raw, 15, 7), Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Nscr_WideTextScreens_AreStoredInPanels() {
    // 512×8: the first 32 stored entries are the left panel, the next 32 the right one.
    var entries = Enumerable.Range(0, 64).Select(i => (ushort)i).ToArray();
    var file = NscrReader.FromSpan(_File("NSCR", ("SCRN", _Scrn(512, 16, 0, 0, entries.Concat(entries.Select(e => (ushort)(e + 64))).ToArray()))));
    Assert.Multiple(() => {
      Assert.That(file.Entries[0], Is.EqualTo(0));
      Assert.That(file.Entries[32], Is.EqualTo(64), "row 0 of the right panel follows both rows of the left one");
      Assert.That(file.Entries[64], Is.EqualTo(32));
      Assert.That(NscrWriter.ToBytes(file)[(16 + 8 + 12)..], Is.EqualTo(_Scrn(512, 16, 0, 0, entries.Concat(entries.Select(e => (ushort)(e + 64))).ToArray())[12..]));
    });
  }

  [Test]
  [Category("Unit")]
  public void Nscr_Affine_HasByteEntries() {
    var file = NscrReader.FromSpan(_File("NSCR", ("SCRN", _Scrn(16, 8, 1, 1, [5, 200]))));
    Assert.That(file.Entries, Is.EqualTo(new ushort[] { 5, 200 }));
  }

  [Test]
  [Category("Unit")]
  public void Nscr_RoundTrip_DeduplicatesMirroredTiles() {
    var image = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Rgba32, PixelData = new byte[16 * 8 * 4] };
    for (var y = 0; y < 8; ++y)
    for (var x = 0; x < 8; ++x) {
      var value = (byte)(x * 32);
      foreach (var px in new[] { x, 15 - x }) {
        var p = (y * 16 + px) * 4;
        (image.PixelData[p], image.PixelData[p + 1], image.PixelData[p + 2], image.PixelData[p + 3]) = (value, 0, 0, 255);
      }
    }

    var file = NscrFile.FromRawImage(image);
    var read = NscrReader.FromSpan(NscrWriter.ToBytes(file)) with {
      Character = NcgrReader.FromSpan(NcgrWriter.ToBytes(file.Character!)),
      Palette = NclrReader.FromSpan(NclrWriter.ToBytes(file.Palette!)),
    };
    var back = NscrFile.ToRawImage(read);
    Assert.Multiple(() => {
      Assert.That(file.Character!.TileCount, Is.EqualTo(1));
      Assert.That(file.Entries[1], Is.EqualTo(0x0400));
      for (var i = 0; i < 16 * 8; ++i) {
        var (r, _, _) = NitroG2d.ToRgb(NitroG2d.FromRgb(image.PixelData[i * 4], 0, 0));
        Assert.That(back.PixelData[i * 4], Is.EqualTo(r));
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void Nscr_WriteCompanions_WritesCharactersAndPalette() {
    var directory = Directory.CreateTempSubdirectory("nscr");
    try {
      var image = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgba32, PixelData = Enumerable.Repeat((byte)255, 256).ToArray() };
      var target = new FileInfo(Path.Combine(directory.FullName, "s.nscr"));
      Assert.That(FormatRegistry.Write(image, ImageFormat.Nscr, target), Is.True);
      var raw = FormatRegistry.Read(target)!;
      Assert.Multiple(() => {
        Assert.That(File.Exists(Path.Combine(directory.FullName, "s.ncgr")), Is.True);
        Assert.That(File.Exists(Path.Combine(directory.FullName, "s.nclr")), Is.True);
        Assert.That(_Rgba(PixelConverter.Convert(raw, PixelFormat.Rgba32), 4, 4), Is.EqualTo(new byte[] { 255, 255, 255, 255 }));
      });
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Nscr_ShortMap_AndAbsurdSize_AreRefusedBeforeAllocating() {
    var bytes = _File("NSCR", ("SCRN", _Scrn(16, 8, 0, 0, [0, 0])));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x18), 0xFFF8);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x1A), 0xFFF8);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => NscrReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  // ---- NCER

  private static byte[] _Cebk(int mapping, params (ushort A0, ushort A1, ushort A2)[][] cells) {
    var cellTable = cells.Length * 8;
    var oam = cells.Sum(c => c.Length * 6);
    var body = new byte[0x18 + cellTable + oam];
    BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)cells.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), 0x18);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)mapping);
    var objAt = 0;
    for (var i = 0; i < cells.Length; ++i) {
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0x18 + i * 8), (ushort)cells[i].Length);
      BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x18 + i * 8 + 4), (uint)objAt);
      foreach (var (a0, a1, a2) in cells[i]) {
        var at = 0x18 + cellTable + objAt;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at), a0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at + 2), a1);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at + 4), a2);
        objAt += 6;
      }
    }

    return body;
  }

  [Test]
  [Category("Unit")]
  public void Ncer_ReadsObjAttributes() {
    // Cell 0: a 16×8 OBJ (shape 1, size 0) at (-8, -4), mirrored, character 2, palette 3.
    var file = NcerReader.FromSpan(_File("NCER", ("CEBK", _Cebk(0, [((ushort)(0x4000 | 0xFC), (ushort)(0x1000 | 0x1F8), (ushort)(0x3000 | 2))], []))));
    var obj = file.Cells[0].Objs[0];
    Assert.Multiple(() => {
      Assert.That(NcerFile.ImageCount(file), Is.EqualTo(2));
      Assert.That((obj.X, obj.Y), Is.EqualTo((-8, -4)));
      Assert.That(obj.Size, Is.EqualTo((16, 8)));
      Assert.That(obj.Mirror, Is.True);
      Assert.That(obj.CharacterName, Is.EqualTo(2));
      Assert.That(obj.PaletteNumber, Is.EqualTo(3));
      Assert.That(file.Cells[1].Objs, Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncer_Draws1DMappedObjsFromTheCharacters() {
    // Four 4-bit tiles; tile n is filled with colour n + 1. A 16×16 OBJ at character 0 takes tiles 0–3 in order.
    var data = new byte[32 * 4];
    for (var t = 0; t < 4; ++t)
      data.AsSpan(t * 32, 32).Fill((byte)((t + 1) * 0x11));

    var chars = NcgrReader.FromSpan(_File("NCGR", ("CHAR", _Char(0xFFFF, 0xFFFF, NcgrFile.Mapping1D32K, data))));
    var colors = Enumerable.Range(0, 16).Select(i => (ushort)i).ToArray();
    var file = NcerReader.FromSpan(_File("NCER", ("CEBK", _Cebk(0, [(0x0000, 0x4000, 0x0000)])))) with { Character = chars, Palette = NclrFile.FromColors(colors) };
    var raw = NcerFile.ToRawImage(file, 0);
    Assert.Multiple(() => {
      Assert.That((raw.Width, raw.Height), Is.EqualTo((16, 16)));
      Assert.That(_Rgba(raw, 0, 0)[0], Is.EqualTo(NitroG2d.ToRgb(1).R));
      Assert.That(_Rgba(raw, 8, 0)[0], Is.EqualTo(NitroG2d.ToRgb(2).R));
      Assert.That(_Rgba(raw, 0, 8)[0], Is.EqualTo(NitroG2d.ToRgb(3).R));
      Assert.That(_Rgba(raw, 15, 15)[0], Is.EqualTo(NitroG2d.ToRgb(4).R));
    });
  }

  [Test]
  [Category("Unit")]
  public void Ncer_OutOfRangeCell_IsRefused() {
    var bytes = _File("NCER", ("CEBK", _Cebk(0, [(0, 0, 0)])));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x18), 0xFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => NcerReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [Category("Unit")]
  public void Ncer_WritesNitrogfxCellBankWithOptionalRecords(int mapping) {
    // nitrogfx c0da0555, JSON -> NCER. The five vectors differ only in the mapping word.
    var reference = Convert.FromHexString(
      "5245434EFFFE0001B9000000100003004B4245438400000002000100180000000200000044000000000000005C000000" +
      "0100110D0000000020001800E8FFF0FF0100070A060000002700450007000500F074E8911F38058B07E64964" +
      "600300000800000001020000400100000010000060030000544143552000000002000100080000001000000014000000" +
      "78563412573E00004C42414C19000000000000000500000069646C650072756E00545845550C00000000000000");
    reference[32] = (byte)mapping;
    var file = new NcerFile {
      MappingMode = mapping,
      BankAttributes = 1,
      Cells = [
        new([new(0x74F0, 0x91E8, 0x381F)], 0x0D11, (32, 24, -24, -16), 0),
        new([new(0x8B05, 0xE607, 0x6449)], 0x0A07, (39, 69, 7, 5), 0),
      ],
      VramTransfer = new(864, [new(513, 320), new(4096, 864)]),
      UserAttributes = [[0x12345678], [0x3E57]],
      Labels = ["idle", "run"],
      UserExtension = new byte[4],
    };

    var fromOracle = NcerReader.FromSpan(reference);
    Assert.Multiple(() => {
      Assert.That(NcerWriter.ToBytes(file), Is.EqualTo(reference));
      Assert.That(NcerWriter.ToBytes(fromOracle), Is.EqualTo(reference));
      Assert.That(fromOracle.VramTransfer?.Entries[0], Is.EqualTo(new NcerVramTransferEntry(513, 320)));
      Assert.That(fromOracle.UserAttributes?[0][0], Is.EqualTo(0x12345678u));
      Assert.That(fromOracle.Labels, Is.EqualTo(new[] { "idle", "run" }));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Ncer_PreservesPaddedAndUnpaddedCellBanks(bool padded) {
    var reference = Convert.FromHexString(padded
      ? "5245434EFFFE000140000000100001004B424543300000000100000018000000020000000000000000000000000000000100110D00000000F074E8911F380000"
      : "5245434EFFFE00013E000000100001004B4245432E0000000100000018000000020000000000000000000000000000000100110D00000000F074E8911F38");
    Assert.That(NcerWriter.ToBytes(NcerReader.FromSpan(reference)), Is.EqualTo(reference));
  }

  [TestCase(NcerCompression.None)]
  [TestCase(NcerCompression.Lz10)]
  [TestCase(NcerCompression.Lz11)]
  [Category("Unit")]
  public void Ncer_PreservesVersionLegacyLengthsAndEmptyLabel(NcerCompression compression) {
    var file = new NcerFile {
      Version = 0x0001,
      LegacySectionLengths = true,
      Compression = compression,
      Cells = [new([new(0, 0, 0)], 0, null, 0), new([new(0, 0, 0)], 0, null, 0)],
      Labels = ["", "b"],
      UserAttributes = [[10, 20], [30, 40]],
    };
    var bytes = NcerWriter.ToBytes(file);
    var unpacked = compression == NcerCompression.None ? bytes : Lz.Decompress(bytes, NitroG2d.MaxUnpackedSize);
    var reopened = NcerReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(unpacked.AsSpan(8)), Is.EqualTo((uint)(unpacked.Length - 16)));
      Assert.That(reopened.Version, Is.EqualTo(0x0001));
      Assert.That(reopened.LegacySectionLengths, Is.True);
      Assert.That(reopened.Labels, Is.EqualTo(file.Labels));
      Assert.That(reopened.UserAttributes?[1], Is.EqualTo(new uint[] { 30, 40 }));
      Assert.That(reopened.Compression, Is.EqualTo(compression));
      Assert.That(NcerWriter.ToBytes(reopened), Is.EqualTo(bytes));
    });
  }

  [TestCase(19, 65, 4, false)]
  [TestCase(19, 65, 4, true)]
  [TestCase(504, 248, 8, false)]
  [Category("Unit")]
  public void Ncer_RegistryWritesCellWithCharacterAndPaletteCompanions(int width, int height, int depth, bool compressed) {
    var directory = Directory.CreateTempSubdirectory("ncer");
    try {
      var rgba = new byte[width * height * 4];
      var paddedWidth = width + 7 & ~7;
      var paddedHeight = height + 7 & ~7;
      var expected = new byte[paddedWidth * paddedHeight * 4];
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var (red, green, blue) = NitroG2d.ToRgb((ushort)((x + y * 3) % (depth == 4 ? 12 : 32) | 0x7C00));
        var offset = (y * width + x) * 4;
        var alpha = (x + y) % 7 == 0 ? (byte)127 : (byte)255;
        rgba[offset] = red;
        rgba[offset + 1] = green;
        rgba[offset + 2] = blue;
        rgba[offset + 3] = alpha;
        if (alpha >= 128)
          rgba.AsSpan(offset, 4).CopyTo(expected.AsSpan((y * paddedWidth + x) * 4));
      }

      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
      var target = new FileInfo(Path.Combine(directory.FullName, compressed ? "sprite.NCER.lz" : "sprite.ncer"));
      Assert.That(FormatRegistry.Write(image, ImageFormat.Ncer, target), Is.True);
      var file = NcerReader.FromFile(target);
      var decoded = FormatRegistry.Read(target)!;
      Assert.Multiple(() => {
        Assert.That(file.Compression, Is.EqualTo(compressed ? NcerCompression.Lz10 : NcerCompression.None));
        Assert.That(FormatRegistry.DetectFromFile(target), Is.EqualTo(ImageFormat.Ncer));
        Assert.That(File.Exists(Path.Combine(directory.FullName, "sprite.ncgr")), Is.True);
        Assert.That(File.Exists(Path.Combine(directory.FullName, "sprite.nclr")), Is.True);
        Assert.That(file.Cells, Has.Count.EqualTo(1));
        Assert.That(file.Cells[0].Objs.Count, Is.InRange(1, 128));
        Assert.That(file.Character?.BitDepth, Is.EqualTo(depth));
        Assert.That(file.Palette?.BitDepth, Is.EqualTo(depth));
        Assert.That((decoded.Width, decoded.Height), Is.EqualTo((paddedWidth, paddedHeight)));
        Assert.That(decoded.PixelData, Is.EqualTo(expected));
      });
    } finally {
      directory.Delete(true);
    }
  }

  // ---- registry

  [Test]
  [Category("Unit")]
  public void Registry_DetectsEachBySignature() {
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(_File("NCLR", ("PLTT", _Pltt(3, 1)))), Is.EqualTo(ImageFormat.Nclr));
      Assert.That(FormatRegistry.DetectFromBytes(_File("NCGR", ("CHAR", _Char(1, 1, 0, new byte[32])))), Is.EqualTo(ImageFormat.Ncgr));
      Assert.That(FormatRegistry.DetectFromBytes(_File("NSCR", ("SCRN", _Scrn(8, 8, 0, 0, [0])))), Is.EqualTo(ImageFormat.Nscr));
      Assert.That(FormatRegistry.DetectFromBytes(_File("NCER", ("CEBK", _Cebk(0, []))) ), Is.EqualTo(ImageFormat.Ncer));
      Assert.That(FormatRegistry.DetectFromExtension(".ncgr"), Is.EqualTo(ImageFormat.Ncgr));
    });
  }
}
