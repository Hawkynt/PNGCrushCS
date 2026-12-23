using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Bclim;
using FileFormat.Bclim.Tests;
using FileFormat.Core;
using FileFormat.Gx2;
using FileFormat.PicaTexture;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Bflim.Tests;

[TestFixture]
public sealed class BflimTests {

  private static byte[] _Unzip(string base64) {
    using var input = new GZipStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
    using var output = new MemoryStream();
    input.CopyTo(output);
    return output.ToArray();
  }

  /// <summary>The 40x24 gradient the BFLIM Extractor fixtures were made from.</summary>
  private static byte[] _Gradient40x24() {
    var data = new byte[40 * 24 * 4];
    for (var y = 0; y < 24; ++y)
      for (var x = 0; x < 40; ++x) {
        var i = (y * 40 + x) * 4;
        data[i] = (byte)(x * 6);
        data[i + 1] = (byte)(y * 10);
        data[i + 2] = (byte)(x * y * 3 + 17);
        data[i + 3] = (byte)(255 - 5 * (x + y));
      }

    return data;
  }

  private static RawImage _Picture(int width, int height, bool alpha) {
    var data = new byte[width * height * 4];
    for (var i = 0; i < width * height; ++i) {
      data[i * 4] = (byte)(i * 7);
      data[i * 4 + 1] = (byte)(i * 3 + 5);
      data[i * 4 + 2] = (byte)(i * 11);
      data[i * 4 + 3] = alpha ? (byte)(i * 13) : (byte)255;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = data };
  }

  [TestCase(nameof(BflimExtractorFixtures.Rgba8Tm4S6), Gx2TileMode.Tiled2DThin1, 0x600u)]
  [TestCase(nameof(BflimExtractorFixtures.Rgba8Tm1), Gx2TileMode.LinearAligned, 0u)]
  public void WiiURgba8_DecodesToTheSourcePicture(string name, Gx2TileMode tileMode, uint swizzle) {
    var fixture = name == nameof(BflimExtractorFixtures.Rgba8Tm1) ? BflimExtractorFixtures.Rgba8Tm1 : BflimExtractorFixtures.Rgba8Tm4S6;
    var file = BflimFile.FromSpan(_Unzip(fixture));
    Assert.Multiple(() => {
      Assert.That(file.IsBigEndian, Is.True);
      Assert.That(file.FormatCode, Is.EqualTo(9));
      Assert.That(file.TileMode, Is.EqualTo(tileMode));
      Assert.That(file.Swizzle, Is.EqualTo(swizzle));
      Assert.That(file.Version, Is.EqualTo(0x02020000u));
    });

    var image = BflimFile.ToRawImage(file);
    Assert.That((image.Width, image.Height), Is.EqualTo((40, 24)));
    Assert.That(image.PixelData, Is.EqualTo(_Gradient40x24()));
  }

