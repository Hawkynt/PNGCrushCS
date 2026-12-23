using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Pgf.Tests;

[TestFixture]
public sealed class PgfTests {

  // Fixtures written by libpgf 7.26.50 (single-threaded, unchanged encoder) from the pattern below:
  // row y, byte i of a tightly packed row is (17*i + 29*y + 50*(i % 3)) & 255.
  private static readonly byte[] _Gray8 = Convert.FromBase64String(
    "UEdGdhAAAAANAAAACwAAAAEACAEBCKfJzgAAADMAqB8gonmnL6G1h2oZQ+gQADDvBwCXAWmFnBtiETqqwiRNVItOpG6kK+HUKVkAcO4HXAAAAO8AZzIra86Y"
    + "pasgzhgBABF/AAAAgIDSBB4zAAC7AOe6qNbZR2j3AcDBHwAAAMY0ZGZkGCgAAAAAYQAxLwYASv5kaUYd1pRpywAAAAAAAAAAPwATAC9/AADSEmnAOUSEAMIA"
    + "AAAAAAAAPwADAC1/AABkyjqZqTVl2jIAAAAAAAAAPwABAC1/AACKRqNpNHvbtm0DAAAAAAAA");

  private static readonly byte[] _RgbRoi = Convert.FromBase64String(
    "UEdGfhAAAAANAAAACwAAAAEAGAMDCKfJ8AIAABMAKoCmEyCGKBlrz9V3teUGAAAATQAphUiVKgDRYBIAOQAx010NAABHPAClAAAAANT1mVQ3AAAAAAAAAMZY"
    + "gA7PAQAAAAAAAP/+/1//AwAAIQBlgOcSYGCgaDGe+aap8SsBd0QJm2QvWTMhxVyVze2pkKJMFQAAAAAAAACrALcy2d9fVBKz5FscAAAAAigyEhEAEQBVACGk"
    + "qaZCA0IxgCQIFAwAAAAAAB0ALzUgADAAn8dzFgAAAAAPAE4AAAAAAAAAAAAAAAAADwBOAAAAAAAAAAAAAAAAABkAKoDoDiC/tqqeNymjAABxAKEi2ZIuWekA"
    + "AAAAAAAAMQCxa9UAAACcRYMCHQAjOr/YkOcJAAAACwATAI7xOnHwAQAAEwAxAYq5OgFIAQAAAAAAAOmSRbtuAQAAAAAAAP//////AwAAKABlgGkKYLoNKp8v"
    + "0wDHECOb1m7utMS+bpFLAQAAAAD5AGVCxExjG2ZEqIi01q3f/w8AACDAsAB7AGHk/4xMEXkWAAA/rhiZhgAAAAAAAABJACPyulQOAACIxAAAGGYAAAAAAAsA"
    + "GwAAAAAAAAAAAAAAAAALABsAAAAAAAAAAAAAAAAACwAbAAAAAAAAAAAAAAAAAAsAGwAAAAAAAAAAAAAAAAAaACqAaA2glJNhjFFGAwAAfwAxZf33dNn/SQAA"
    + "AQAAADkAMVXIDgAAWpkPFykAYVINAAAAWqkQtgUAAAATACEBlkicnDEAAAAAAAAAJJS5O6MAAAAAAAAA23SJIl0DAAAAAAAA//////8DAAAnAGWAqQogMSQN"
    + "GVPvAFNYWSFL6OIoI2KCmh7lWAAAAAAAAADXALetlEVb6kiR0/ok+VoGRWjADpEAIx437W+V2WjRAB3nn0wAAAAAUQAz+29S8QBAAQDICAAMAAAAAAAPAEoA"
    + "AAAAAAAAAAAAAAAADwBKAAAAAAAAAAAAAAAAAA8ASgAAAAAAAAAAAAAAAAAPAEoAAAAAAAAAAAAAAAAA");

