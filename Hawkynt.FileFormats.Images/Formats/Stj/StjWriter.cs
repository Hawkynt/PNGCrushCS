using System;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Stj;

/// <summary>Writes STJ stereoscopic images: a baseline JPEG with the APP5 <c>3Dpic</c> segment right after JFIF's APP0.</summary>
public static class StjWriter {

  public static byte[] ToBytes(StjFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Jpeg.Length < 4 || file.Jpeg[0] != 0xFF || file.Jpeg[1] != 0xD8)
      throw new ArgumentException("The STJ file holds no JPEG.", nameof(file));

    return StjReader.HasMarker(file.Jpeg) ? file.Jpeg[..] : InsertMarker(file.Jpeg);
  }

  /// <summary>Encodes a side-by-side picture as a baseline JPEG and marks it as STJ.</summary>
  internal static StjFile Encode(RawImage image) {
    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24);
    if (rgb.Width < 2)
      throw new ArgumentException("An STJ picture must be at least two pixels wide to hold two views.", nameof(image));

    var jpeg = JpegWriter.LossyEncode(rgb.PixelData, rgb.Width, rgb.Height, 90, JpegMode.Baseline, JpegSubsampling.Chroma444, optimizeHuffman: true, isGrayscale: false, metadata: null);
    return new() { Jpeg = InsertMarker(jpeg), Width = rgb.Width, Height = rgb.Height };
  }

  /// <summary>
  /// Puts <c>FF E5 00 08 '3Dpic' 00</c> after the JFIF APP0 segment (or straight after SOI when there is
  /// none), the position StereoPhoto Maker's files have it in: before the quantisation tables.
  /// </summary>
  internal static byte[] InsertMarker(byte[] jpeg) {
    var at = 2;
    if (jpeg.Length >= 6 && jpeg[2] == 0xFF && jpeg[3] == 0xE0)
      at = 4 + (jpeg[4] << 8 | jpeg[5]);
    if (at > jpeg.Length)
      throw new ArgumentException("The JPEG's APP0 segment runs past its end.", nameof(jpeg));

    byte[] segment = [0xFF, 0xE5, 0x00, 0x08, (byte)'3', (byte)'D', (byte)'p', (byte)'i', (byte)'c', 0x00];
    var result = new byte[jpeg.Length + segment.Length];
    jpeg.AsSpan(0, at).CopyTo(result);
    segment.CopyTo(result, at);
    jpeg.AsSpan(at).CopyTo(result.AsSpan(at + segment.Length));
    return result;
  }
}
