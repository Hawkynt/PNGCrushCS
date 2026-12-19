using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Fuif.Tests;

[TestFixture]
public sealed class FuifTests {

  // Fixtures written by the reference fuif (cloudinary/fuif 49ff10b5) with default options from
  // the patterns below; _LossyQuality50 with -Q 50, checked against the SHA-256 of what the
  // reference decoder makes of it.
  private static readonly byte[] _Grey = Convert.FromBase64String(
    "RlVJRjEuDAoADFlFAAAAAjYAAGwHBwGBZAHh0YnzdVEFGm5mNKxyV6KZF1CkULlC1CjOJzAtSxrmsHTtLCQFAAJoAeAN6cXgK4gVuOw4r2mwzrQuuy3yw1V9"
    + "ryvsX0WXqYaKffRr5AMBCxIBFdc5PEVG1WSY+R47Fk5HxVH5ziVOAQ8UAQvdCcJidPX25WMSZf+3j9wigdcKDLw+nuFSDE9WwT0jNA9fh8aPEP8=");

  private static readonly byte[] _Colour = Convert.FromBase64String(
    "RlVJRjMuEgwADIMrgUYAAAAFNgAAgSk2AQGBKQE2AAKBKQcHgQ6CLwHQAAooQXtyaAdM+9N3cOYPh5EyT+nY/xe1jBLbN5nQCVgETks6vROhbDmhPnuEIMBK"
    + "i/NOGDp71RrsuYgEZFTwebTUdKFJ/9jJT9UXmx01CZ/prQqb3sDTCGGlSjG0tKdUM2NMo+dmS9UZUG44593nz2J+z98lVFj6fsC8aoOfCY1yvlAkuALVzcj8"
    + "pkVCw6W4VfcZWJrkyVFT0MHaaEs707wu60ddtvjxaHEJpZ3DqpbM3O+IYIr2NDb7nVGkYYgdh9W187BSWs/y8bpcHIyHKAMDLyjEqjRE7ilsA8G+JtfnSkiW"
    + "qd+IzjW8TrmjOhDEStVGJlu2F+0Xrv7JmmdH2juY8vEOEiXWeKZWiCEUCVMijmUlTagHAYF/Aeq2Su2541ViqSYH4r7kYgXo9OKae5IQopjtFsR5JhRyAuHr"
    + "XeIHAYF/AeMOUhHBNJ+m3pvt42GnxdSo+XYIrFvS5kk945UJnpWBdHtMYwoEAA+BBQEM53ajxiR+nk0lTm/AGWbsZEQHSwgkMn/bHm6/iiGUgP//AClSARop"
    + "U0QNtCFkkob9rS0n5TRos0Qsc9TcWAsw0pT//wEYTgEO0O8BRFIW+YEdqA/tNPVbJN8Ec29QIdh7PuOiwLlxVZULv95cJuiRwMttW7ss+B+uIwFFgSUBBddP"
    + "6onwetGUYxGCkztcabGgObmaur/eEU448RPwgsPcYeJopS0JT+Rd/cocUcafw9VYbDmZLbG+6rtXKk+Z7X1LOCBT1iTDbm8w/m6qGLfkxerH+vx4rTE7G5Zm"
    + "zEYSBqzp/J+4px+ZAA==");

  private static readonly byte[] _Rgba = Convert.FromBase64String(
    "RlVJRjQuCwgADIE/PwAAAAMBNgADVwcHUYJNAdAAE4/3TKQzyA+EIe5umsFJdTBQv0ZdcZ9lN/M3UD6+9wBTqP////McpAAAAAAAAAAAAAEldwAAMw6jAAAA"
    + "AXfBR3ekE2B/kIyOUAnKgCW+1iTu0vHydWnNhpTNEhFx5eRndhg8188qlJ000O5gXHa+OfvC1I/bet7LTlg/bUU1ORMUMBWR+KZOvL4572vgjc3A/wQAAk8B"
    + "ADoG6OkMyvHl5IIt1b6DDMWf+SLmhw04gP//AQ0aASDSsLPYZwS9yteprHJfz8EBEDABCd2bPhvQWG9Tjdz+viOtBEFpwiOVnMu7GhQLeUoFaFoDO+O32mv/");