  private static readonly byte[] _RgbaQuality4 = Convert.FromBase64String(
    "UEdGdhAAAAANAAAACwAAAAEEIAQRCKfJBgEAAEEAZhRABCM2A+qBDIAdPwAAAGcCMdqI0yPNW4mtiDHEzZh7IDEQ1OSan52pqwgjhSsZlJSiaH0A8N8HAAAA"
    + "AAAAAMcCYSadZjr55FkxE6p6GPl5b/uEiLBdVUkbIb8QzRj1ddPWPtUvJUPERWQAkN4HAKt0AGBVA4vQDgAAAJUBMbqqUIkyk++IrBOdSYzMXIqO7m6rKQB4"
    + "7wP2m4MpFoA2Y5gKSlcIylpp8uoBCAMBIdVLRMteL7WNthH1BACs9wEAdcQTIl0ICy6K1hAAgIaELAQRKzNfFBt5MSUAAGEA8hgSAOb79HIBCWkigUCUgCZg"
    + "BgAAAPZOiABA4xYZAOCUHfQAAAA=");

  private static readonly byte[] _Gray16 = Convert.FromBase64String(
    "UEdGdhAAAAANAAAACwAAAAEAEAEKEKfJrgEAAGsAMB2gUXQbQ8NZ2veYMwwArPsBAAB7AbFVvZe25xpRY6uxkbi6YkgMKQnJBEC7HwAAABIAABMBYV6MEFaa"
    + "EoKaCTNTCCQA1PsBsWCSZhoAAADBAPOzqq/rpC7nCgAO/gAA1IyBicMQlCUAIAAAUQDhAwBm/gCUeRmuEsvTWQECAIAAAAAAPwABAD1/AAAuGZpZPLdzMw0Q"
    + "AAAEAAAAPwABADt/AAA7VI+6mLE8nRUgAAAIAAAAMwAADP0BAABoA9/qg1FcejlAAAAQAAAAbwAaxRkDAO9+AAAAKp5Jz0nu64kGQACAEAAAAKUAtaW8qptt"
    + "MgA49wMAAAAdppu/jISDhCCgQBAEAwAAZwAhyycAcO8HAAAAjihMcZ3LjUswAjhgAAAAAF0AMSMBgHs/f2sCIxAH09ZcORABJQAAADMAABz8AQAAe7riMzhr"
    + "0rRpEAAAAAAAAAAAAAAzAAAc/AEAAAKr+ejDBAkCBAsAAAAAAAAAAAAAMwAAHPwBAAAz9gf4Y2rStGkQAAAAAAAAAAAAADMAABz8AQAALBaLxWJt27ZtGwAA"
    + "AAAAAAAAAAA=");

  private static readonly byte[] _Bitmap = Convert.FromBase64String(
    "UEdGdhAAAAANAAAACwAAAAEAAQEAAafJNgAAAA0A4ggATgDS/gApAoIQSyypSsoSKSaqTFRXsvpEVT11f019fZnpJWsn7lIA4NwPAAAAAAAAAA==");

  private static readonly byte[] _TinyRgb = Convert.FromBase64String(
    "UEdGdhAAAAADAAAAAwAAAAAAGAMDCKfJw/////b///8pAAAA4P///xMAAAAGAAAA/f///zAAAAAjAAAAQwAAAEMAAABDAAAAQwAAAEMAAABD////QwAAAEMA"
    + "AABD////vf///73///+9////vf///73///+9////vf///73///+9////");

