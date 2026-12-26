using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DoomPicture;
using FileFormat.DoomPicture.Tests;
using FileFormat.Wad;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DoomWad.Tests;

[TestFixture]
public sealed class DoomWadTests {

  private static WadLump _Lump(string name, byte[] data) => new() { Name = name, Data = data };

  /// <summary>A PWAD of every kind of lump the reader tells apart.</summary>
  private static DoomWadFile _Mixed() {
    var palette = new byte[768 * 14];
    for (var i = 0; i < 768; ++i)
      palette[i] = (byte)(i / 3);

    var flat = Enumerable.Range(0, 4096).Select(i => (byte)(i % 64)).ToArray();
    var screen = Enumerable.Range(0, 64000).Select(i => (byte)(i % 200)).ToArray();
    var picture = DoomPictureWriter.ToBytes(new DoomPictureFile { Width = 3, Height = 2, Pixels = [1, 2, 3, 4, 5, 6], Opaque = [true, true, false, true, true, true] });
    var lumps = new[] {
      _Lump("PLAYPAL", palette),
      _Lump("MAP01", []),
      _Lump("THINGS", picture),
      _Lump("F_START", []),
      _Lump("FLOOR0", flat),
      _Lump("ODDSIZE", new byte[100]),
      _Lump("F_END", []),
      _Lump("TITLE", screen),
      _Lump("PATCH", picture),
      _Lump("DSPISTOL", [3, 0, 0x11, 0x2B, 4, 0, 0, 0, 0x80, 0x80, 0x80, 0x80]),
    };
    var bytes = DoomWadWriter.ToBytes(new DoomWadFile { Type = WadType.Pwad, Lumps = lumps });
    return DoomWadReader.FromBytes(bytes);
  }

