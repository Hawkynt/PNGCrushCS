using System;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Btpc.Tests;

[TestFixture]
public sealed class BtpcTests {

  // Fixtures written by the reference cbtpc of BTPC 5 from the patterns below; the lossy ones are
  // checked against SHA-256 hashes of what the reference dbtpc decodes from them.
  private static readonly byte[] _Grey = Convert.FromBase64String(
    "YnRwYyA1LmExNjhNMAoxNwoyMwoAAQEBAQEBAQEBAQEBAP8A/xQeAAAGAAAQbDAcAAYgABFgLD/yBzXAwMEwBAAEmAQIDDwgAAbz4JZzQrIiAABAAAxAAA34"
    + "GB+BfwIsw/1uI/gcLh/8/Owh8EeFhhZAQWDn6sAAEAgoEC/vsBBj5B/RWhAAIsBYfkAAJsAAYFZh/n5sYDCKcGgIEd7jTRYICMH/mU0A82xgj5ub53zvoI+b"
    + "hwjfON0BET+COEQBYCwuAGBQN//1oAQEBAQECA/wL9H12jAAJ+Yi8AAEAAoGBgwR8gQN9fn6IPMQBhgaHsz7AQXmAAmwABgWfn+XBXjC+XRgUMfV0C+/vmrF"
    + "DHyWvEGvAUvmIa+OBPpB6LpaKS4S4+r8yvJBJ9QXxziHVBcJ9w+MGcYRL8kfZg9Eu53knmYHYrUBeysnFanLLWWJyr5LXiF4Fbe/ciAOB0g9F0vXik3H8uqU"
    + "ryQYMHx1gp9YIfaCng9uoHz///4=");

  private static readonly byte[] _GreyQuality50 = Convert.FromBase64String(
    "YnRwYyA1LmExNjhNMAoxNwoyMwoAAwMEBQYHCQsNEBQZAP8A/xQeAAAGAAAQbDAUAAYYABFgLD/yGlYwMEwAAAEmAQIDDQUAAb+CZ3FZOAAAoAAwgAA2AkSy"
    + "/85TdhsHpwsSzYLEEAAGEAAGsnSwf4enOEM/ChvmQ1wCQWKwEMMQAAYMAAZOPJQ8/sfzcHPU38lDz/g/6Q16HmA=");

  private static readonly byte[] _Colour = Convert.FromBase64String(
    "YnRwYyA1LmEzNjhHCjEzCjE5CgABAQEBAQEBAQEBAQEA/wD/Av8A/yCjqIAOohQ6gAACAAAEIwMAAABCMAgghGALA+OloaAAgghGAIA+CCBiNZubn+JCSRwc"
    + "cY976KBCEEEEIwBQH+OQQRAwMDAwOD+BYWF/gQERDH9c/PH+Xlnt8B45wcHP/yLCxMTE7HRjIz///IIIIIIIUgAAgIEwP+4+IjH1+fPDAUFBRAwMDCAgI//3"
    + "9/QX9/aDAwNQIBIIICIi4kQMDTXv74Ds7P8FBQX9/f0Qj9/QgICM/2g/T0K8hARuPfxF/QHyCgv/+/v77AYGIR9/fz8/Pz+/v77fgPkCATsB3d24JQYGQgCg"
    + "X5BQXgYIwP+vrAiaHB2C/7+wELhER////qwAgIABgQH+Bb76O0ZA6wAgIABAn7+A30+ePp8EgaCKwAgAACg3+/4GR8fMBH3Fzf560AACAgwIEBHyAgUB9fn6"
    + "BggMIAoOGBr0+xGuvACAgACCAQIAgQGCff5+wH0G+ft8rwAgIAAgYICAIEBgn3+wHz9fga/+fsrACAgIACfH/j4WhwcnmYOk7P1YzBWYDN3CzpLAn7/rrYzB"
    + "aaPv6P3/CwbkgVqn6asSOk2QeFIj3vSQK15rW5+xI6TC5X5DMytcmp9WrntqRb2n7T5pAZn7m1vrlb3vvm61It7ZvCFfkKSbncsBCoM1+5vfGoX7vCwt3c83"
    + "AGDpIXUkV+NmVpmEH//x7o3/7k/H/MLUnvnErTMgt7SGQh/WFK1mA2v2rnotHz5kBOf9SGFoVu2sudaWEmA77yXWY/98lgGda033n///////+A==");