  /// <summary>Block data untiled from the Wii U files must be the blocks of the DDS BFLIM Extractor was given.</summary>
  [TestCase(nameof(BflimExtractorFixtures.Bc1Default), 0x31u, "6d0e0ed074fc992d7e62aff77ba19f6d62f1d7baadaa8f0bebe5380ad0765ed5")]
  [TestCase(nameof(BflimExtractorFixtures.Bc3Tm2), 0x33u, "5843a22dce767a7d0f8971c38df55198bc7064a16f552ae38ecd04f9217b3fa1")]
  public void WiiUBlocks_UntileToTheDdsBlocks(string name, uint format, string expected) {
    var fixture = name == nameof(BflimExtractorFixtures.Bc1Default) ? BflimExtractorFixtures.Bc1Default : BflimExtractorFixtures.Bc3Tm2;
    var file = BflimFile.FromSpan(_Unzip(fixture));
    Assert.That(BflimFile.Gx2Format(file.FormatCode)!.Value.Format, Is.EqualTo(format));
    var linear = Gx2SurfaceDecoder.UntileLevel(file.Data, format, file.TileMode, file.Swizzle, file.Width, file.Height, 1, 0, false, false);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(linear)), Is.EqualTo(expected));
    Assert.That(BflimFile.ToRawImage(file).PixelData, Has.Length.EqualTo(40 * 24 * 4));
  }

  [Test]
  public void WiiUFile_SurvivesReadAndWriteByteForByte() {
    var data = _Unzip(BflimExtractorFixtures.Rgba8Tm4S6);
    Assert.That(BflimFile.ToBytes(BflimFile.FromSpan(data)), Is.EqualTo(data));
  }

  /// <summary>A 3DS BFLIM is a BCLIM with another footer magic: the bclimtool texels must decode the same.</summary>
  private static string[] _BclimToolFormats => BclimToolFixtures.Files.Select(f => f.Format).ToArray();

  [TestCaseSource(nameof(_BclimToolFormats))]
  public void ThreeDsFile_DecodesLikeTheSameBclim(string formatName) {
    var bclim = BclimFile.FromSpan(Convert.FromBase64String(BclimToolFixtures.Files.Single(f => f.Format == formatName).Base64));
    var format = bclim.Format;
    var data = BflimFile.ToBytes(new BflimFile {
      Width = bclim.Width,
      Height = bclim.Height,
      Alignment = BflimFile.Default3dsAlignment,
      FormatCode = BclimFile.CodeFromFormat(format),
      Version = BflimFile.Default3dsVersion,
      Data = bclim.TexelData,
    });

    Assert.That(data.AsSpan(data.Length - 0x28, 4).ToArray(), Is.EqualTo("FLIM"u8.ToArray()));
    Assert.That(data[data.Length - 0x24], Is.EqualTo(0xFF));
    var file = BflimFile.FromSpan(data);
    Assert.That(file.IsBigEndian, Is.False);
    Assert.That(file.PicaFormat, Is.EqualTo(format));
    Assert.That(BflimFile.ToRawImage(file).PixelData, Is.EqualTo(BclimFile.ToRawImage(bclim).PixelData));
  }

  [TestCase(false)]
  [TestCase(true)]
  public void ThreeDsRoundTrip_IsLossless(bool alpha) {
    var picture = _Picture(20, 9, alpha);
    var file = BflimFile.FromRawImage(picture);
    Assert.That(file.PicaFormat, Is.EqualTo(alpha ? PicaTextureFormat.Rgba8 : PicaTextureFormat.Rgb8));
    var back = BflimFile.ToRawImage(BflimFile.FromSpan(BflimFile.ToBytes(file)));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  public void ThreeDsOrientationFlag_IsRefusedByName() {
    var data = BflimFile.ToBytes(BflimFile.FromRawImage(_Picture(8, 8, false)));
    data[^5] = 4;
    Assert.That(() => BflimFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("orientation"));
  }

  [Test]
  public void Truncated_IsRefused() {
    var data = _Unzip(BflimExtractorFixtures.Rgba8Tm4S6);
    foreach (var length in (int[])[0, 0x27, 0x28, data.Length / 2])
      Assert.That(() => BflimFile.FromSpan(data.AsSpan(data.Length - length)), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  [Test]
  public void AbsurdDimensions_AreRefusedBeforeDecoding() {
    var data = _Unzip(BflimExtractorFixtures.Rgba8Tm4S6);
    data[^0xC] = 0x7F;
    data[^0xB] = 0xFF;
    Assert.That(() => BflimFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());
    data[^0xC] = 0x20;
    data[^0xB] = 0x00;
    data[^0xA] = 0x20;
    data[^9] = 0x00;
    Assert.That(() => BflimFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void UnknownFormat_IsRefused() {
    var data = _Unzip(BflimExtractorFixtures.Rgba8Tm4S6);
    data[^6] = 6;
    Assert.That(() => BflimFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  public void ForeignPicture_IsRefused(ImageFormat format) {
    var data = FormatRegistry.Write(_Picture(8, 8, true), format)!;
    Assert.That(() => BflimFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void Registry_DetectsReadsAndWrites() {
    var data = _Unzip(BflimExtractorFixtures.Rgba8Tm1);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Bflim));
      Assert.That(FormatRegistry.DetectFromExtension(".bflim"), Is.EqualTo(ImageFormat.Bflim));
      Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Bflim));
      Assert.That(FormatRegistry.Read(data)!.PixelData, Is.EqualTo(_Gradient40x24()));
      var written = FormatRegistry.Write(_Picture(8, 8, true), ImageFormat.Bflim)!;
      Assert.That(FormatRegistry.Read(written)!.PixelData, Is.EqualTo(_Picture(8, 8, true).PixelData));
    });
  }
}
