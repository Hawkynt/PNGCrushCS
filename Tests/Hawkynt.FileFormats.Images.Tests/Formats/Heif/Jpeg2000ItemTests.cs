using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Heif;
using NUnit.Framework;

namespace FileFormat.Heif.Tests;

/// <summary>JPEG 2000 coded HEIF items (ISO/IEC 15444-16, brand <c>j2ki</c>, item type <c>j2k1</c>).</summary>
/// <remarks>
/// The fixtures were written by libheif 1.23.7's <c>heif-enc --jpeg2000</c> (OpenJPEG 2.5.4) and
/// <c>--htj2k</c> (OpenJPH 0.33) from a synthetic 48x32 picture, <c>src48.rgb</c>. The lossless
/// ones decode to that picture exactly; the lossy one is held to libheif's own decode of it
/// (<c>j2k_lossy.libheif.rgb</c>), within the rounding of the irreversible 9/7 wavelet.
/// </remarks>
[TestFixture]
public sealed class Jpeg2000ItemTests {

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Heif", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  [TestCase("j2k_lossless.heif")]
  [TestCase("htj2k_lossless.heif")]
  [Category("Conformance")]
  public void Lossless_DecodesToTheSourcePicture(string name) {
    var file = HeifReader.FromBytes(_Fixture(name));
    Assert.Multiple(() => {
      Assert.That(file.Compression, Is.EqualTo(HeifCompression.Jpeg2000));
      Assert.That((file.Width, file.Height), Is.EqualTo((48, 32)));
      Assert.That(file.PixelData, Is.EqualTo(_Fixture("src48.rgb")));
    });
  }

  [Test]
  [Category("Conformance")]
  public void Lossy_DecodesToWhatLibheifDecodes() {
    var file = HeifReader.FromBytes(_Fixture("j2k_lossy.heif"));
    var expected = _Fixture("j2k_lossy.libheif.rgb");
    Assert.That(file.PixelData.Length, Is.EqualTo(expected.Length));
    var worst = 0;
    for (var i = 0; i < expected.Length; ++i)
      worst = Math.Max(worst, Math.Abs(file.PixelData[i] - expected[i]));
    Assert.That(worst, Is.LessThanOrEqualTo(2));
  }

  [Test]
  public void Signature_ClaimsTheJ2kiBrand() {
    Assert.That(_Matches<HeifFile>(_Fixture("j2k_lossless.heif")), Is.True);
  }

  [TestCase(1, 1)]
  [TestCase(48, 32)]
  [TestCase(67, 13)]
  public void Writer_RoundTripsLosslessly(int width, int height) {
    var pixels = new byte[width * height * 3];
    new Random(width + 7 * height).NextBytes(pixels);
    var bytes = HeifWriter.ToBytes(new HeifFile { Width = width, Height = height, PixelData = pixels, Compression = HeifCompression.Jpeg2000 });

    Assert.That(bytes.AsSpan(8, 4).SequenceEqual("j2ki"u8), Is.True, "major brand");
    var back = HeifReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(back.Compression, Is.EqualTo(HeifCompression.Jpeg2000));
      Assert.That(back.PixelData, Is.EqualTo(pixels));
    });
  }

  [Test]
  public void Truncated_IsRefused() {
    var bytes = _Fixture("j2k_lossless.heif");
    for (var cut = 16; cut < bytes.Length; cut += 53)
      Assert.That(() => HeifReader.FromBytes(bytes[..cut]), Throws.InstanceOf<Exception>(), $"cut at {cut}");
  }

  [Test]
  public void ACodestreamLargerThanTheItem_IsRefusedBeforeDecoding() {
    var bytes = _Fixture("j2k_lossless.heif");
    // SIZ Xsiz/Ysiz: refuse a codestream whose extent disagrees with ispe before any tile is decoded.
    var siz = bytes.AsSpan().IndexOf(new byte[] { 0xFF, 0x51 });
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(siz + 6), 0x00FFFFFF);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(siz + 10), 0x00FFFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => HeifReader.FromBytes(bytes), Throws.InstanceOf<Exception>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20));
  }

  private static bool? _Matches<T>(ReadOnlySpan<byte> header) where T : IImageFormatMetadata<T> => T.MatchesSignature(header);
}
