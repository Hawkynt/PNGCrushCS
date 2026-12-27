using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Utx.Tests;

[TestFixture]
public sealed class UtxTests {

  private static byte[] _Bytes(ushort version, params UtxTexture[] textures)
    => UtxWriter.ToBytes(new UtxFile { FileVersion = version, Textures = textures });

  private static UtxTexture _Texture(byte format, int width, int height, byte[] data, byte[]? palette = null, bool masked = false)
    => new() { Name = "Tex", Format = format, Masked = masked, Palette = palette, Mips = [new UtxMip(width, height, data)] };

  private static byte[] _Decode(ushort version, UtxTexture texture) => UtxFile.ToRawImage(UtxReader.FromBytes(_Bytes(version, texture))).PixelData;

  private static byte[] _Palette() {
    var palette = new byte[256 * 4];
    for (var i = 0; i < 256; ++i) {
      palette[i * 4] = (byte)i;
      palette[i * 4 + 1] = (byte)(255 - i);
      palette[i * 4 + 2] = 7;
      palette[i * 4 + 3] = 99;
    }

    return palette;
  }

  [Test]
  [Category("Unit")]
  public void Header_SummaryTablesAndDetection() {
    var bytes = _Bytes(UtxFile.DefaultVersion, _Texture(5, 2, 1, [1, 2, 3, 4, 5, 6, 7, 8]));
    var file = UtxReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x83, 0x2A, 0x9E }));
      Assert.That(BitConverter.ToUInt16(bytes, 4), Is.EqualTo(128));
      Assert.That(BitConverter.ToUInt16(bytes, 6), Is.EqualTo(29));
      Assert.That(BitConverter.ToInt32(bytes, 20), Is.EqualTo(1), "export count");
      Assert.That(BitConverter.ToInt32(bytes, 28), Is.EqualTo(3), "import count");
      Assert.That((file.FileVersion, file.LicenseeVersion, file.IsEngine1), Is.EqualTo(((ushort)128, (ushort)29, false)));
      Assert.That(file.Textures[0].Name, Is.EqualTo("Tex"));
      Assert.That((file.Textures[0].Mips[0].Width, file.Textures[0].Mips[0].WidthBits), Is.EqualTo((2, (byte)1)));
      Assert.That(UtxFile.MatchesSignature(bytes), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Utx));
      Assert.That(UtxFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignFiles_AreNotTakenForUtx() {
    var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(new byte[200]).ToArray();
    var ue3 = _Bytes(UtxFile.DefaultVersion, _Texture(5, 1, 1, new byte[4]));
    BitConverter.GetBytes((ushort)868).CopyTo(ue3, 4);
    Assert.Multiple(() => {
      Assert.That(UtxFile.MatchesSignature(png), Is.False);
      Assert.That(UtxFile.MatchesSignature(new byte[64]), Is.False);
      Assert.That(UtxFile.MatchesSignature(ue3), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(png), Is.EqualTo(ImageFormat.Png));
      Assert.That(() => UtxReader.FromBytes(ue3), Throws.TypeOf<NotSupportedException>().With.Message.Contains("Unreal Engine 3"));
    });
  }

  [Test]
  [Category("Unit")]
  public void KillingFloorTag_IsReadAndWrittenBack() {
    var bytes = _Bytes(UtxFile.DefaultVersion, _Texture(5, 1, 1, [1, 2, 3, 4]));
    bytes[0] = 0xC2;
    var file = UtxReader.FromBytes(bytes);
    var other = (byte[])bytes.Clone();
    other[0] = 0xC3;
    Assert.Multiple(() => {
      Assert.That(UtxFile.MatchesSignature(bytes), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Utx));
      Assert.That(file.PackageTag, Is.EqualTo(UtxFile.KillingFloorTag));
      Assert.That(UtxFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 3, 2, 1, 4 }));
      Assert.That(UtxWriter.ToBytes(file), Is.EqualTo(bytes));
      Assert.That(UtxFile.MatchesSignature(other), Is.False);
      Assert.That(() => UtxReader.FromBytes(other), Throws.InstanceOf<InvalidDataException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void PackageWithoutTextures_IsRefused() {
    var bytes = _Bytes(UtxFile.DefaultVersion, _Texture(5, 1, 1, new byte[4]));
    var exportOffset = BitConverter.ToInt32(bytes, 24);
    bytes[exportOffset] = 0x83; // class -3: the export now claims to be a Palette
    Assert.That(() => UtxReader.FromBytes(bytes), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("no Texture"));
  }

  [TestCase((byte)5, new byte[] { 0x30, 0x20, 0x10, 0x40 }, new byte[] { 0x10, 0x20, 0x30, 0x40 })]
  [TestCase((byte)4, new byte[] { 0x30, 0x20, 0x10 }, new byte[] { 0x10, 0x20, 0x30, 255 })]
  [TestCase((byte)9, new byte[] { 0x55 }, new byte[] { 0x55, 0x55, 0x55, 255 })]
  [Category("Unit")]
  public void Engine2_PlainTexels(byte format, byte[] texel, byte[] expected)
    => Assert.That(_Decode(UtxFile.DefaultVersion, _Texture(format, 1, 1, texel)), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void Engine2_P8_KeepsPaletteAlphaButClearsEntryZero() {
    var pixels = _Decode(UtxFile.DefaultVersion, _Texture(0, 2, 1, [0, 3], _Palette()));
    Assert.That(pixels, Is.EqualTo(new byte[] { 0, 255, 7, 0, 3, 252, 7, 99 }));
  }

  [Test]
  [Category("Unit")]
  public void Engine1_P8_IsOpaqueUnlessMasked() {
    var plain = _Decode(69, _Texture(0, 2, 1, [0, 3], _Palette()));
    var masked = _Decode(69, _Texture(0, 2, 1, [0, 3], _Palette(), masked: true));
    Assert.Multiple(() => {
      Assert.That(plain, Is.EqualTo(new byte[] { 0, 255, 7, 255, 3, 252, 7, 255 }));
      Assert.That(masked, Is.EqualTo(new byte[] { 0, 255, 7, 0, 3, 252, 7, 255 }));
      Assert.That(UtxReader.FromBytes(_Bytes(69, _Texture(0, 1, 1, [0], _Palette(), masked: true))).Textures[0].Masked, Is.True);
    });
  }

  [TestCase((ushort)69, (byte)6)]
  [TestCase((ushort)128, (byte)7)]
  [Category("Unit")]
  public void Dxt3Code_DependsOnEngineGeneration(ushort version, byte format) {
    // Explicit alpha all 0xF, colour block pure green.
    byte[] block = [.. Enumerable.Repeat((byte)0xFF, 8), 0xE0, 0x07, 0xE0, 0x07, 0, 0, 0, 0];
    Assert.That(_Decode(version, _Texture(format, 4, 4, block)).AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
  }

  [TestCase((ushort)128, (byte)3)]
  [TestCase((ushort)128, (byte)8)]
  [TestCase((ushort)128, (byte)13)]
  [TestCase((ushort)128, (byte)14)]
  [TestCase((ushort)63, (byte)3)]
  [TestCase((ushort)69, (byte)7)]
  [Category("Unit")]
  public void BlockFormats_Decode(ushort version, byte format) {
    var size = format is 3 ? 8 : 16;
    var pixels = _Decode(version, _Texture(format, 4, 4, new byte[size]));
    Assert.That(pixels, Has.Length.EqualTo(64));
  }

  [TestCase((byte)1, "RGBA7")]
  [TestCase((byte)2, "RGB16")]
  [TestCase((byte)6, "NODATA")]
  [TestCase((byte)10, "G16")]
  [TestCase((byte)11, "RRRGGGBBB")]
  [TestCase((byte)12, "CxV8U8")]
  [Category("Unit")]
  public void UnsupportedEngine2Formats_AreRefusedByName(byte format, string name) {
    var file = UtxReader.FromBytes(_Bytes(UtxFile.DefaultVersion, _Texture(format, 1, 1, new byte[4])));
    Assert.That(() => UtxFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains(name));
  }

  [Test]
  [Category("Unit")]
  public void EmptyLargestLevels_AreSkipped() {
    var texture = new UtxTexture { Name = "T", Format = 9, Mips = [new UtxMip(4, 4, []), new UtxMip(2, 2, [1, 2, 3, 4])] };
    var image = UtxFile.ToRawImage(UtxReader.FromBytes(_Bytes(UtxFile.DefaultVersion, texture)));
    Assert.That((image.Width, image.Height, image.PixelData[12]), Is.EqualTo((2, 2, (byte)4)));
  }

  [Test]
  [Category("Unit")]
  public void SharedPalette_IsWrittenOnce() {
    var palette = _Palette();
    var a = _Texture(0, 1, 1, [1], palette) with { Name = "A", PaletteName = "Pal" };
    var b = _Texture(0, 1, 1, [2], palette) with { Name = "B", PaletteName = "Pal" };
    var bytes = _Bytes(UtxFile.DefaultVersion, a, b);
    var file = UtxReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(BitConverter.ToInt32(bytes, 20), Is.EqualTo(3));
      Assert.That(UtxFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(file.Textures.Select(t => t.PaletteName), Is.EqualTo(new[] { "Pal", "Pal" }));
      Assert.That(UtxFile.ToRawImage(file, 1).PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 2, 253, 7 }));
    });
  }

  [TestCase((ushort)61)]
  [TestCase((ushort)63)]
  [TestCase((ushort)69)]
  [TestCase((ushort)128)]
  [Category("Unit")]
  public void RoundTrip_AcrossVersions(ushort version) {
    var image = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = Enumerable.Range(0, 24).Select(i => (byte)(i * 9)).ToArray() };
    var file = UtxFile.FromRawImage(image) with { FileVersion = version };
    var bytes = UtxWriter.ToBytes(file);
    var read = UtxReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(read.FileVersion, Is.EqualTo(version));
      Assert.That(UtxFile.ToRawImage(read).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(UtxWriter.ToBytes(read), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void LazyArraySkip_PointsPastTheTexels() {
    var bytes = _Bytes(UtxFile.DefaultVersion, _Texture(9, 2, 2, [1, 2, 3, 4]));
    var at = bytes.AsSpan().IndexOf(new byte[] { 4, 1, 2, 3, 4 }) ;
    Assert.That(BitConverter.ToInt32(bytes, at - 4), Is.EqualTo(at + 5));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Bytes(UtxFile.DefaultVersion, _Texture(5, 2, 2, new byte[16]));
    for (var length = 0; length < bytes.Length; length += 5)
      Assert.That(() => UtxReader.FromBytes(bytes[..length]), Throws.InstanceOf<InvalidDataException>(), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizes_AreRefusedBeforeAllocating() {
    var bytes = _Bytes(UtxFile.DefaultVersion, _Texture(5, 1, 1, new byte[4]));
    var manyNames = (byte[])bytes.Clone();
    BitConverter.GetBytes(0x7FFFFFFF).CopyTo(manyNames, 12);
    var hugeLevel = (byte[])bytes.Clone();
    var at = hugeLevel.AsSpan().IndexOf(new byte[] { 4, 0, 0, 0, 0, 1, 0, 0, 0 });
    hugeLevel[at] = 0x7F; // compact index: 63 with continuation …
    hugeLevel[at + 1] = 0xFF;
    hugeLevel[at + 2] = 0xFF;
    hugeLevel[at + 3] = 0xFF;
    hugeLevel[at + 4] = 0x07;
    var giant = _Bytes(UtxFile.DefaultVersion, _Texture(5, 65536, 65536, new byte[4]));
    Assert.Multiple(() => {
      Assert.That(() => UtxReader.FromBytes(manyNames), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => UtxReader.FromBytes(hugeLevel), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => UtxFile.ToRawImage(UtxReader.FromBytes(giant)), Throws.InstanceOf<InvalidDataException>());
    });
  }

  /// <summary>
  /// UE1 bHasComp: the compressed mip array in CompFormat follows the base mips (UE Viewer's
  /// UTexture::Serialize; UT GOTY's S3TC packages are laid out that way). It is written back
  /// only for UE1 file versions.
  /// </summary>
  [TestCase((ushort)61)]
  [TestCase((ushort)69)]
  [Category("Unit")]
  public void Engine1_CompressedMipsFollowTheBaseMips(ushort version) {
    // One DXT1 block: colour0 white, colour1 black, all texels index 0 → white.
    var block = new byte[] { 0xFF, 0xFF, 0x00, 0x00, 0, 0, 0, 0 };
    var texture = _Texture(0, 4, 4, new byte[16], _Palette()) with {
      HasComp = true, CompFormat = 3, CompMips = [new UtxMip(4, 4, block), new UtxMip(2, 2, block), new UtxMip(1, 1, block)],
    };
    var file = UtxReader.FromBytes(_Bytes(version, texture));
    var read = file.Textures[0];
    Assert.Multiple(() => {
      Assert.That(read.HasComp, Is.True);
      Assert.That(read.CompFormat, Is.EqualTo(3));
      Assert.That(read.CompMips.Select(m => (m.Width, m.Height)), Is.EqualTo(new[] { (4, 4), (2, 2), (1, 1) }));
      Assert.That(read.Mips.Single().Data, Is.EqualTo(new byte[16]));
      var compressed = UtxFile.DecodeCompressed(file, 0);
      Assert.That(compressed.PixelData.Take(4), Is.EqualTo(new byte[] { 255, 255, 255, 255 }));
      Assert.That(UtxWriter.ToBytes(file), Is.EqualTo(_Bytes(version, texture)));
    });
    Assert.Throws<InvalidOperationException>(() => UtxFile.DecodeCompressed(UtxReader.FromBytes(_Bytes(version, _Texture(0, 4, 4, new byte[16], _Palette()))), 0));
  }
}