  private static readonly byte[] _ColourQuality60 = Convert.FromBase64String(
    "YnRwYyA1LmEzNjhZCjEzCjE5CgAyOTc2IDMwNzYxIC0xMDg4OSAyNzk4OSAzMjE1IDE2NzMzIDE2Nzc3IC0xMDgyMSAtMjU5ODMKAwMDBAUGBwkLDRAUAP8A"
    + "/wL/AP8j2byKb8Ia9wAAAgAABCMDAAAAQjAFFERgCwPj+tgBBBkYAgD4FGDI/Mf/OJkcrDqEBBBAYUUgQUUjDDD//hhaIH9FMG+Axx1rvgxYea1nNC8zkXUB"
    + "j5XA3xRBSBRRSMhuwkJAwNJaskIKwLX2fGAuFeBV0C5wrVwoeRRE3CiCfKohkYCBpLTr2T47IQYb0MKLER4L+BIKgMCwIIiFwAYiEwQQQgQRJAECEqWgAAgI"
    + "CAwLByNDS8vbJ1PTW8FAXjvITWOGELYsWwGPSpWIlcCSR0dp1RB4QRAGgI9CiuaCJF5KIUPonISmBKR7adABUBfFbEYHyEVjzBai+QR4kGmPiaiIWkJaQ5DL"
    + "RcQoLWiCBDgI/AgpKAkwIf5HAWScsA==");

  private static readonly byte[] _Bilevel = Convert.FromBase64String(
    "YnRwYyA1LmExNjhCMAoxMQoyMQoAAQEBAQEBAQEBAQEBHsgAAQYAAAYAABBsMAAAEGwAAARYCw0gAAAEWAgMAAABuuAAAAAAGAAAGwa4yaYSSQSAAADAAADY"
    + "5EMNUMNYNMcmFDLogjgg1wwcYMiLkV0irqRVdUiquqkVVdVUAAAAYAABJgEC1x0UoeioJFQEKTQpNpFGNoqCRUBCk0ODoeA=");

  private static readonly byte[] _BilevelColour = Convert.FromBase64String(
    "YnRwYyA1LmEzNjhDCjExCjIxCgABAQEBAQEBAQEBAQEeyB7IHsgAAQYGBgAACAAAEIwMAAABCMAEEFGALA+P4AAABGAIAwAQQSOf/4AAABAAIQGCCRgMnwcR"
    + "/H8CIxGAiIIABCAwQSMHxFAwPn9AwM/+AyPB4jgUDE+RoCDwEBk+BgODgMRRciukVdSKrqkVV1UiqrqqgIDAAVgAAgMBAkCAQUiIyIHBQGAAlACBZODkXffl"
    + "Wyqy95e92u3/flWyqy953z4=");

  private const string _GREY_QUALITY50_SHA256 = "0a7a95a6e186ea67a3b6128e9c43781f4453459dfe9ffbef5d91e06236cb2064";
  private const string _COLOUR_QUALITY60_SHA256 = "26cb9923e645cf98b0cc5b72049e312e1985fcaf4196d6834b9fb7e4897cf32c";

  private static byte[] _Pattern(int width, int height, int channels) {
    var data = new byte[width * height * channels];
    var i = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var k = 0; k < channels; ++k)
          data[i++] = (byte)(x * 13 + y * 7 + x * y % 5 * 3 + k * 40);