  [Test]
  [Category("Unit")]
  public void Images_AreFoundByKindAndSkippedByName() {
    var wad = _Mixed();
    Assert.Multiple(() => {
      Assert.That(wad.Type, Is.EqualTo(WadType.Pwad));
      Assert.That(wad.Lumps, Has.Count.EqualTo(10));
      Assert.That(wad.Images.Select(i => (i.Name, i.Kind, i.Width, i.Height)), Is.EqualTo(new[] {
        ("FLOOR0", DoomWadImageKind.Flat, 64, 64),
        ("TITLE", DoomWadImageKind.Fullscreen, 320, 200),
        ("PATCH", DoomWadImageKind.Picture, 3, 2),
        ("PLAYPAL", DoomWadImageKind.Palette, 256, 14),
      }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Images_UseTheWadsPlaypal() {
    var wad = _Mixed();
    var flat = DoomWadFile.ToRawImage(wad, 0);
    var patch = DoomWadFile.ToRawImage(wad, 2);
    Assert.Multiple(() => {
      Assert.That(flat.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(flat.Palette![30], Is.EqualTo(10));
      Assert.That(patch.PixelData[..4], Is.EqualTo(new byte[] { 1, 1, 1, 255 }));
      Assert.That(patch.PixelData[11], Is.Zero, "the gap");
    });
  }

  [Test]
  [Category("Unit")]
  public void DeuTexWad_YieldsItsSprites() {
    var wad = DoomWadReader.FromBytes(Convert.FromBase64String(DoomPictureTestData.Wad));
    Assert.That(wad.Images.Select(i => i.Name), Is.EqualTo(new[] { "TALLA0", "SMALA0" }));
    Assert.That(DoomWadFile.ToRawImage(wad, 0).Height, Is.EqualTo(300));
  }

  private static DoomWadFile _Read(params WadLump[] lumps)
    => DoomWadReader.FromBytes(DoomWadWriter.ToBytes(new DoomWadFile { Type = WadType.Pwad, Lumps = lumps }));

  [Test]
  [Category("Unit")]
  public void HereticAutopage_IsARaw320x158Screen_OnlyByName() {
    var page = Enumerable.Range(0, 320 * 158).Select(i => (byte)(i % 7)).ToArray();
    var wad = _Read(_Lump("AUTOPAGE", page), _Lump("OTHER", page));
    var raw = DoomWadFile.ToRawImage(wad, 0);
    Assert.Multiple(() => {
      Assert.That(wad.Images.Select(i => (i.Name, i.Kind, i.Width, i.Height)), Is.EqualTo(new[] { ("AUTOPAGE", DoomWadImageKind.Fullscreen, 320, 158) }));
      Assert.That(raw.PixelData, Is.EqualTo(page));
    });
  }

  [Test]
  [Category("Unit")]
  public void HexenStartup_IsFourBitPlanesWithItsOwnPalette() {
    var lump = new byte[48 + 4 * 38400];
    for (var i = 0; i < 48; ++i)
      lump[i] = (byte)(i + 15 & 0x3F);
    // Pixel 0: planes 0 and 2 set, colour 5. Pixel 9 (second byte, second bit from the top): plane 3, colour 8.
    lump[48] = 0x80;
    lump[48 + 2 * 38400] = 0x80;
    lump[48 + 3 * 38400 + 1] = 0x40;
    var wad = _Read(_Lump("STARTUP", lump));
    var raw = DoomWadFile.ToRawImage(wad, 0);
    Assert.Multiple(() => {
      Assert.That(wad.Images.Single().Kind, Is.EqualTo(DoomWadImageKind.PlanarScreen));
      Assert.That((raw.Width, raw.Height, raw.PaletteCount), Is.EqualTo((640, 480, 16)));
      Assert.That(raw.PixelData[0], Is.EqualTo(5));
      Assert.That(raw.PixelData[9], Is.EqualTo(8));
      Assert.That(raw.PixelData[1], Is.Zero);
      Assert.That(raw.Palette![0], Is.EqualTo(15 << 2 | 15 >> 4), "6-bit values widened");
      Assert.That(raw.Palette![47], Is.EqualTo(62 << 2 | 62 >> 4));
    });
  }

  [Test]
  [Category("Unit")]
  public void Colormap_IsDrawnThroughThePalette_AfterTheGraphics() {
    var colormap = new byte[34 * 256];
    for (var i = 0; i < colormap.Length; ++i)
      colormap[i] = (byte)(255 - i % 256);
    var wad = _Read(_Lump("COLORMAP", colormap), _Lump("TITLE", new byte[64000]));
    var map = DoomWadFile.ToRawImage(wad, 1);
    Assert.Multiple(() => {
      Assert.That(wad.Images.Select(i => (i.Name, i.Kind, i.Width, i.Height)), Is.EqualTo(new[] {
        ("TITLE", DoomWadImageKind.Fullscreen, 320, 200),
        ("COLORMAP", DoomWadImageKind.Colormap, 256, 34),
      }));
      Assert.That(map.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(map.PixelData, Is.EqualTo(colormap));
    });
  }

  /// <summary>A texture lump in Doom's layout (or Strife's) of one texture.</summary>
  private static byte[] _TextureLump(string name, int width, int height, bool strife, params (short X, short Y, short Patch)[] patches) {
    var entry = new System.Collections.Generic.List<byte>();
    entry.AddRange(System.Text.Encoding.ASCII.GetBytes(name.PadRight(8, '\0')));
    entry.AddRange(new byte[4]);
    entry.AddRange(BitConverter.GetBytes((short)width));
    entry.AddRange(BitConverter.GetBytes((short)height));
    if (!strife)
      entry.AddRange(new byte[4]);
    entry.AddRange(BitConverter.GetBytes((short)patches.Length));
    foreach (var (x, y, patch) in patches) {
      entry.AddRange(BitConverter.GetBytes(x));
      entry.AddRange(BitConverter.GetBytes(y));
      entry.AddRange(BitConverter.GetBytes(patch));
      if (!strife)
        entry.AddRange(new byte[4]);
    }

    return [.. BitConverter.GetBytes(1), .. BitConverter.GetBytes(8), .. entry];
  }

  private static byte[] _Pnames(params string[] names)
    => [.. BitConverter.GetBytes(names.Length), .. names.SelectMany(n => System.Text.Encoding.ASCII.GetBytes(n.PadRight(8, '\0')))];

  [Test]
  [Category("Unit")]
  [TestCase(false)]
  [TestCase(true)]
  public void Textures_AreComposedFromTheirPatches(bool strife) {
    // Patch A 2x2 of index 1 (its top right clear), patch B 2x1 of index 2; B drawn over A at (1, 1), A again at (-1, 1), clipped; a missing patch.
    var a = DoomPictureWriter.ToBytes(new DoomPictureFile { Width = 2, Height = 2, Pixels = [1, 1, 1, 1], Opaque = [true, false, true, true] });
    var b = DoomPictureWriter.ToBytes(new DoomPictureFile { Width = 2, Height = 1, Pixels = [2, 2], Opaque = [true, true] });
    var wad = _Read(
      _Lump("PNAMES", _Pnames("PATCHA", "PATCHB", "MISSING")),
      _Lump("TEXTURE1", _TextureLump("WALL", 4, 3, strife, (0, 0, 0), (1, 1, 1), (-1, 1, 0), (0, 0, 2))),
      _Lump("PATCHA", a),
      _Lump("PATCHB", b));
    var texture = wad.Images.Single(i => i.Kind == DoomWadImageKind.Texture);
    var raw = DoomWadFile.ToRawImage(wad, wad.Images.ToList().IndexOf(texture)).ToRgba32();
    // Indices, -1 clear. The second A puts only its bottom right pixel inside, at (0, 2).
    int[] expected = [1, -1, -1, -1, 1, 2, 2, -1, 1, -1, -1, -1];
    var palette = DoomPlaypal.ToRgb();
    var want = expected.SelectMany(i => i < 0 ? new byte[4] : [palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2], 255]).ToArray();
    Assert.Multiple(() => {
      Assert.That((texture.Name, texture.Width, texture.Height), Is.EqualTo(("WALL", 4, 3)));
      Assert.That(raw, Is.EqualTo(want));
    });
  }

  [Test]
  [Category("Unit")]
  public void Textures_OfAbsurdSize_OrRunningPastTheLump_AreSkipped() {
    var huge = _TextureLump("HUGE", 30000, 30000, false, (0, 0, 0));
    var cut = _TextureLump("CUT", 8, 8, false, (0, 0, 0))[..^4];
    var wad = _Read(_Lump("TEXTURE1", huge), _Lump("TEXTURE2", cut));
    Assert.That(wad.Images, Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void Writer_KeepsEveryLump() {
    var wad = _Mixed();
    var back = DoomWadReader.FromBytes(DoomWadWriter.ToBytes(wad));
    Assert.That(back.Lumps.Select(l => (l.Name, Convert.ToBase64String(l.Data))), Is.EqualTo(wad.Lumps.Select(l => (l.Name, Convert.ToBase64String(l.Data)))));
  }

  [Test]
  [Category("Integration")]
  public void RawImage_BecomesAOnePicturePwad() {
    var image = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgb24, PixelData = [255, 255, 255, 0, 0, 0, 255, 255, 255, 0, 0, 0] };
    var bytes = FormatIO.Encode<DoomWadFile>(image);
    var wad = DoomWadReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes[..4], Is.EqualTo("PWAD"u8.ToArray()));
      Assert.That(wad.Images.Single().Name, Is.EqualTo(DoomWadFile.ImageLumpName));
      Assert.That(DoomWadFile.ToRawImage(wad, 0).ToRgb24(), Is.EqualTo(image.PixelData));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.DoomWad));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignAndTruncated_AreRefused() {
    var bytes = DoomWadWriter.ToBytes(_Mixed());
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => DoomWadReader.FromBytes("WAD2\0\0\0\0\0\0\0\0"u8.ToArray()));
      Assert.Throws<InvalidDataException>(() => DoomWadReader.FromBytes(bytes[..^1]));
      Assert.Throws<InvalidDataException>(() => DoomWadReader.FromBytes(bytes[..11]));
    });
  }

  [Test]
  [Category("Unit")]
  public void LumpsOutsideTheFile_AreRefused() {
    var bytes = DoomWadWriter.ToBytes(_Mixed());
    var directory = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(directory + 4), int.MaxValue);
    Assert.Throws<InvalidDataException>(() => DoomWadReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdLumpCount_IsRefusedBeforeAllocating() {
    var bytes = DoomWadWriter.ToBytes(_Mixed());
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), int.MaxValue);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => DoomWadReader.FromBytes(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void SharedDataBeyondAnyRealWad_IsRefused() {
    // 64 lumps that all point at the same 64000-byte block: 4 MB from a 65 KB file.
    var lumps = new WadLump[] { _Lump("BIG", new byte[64000]) };
    var bytes = DoomWadWriter.ToBytes(new DoomWadFile { Lumps = lumps }).ToList();
    for (var i = 0; i < 63; ++i)
      bytes.AddRange(bytes.Skip(12 + 64000).Take(16).ToArray());
    var data = bytes.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 64);
    Assert.Throws<InvalidDataException>(() => DoomWadReader.FromBytes(data));
  }
}
