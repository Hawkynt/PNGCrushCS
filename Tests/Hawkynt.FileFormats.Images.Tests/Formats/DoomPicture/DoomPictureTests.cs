using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DoomWad;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DoomPicture.Tests;

[TestFixture]
public sealed class DoomPictureTests {

  /// <summary>A 2x3 picture by hand: column 0 rows 0-1 (indices 4, 5), column 1 row 2 (index 6); offsets 1, 2.</summary>
  private static readonly byte[] _Tiny = [
    2, 0, 3, 0, 1, 0, 2, 0,
    16, 0, 0, 0, 23, 0, 0, 0,
    0, 2, 4, 4, 5, 5, 0xFF,
    2, 1, 6, 6, 6, 0xFF,
  ];

  private static byte[] _Lump(string name) {
    var wad = DoomWadReader.FromBytes(Convert.FromBase64String(DoomPictureTestData.Wad));
    return wad.Lumps.Single(l => l.Name == name).Data;
  }

  private static void _AssertPicture(DoomPictureFile picture, string indices, string coverage) {
    var expectedIndices = Convert.FromBase64String(indices);
    var expectedCoverage = Convert.FromBase64String(coverage);
    for (var i = 0; i < expectedCoverage.Length; ++i) {
      Assert.That(picture.Opaque[i], Is.EqualTo(expectedCoverage[i] == 1), $"coverage at {i}");
      if (expectedCoverage[i] == 1)
        Assert.That(picture.Pixels[i], Is.EqualTo(expectedIndices[i]), $"index at {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void Header_IsParsed() {
    var picture = DoomPictureReader.FromBytes(_Tiny);
    Assert.Multiple(() => {
      Assert.That((picture.Width, picture.Height, picture.LeftOffset, picture.TopOffset), Is.EqualTo((2, 3, 1, 2)));
      Assert.That(picture.Pixels, Is.EqualTo(new byte[] { 4, 0, 5, 0, 0, 6 }));
      Assert.That(picture.Opaque, Is.EqualTo(new[] { true, false, true, false, false, true }));
    });
  }

  [Test]
  [Category("Unit")]
  public void DeuTexPicture_DecodesAsItsSource() {
    var picture = DoomPictureReader.FromBytes(_Lump("SMALA0"));
    Assert.That((picture.Width, picture.Height, picture.LeftOffset, picture.TopOffset), Is.EqualTo((5, 4, -2, 3)));
    _AssertPicture(picture, DoomPictureTestData.SmallIndices, DoomPictureTestData.SmallCoverage);
  }

  [Test]
  [Category("Unit")]
  public void DeuTexTallPicture_DecodesPastRow254() {
    var picture = DoomPictureReader.FromBytes(_Lump("TALLA0"));
    Assert.That((picture.Width, picture.Height), Is.EqualTo((3, 300)));
    _AssertPicture(picture, DoomPictureTestData.TallIndices, DoomPictureTestData.TallCoverage);
  }

  [Test]
  [Category("Unit")]
  public void Writer_RoundTripsTallAndSmallPictures() {
    foreach (var name in new[] { "SMALA0", "TALLA0" }) {
      var picture = DoomPictureReader.FromBytes(_Lump(name));
      var back = DoomPictureReader.FromBytes(DoomPictureWriter.ToBytes(picture));
      Assert.Multiple(() => {
        Assert.That(back.Opaque, Is.EqualTo(picture.Opaque), name);
        Assert.That((back.LeftOffset, back.TopOffset), Is.EqualTo((picture.LeftOffset, picture.TopOffset)), name);
        for (var i = 0; i < picture.Pixels.Length; ++i)
          if (picture.Opaque[i])
            Assert.That(back.Pixels[i], Is.EqualTo(picture.Pixels[i]), $"{name} pixel {i}");
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesTheHandBuiltPicture() {
    Assert.That(DoomPictureWriter.ToBytes(DoomPictureReader.FromBytes(_Tiny)), Is.EqualTo(_Tiny));
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReachesRowsFarBelow254() {
    const int height = 2000;
    var opaque = new bool[height];
    var pixels = new byte[height];
    foreach (var row in new[] { 3, 254, 255, 600, 1999 }) {
      opaque[row] = true;
      pixels[row] = (byte)(row % 251 + 1);
    }

    var picture = new DoomPictureFile { Width = 1, Height = height, Pixels = pixels, Opaque = opaque };
    var back = DoomPictureReader.FromBytes(DoomPictureWriter.ToBytes(picture));
    Assert.Multiple(() => {
      Assert.That(back.Opaque, Is.EqualTo(opaque));
      Assert.That(back.Pixels, Is.EqualTo(pixels));
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_SharesIdenticalColumns() {
    var picture = new DoomPictureFile { Width = 4, Height = 2, Pixels = new byte[8], Opaque = Enumerable.Repeat(true, 8).ToArray() };
    var bytes = DoomPictureWriter.ToBytes(picture);
    Assert.That(bytes.Length, Is.EqualTo(8 + 16 + 7));
  }

  [Test]
  [Category("Unit")]
  public void RawImage_GapsBecomeTransparent() {
    var raw = DoomPictureFile.ToRawImage(DoomPictureReader.FromBytes(_Tiny));
    var palette = DoomPlaypal.ToRgb();
    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgba32));
      Assert.That(raw.PixelData[..4], Is.EqualTo(new[] { palette[12], palette[13], palette[14], (byte)255 }));
      Assert.That(raw.PixelData[7], Is.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void RawImage_RoundTripsThroughDoomsPalette() {
    var palette = DoomPlaypal.ToRgb();
    var rgba = new byte[6 * 5 * 4];
    for (var i = 0; i < 30; ++i) {
      var entry = i * 37 % 256;
      rgba[i * 4] = palette[entry * 3];
      rgba[i * 4 + 1] = palette[entry * 3 + 1];
      rgba[i * 4 + 2] = palette[entry * 3 + 2];
      rgba[i * 4 + 3] = i % 4 == 0 ? (byte)0 : (byte)255;
    }

    var image = new RawImage { Width = 6, Height = 5, Format = PixelFormat.Rgba32, PixelData = rgba };
    var back = DoomPictureFile.ToRawImage(DoomPictureReader.FromBytes(DoomPictureWriter.ToBytes(DoomPictureFile.FromRawImage(image))));
    Assert.That(back.ToRgba32(), Is.EqualTo(rgba.Select((b, i) => rgba[i / 4 * 4 + 3] == 0 ? (byte)0 : b).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void Playpal_IsDoomsPalette() {
    var palette = DoomPlaypal.ToRgb();
    // 0 black, 4 white, 16 the first of the pink ramp.
    Assert.Multiple(() => {
      Assert.That(palette[..3], Is.EqualTo(new byte[] { 0, 0, 0 }));
      Assert.That(palette[12..15], Is.EqualTo(new byte[] { 255, 255, 255 }));
      Assert.That(palette[48..51], Is.EqualTo(new byte[] { 255, 183, 183 }));
    });
  }

  [Test]
  [Category("Integration")]
  public void FromFile_UsesPlaypalBeside() {
    var root = Directory.CreateTempSubdirectory("doompic");
    try {
      var path = Path.Combine(root.FullName, "TINY.lmp");
      File.WriteAllBytes(path, _Tiny);
      var playpal = new byte[768 * 14];
      playpal[4 * 3] = 9;
      File.WriteAllBytes(Path.Combine(root.FullName, "PLAYPAL.lmp"), playpal);
      var picture = DoomPictureReader.FromFile(new FileInfo(path));
      Assert.That(picture.Palette![12], Is.EqualTo(9));
      Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(ImageFormat.DoomPicture));
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Info_ReadsTheHeader() {
    var info = DoomPictureFile.ReadImageInfo(_Tiny)!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((2, 3)));
  }

  [Test]
  [Category("Unit")]
  public void QuakeLumpsAreNotPictures() {
    var quake = new byte[8 + 6];
    BinaryPrimitives.WriteInt32LittleEndian(quake, 3);
    BinaryPrimitives.WriteInt32LittleEndian(quake.AsSpan(4), 2);
    Assert.That(DoomPictureReader.IsValid(quake), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    for (var length = 0; length < _Tiny.Length; ++length)
      Assert.Throws<InvalidDataException>(() => DoomPictureReader.FromBytes(_Tiny[..length]), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void BadColumnOffset_IsRefused() {
    var bytes = (byte[])_Tiny.Clone();
    bytes[8] = 4;
    Assert.Throws<InvalidDataException>(() => DoomPictureReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = (byte[])_Tiny.Clone();
    BinaryPrimitives.WriteInt16LittleEndian(bytes, 2);
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2), short.MaxValue);
    var big = new byte[8 + 4 * 32000 + 1];
    BinaryPrimitives.WriteInt16LittleEndian(big, 32000);
    BinaryPrimitives.WriteInt16LittleEndian(big.AsSpan(2), 32000);
    for (var x = 0; x < 32000; ++x)
      BinaryPrimitives.WriteUInt32LittleEndian(big.AsSpan(8 + 4 * x), (uint)(big.Length - 1));
    big[^1] = 0xFF;
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => DoomPictureReader.FromBytes(big));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
    Assert.That(DoomPictureReader.FromBytes(bytes).Height, Is.EqualTo(short.MaxValue), "a tall but narrow picture is fine");
  }
}