    return data;
  }

  private static byte[] _TwoLevels(int width, int height, int channels) {
    var data = new byte[width * height * channels];
    var i = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var k = 0; k < channels; ++k)
          data[i++] = (byte)((x / 3 + y / 2) % 3 == 0 ? 200 : 30);

    return data;
  }

  private static byte[] _Fixture(string name) => name switch {
    "Grey" => _Grey,
    "GreyQuality50" => _GreyQuality50,
    "Colour" => _Colour,
    "ColourQuality60" => _ColourQuality60,
    "Bilevel" => _Bilevel,
    "BilevelColour" => _BilevelColour,
    _ => throw new ArgumentOutOfRangeException(nameof(name)),
  };

  private static byte[] _Source(string name) => name switch {
    "Grey" or "GreyQuality50" => _Pattern(23, 17, 1),
    "Colour" or "ColourQuality60" => _Pattern(19, 13, 3),
    "Bilevel" => _TwoLevels(21, 11, 1),
    _ => _TwoLevels(21, 11, 3),
  };

  [Test]
  [Category("Unit")]
  public void Header_IsParsed() {
    var file = BtpcReader.FromBytes(_Colour);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Channels), Is.EqualTo((19, 13, 3)));
      Assert.That(file.ColourType, Is.EqualTo('G'));
      Assert.That(file.Comment, Is.Empty);
      Assert.That(BtpcFile.ReadImageInfo(_Colour)!.Value.BitsPerPixel, Is.EqualTo(24));
      Assert.That(BtpcFile.ReadImageInfo(_Grey)!.Value.BitsPerPixel, Is.EqualTo(8));
    });
  }

  [TestCase("Grey", 'M')]
  [TestCase("Colour", 'G')]
  [TestCase("Bilevel", 'B')]
  [TestCase("BilevelColour", 'C')]
  [Category("Conformance")]
  public void LosslessFixture_DecodesToItsSource(string name, char colourType) {
    var file = BtpcReader.FromBytes(_Fixture(name));
    Assert.Multiple(() => {
      Assert.That(file.ColourType, Is.EqualTo(colourType));
      Assert.That(file.PixelData, Is.EqualTo(_Source(name)));
    });
  }

  [TestCase("GreyQuality50", _GREY_QUALITY50_SHA256)]
  [TestCase("ColourQuality60", _COLOUR_QUALITY60_SHA256)]
  [Category("Conformance")]
  public void LossyFixture_MatchesReferenceDecoder(string name, string sha256) {
    var file = BtpcReader.FromBytes(_Fixture(name));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(file.PixelData)), Is.EqualTo(sha256));
  }

  [TestCase("Grey", 23, 17, 1, 100)]
  [TestCase("GreyQuality50", 23, 17, 1, 50)]
  [TestCase("Colour", 19, 13, 3, 100)]
  [TestCase("Bilevel", 21, 11, 1, 100)]
  [TestCase("BilevelColour", 21, 11, 3, 100)]
  [Category("Conformance")]
  public void Writer_MatchesReferenceEncoderByteForByte(string name, int width, int height, int channels, int quality) {
    var file = new BtpcFile { Width = width, Height = height, Channels = channels, Quality = quality, Comment = "", PixelData = _Source(name) };
    Assert.That(BtpcWriter.ToBytes(file), Is.EqualTo(_Fixture(name)));
  }

  [Test]
  [Category("Unit")]
  public void LossyColour_IsCodedAsGrbAndStaysClose() {
    var source = _Pattern(70, 50, 3);
    var file = new BtpcFile { Width = 70, Height = 50, Channels = 3, Quality = 60, Comment = "", PixelData = source };
    var back = BtpcReader.FromBytes(BtpcWriter.ToBytes(file));
    var worst = 0;
    for (var i = 0; i < source.Length; ++i)
      worst = Math.Max(worst, Math.Abs(source[i] - back.PixelData[i]));

    Assert.Multiple(() => {
      Assert.That(back.ColourType, Is.EqualTo('G'));
      Assert.That(worst, Is.InRange(1, 40));
    });
  }

  [TestCase(PixelFormat.Gray8)]
  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Bgra32)]
  [Category("Unit")]
  public void RawImage_RoundTripsLosslessly(PixelFormat format) {
    var random = new Random(543);
    var bytesPerPixel = format switch { PixelFormat.Gray8 => 1, PixelFormat.Rgb24 => 3, _ => 4 };
    var pixels = new byte[97 * 61 * bytesPerPixel];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i / bytesPerPixel % 97 * 2 + i / bytesPerPixel / 97 + random.Next(6) + (format == PixelFormat.Bgra32 && i % 4 == 3 ? 255 : 0));

    var image = new RawImage { Width = 97, Height = 61, Format = format, PixelData = pixels };
    var expected = format == PixelFormat.Bgra32 ? image.EnsureFormat(PixelFormat.Rgb24) : image;
    var back = BtpcFile.ToRawImage(BtpcReader.FromBytes(BtpcWriter.ToBytes(BtpcFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(expected.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Comment_RoundTrips() {
    var file = new BtpcFile { Width = 5, Height = 3, Channels = 1, Quality = 100, Comment = "made for a test", PixelData = _Pattern(5, 3, 1) };
    Assert.That(BtpcReader.FromBytes(BtpcWriter.ToBytes(file)).Comment, Is.EqualTo("made for a test"));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    foreach (var length in new[] { 0, 6, 12, 20, 30 })
      Assert.Throws<InvalidDataException>(() => BtpcReader.FromBytes(_Grey[..length]), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = System.Text.Encoding.ASCII.GetBytes("btpc 5.a168M0\n99999\n99999\n\0").AsSpan().ToArray();
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => BtpcReader.FromBytes([.. data, .. new byte[64]]));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(16 << 20));
  }

  [Test]
  [Category("Unit")]
  public void ForeignData_IsRefused() {
    var png = FormatRegistry.Write(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] }, ImageFormat.Png)!;
    Assert.Multiple(() => {
      Assert.That(BtpcFile.ReadImageInfo(png), Is.Null);
      Assert.Throws<InvalidDataException>(() => BtpcReader.FromBytes(png));
    });
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsBtpcByItsSignature() =>
    Assert.That(FormatRegistry.DetectFromBytes(_Colour), Is.EqualTo(ImageFormat.Btpc));
}
