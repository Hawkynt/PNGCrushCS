using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gnf.Tests;

[TestFixture]
public sealed class GnfTests {

  private static GnfTexture _Texture(int format, int number, int width, int height, int pitch, int tileMode, byte[] data, int[]? dstSel = null)
    => new() { Descriptor = GnfTexture.Build(format, number, width, height, pitch, tileMode, dstSel ?? [4, 5, 6, 7], (uint)data.Length), Data = data };

  private static RawImage _Decode(GnfTexture texture) {
    var bytes = GnfWriter.ToBytes(new GnfFile { Version = 2, Alignment = 8, Textures = [texture], UserData = [] });
    return GnfFile.ToRawImage(GnfReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void Header_AndDescriptorFields() {
    var texture = _Texture(GnfFile.FormatBc3, GnfFile.NumberSrgb, 512, 256, 512, GnfFile.TileThin1DThin, new byte[512 * 256], [6, 5, 4, 7]);
    var bytes = GnfWriter.ToBytes(new GnfFile { Version = 2, Alignment = 8, Textures = [texture], UserData = "USER"u8.ToArray() });
    var read = GnfReader.FromBytes(bytes).Textures[0];
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo("GNF "u8.ToArray()));
      Assert.That(BitConverter.ToUInt32(bytes, 4), Is.EqualTo(0xF8u));
      Assert.That((bytes[8], bytes[9], bytes[10]), Is.EqualTo(((byte)2, (byte)1, (byte)8)));
      Assert.That(BitConverter.ToUInt32(bytes, 12), Is.EqualTo((uint)bytes.Length));
      Assert.That((read.DataFormat, read.NumberFormat, read.Width, read.Height, read.Pitch), Is.EqualTo((37, 9, 512, 256, 512)));
      Assert.That((read.DstSel(0), read.DstSel(1), read.DstSel(2), read.DstSel(3)), Is.EqualTo((6, 5, 4, 7)));
      Assert.That((read.TileMode, read.ResourceType, read.StoredSize), Is.EqualTo((13, 9, 512u * 256)));
      Assert.That(GnfReader.FromBytes(bytes).UserData.AsSpan(0, 4).ToArray(), Is.EqualTo("USER"u8.ToArray()));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Gnf));
      Assert.That(GnfFile.ReadImageInfo(bytes)!.Value.Width, Is.EqualTo(512));
    });
  }

  /// <summary>The descriptor of the real icelogo-color.gnf, decoded field by field.</summary>
  [Test]
  [Category("Unit")]
  public void Descriptor_OfAKnownFile() {
    var texture = new GnfTexture { Descriptor = [0, 0x26500008, 0x007FC1FF, 0x96D90FAC, 0x003FE000, 0, 0, 0x00056800] };
    Assert.Multiple(() => {
      Assert.That((texture.DataFormat, texture.NumberFormat), Is.EqualTo((GnfFile.FormatBc3, GnfFile.NumberSrgb)));
      Assert.That((texture.Width, texture.Height, texture.Pitch), Is.EqualTo((512, 512, 512)));
      Assert.That((texture.TileMode, texture.LastLevel, texture.ResourceType), Is.EqualTo((13, 9, 9)));
      Assert.That(texture.StoredSize, Is.EqualTo(0x56800u));
    });
  }

  [TestCase(GnfFile.Format8_8_8_8, new byte[] { 1, 2, 3, 4 }, new[] { 4, 5, 6, 7 }, new byte[] { 1, 2, 3, 4 })]
  [TestCase(GnfFile.Format8_8_8_8, new byte[] { 1, 2, 3, 4 }, new[] { 6, 5, 4, 7 }, new byte[] { 3, 2, 1, 4 })]
  [TestCase(GnfFile.Format8_8_8_8, new byte[] { 1, 2, 3, 4 }, new[] { 4, 4, 4, 1 }, new byte[] { 1, 1, 1, 255 })]
  [TestCase(GnfFile.Format8, new byte[] { 9 }, new[] { 4, 4, 4, 1 }, new byte[] { 9, 9, 9, 255 })]
  [TestCase(GnfFile.Format8_8, new byte[] { 9, 8 }, new[] { 4, 5, 0, 1 }, new byte[] { 9, 8, 0, 255 })]
  [TestCase(GnfFile.Format5_6_5, new byte[] { 0x1F, 0x00 }, new[] { 4, 5, 6, 1 }, new byte[] { 255, 0, 0, 255 })]
  [TestCase(GnfFile.Format4_4_4_4, new byte[] { 0x0F, 0xF0 }, new[] { 4, 5, 6, 7 }, new byte[] { 255, 0, 0, 255 })]
  [Category("Unit")]
  public void PlainFormats_RouteComponentsByDestinationSelect(int format, byte[] texel, int[] dstSel, byte[] rgba) {
    var data = new byte[8 * texel.Length];
    texel.CopyTo(data, 0);
    var decoded = _Decode(_Texture(format, GnfFile.NumberUnorm, 1, 1, 8, GnfFile.TileDisplayLinearAligned, data, dstSel));
    Assert.That(decoded.PixelData, Is.EqualTo(rgba));
  }

  [TestCase(GnfFile.TileThin1DThin, (int)TextureSwizzle.GcnMicroTileType.NonDisplayable)]
  [TestCase(GnfFile.TileDepth1DThin, (int)TextureSwizzle.GcnMicroTileType.NonDisplayable)]
  [TestCase(GnfFile.TileDisplay1DThin, (int)TextureSwizzle.GcnMicroTileType.Displayable)]
  [Category("Unit")]
  public void OneDThin_ReordersMicroTiles(int tileMode, int type) {
    const int width = 16, height = 16;
    var rows = Enumerable.Range(0, width * height * 4).Select(static i => (byte)(i * 5 + 3)).ToArray();
    var stored = new byte[rows.Length];
    TextureSwizzle.FromRows(rows, stored, width, height, 4, (x, y) => TextureSwizzle.Gcn1DThinIndex(x, y, width, 32, (TextureSwizzle.GcnMicroTileType)type));
    var decoded = _Decode(_Texture(GnfFile.Format8_8_8_8, GnfFile.NumberUnorm, width, height, width, tileMode, stored));
    Assert.That(decoded.PixelData, Is.EqualTo(rows));
  }

  [Test]
  [Category("Unit")]
  public void Bc1_OneDThinOverBlocks() {
    // 32×32 texels = 8×8 blocks = one micro tile; block (1, 0) red.
    var stored = new byte[64 * 8];
    byte[] red = [0x00, 0xF8, 0x00, 0x00, 0, 0, 0, 0];
    red.CopyTo(stored, TextureSwizzle.Gcn1DThinIndex(1, 0, 8, 64, TextureSwizzle.GcnMicroTileType.NonDisplayable) * 8);
    var decoded = _Decode(_Texture(GnfFile.FormatBc1, GnfFile.NumberUnorm, 32, 32, 32, GnfFile.TileThin1DThin, stored)).PixelData;
    Assert.Multiple(() => {
      Assert.That(decoded[4 * 4], Is.EqualTo(255));
      Assert.That(decoded[0], Is.EqualTo(0));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughRawImage() {
    var pixels = Enumerable.Range(0, 5 * 3 * 4).Select(static i => (byte)(i * 11)).ToArray();
    var image = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Rgba32, PixelData = pixels };
    var back = GnfFile.ToRawImage(GnfReader.FromBytes(GnfWriter.ToBytes(GnfFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedForeignAndAbsurdInput_IsRefused() {
    var bytes = GnfWriter.ToBytes(GnfFile.FromRawImage(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgba32, PixelData = new byte[256] }));
    var huge = (byte[])bytes.Clone();
    huge[0x18] = 0xFF;
    huge[0x19] = 0xFF;
    huge[0x1A] = 0xFF;
    huge[0x1B] = 0x0F;
    var noHeader = (byte[])bytes.Clone();
    noHeader[4] = 0xFF;
    noHeader[5] = 0xFF;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => GnfReader.FromBytes(bytes[..40]));
      Assert.Throws<InvalidDataException>(() => GnfReader.FromBytes(noHeader));
      Assert.Throws<InvalidDataException>(() => GnfReader.FromBytes("GXT\0"u8.ToArray().Concat(new byte[60]).ToArray()));
      Assert.Throws<InvalidDataException>(() => GnfFile.ToRawImage(GnfReader.FromBytes(huge)));
      Assert.Throws<InvalidDataException>(() => GnfFile.ToRawImage(GnfReader.FromBytes(bytes[..(bytes.Length - 64)])));
    });
  }

  [Test]
  [Category("Unit")]
  public void MacroTiledModes_AreRefusedByName() {
    var texture = _Texture(GnfFile.Format8_8_8_8, GnfFile.NumberUnorm, 8, 8, 8, 14, new byte[256]);
    Assert.That(() => _Decode(texture), Throws.TypeOf<NotSupportedException>().With.Message.Contains("macro-tiled"));
  }

  /// <summary>
  /// Real files from netwarm007/GameEngineFromScratch (MIT), Asset/Textures; set
  /// <c>SONY_TEXTURE_SAMPLES</c> to a folder holding them. Both are thin-1D-thin tiled; the decodes
  /// were compared with the repository's BMPs of the same pictures (BC3 colour file: mean absolute
  /// error 0.06 of 255; uncompressed 8_8_8_8 normal map: identical). The hashes are of those decodes.
  /// </summary>
  [TestCase("icelogo-color.gnf", 512, 512, "25E535E44CCFEA7CF47C04F68F9FF43DA0556140C3C8E29AF8FA3A82CF3D4239")]
  [TestCase("icelogo-normal.gnf", 512, 512, "87BC1DBBCF4DB6A2046042F51D474AF7C6CA4EA2B4EA8D452EC0E19A4125D27C")]
  [Category("Unit")]
  public void RealSamples_DecodeToCapturedHashes(string name, int width, int height, string sha256) {
    var folder = Environment.GetEnvironmentVariable("SONY_TEXTURE_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, name);
    if (path == null || !File.Exists(path))
      Assert.Ignore("SONY_TEXTURE_SAMPLES does not point at the GameEngineFromScratch textures.");

    var image = GnfFile.ToRawImage(GnfReader.FromFile(new FileInfo(path)));
    var hash = Convert.ToHexString(SHA256.HashData(image.PixelData));
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((width, height)));
      Assert.That(hash, Is.EqualTo(sha256));
    });
  }
}