  private static readonly byte[] _Cmyk = Convert.FromBase64String(
    "UEdGdhAAAAANAAAACwAAAAEAIAQECKfJtgIAAK0AKRMAGidGZ9TtAET1AQAAAO8DUHOguPSn/1pUdFHRS0tZNNoxF6WTaVFVwdrxTnxyqaSm0stzaGcQhL2q"
    + "MJkcLJ2iyiUJK6rgGd4jprQBAJF7AAAAAAAAAP8EIqLBcJ+6B88wphERtquqyJFpcgmTxbKixZPZpZI8l++S6t9ThGzuKSlV9BfibQs5lTRhUtfal1BnI6wo"
    + "6oqK9RKVLy+PtFoFt5WIUwEAi3sAAACTJWJmABDuqgnnAAAaAACtAzHaiNMjzVuJuWryrExiQlUPIz/v90xitJYlZi61rksz0kyTxCeT/HqqR2vZlsiJluj2"
    + "SgofnZwAgNM9AAAAgJmKALJjw4p+mPUIAAAAaFZR20BpQMEBAAAAGEB71SYhAQAAHQJhJp2xVaESZSbfEVknW+p2y24kNyLuBGHsuzUlRJQBgNQ9o3SQgDUZ"
    + "AwA0DNZ1UCygAhkgABIAAABAFQncxVhABScACRABAAAAC3WIVEANiBJKAAAAADMBcbumjBDTsme/VAgpP2JEBQD87gEAAPybwioKyG6K1hAAAAAI/sKPhM6c"
    + "OTMAAAAAAAAAjI7h4WfOnDljAAAAAAAAANiKGBoVlDJFiQAAAAAAAHcAIYhhUQPwvAcAAH/gTLA8gcKEATQBMwAAAEAEgAQwEGOMMWYAAAAAAAAASAAAQgCM"
    + "McaYEwAAAAAAAIBPpcLSEYsRokgBAAAAAAB/AHE7jhMFAM97AADuZYqMXZVKk1IAAAAAAAAAwACQAIaed8+7FwAAAAAAAACJIEEkQs+7580DAAAAAAAAgJIi"
    + "MqQUlDJFiQAAAAAAYwAjmBQANO8BAAAAGheLhdJIEpKEBAAAAAAAAIAMk8lksm3btm0DAAAAAAAAAAAAAADAtm3btgEAAAAAAABQLpflctn2tm3bAAAAAAAA"
    + "AAA=");

  // SHA-256 of libpgf's own decoding of _RgbaQuality4 (BGRA, 13x11).
  private const string _RGBA_QUALITY4_SHA256 = "ab0033e2421b42bdd4a02484afa0aa45fabc9c1236191c0000b5862c36790f8f";

  private static byte[] _Pattern(int width, int height, int bitsPerPixel) {
    var pitch = (width * bitsPerPixel + 7) / 8;
    var data = new byte[pitch * height];
    for (var y = 0; y < height; ++y)
      for (var i = 0; i < pitch; ++i)
        data[y * pitch + i] = (byte)(17 * i + 29 * y + 50 * (i % 3));

    return data;
  }

  private static byte[] _Fixture(string name) => name switch {
    "Gray8" => _Gray8,
    "RgbRoi" => _RgbRoi,
    "RgbaQuality4" => _RgbaQuality4,
    "Gray16" => _Gray16,
    "Bitmap" => _Bitmap,
    "TinyRgb" => _TinyRgb,
    "Cmyk" => _Cmyk,
    _ => throw new ArgumentOutOfRangeException(nameof(name)),
  };

