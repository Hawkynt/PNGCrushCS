using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Bti.Tests;

/// <summary>Nintendo GameCube BTI textures.</summary>
/// <remarks>
/// The two embedded files are synthetic 10×6 pictures: one written by wimgt 2.42a (Wiimms SZS
/// Tools, GPL — run locally, its output is not its code) in RGBA32, one by gclib (MIT) in C8 with an
/// RGB5A3 palette after the texels and two levels. The hashes are of the RGBA pixels those tools'
/// own decoders produced, which this package matches exactly; both files are written back byte for byte.
/// </remarks>
[TestFixture]
public sealed class BtiTests {

  private const string _WIMGT_RGBA32 =
    "BgIACgAGAQEAAAAAAAAAAAAAAAABAQAAAQAAAAAAACAAAP8l/0oAb/8F/yoOT/90/woOL/9U/3kAD/80/1k/fgAAAx0GOglX" +
    "NR04ADtXPjpqOm1XcABzHZ9XojqlHagA/5T/uQDe/wP/mSO+/+P/CDie/8P/6GIN/6P/yH7t/xIMdA+REq4Vy0GRRHRHy0qu" +
    "dq55y3x0f5Gry66usZG0dP8oAE0AAAAAOC3/UgAAAAD/Mv9XAAAAAP83vVwAAAAAGOgbBQAAAABNBVDoAAAAAIIihT8AAAAA" +
    "tz+6IgAAAAD/FP85OF7/g/8ZIz7/Y/+IAAAAAAAAAAAAAAAAAAAAANR015Hart3LCZEMdA/LEq4AAAAAAAAAAAAAAAAAAAAA" +
    "/6iMzf/y/xeMrf/S//f1HAAAAAAAAAAAAAAAAAAAAADgAOMd5jrpVxUdGAAbVx46AAAAAAAAAAAAAAAAAAAAAOA8/2EAAAAA" +
    "/0H/ZgAAAAAAAAAAAAAAAAAAAAAAAAAA7FzveQAAAAAheSRcAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

  private const string _GCLIB_C8_RGB5A3_MM2 =
    "CQAACgAGAAABAgAGAAAAwAAAAAAAAAAIAgAAAAAAACAAAAABAQECAgAAAAEBAQICAQEBAgICAwMBAQECAgIDAwID////////" +
    "AgP///////8DBP///////wME////////AgICAwMDBAQCAgIDAwMEBP////////////////////8EBf///////wQF////////" +
    "/////////////////////wABAQID////AQICAwT///8CAwMEBf///////////////ACD4EAPBHSEQ+WG";

  private static string _Sha(byte[] rgba) => Convert.ToHexString(SHA256.HashData(rgba)).ToLowerInvariant();

  private static byte[] _Level(BtiFile file, int level) {
    var palette = GxTextureCodec.BuildPalette(file.Format, file.PaletteFormat, file.PaletteData, file.PaletteData == null);
    int w = GxTextureCodec.LevelSide(file.Width, level), h = GxTextureCodec.LevelSide(file.Height, level);
    var rgba = new byte[w * h * 4];
    GxTextureCodec.Decode(file.Format, level == 0 ? file.TextureData : file.MipMaps[level - 1], w, h, rgba, palette);
    return rgba;
  }

  [Test]
  [Category("Unit")]
  public void WimgtRgba32_DecodesAsWimgt_AndRewritesIdentically() {
    var bytes = Convert.FromBase64String(_WIMGT_RGBA32);
    var file = BtiReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Format, Is.EqualTo(GxTextureFormat.Rgba8));
      Assert.That((file.Width, file.Height), Is.EqualTo((10, 6)));
      Assert.That((file.MinFilter, file.MagFilter), Is.EqualTo(((byte)1, (byte)1)));
      Assert.That(_Sha(BtiFile.ToRawImage(file).PixelData), Is.EqualTo("93fa97d56aace1ec7cf1e8773f56a8d68fe96c0fc5e9050dbc93e4ed12c4c074"));
      Assert.That(BtiWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void GclibPaletteWithMipmaps_DecodesAsGclib_AndRewritesIdentically() {
    var bytes = Convert.FromBase64String(_GCLIB_C8_RGB5A3_MM2);
    var file = BtiReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Format, Is.EqualTo(GxTextureFormat.C8));
      Assert.That(file.PaletteFormat, Is.EqualTo(GxPaletteFormat.Rgb5A3));
      Assert.That(file.PaletteData, Has.Length.EqualTo(12));
      Assert.That(file.MipMaps, Has.Length.EqualTo(1));
      Assert.That(_Sha(_Level(file, 0)), Is.EqualTo("d38f485a4774e0ba10c5bc2d46c88120b527447777176f687183fe28b136da65"));
      Assert.That(_Sha(_Level(file, 1)), Is.EqualTo("d285aeb2a7f03426a307daa7aaf6788961b9c15fbf37c5f370b8e4518c858a47"));
      Assert.That(BtiWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void IndexedWithoutPalette_IsDrawnAsGreyRamp() {
    var bytes = Convert.FromBase64String(_GCLIB_C8_RGB5A3_MM2);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x0A), 0);
    var raw = BtiFile.ToRawImage(BtiReader.FromSpan(bytes));
    // Texel (0,0) holds index 0 and (4,0) index 1 of 256: black and the second grey step.
    Assert.Multiple(() => {
      Assert.That(raw.PixelData[0], Is.EqualTo(0));
      Assert.That(raw.PixelData[4 * 4], Is.EqualTo(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromRawImage_IsLossless() {
    var image = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Rgba32, PixelData = new byte[60] };
    for (var i = 0; i < 60; ++i)
      image.PixelData[i] = (byte)(i * 41);

    var back = BtiFile.ToRawImage(BtiReader.FromSpan(BtiWriter.ToBytes(BtiFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_Foreign_AndBadFields_AreRefused() {
    var bytes = Convert.FromBase64String(_WIMGT_RGBA32);
    var badFormat = (byte[])bytes.Clone();
    badFormat[0] = 0x07;
    var badLevels = (byte[])bytes.Clone();
    badLevels[0x18] = 9;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => BtiReader.FromSpan(bytes[..^1]));
      Assert.Throws<InvalidDataException>(() => BtiReader.FromSpan(bytes[..0x10]));
      Assert.Throws<InvalidDataException>(() => BtiReader.FromSpan(badFormat));
      Assert.Throws<InvalidDataException>(() => BtiReader.FromSpan(badLevels));
      Assert.Throws<InvalidDataException>(() => BtiReader.FromSpan("\x89PNG\r\n\x1a\n\0\0\0\rIHDR\0\0\0\x10\0\0\0\x10\x08\x06\0\0\0\0\0\0"u8));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = Convert.FromBase64String(_WIMGT_RGBA32);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 1024);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), 1024);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => BtiReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsByExtension() {
    Assert.That(FormatRegistry.DetectFromExtension(".bti"), Is.EqualTo(ImageFormat.Bti));
  }
}
