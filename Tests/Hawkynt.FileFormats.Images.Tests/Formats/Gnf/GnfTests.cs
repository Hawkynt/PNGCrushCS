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
    var data = new byte[256];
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
  public void UnknownModesAndFormats_AreRefusedByName() {
    Assert.Multiple(() => {
      Assert.That(() => _Decode(_Texture(GnfFile.Format8_8_8_8, GnfFile.NumberUnorm, 8, 8, 8, 27, new byte[256])),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("not a PS4 tile mode"));
      Assert.That(() => _Decode(_Texture(13, GnfFile.NumberFloat, 8, 8, 8, GnfFile.TileThin1DThin, new byte[768])),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("96-bit"));
      Assert.That(() => _Decode(_Texture(20, GnfFile.NumberUnorm, 8, 8, 8, GnfFile.TileThin1DThin, new byte[256])),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("depth"));
      Assert.That(() => _Decode(_Texture(GnfFile.FormatBc4, GnfFile.NumberSnorm, 8, 8, 8, GnfFile.TileThin1DThin, new byte[512])),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("signed BC4/BC5"));
    });
  }

  [Test]
  [Category("Unit")]
  public void MacroTiled2DThin_DecodesWhatTheAddressFunctionStored() {
    const int width = 200, height = 100;
    var mode = GnfTiling.Mode(14);
    var level = GnfTiling.Levels(mode, 32, false, width, height, 1, 1, 1, false)[0];
    var rows = Enumerable.Range(0, width * height * 4).Select(static i => (byte)(i * 7 + 1)).ToArray();
    var stored = new byte[level.Size];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      rows.AsSpan((y * width + x) * 4, 4).CopyTo(stored.AsSpan((int)GnfTiling.Offset(mode, level, 32, x, y, 0)));

    var decoded = _Decode(_Texture(GnfFile.Format8_8_8_8, GnfFile.NumberUnorm, width, height, width, 14, stored));
    Assert.That(decoded.PixelData, Is.EqualTo(rows));
  }

  /// <summary>
  /// Element orders of every tile family against hashes captured from a local transliteration of
  /// shadPS4's <c>tiling.comp</c> and <c>ComputeImageSize</c> (GPL-2.0, run outside the repository):
  /// the stored bytes are a fixed pseudo-random sequence, the hash covers every visible element of
  /// every level and slice in row order. Arguments: tile mode, bits per element, width, height, pitch,
  /// levels, array slices, depth, power-of-two padding, total stored bytes, SHA-256. For the PRT 2D/3D
  /// modes (6, 17, 18, 23, 24) the transliteration was run with coordinates folded into one macro tile
  /// only for the plain PRT modes, as addrlib's <c>IsPrtNoRotationTileMode</c> says; shadPS4 folds them
  /// for every PRT mode and gives different hashes there.
  /// </summary>
  [TestCase(14, 32, 100, 70, 100, 1, 1, 1, false, 65536, "4B930049CA0A797EC4BC3F00347CD62A6FAB3971B7C70900AABBA6135CAAFBD8")]
  [TestCase(14, 32, 300, 200, 300, 4, 1, 1, false, 547328, "DF911800F6ABA92243D01E5488A127984FB957FA078D33E1589BA8AA81B0F64B")]
  [TestCase(10, 32, 256, 256, 256, 3, 1, 1, false, 344064, "3C70C1B2E9BA9D288442EC8CD3D7E42533C92E77957DA94065860D9729C20DBA")]
  [TestCase(10, 8, 300, 130, 300, 2, 1, 1, false, 142592, "3FD6D2ABF3B3570E502DE811F70E159613381B80874265226419A5C92BE22B93")]
  [TestCase(14, 16, 200, 300, 200, 3, 2, 1, false, 479232, "7D67CD34836FC497EF23F7494B869C2C721FA81787A2C494AF03940888E8AB6D")]
  [TestCase(14, 64, 128, 128, 128, 2, 1, 1, false, 163840, "63B8D252C21119909E475650F3330CCC2FE7D1BA585ECAF9832EC520EB010904")]
  [TestCase(14, 128, 130, 90, 130, 3, 1, 1, false, 460800, "C863997B8E412E4F38162F82C6BF575DE8E0645750C67AC851086881796B21DB")]
  [TestCase(2, 32, 256, 64, 256, 1, 1, 1, false, 65536, "5404094E47B0451252643EF04F89D33277AE3AB67A4AD308E4107D4833093A32")]
  [TestCase(0, 16, 300, 100, 300, 1, 1, 1, false, 131072, "84F8A4F01012310B83C7438CC094A0A3E1B3C27F1CE76356955F9E6A039EFEF7")]
  [TestCase(4, 64, 64, 64, 64, 2, 1, 1, false, 73728, "E24F19F6349CE7BF81A81C141E41CAB63110978E2FAA81F5E8BA0307EF8BD633")]
  [TestCase(15, 32, 128, 128, 128, 2, 3, 1, false, 245760, "AE5555B42CBA7743BB69D451BC604625878FD81BEC5D0EDD7A36B1CFB56BBE64")]
  [TestCase(16, 32, 200, 200, 200, 2, 1, 1, false, 305408, "13E124DC63625AFE4F4BD836C24D987639BF12E55AFDF9090B3A5D99F7776A26")]
  [TestCase(11, 16, 300, 300, 300, 1, 1, 1, false, 393216, "DD6326C6C0EFC944E6A4043DE4587BB0AEB1C639C78B5573A7C1E692D0B45487")]
  [TestCase(17, 32, 300, 300, 300, 1, 2, 1, false, 1179648, "4A10B2AFF472E901F064C7B3A51091E811DDB770F06D8DCB63947C03A957229E")]
  [TestCase(18, 32, 300, 300, 300, 1, 2, 1, false, 1179648, "4A10B2AFF472E901F064C7B3A51091E811DDB770F06D8DCB63947C03A957229E")]
  [TestCase(6, 32, 300, 300, 300, 1, 1, 1, false, 589824, "58E2E9F4BD9CBBF1DF986401C0ED5B07AFEC6347624BEC49ECE4E07393BC1CDB")]
  [TestCase(20, 32, 128, 64, 128, 2, 1, 8, false, 294912, "E6FE487C835533A1B74CB18BABDB18BD06785E2F0B3D141AD08E9BEF28629CA4")]
  [TestCase(21, 16, 128, 64, 128, 1, 1, 8, false, 131072, "3FDF2B5A7FD618EB2A5DEB84CEBF7E710B7FA9C67BA61665762AAF6ED50B346D")]
  [TestCase(25, 32, 128, 128, 128, 2, 1, 16, false, 1179648, "47843D677EA90CB1215F55A328C521B65F371BF384ECB39079ED2A99DC8B98B8")]
  [TestCase(26, 8, 256, 128, 256, 1, 1, 16, false, 524288, "B145EA4AB8D282FAC1ACCC32280C32DE30589535D251C3A38993AED53DA720B3")]
  [TestCase(22, 32, 160, 160, 160, 1, 1, 4, false, 589824, "6AC6250A54E493A64E0053C3150CBC220B39F6BE871FD829CB9C62828C824CED")]
  [TestCase(23, 64, 160, 160, 160, 1, 1, 4, false, 1179648, "12A9378FAD81D4A6917447C03066BBB9FEB990B078A4871F91B3D691BA5FCA3C")]
  [TestCase(24, 32, 160, 160, 160, 1, 1, 4, false, 589824, "17745401E660853EABD3EA073573597C7FCFBFAB564BBCAF122883D8828CA628")]
  [TestCase(19, 32, 40, 40, 40, 2, 1, 8, false, 60416, "1FD7C67566BF5614F2C048EF0BCC2CED3CE2DD1D74647716435D8E767293B7BC")]
  [TestCase(13, 8, 30, 20, 30, 3, 2, 1, false, 2560, "826A14CAC0E9087348B615F2FEBFBDA68CB6F79932D9329CE49D75C23FA76DC9")]
  [TestCase(13, 128, 100, 60, 100, 4, 1, 1, true, 174080, "6B2DF0C3DCD12295E4C2686F16B654BAB81CA0F4542889EEC85F96085A9E79C2")]
  [TestCase(9, 16, 50, 50, 50, 3, 1, 1, false, 9728, "1822C9C70BCE1403F31560ED78244F275B587C0AC59A359F3AD4DEDADA04E15F")]
  [TestCase(5, 32, 33, 17, 33, 2, 1, 1, false, 4352, "F552458CD57B8013E895F5776EF0724C590F9C0879EFE7C5DD23108C1042839A")]
  [TestCase(8, 8, 37, 9, 37, 3, 1, 1, false, 2816, "4C15B6ECA84A9864F49064812894378BA81900C5013E60820A6F52AB76827F2E")]
  [TestCase(8, 128, 37, 9, 37, 2, 3, 1, true, 55296, "E9EF8FA0548263C41355E24ADF11D60895615E82A4FCF0F8F7873DC941AEC98F")]
  [TestCase(14, 32, 300, 200, 300, 6, 6, 1, true, 4193280, "D9777E7ED001CEFEEBE72ADEDD1CCF169F0788C0E1F4B59972066118D15C3BAA")]
  [Category("Unit")]
  public void Tiling_MatchesTheCapturedOracle(int tileMode, int bits, int width, int height, int pitch, int levelCount, int layers, int depth, bool pow2, long total, string sha256) {
    var mode = GnfTiling.Mode(tileMode);
    var levels = GnfTiling.Levels(mode, bits, false, pitch, height, depth, layers, levelCount, pow2);
    var stored = levels[^1].Offset + levels[^1].Size;
    var data = new byte[stored];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)((long)i * 2654435761L >> 13);

    var bytes = bits / 8;
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (var level = 0; level < levels.Length; ++level) {
      int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
      var slices = depth > 1 ? Math.Max(1, depth >> level) : layers;
      for (var slice = 0; slice < slices; ++slice)
      for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x)
        hash.AppendData(data, (int)(levels[level].Offset + GnfTiling.Offset(mode, levels[level], bits, x, y, slice)), bytes);
    }

    Assert.Multiple(() => {
      Assert.That(stored, Is.EqualTo(total));
      Assert.That(Convert.ToHexString(hash.GetHashAndReset()), Is.EqualTo(sha256));
    });
  }

  /// <summary>Macro tile extents computed from the bank tables, against shadPS4's precomputed table (tile.h, single sample).</summary>
  [TestCase(14, 8, 256, 128)]
  [TestCase(14, 32, 128, 64)]
  [TestCase(14, 128, 64, 64)]
  [TestCase(0, 128, 256, 128)]
  [TestCase(4, 128, 64, 64)]
  [TestCase(6, 8, 256, 256)]
  [TestCase(16, 32, 128, 128)]
  [TestCase(20, 8, 128, 64)]
  [TestCase(25, 16, 64, 64)]
  [Category("Unit")]
  public void MacroTileExtents_MatchTheReferenceTable(int tileMode, int bits, int width, int height) {
    var info = GnfTiling.MacroInfo(GnfTiling.Mode(tileMode), bits);
    Assert.That((info.MacroTileWidth, info.MacroTileHeight), Is.EqualTo((width, height)));
  }

  [Test]
  [Category("Unit")]
  public void MipLevelsSlicesAndCubeFaces_AreSeparatePictures() {
    // 8×8 8_8_8_8 cube map, two levels, linear aligned: level 0 is 16×8 elements per face, level 1 16×4.
    var mode = GnfTiling.Mode(GnfFile.TileDisplayLinearAligned);
    var levels = GnfTiling.Levels(mode, 32, false, 8, 8, 1, 6, 2, false);
    var data = new byte[levels[1].Offset + levels[1].Size];
    for (var face = 0; face < 6; ++face) {
      data[levels[0].Offset + face * levels[0].SliceBytes] = (byte)(10 + face);
      data[levels[1].Offset + face * levels[1].SliceBytes] = (byte)(20 + face);
    }

    var texture = new GnfTexture {
      Descriptor = GnfTexture.Build(GnfFile.Format8_8_8_8, GnfFile.NumberUnorm, 8, 8, 8, GnfFile.TileDisplayLinearAligned, [4, 5, 6, 7], (uint)data.Length, 2, 1, GnfTexture.ResourceTypeCube),
      Data = data,
    };
    var file = GnfReader.FromBytes(GnfWriter.ToBytes(new GnfFile { Version = 2, Alignment = 8, Textures = [texture], UserData = [] }));
    Assert.Multiple(() => {
      Assert.That(GnfFile.ImageCount(file), Is.EqualTo(12));
      Assert.That(GnfFile.ToRawImage(file, 5).PixelData[0], Is.EqualTo(15));
      Assert.That(GnfFile.ToRawImage(file, 6).Width, Is.EqualTo(4));
      Assert.That(GnfFile.ToRawImage(file, 11).PixelData[0], Is.EqualTo(25));
    });
  }

  [Test]
  [Category("Unit")]
  public void VolumeLevels_HalveTheDepth() {
    var mode = GnfTiling.Mode(19);
    var levels = GnfTiling.Levels(mode, 32, false, 16, 16, 8, 1, 2, false);
    var texture = new GnfTexture {
      Descriptor = GnfTexture.Build(GnfFile.Format8_8_8_8, GnfFile.NumberUnorm, 16, 16, 16, 19, [4, 5, 6, 7], 0, 2, 8, GnfTexture.ResourceType3D),
      Data = new byte[levels[1].Offset + levels[1].Size],
    };
    var file = new GnfFile { Version = 2, Alignment = 8, Textures = [texture], UserData = [] };
    Assert.That(GnfFile.ImageCount(file), Is.EqualTo(8 + 4));
  }

  [TestCase(2, 7, new byte[] { 0x00, 0x3C }, new[] { 4, 0, 0, 1 }, 1f, 0f)]
  [TestCase(2, 1, new byte[] { 0x00, 0x80 }, new[] { 4, 0, 0, 1 }, -1f, 0f)]
  [TestCase(2, 5, new byte[] { 0xFE, 0xFF }, new[] { 4, 0, 0, 1 }, -2f, 0f)]
  [TestCase(4, 7, new byte[] { 0x00, 0x00, 0x80, 0xBF }, new[] { 4, 0, 0, 1 }, -1f, 0f)]
  [TestCase(4, 4, new byte[] { 0x2A, 0x00, 0x00, 0x00 }, new[] { 4, 0, 0, 1 }, 42f, 0f)]
  [TestCase(5, 7, new byte[] { 0x00, 0x38, 0x00, 0x40 }, new[] { 4, 5, 0, 1 }, 0.5f, 2f)]
  [TestCase(1, 1, new byte[] { 0x81 }, new[] { 4, 0, 0, 1 }, -1f, 0f)]
  [TestCase(3, 5, new byte[] { 0xFF, 0x05 }, new[] { 4, 5, 0, 1 }, -1f, 5f)]
  [Category("Unit")]
  public void WideAndSignedFormats_DecodeToFloats(int format, int number, byte[] texel, int[] dstSel, float red, float green) {
    var data = new byte[256 * texel.Length];
    texel.CopyTo(data, 0);
    var decoded = _Decode(_Texture(format, number, 1, 1, 1, GnfFile.TileDisplayLinearAligned, data, dstSel));
    Assert.Multiple(() => {
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.RgbaF32));
      Assert.That(BitConverter.ToSingle(decoded.PixelData, 0), Is.EqualTo(red));
      Assert.That(BitConverter.ToSingle(decoded.PixelData, 4), Is.EqualTo(green));
      Assert.That(BitConverter.ToSingle(decoded.PixelData, 12), Is.EqualTo(1f));
    });
  }

  [Test]
  [Category("Unit")]
  public void PackedFloatFormats_Decode() {
    // 10_11_11 FLOAT: X = 1.0 (11-bit: exponent 15), Y = 2.0 (exponent 16), Z = 0.5 (10-bit: exponent 14).
    var packed = 15u << 6 | (16u << 6) << 11 | (14u << 5) << 22;
    var shared = 24u << 27 | 256u | 128u << 9;   // 5_9_9_9: mantissas 256, 128, 0 at scale 2^(24−15−9) = 1
    var data = new byte[256 * 4];
    BitConverter.GetBytes(packed).CopyTo(data, 0);
    var floats = _Decode(_Texture(6, GnfFile.NumberFloat, 1, 1, 1, GnfFile.TileDisplayLinearAligned, data)).PixelData;
    BitConverter.GetBytes(shared).CopyTo(data, 0);
    var e5 = _Decode(_Texture(34, GnfFile.NumberFloat, 1, 1, 1, GnfFile.TileDisplayLinearAligned, data)).PixelData;
    Assert.Multiple(() => {
      Assert.That((BitConverter.ToSingle(floats, 0), BitConverter.ToSingle(floats, 4), BitConverter.ToSingle(floats, 8)), Is.EqualTo((1f, 2f, 0.5f)));
      Assert.That((BitConverter.ToSingle(e5, 0), BitConverter.ToSingle(e5, 4), BitConverter.ToSingle(e5, 8)), Is.EqualTo((256f, 128f, 0f)));
    });
  }

  [Test]
  [Category("Unit")]
  public void SixteenBitUnorm_DecodesToRgba64() {
    var data = new byte[256 * 8];
    byte[] texel = [0x34, 0x12, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x80];
    texel.CopyTo(data, 0);
    var decoded = _Decode(_Texture(12, GnfFile.NumberUnorm, 1, 1, 1, GnfFile.TileDisplayLinearAligned, data));
    Assert.Multiple(() => {
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Rgba64));
      Assert.That(decoded.PixelData, Is.EqualTo(new byte[] { 0x12, 0x34, 0xFF, 0xFF, 0x00, 0x00, 0x80, 0x00 }));
    });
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

  /// <summary>
  /// Every mip level of the same two real files. Each decoded level was compared with a box-filtered
  /// reduction of the repository's BMP: mean absolute error 0.06–5.8 of 255 for the BC3 file and
  /// 0–1.8 for the 8_8_8_8 file, where a wrong level offset gives noise. Hashes of levels 1, 5 and 9.
  /// </summary>
  [TestCase("icelogo-color.gnf", "034574CD5804434321595ED69786D63E59BAEA64A56B0015372137D45E3DCEEE", "9E08D9169D7DBB94EF190FD9861876170263E75542FBA3F589E1B6099E63A150", "279D331FF818DB19A0BD39E6C9D6FD7786802E9C8581E16129B4A217C5C95CA9")]
  [TestCase("icelogo-normal.gnf", "8D8C3736396CE9C84F8E7BE88D523BB94DCF1674B6CD3A39A0AF15E8279DC80A", "28FFE759005C75E8EE6B863E6BA5C2989726A2A49AF59CA800FAF9E2F9C8B6D5", "ACD3DB9A7E447EB68832BE9EA452BB6A217BC90B22B88DE6394BF23F8A0270F4")]
  [Category("Unit")]
  public void RealSamples_MipLevelsDecodeToCapturedHashes(string name, string level1, string level5, string level9) {
    var folder = Environment.GetEnvironmentVariable("SONY_TEXTURE_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, name);
    if (path == null || !File.Exists(path))
      Assert.Ignore("SONY_TEXTURE_SAMPLES does not point at the GameEngineFromScratch textures.");

    var file = GnfReader.FromFile(new FileInfo(path));
    string Hash(int index) => Convert.ToHexString(SHA256.HashData(GnfFile.ToRawImage(file, index).PixelData));
    Assert.Multiple(() => {
      Assert.That(GnfFile.ImageCount(file), Is.EqualTo(10));
      Assert.That(GnfFile.ToRawImage(file, 9).Width, Is.EqualTo(1));
      Assert.That((Hash(1), Hash(5), Hash(9)), Is.EqualTo((level1, level5, level9)));
    });
  }
}
