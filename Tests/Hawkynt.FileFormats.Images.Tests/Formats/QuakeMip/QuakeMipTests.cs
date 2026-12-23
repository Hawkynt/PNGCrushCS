using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Wad2;
using FileFormat.Wad3;
using Hawkynt.FileFormats.Images;

namespace FileFormat.QuakeMip.Tests;

/// <summary>What a loose Quake / Half-Life miptex lump is.</summary>
/// <remarks>
/// The lumps are built by hand from <c>miptex_t</c> in Quake's <c>bspfile.h</c> and, for the
/// palette, the layout of Valve's <c>qlumpy</c>: a 16-bit count of 256 and 768 bytes of RGB after
/// the fourth level.
/// </remarks>
[TestFixture]
public sealed class QuakeMipTests {

  /// <summary>A 16x8 lump: name, size, four offsets, levels filled with their own number plus the pixel position.</summary>
  private static byte[] _HandBuilt(bool halfLife, string name = "brick1") {
    const int w = 16, h = 8;
    var sizes = new[] { w * h, w * h / 4, w * h / 16, w * h / 64 };
    var length = 40 + sizes.Sum() + (halfLife ? 2 + 768 : 0);
    var data = new byte[length];
    System.Text.Encoding.ASCII.GetBytes(name).CopyTo(data, 0);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), w);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), h);
    var at = 40;
    for (var level = 0; level < 4; ++level) {
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(24 + level * 4), at);
      for (var i = 0; i < sizes[level]; ++i)
        data[at + i] = (byte)(level * 64 + i);

      at += sizes[level];
    }

    if (halfLife) {
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), 256);
      for (var i = 0; i < 256; ++i) {
        data[at + 2 + i * 3] = (byte)i;
        data[at + 3 + i * 3] = (byte)(255 - i);
        data[at + 4 + i * 3] = 0x42;
      }
    }

    return data;
  }

  [Test]
  [Category("Unit")]
  public void QuakeLump_ReadsHeaderAndAllFourLevels_WithoutAPalette() {
    var file = QuakeMipReader.FromBytes(_HandBuilt(false));
    Assert.Multiple(() => {
      Assert.That(file.Name, Is.EqualTo("brick1"));
      Assert.That(file.Width, Is.EqualTo(16));
      Assert.That(file.Height, Is.EqualTo(8));
      Assert.That(file.Palette, Is.Null);
      Assert.That(file.PixelData[17], Is.EqualTo(17));
      Assert.That(file.MipMaps.Select(m => m.Length), Is.EqualTo(new[] { 32, 8, 2 }));
      Assert.That(file.MipMaps[2], Is.EqualTo(new byte[] { 192, 193 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void QuakeLump_IsDrawnWithTheQuakePalette() {
    var raw = QuakeMipFile.ToRawImage(QuakeMipReader.FromBytes(_HandBuilt(false)));

    // gfx/palette.lmp: index 1 is 0F0F0F, index 17 is 170F0B.
    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(raw.Palette![3..6], Is.EqualTo(new byte[] { 0x0F, 0x0F, 0x0F }));
      Assert.That(raw.Palette![51..54], Is.EqualTo(new byte[] { 0x17, 0x0F, 0x0B }));
      Assert.That(raw.AlphaTable, Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void HalfLifeLump_ReadsItsOwnPalette() {
    var file = QuakeMipReader.FromBytes(_HandBuilt(true));
    Assert.Multiple(() => {
      Assert.That(file.Palette, Has.Length.EqualTo(768));
      Assert.That(file.Palette![30..33], Is.EqualTo(new byte[] { 10, 245, 0x42 }));
      Assert.That(QuakeMipFile.ToRawImage(file).Palette![30..33], Is.EqualTo(new byte[] { 10, 245, 0x42 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void HalfLifeLump_PaddedAfterThePalette_TakesTheCountNotTheLength() {
    var data = _HandBuilt(true).Concat(new byte[100]).ToArray();
    Assert.That(QuakeMipReader.FromBytes(data).Palette, Has.Length.EqualTo(768));
  }

  [Test]
  [Category("Unit")]
  public void HalfLifeLump_NamedWithABrace_MakesIndex255Transparent() {
    var raw = QuakeMipFile.ToRawImage(QuakeMipReader.FromBytes(_HandBuilt(true, "{fence")));
    Assert.Multiple(() => {
      Assert.That(raw.AlphaTable![255], Is.EqualTo(0));
      Assert.That(raw.AlphaTable![254], Is.EqualTo(255));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Writer_ReproducesAHandBuiltLumpByteForByte(bool halfLife) {
    var original = _HandBuilt(halfLife);
    Assert.That(QuakeMipWriter.ToBytes(QuakeMipReader.FromBytes(original)), Is.EqualTo(original));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_RoundTripsIndicesAndColours() {
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i)
      palette[i] = (byte)(i * 5);

    var pixels = Enumerable.Range(0, 32 * 16).Select(i => (byte)(i % 200)).ToArray();
    var image = new RawImage { Width = 32, Height = 16, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
    var back = QuakeMipFile.ToRawImage(QuakeMipReader.FromBytes(QuakeMipWriter.ToBytes(QuakeMipFile.FromRawImage(image))));
    Assert.That(back.ToRgba32(), Is.EqualTo(image.ToRgba32()));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var data = _HandBuilt(false);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => QuakeMipReader.FromBytes(data[..39]));
      Assert.Throws<InvalidDataException>(() => QuakeMipReader.FromBytes(data[..^1]));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _HandBuilt(false);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 0xFFFFFFF0);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 0x10000);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => QuakeMipReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void HalfLifeCountBeyondTheLump_IsReadAsAQuakeLumpWithTrailingBytes() {
    var data = _HandBuilt(true)[..^10];
    Assert.That(QuakeMipReader.FromBytes(data).Palette, Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void BspHeaderWithNoughtOffsets_IsRefusedAsExternal() {
    var data = _HandBuilt(false);
    data.AsSpan(24, 16).Clear();
    var error = Assert.Throws<InvalidDataException>(() => QuakeMipReader.FromBytes(data));
    Assert.That(error!.Message, Does.Contain("external WAD"));
  }

  [Test]
  [Category("Unit")]
  public void SameLump_InsideWad2AndWad3_ReadsTheSame() {
    var quake = QuakeMipReader.FromBytes(_HandBuilt(false));
    var halfLife = QuakeMipReader.FromBytes(_HandBuilt(true));
    var wad2 = Wad2Reader.FromBytes(Wad2Writer.ToBytes(new() { Textures = [new() { Name = quake.Name, Width = 16, Height = 8, PixelData = quake.PixelData, MipMaps = quake.MipMaps }] }));
    var wad3 = Wad3Reader.FromBytes(Wad3Writer.ToBytes(new() { Textures = [new() { Name = halfLife.Name, Width = 16, Height = 8, PixelData = halfLife.PixelData, MipMaps = halfLife.MipMaps, Palette = halfLife.Palette! }] }));
    Assert.Multiple(() => {
      Assert.That(wad2.Textures[0].PixelData, Is.EqualTo(quake.PixelData));
      Assert.That(wad2.Textures[0].MipMaps, Is.EqualTo(quake.MipMaps));
      Assert.That(wad3.Textures[0].MipMaps, Is.EqualTo(halfLife.MipMaps));
      Assert.That(wad3.Textures[0].Palette, Is.EqualTo(halfLife.Palette));
    });
  }

  [Test]
  [Category("Unit")]
  public void Registry_FindsTheFormatByItsExtension() {
    Assert.That(FormatRegistry.DetectFromExtension(".mip"), Is.EqualTo(ImageFormat.QuakeMip));
    var raw = FormatRegistry.GetEntry(ImageFormat.QuakeMip)!.LoadRawImageFromBytes(_HandBuilt(true));
    Assert.That(raw!.Width, Is.EqualTo(16));
  }
}
