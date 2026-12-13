using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DeskMatePaint.Tests;

[TestFixture]
public sealed class DeskMatePaintTests {

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void BothModesRoundTrip(bool compressed) {
    var pixels = new byte[312 * 176];
    Array.Fill(pixels, (byte)6, 312, 312);
    var bytes = DeskMatePaintFile.ToBytes(new DeskMatePaintFile { PixelData = pixels, Compressed = compressed });
    var file = DeskMatePaintFile.FromSpan(bytes);
    Assert.That(file.PixelData, Is.EqualTo(pixels));
    Assert.That(file.Compressed, Is.EqualTo(compressed));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.DeskMatePaint));
    Assert.That(DeskMatePaintFile.ReadImageInfo(bytes)!.Value.BitsPerPixel, Is.EqualTo(4));
    Assert.Throws<InvalidDataException>(() => DeskMatePaintFile.FromSpan(bytes[..21]));
    Assert.That(DeskMatePaintFile.ReadImageInfo(bytes[..21]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ReadsIndependentRawFixtureAndPreservesHeader() {
    var bytes = new byte[22 + 312 * 176 / 2];
    bytes[0] = 0x13;
    bytes[1] = (byte)'P';
    bytes[2] = (byte)'N';
    bytes[3] = (byte)'T';
    bytes[10] = 0x42;
    bytes[22] = 0x1F;
    bytes[^1] = 0xA3;
    var decoded = DeskMatePaintFile.FromSpan(bytes);
    Assert.That(decoded.PixelData[..2], Is.EqualTo(new byte[] { 1, 15 }));
    Assert.That(decoded.PixelData[^2..], Is.EqualTo(new byte[] { 10, 3 }));
    Assert.That(DeskMatePaintFile.ToBytes(decoded), Is.EqualTo(bytes));
  }

  /// <summary>Deark's reading of a stream that does not fill the raster: zero-filled, overlong run cut off.</summary>
  [Test]
  [Category("Unit")]
  public void ShortAndOverlongRunStreamsAreClampedToTheRaster() {
    var shortStream = new byte[22 + 3];
    "\x13PNT"u8.CopyTo(shortStream);
    shortStream[22] = 0x5A;
    shortStream[23] = 2;
    shortStream[24] = 0xFF;
    var decoded = DeskMatePaintFile.FromSpan(shortStream).PixelData;
    Assert.That(decoded[..4], Is.EqualTo(new byte[] { 5, 10, 5, 10 }));
    Assert.That(decoded[4..], Is.All.EqualTo(0), "past the stream, and the lone trailing byte has no count");

    var overlong = new byte[22 + 2 * 109];
    "\x13PNT"u8.CopyTo(overlong);
    for (var at = 22; at < overlong.Length; at += 2) {
      overlong[at] = 0x77;
      overlong[at + 1] = 255;
    }
    Assert.That(DeskMatePaintFile.FromSpan(overlong).PixelData, Is.All.EqualTo(7));
    Assert.That(FormatRegistry.DetectFromBytes(overlong.AsSpan(0, 64)), Is.EqualTo(ImageFormat.DeskMatePaint), "the magic alone identifies it");
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pnt");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => DeskMatePaintFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
