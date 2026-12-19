using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Tpl.Tests;

/// <summary>Nintendo GameCube / Wii TPL texture libraries.</summary>
/// <remarks>
/// The embedded files are a synthetic 10×6 picture written by wimgt 2.42a (Wiimms SZS Tools, GPL —
/// run locally, its output is not its code) as I8 and IA4. The hashes are of the RGBA pixels wimgt's
/// own decoder produced, which this package matches exactly; both files are written back byte for byte.
/// </remarks>
[TestFixture]
public sealed class TplTests {

  private const string _WIMGT_I8 =
    "ACCvMAAAAAEAAAAMAAAAFAAAAAAABgAKAAAAAQAAAEAAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAAAAAAAAAAAAXLkVcc4pM" +
    "HSFLT3l9p1U6UUFYlq2dX1dbXmKzt7ppYyQAAAAAAAAqgwAAAAAAAEdeAAAAAAAAZGgAAAAAAAB0i6K5g5qxcjw/am1KTngn" +
    "AAAAAAAAAAAAAAAAAAAAAIGYAAAAAAAASU0AAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

  private const string _WIMGT_IA4 =
    "ACCvMAAAAAEAAAAMAAAAFAAAAAAABgAKAAAAAgAAAEAAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAAAAAAAAAAADx8wT19wj0" +
    "8vIU9fcn+vXzFfT1Ofr5ZgX19kb7+3v29gIAAAAAAAAy+AAAAAAAAPT2AAAAAAAA9rYAAAAAAAD3+Dr7+In69/Qk9vaE9ffi" +
    "AAAAAAAAAAAAAAAAAAAAANj5AAAAAAAA9PUAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

  private static string _Sha(byte[] rgba) => Convert.ToHexString(SHA256.HashData(rgba)).ToLowerInvariant();

  [TestCase(_WIMGT_I8, GxTextureFormat.I8, "d97ae3c41f8411ab93b4792596952b9bc0173f328594facf076765a009915fa5")]
  [TestCase(_WIMGT_IA4, GxTextureFormat.IA4, "e5938311b2805396c4f558da82d7a8e183a5a15ceac2aa5294581338e703d558")]
  [Category("Unit")]
  public void WimgtFiles_DecodeAsWimgt_AndRewriteIdentically(string base64, GxTextureFormat format, string sha) {
    var bytes = Convert.FromBase64String(base64);
    var file = TplReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Images, Has.Count.EqualTo(1));
      Assert.That(file.Images[0].Format, Is.EqualTo(format));
      Assert.That((file.Images[0].Width, file.Images[0].Height), Is.EqualTo((10, 6)));
      Assert.That(_Sha(TplFile.ToRawImage(file).PixelData), Is.EqualTo(sha));
      Assert.That(TplWriter.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void MultipleImages_WithPalettes_RoundTrip() {
    var first = TplReader.FromSpan(Convert.FromBase64String(_WIMGT_I8)).Images[0];
    var indexed = new TplImage {
      Format = GxTextureFormat.C4, Width = 8, Height = 8,
      TextureData = Enumerable.Range(0, 32).Select(i => (byte)(i * 0x11)).ToArray(),
      PaletteFormat = GxPaletteFormat.Rgb565, PaletteData = new byte[] { 0xF8, 0x00, 0x07, 0xE0, 0x00, 0x1F },
    };
    var bytes = TplWriter.ToBytes(new TplFile { Images = [first, indexed] });
    var read = TplReader.FromSpan(bytes);
    var second = TplFile.ToRawImage(read, 1);
    Assert.Multiple(() => {
      Assert.That(TplFile.ImageCount(read), Is.EqualTo(2));
      Assert.That(read.Images[1].PaletteData, Is.EqualTo(indexed.PaletteData));
      Assert.That(second.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 255 }), "index 0 is red");
      Assert.That(TplWriter.ToBytes(read), Is.EqualTo(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromRawImage_IsLossless() {
    var image = new RawImage { Width = 7, Height = 5, Format = PixelFormat.Rgba32, PixelData = Enumerable.Range(0, 140).Select(i => (byte)(i * 13)).ToArray() };
    var back = TplFile.ToRawImage(TplReader.FromSpan(TplWriter.ToBytes(TplFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_AndForeign_AreRefused() {
    var bytes = Convert.FromBase64String(_WIMGT_I8);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => TplReader.FromSpan(bytes[..0x50]));
      Assert.Throws<InvalidDataException>(() => TplReader.FromSpan("BM6\0\0\0\0\0\0\06\0\0\0(\0\0\0"u8));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdCountsAndSizes_AreRefusedBeforeAllocating() {
    var count = Convert.FromBase64String(_WIMGT_I8);
    BinaryPrimitives.WriteUInt32BigEndian(count.AsSpan(4), 0x7FFFFFFF);
    var size = Convert.FromBase64String(_WIMGT_I8);
    BinaryPrimitives.WriteUInt16BigEndian(size.AsSpan(0x14), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(size.AsSpan(0x16), 0xFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => TplReader.FromSpan(count));
    Assert.Throws<InvalidDataException>(() => TplReader.FromSpan(size));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsByMagic() {
    Assert.That(FormatRegistry.DetectFromBytes(Convert.FromBase64String(_WIMGT_I8)), Is.EqualTo(ImageFormat.Tpl));
  }
}
