using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.Tiff.Tests;

/// <summary>
/// Separated (CMYK) TIFFs come out as the colours they print as.
/// </summary>
/// <remarks>
/// The ink samples were handed on as if they were red, green, blue and alpha, so a cyan page came
/// out red and a page with any black on it came out see-through. They are now turned into light the
/// way libtiff's RGBA interface does it: each channel is the white its ink and the black leave.
/// </remarks>
[TestFixture]
public sealed class TiffCmykTests {

  /// <summary>Builds a little-endian one-strip 8-bit separated TIFF with <paramref name="samplesPerPixel"/> samples per pixel.</summary>
  private static byte[] _Separated(byte[] samples, int width, int height, int samplesPerPixel) {
    const int entries = 9;
    var ifd = 8;
    var dataAt = ifd + 2 + entries * 12 + 4;
    var file = new byte[dataAt + samples.Length];

    file[0] = (byte)'I'; file[1] = (byte)'I';
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2), 42);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)ifd);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(ifd), entries);

    var at = ifd + 2;
    void Entry(ushort tag, ushort type, uint count, uint value) {
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), tag);
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 2), type);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 4), count);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 8), value);
      at += 12;
    }

    Entry(256, 3, 1, (uint)width);                // width
    Entry(257, 3, 1, (uint)height);               // height
    Entry(258, 3, 1, 8);                          // bits per sample
    Entry(259, 3, 1, 1);                          // no compression
    Entry(262, 3, 1, 5);                          // separated
    Entry(273, 4, 1, (uint)dataAt);               // strip offset
    Entry(277, 3, 1, (uint)samplesPerPixel);      // samples per pixel
    Entry(279, 4, 1, (uint)samples.Length);       // strip byte count
    Entry(284, 3, 1, 1);                          // chunky

    samples.CopyTo(file, dataAt);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void InksComeOutAsTheColoursTheyPrint() {
    byte[] ink = [
      255, 0, 0, 0,     // cyan
      0, 255, 0, 0,     // magenta
      0, 0, 255, 0,     // yellow
      0, 0, 0, 255,     // black
      0, 0, 0, 0,       // paper
    ];
    var rgb = TiffFile.ToRawImage(TiffReader.FromBytes(_Separated(ink, 5, 1, 4))).ToRgb24();

    Assert.That(rgb, Is.EqualTo(new byte[] {
      0, 255, 255,
      255, 0, 255,
      255, 255, 0,
      0, 0, 0,
      255, 255, 255,
    }));
  }

  [Test]
  [Category("Unit")]
  public void BlackDarkensEveryChannelByWhatItLeaves() {
    // 100 cyan, 50 magenta, 0 yellow under 128 black: each channel is (255 - ink) * (255 - 128) / 255.
    var rgb = TiffFile.ToRawImage(TiffReader.FromBytes(_Separated([100, 50, 0, 128], 1, 1, 4))).ToRgb24();

    Assert.That(rgb, Is.EqualTo(new byte[] { 155 * 127 / 255, 205 * 127 / 255, 255 * 127 / 255 }));
  }

  [Test]
  [Category("Unit")]
  public void AFifthSampleIsKeptAsAlpha() {
    var image = TiffFile.ToRawImage(TiffReader.FromBytes(_Separated([0, 255, 0, 0, 77], 1, 1, 5)));
    var rgba = image.ToRgba32();

    Assert.That(rgba, Is.EqualTo(new byte[] { 255, 0, 255, 77 }));
  }
}
