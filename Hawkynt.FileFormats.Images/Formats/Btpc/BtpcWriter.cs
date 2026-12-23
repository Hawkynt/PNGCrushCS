using System;
using FileFormat.Btpc.Codec;

namespace FileFormat.Btpc;

/// <summary>Writes BTPC 5 files that the reference dbtpc decodes.</summary>
public static class BtpcWriter {

  public static byte[] ToBytes(BtpcFile file) {
    ArgumentNullException.ThrowIfNull(file.PixelData);
    var channels = file.Channels == 0 ? 3 : file.Channels;
    if (channels is not (1 or 3))
      throw new ArgumentException("BTPC stores grey or RGB pictures only.", nameof(file));

    if (file.Width <= 0 || file.Height <= 0)
      throw new ArgumentException("BTPC pictures need a positive size.", nameof(file));

    var count = file.Width * file.Height;
    if (file.PixelData.Length < (long)count * channels)
      throw new ArgumentException("Pixel data is shorter than the picture.", nameof(file));

    var planes = new byte[channels][];
    if (channels == 1)
      planes[0] = file.PixelData[..count];
    else {
      // Components go in G, R, B order.
      for (var k = 0; k < 3; ++k)
        planes[k] = new byte[count];

      for (var i = 0; i < count; ++i) {
        planes[1][i] = file.PixelData[3 * i];
        planes[0][i] = file.PixelData[3 * i + 1];
        planes[2][i] = file.PixelData[3 * i + 2];
      }
    }

    var quality = file.Quality is > 0 and < 100 ? file.Quality : 100;
    var comment = file.Comment ?? "";
    if (comment.Length > 254 || comment.Contains('\0'))
      throw new ArgumentException("BTPC comments are at most 254 characters without NUL.", nameof(file));

    return BtpcEncoder.Encode(planes, file.Height, file.Width, quality, comment);
  }
}
