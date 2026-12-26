using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Tiff.Tests;

/// <summary>What goes through the registry's TIFF writer comes back from its reader: no sample dropped or reordered.</summary>
[TestFixture]
[Category("Unit")]
public sealed class TiffRegistryWriteTests {

  private static RawImage _Image(PixelFormat format, int bytesPerPixel)
    => new() {
      Width = 3,
      Height = 2,
      Format = format,
      PixelData = Enumerable.Range(0, 3 * 2 * bytesPerPixel).Select(i => (byte)(i * 37 + 11)).ToArray(),
    };

  private static RawImage _RoundTrip(RawImage source) => FormatRegistry.Read(FormatRegistry.Write(source, ImageFormat.Tiff)!)!;

  [Test]
  public void Rgba32_KeepsItsAlpha() {
    var source = _Image(PixelFormat.Rgba32, 4);
    var back = _RoundTrip(source);
    Assert.That((back.Format, back.PixelData), Is.EqualTo((PixelFormat.Rgba32, source.PixelData)));
  }

  [Test]
  public void GrayAlpha16_KeepsItsAlphaAndIsGrey() {
    var source = _Image(PixelFormat.GrayAlpha16, 2);
    var bytes = FormatRegistry.Write(source, ImageFormat.Tiff)!;
    var back = FormatRegistry.Read(bytes)!;
    Assert.Multiple(() => {
      Assert.That((back.Format, back.PixelData), Is.EqualTo((PixelFormat.GrayAlpha16, source.PixelData)));
      Assert.That(TiffReader.FromBytes(bytes).ColorMode, Is.EqualTo(TiffColorMode.Grayscale));
    });
  }

  [Test]
  public void Rgb48_IsWrittenNotRefused() {
    var source = _Image(PixelFormat.Rgb48, 6);
    var bytes = FormatRegistry.Write(source, ImageFormat.Tiff)!;
    var file = TiffReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That((file.SamplesPerPixel, file.BitsPerSample), Is.EqualTo((3, 16)));
      // RawImage's sixteen-bit samples are big-endian; the file is little-endian ("II").
      var first = (source.PixelData[0] << 8) | source.PixelData[1];
      Assert.That(BitConverter.ToUInt16(file.PixelData, 0), Is.EqualTo(first));
    });
  }

  [Test]
  public void Rgba64_KeepsItsAlphaAtSixteenBits() {
    var source = _Image(PixelFormat.Rgba64, 8);
    var file = TiffReader.FromBytes(FormatRegistry.Write(source, ImageFormat.Tiff)!);
    Assert.Multiple(() => {
      Assert.That((file.SamplesPerPixel, file.BitsPerSample), Is.EqualTo((4, 16)));
      var alpha = (source.PixelData[6] << 8) | source.PixelData[7];
      Assert.That(BitConverter.ToUInt16(file.PixelData, 6), Is.EqualTo(alpha));
    });
  }

  [Test]
  public void Gray16_RoundTripsInItsOwnByteOrder() {
    var source = _Image(PixelFormat.Gray16, 2);
    var back = _RoundTrip(source);
    Assert.That((back.Format, back.PixelData), Is.EqualTo((PixelFormat.Gray16, source.PixelData)));
  }
}