  private static readonly byte[] _Palette = Convert.FromBase64String(
    "RlVJRjMuDwsADDMAAAAAAgE2AAIEBoFJgzgBnE4s/8Af7QczkW9w5v//BQEDAdVpD/p4z2p7Uh1bUBTXuEC5tksjAA==");

  private static readonly byte[] _LossyQuality50 = Convert.FromBase64String(
    "RlVJRjMuJx0ADEuDDAAAAAMBBwUEAFBeATP4HDFfvEeBmR9LyA8FZbg3aB2pWbAzwEqtF9wPUTMqjfz//wQpVgJih/kOEEskA7IRAP//BAwXArYWFgg10P7/"
    + "/wATLwMFrQ/B1INqDiZKk3JuAZqC6AbEViB8y04lBFoKIP//ADJaBCk0iA2N/7D//wAOGQRALR304P//AQQHB0DACfXvt7u8+tyj7ly2/lGQ0PN6LI+kPwAJ"
    + "DwmB8+foW0t9jIDhAP//AAUICXxOLmGga+4IgP//AQMHDj3Ht1fOVRyPsN37Y4y8V/toIF+N+4ouaxGlFq0B07+g81WxpcwB0JA7nZzU0zH/AQ0XEzPmoLLZ"
    + "RP9968SHaQEZE5pU3aLIBaxKMwj/AQUMEzDoHY6BziAnRBpLpczbcjPMLAPX/wECAh123FBxAJD5mbvIUA2OYPvGxqU7W2YBAwMmc9DSZivYPF6zYQECAiZv"
    + "8FgS8ySPPDNaAQICOnjXufC7oaK+Y9LYi/pfh1p6pi+PyJGXwalMIvnGl9j72QEDBExo3mLJonmSs1GQKMtM0fBu6zKPM9k3rzEBAgNMYOW3+XXYTmcUvmTt"
    + "p7Z2t/SieauRElV0QNf/AQIBgRl+1ZQaeVUETAABAAABAAABAAA=");

  // Three 8x6 frames, written by the reference fuif (which applies 2-D matching to animations).
  private static readonly byte[] _Animation = Convert.FromBase64String(
    "RlVBRjMuBxEBCQAAAAx3WgAAAAQBNgACIwgHBgEAB4EBgkIB0AAfmYY6eMd9pCadXXmgTUlwDn2K6wAAAAHsngABmMa0AXpcqiLM3yOoGBldJX0ZNnMUoaRyPkNJt5Jx94y37OOb1Clonf8EAAgWASsmt/RMGXKXYilKsY5Ti9bpV26VWEYBgP//ABYvARjJRccp0zhIUIoQoZsc/ubqgBr4nRtA//8BIkIBAdneOXnvBTTW7V/3wD6HY9l0SaICc86zYjnCLecNLJoLXvqLqjdyXgre/w+KqkDPUXc0+ReWGY81AA==");

  private const string _LOSSY_QUALITY50_SHA256 = "023cb249fdc65f8a9c8ee7485a5cb166a681fd92a312dd42299842995aaf7f60";

  private static byte[] _Pattern(int width, int height, int channels) {
    var data = new byte[width * height * channels];
    var i = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var k = 0; k < channels; ++k)
          data[i++] = (byte)(x * 13 + y * 7 + x * y % 5 * 3 + k * 40);

