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