  [Test]
  [Category("Unit")]
  public void Header_IsParsed() {
    var file = PgfReader.FromBytes(_Gray8);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((13, 11)));
      Assert.That(file.Mode, Is.EqualTo(PgfImageMode.GrayScale));
      Assert.That(file.Levels, Is.EqualTo(1));
      Assert.That(file.Quality, Is.EqualTo(0));
      Assert.That(file.VersionFlags, Is.EqualTo(PgfFile.CurrentVersion));
      Assert.That(PgfFile.ReadImageInfo(_Gray8)!.Value.BitsPerPixel, Is.EqualTo(8));
    });
  }

  [TestCase("Gray8", 13, 11, 8, PgfImageMode.GrayScale)]
  [TestCase("RgbRoi", 13, 11, 24, PgfImageMode.RgbColor)]
  [TestCase("Gray16", 13, 11, 16, PgfImageMode.Gray16)]
  [TestCase("TinyRgb", 3, 3, 24, PgfImageMode.RgbColor)]
  [TestCase("Cmyk", 13, 11, 32, PgfImageMode.CmykColor)]
  [Category("Conformance")]
  public void LosslessFixture_DecodesToItsSource(string name, int width, int height, int bpp, PgfImageMode mode) {
    var file = PgfReader.FromBytes(_Fixture(name));
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Mode), Is.EqualTo((width, height, mode)));
      Assert.That(file.PixelData, Is.EqualTo(_Pattern(width, height, bpp)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void Bitmap_DecodesToItsSourceWithClearedPadding() {
    var expected = _Pattern(13, 11, 1);
    for (var y = 0; y < 11; ++y)
      expected[y * 2 + 1] &= 0xF8;

    Assert.That(PgfReader.FromBytes(_Bitmap).PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Conformance")]
  public void LossyRgba_MatchesLibpgf() {
    var file = PgfReader.FromBytes(_RgbaQuality4);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(file.PixelData)), Is.EqualTo(_RGBA_QUALITY4_SHA256));
  }

  [TestCase("Gray8", 13, 11, PgfImageMode.GrayScale, 0)]
  [TestCase("Gray16", 13, 11, PgfImageMode.Gray16, 0)]
  [TestCase("Bitmap", 13, 11, PgfImageMode.Bitmap, 0)]
  [TestCase("TinyRgb", 3, 3, PgfImageMode.RgbColor, 0)]
  [TestCase("Cmyk", 13, 11, PgfImageMode.CmykColor, 0)]
  [TestCase("RgbaQuality4", 13, 11, PgfImageMode.Rgba, 4)]
  [Category("Conformance")]
  public void Writer_MatchesLibpgfByteForByte(string name, int width, int height, PgfImageMode mode, int quality) {
    var file = new PgfFile {
      Width = width, Height = height, Mode = mode, Quality = quality,
      PixelData = _Pattern(width, height, PgfFile.BitsPerPixelOf(mode)),
    };
    Assert.That(PgfWriter.ToBytes(file), Is.EqualTo(_Fixture(name)));
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  [TestCase(PixelFormat.Rgb24, 3)]
  [TestCase(PixelFormat.Rgba32, 4)]
  [TestCase(PixelFormat.Rgb48, 6)]
  [Category("Unit")]
  public void RawImage_RoundTripsLosslessly(PixelFormat format, int bytesPerPixel) {
    const int width = 70, height = 45;
    var pixels = new byte[width * height * bytesPerPixel];
    var random = new Random(549);
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)((i % (width * bytesPerPixel)) * 3 + i / (width * bytesPerPixel) * 2 + random.Next(8));

    var image = new RawImage { Width = width, Height = height, Format = format, PixelData = pixels };
    var bytes = PgfWriter.ToBytes(PgfFile.FromRawImage(image));
    var back = PgfFile.ToRawImage(PgfReader.FromBytes(bytes)).EnsureFormat(format);
    Assert.That(back.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void IndexedImage_KeepsIndicesAndPalette() {
    var palette = new byte[256 * 3];
    for (var i = 0; i < palette.Length; ++i)
      palette[i] = (byte)(i * 7);

    var pixels = Enumerable.Range(0, 40 * 30).Select(i => (byte)(i % 97)).ToArray();
    var image = new RawImage { Width = 40, Height = 30, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
    var back = PgfFile.ToRawImage(PgfReader.FromBytes(PgfWriter.ToBytes(PgfFile.FromRawImage(image))));
    Assert.Multiple(() => {
      Assert.That(back.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(back.PixelData, Is.EqualTo(pixels));
      Assert.That(back.Palette, Is.EqualTo(palette));
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    foreach (var length in new[] { 0, 3, 7, 12, 20, 30, _Gray8.Length / 2, _Gray8.Length - 9 })
      Assert.Throws<InvalidDataException>(() => PgfReader.FromBytes(_Gray8[..length]), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _Gray8[..];
    data[8] = data[9] = data[10] = 0xFF;
    data[11] = 0x7F;
    data[12] = data[13] = data[14] = 0xFF;
    data[15] = 0x7F;
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => PgfReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(16 << 20));
  }

  [Test]
  [Category("Unit")]
  public void ForeignData_IsRefused() {
    var png = FormatRegistry.Write(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] }, ImageFormat.Png)!;
    Assert.Multiple(() => {
      Assert.That(PgfFile.ReadImageInfo(png), Is.Null);
      Assert.Throws<InvalidDataException>(() => PgfReader.FromBytes(png));
    });
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsPgfByItsSignature() {
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(_Gray8), Is.EqualTo(ImageFormat.Pgf));
      Assert.That(FormatRegistry.DetectFromBytes(_RgbRoi), Is.EqualTo(ImageFormat.Pgf));
    });
  }
}
