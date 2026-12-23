using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.PicaTexture;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Bclim.Tests;

[TestFixture]
public sealed class BclimTests {

  private static byte[] _Fixture(string format)
    => Convert.FromBase64String(BclimToolFixtures.Files.Single(f => f.Format == format).Base64);

  private static RawImage _Gradient(int width, int height, bool alpha = true) {
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 4;
      pixels[at] = (byte)(x * 21);
      pixels[at + 1] = (byte)(y * 25);
      pixels[at + 2] = (byte)(x * y * 7 + 40);
      pixels[at + 3] = alpha ? (byte)(255 - (x + y) * 9) : (byte)255;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  public static string[] FixtureFormats => BclimToolFixtures.Files.Select(f => f.Format).ToArray();

  [TestCaseSource(nameof(FixtureFormats))]
  [Category("Conformance")]
  public void BclimToolFile_DecodesExactlyAsBclimToolDoes(string format) {
    var entry = BclimToolFixtures.Files.Single(f => f.Format == format);
    var file = BclimFile.FromSpan(Convert.FromBase64String(entry.Base64));
    var image = BclimFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.Format.ToString(), Is.EqualTo(format));
      Assert.That((image.Width, image.Height), Is.EqualTo((12, 10)));
      Assert.That((file.StoredWidth, file.StoredHeight), Is.EqualTo((16, 16)));
      Assert.That(Convert.ToHexString(SHA256.HashData(image.PixelData)), Is.EqualTo(entry.DecodedSha256).IgnoreCase);
    });
  }

  [TestCaseSource(nameof(FixtureFormats))]
  [Category("Unit")]
  public void BclimToolFile_SurvivesReadAndWriteByteForByte(string format) {
    var data = _Fixture(format);
    Assert.That(BclimFile.ToBytes(BclimFile.FromSpan(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void Footer_IsParsed() {
    var data = _Fixture("Etc1A4");
    var file = BclimFile.FromSpan(data);
    var info = BclimFile.ReadImageInfo(data)!.Value;
    Assert.Multiple(() => {
      Assert.That(file.Version, Is.EqualTo(BclimFile.DefaultVersion));
      Assert.That(file.FormatCode, Is.EqualTo(11));
      Assert.That(file.TexelData.Length, Is.EqualTo(16 * 16));
      Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((12, 10, 8)));
      Assert.That(info.Compression, Is.EqualTo("Etc1A4"));
    });
  }

  [Test]
  [Category("Unit")]
  public void SecondEtc1Number_IsReadAndKept() {
    var data = _Fixture("Etc1");
    data[^8] = 0x13;
    var file = BclimFile.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That(file.Format, Is.EqualTo(PicaTextureFormat.Etc1));
      Assert.That(BclimFile.ToBytes(file), Is.EqualTo(data));
    });
  }

  [TestCase(PicaTextureFormat.Rgba8)]
  [TestCase(PicaTextureFormat.Rgb8)]
  [Category("Integration")]
  public void LosslessFormats_RoundTrip(PicaTextureFormat format) {
    var image = _Gradient(12, 10, format == PicaTextureFormat.Rgba8);
    var restored = BclimFile.ToRawImage(BclimFile.FromSpan(BclimFile.ToBytes(BclimFile.FromRawImage(image, format))));
    Assert.That(restored.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Integration")]
  public void FromRawImage_ChoosesALosslessFormat() {
    Assert.Multiple(() => {
      Assert.That(BclimFile.FromRawImage(_Gradient(4, 4)).Format, Is.EqualTo(PicaTextureFormat.Rgba8));
      Assert.That(BclimFile.FromRawImage(_Gradient(4, 4, false)).Format, Is.EqualTo(PicaTextureFormat.Rgb8));
    });
  }

  /// <summary>Our encoder lays out each uncompressed format byte for byte as PVRTexTool did for bclimtool.</summary>
  /// <remarks>Both pad the stored area by repeating the last column and row, so even the padding agrees.</remarks>
  [TestCase("L8")]
  [TestCase("A8")]
  [TestCase("La4")]
  [TestCase("La8")]
  [TestCase("HiLo8")]
  [TestCase("Rgb565")]
  [TestCase("Rgb8")]
  [TestCase("Rgba5551")]
  [TestCase("Rgba4")]
  [TestCase("Rgba8")]
  [TestCase("L4")]
  [TestCase("A4")]
  [Category("Conformance")]
  public void Encoder_ReproducesBclimToolsTexels(string format) {
    var theirs = BclimFile.FromSpan(_Fixture(format));
    var ours = BclimFile.FromRawImage(BclimFile.ToRawImage(theirs), theirs.Format);
    Assert.That(ours.TexelData, Is.EqualTo(theirs.TexelData));
  }

  [Test]
  [Category("Unit")]
  public void OnePixel_IsStoredInOneTile() {
    var image = _Gradient(1, 1);
    var file = BclimFile.FromRawImage(image);
    var bytes = BclimFile.ToBytes(file);
    Assert.Multiple(() => {
      // An opaque pixel is stored as RGB8: three bytes for each texel of the 8x8 tile.
      Assert.That(bytes.Length, Is.EqualTo(8 * 8 * 3 + 0x28));
      Assert.That(BclimFile.ToRawImage(BclimFile.FromSpan(bytes)).PixelData, Is.EqualTo(image.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var data = _Fixture("Rgba8");
    var cut = data[..0x28].Concat(data[^0x28..]).ToArray();
    Assert.Throws<InvalidDataException>(() => BclimFile.FromSpan(cut));
    Assert.Throws<InvalidDataException>(() => BclimFile.FromSpan(data[..0x20]));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdDimensions_AreRefusedBeforeDecoding() {
    var data = _Fixture("Rgba8");
    data[^0xC] = 0xFF;
    data[^0xB] = 0xFF;
    Assert.Throws<InvalidDataException>(() => BclimFile.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void UnknownFormat_IsRefused() {
    var data = _Fixture("Rgba8");
    data[^8] = 14;
    Assert.That(BclimFile.ReadImageInfo(data), Is.Null);
    Assert.Throws<InvalidDataException>(() => BclimFile.FromSpan(data));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPicture_IsRefused(ImageFormat format) {
    var data = FormatRegistry.Write(_Gradient(8, 8), format)!;
    Assert.Multiple(() => {
      Assert.That(BclimFile.MatchesSignature(data), Is.False);
      Assert.Throws<InvalidDataException>(() => BclimFile.FromSpan(data));
    });
  }

  [Test]
  [Category("Integration")]
  public void Registry_DetectsReadsAndWrites() {
    var data = _Fixture("Rgba8");
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Bclim));
      Assert.That(FormatRegistry.DetectFromExtension(".bclim"), Is.EqualTo(ImageFormat.Bclim));
      Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Bclim));
      var image = FormatRegistry.Read(data)!;
      Assert.That((image.Width, image.Height), Is.EqualTo((12, 10)));
      var written = FormatRegistry.Write(image, ImageFormat.Bclim)!;
      Assert.That(FormatRegistry.Read(written)!.PixelData, Is.EqualTo(image.PixelData));
    });
  }
}