    return data;
  }

  private static byte[] _FourColours(int width, int height) {
    byte[][] colours = [[250, 10, 10], [10, 200, 30], [20, 20, 220], [240, 240, 240]];
    var data = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        colours[(x / 4 + y / 3) % 4].CopyTo(data, (y * width + x) * 3);

    return data;
  }

  [Test]
  [Category("Unit")]
  public void Header_IsParsed() {
    var file = FuifReader.FromBytes(_Colour);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Channels, file.BitDepth), Is.EqualTo((19, 13, 3, 8)));
      Assert.That(file.Transforms, Is.EqualTo(new[] { "Palette", "Palette", "YCoCg", "Palette", "Squeeze" }));
      Assert.That(FuifFile.ReadImageInfo(_Rgba)!.Value.BitsPerPixel, Is.EqualTo(32));
    });
  }

  [TestCase("Grey", 13, 11, 1)]
  [TestCase("Colour", 19, 13, 3)]
  [TestCase("Rgba", 12, 9, 4)]
  [Category("Conformance")]
  public void LosslessFixture_DecodesToItsSource(string name, int width, int height, int channels) {
    var data = name switch { "Grey" => _Grey, "Colour" => _Colour, _ => _Rgba };
    var file = FuifReader.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Channels), Is.EqualTo((width, height, channels)));
      Assert.That(file.PixelData, Is.EqualTo(_Pattern(width, height, channels)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void PaletteFixture_DecodesToItsSource() =>
    Assert.That(FuifReader.FromBytes(_Palette).PixelData, Is.EqualTo(_FourColours(16, 12)));

  [Test]
  [Category("Conformance")]
  public void LossyFixture_MatchesReferenceDecoder() {
    var file = FuifReader.FromBytes(_LossyQuality50);
    Assert.Multiple(() => {
      Assert.That(file.Transforms, Does.Contain("Quantization"));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(file.PixelData)), Is.EqualTo(_LOSSY_QUALITY50_SHA256));
    });
  }

  [Test]
  [Category("Conformance")]
  public void Animation_DecodesItsFirstFrame() {
    var expected = new byte[8 * 6 * 3];
    var i = 0;
    for (var y = 0; y < 6; ++y)
      for (var x = 0; x < 8; ++x)
        for (var k = 0; k < 3; ++k)
          expected[i++] = (byte)(x * 20 + y * 30 + k * 60);

    var file = FuifReader.FromBytes(_Animation);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.FrameCount), Is.EqualTo((8, 6, 3)));
      Assert.That(file.Transforms, Does.Contain("Matching"));
      Assert.That(file.PixelData, Is.EqualTo(expected));
    });
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.GrayAlpha16, 2)]
  [TestCase(PixelFormat.Rgb24, 3)]
  [TestCase(PixelFormat.Rgba32, 4)]
  [Category("Unit")]
  public void RawImage_RoundTripsLosslessly(PixelFormat format, int bytesPerPixel) {
    var random = new Random(549);
    const int width = 53, height = 37;
    var pixels = new byte[width * height * bytesPerPixel];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i / bytesPerPixel % width * 3 + i / bytesPerPixel / width * 2 + i % bytesPerPixel * 50 + random.Next(9));

    var image = new RawImage { Width = width, Height = height, Format = format, PixelData = pixels };
    var bytes = FuifWriter.ToBytes(FuifFile.FromRawImage(image));
    var back = FuifFile.ToRawImage(FuifReader.FromBytes(bytes));
    Assert.Multiple(() => {
      Assert.That(back.Format, Is.EqualTo(format));
      Assert.That(back.PixelData, Is.EqualTo(pixels));
    });
  }

  [Test]
  [Category("Unit")]
  public void FlatPicture_RoundTrips() {
    var image = new RawImage { Width = 9, Height = 4, Format = PixelFormat.Rgb24, PixelData = Enumerable.Repeat((byte)77, 9 * 4 * 3).ToArray() };
    var back = FuifFile.ToRawImage(FuifReader.FromBytes(FuifWriter.ToBytes(FuifFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    foreach (var length in new[] { 0, 3, 6, 10, _Colour.Length / 2, _Colour.Length * 3 / 4 })
      Assert.Throws<InvalidDataException>(() => FuifReader.FromBytes(_Colour[..length]), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    // "FUIF", 3 channels, 8 bits, width and height 2^20 each.
    byte[] data = [.. "FUIF"u8, 51, 46, 0xC0, 0x80, 0x7F, 0xC0, 0x80, 0x7F, 0, 0, 0, 0, 0, 0, 0, 0];
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => FuifReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(16 << 20));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedTransform_IsRefusedByName() {
    // A 1x1 grey picture that claims a DCT transform.
    byte[] data = [.. "FUIF"u8, 49, 46, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 4];
    var ex = Assert.Throws<InvalidDataException>(() => FuifReader.FromBytes(data));
    Assert.That(ex!.Message, Does.Contain("DCT"));
  }

  [Test]
  [Category("Unit")]
  public void ForeignData_IsRefused() {
    var png = FormatRegistry.Write(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] }, ImageFormat.Png)!;
    Assert.Multiple(() => {
      Assert.That(FuifFile.ReadImageInfo(png), Is.Null);
      Assert.Throws<InvalidDataException>(() => FuifReader.FromBytes(png));
    });
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsFuifByItsSignature() =>
    Assert.That(FormatRegistry.DetectFromBytes(_Colour), Is.EqualTo(ImageFormat.Fuif));
}
