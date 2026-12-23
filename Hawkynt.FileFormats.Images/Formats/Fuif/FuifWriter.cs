using System;
using FileFormat.Fuif.Codec;

namespace FileFormat.Fuif;

/// <summary>Writes 8-bit FUIF files losslessly; see <see cref="FuifEncoder"/> for how.</summary>
public static class FuifWriter {

  public static byte[] ToBytes(FuifFile file) {
    ArgumentNullException.ThrowIfNull(file.PixelData);
    if (file.Channels is < 1 or > 4)
      throw new ArgumentException("FUIF writer stores 1 to 4 channels.", nameof(file));

    if (file.BitDepth is not (0 or 8))
      throw new ArgumentException("FUIF writer stores 8-bit samples only.", nameof(file));

    if (file.Width <= 0 || file.Height <= 0)
      throw new ArgumentException("FUIF pictures need a positive size.", nameof(file));

    var count = file.Width * file.Height;
    if (file.PixelData.Length < (long)count * file.Channels)
      throw new ArgumentException("Pixel data is shorter than the picture.", nameof(file));

    var planes = new short[file.Channels][];
    for (var c = 0; c < file.Channels; ++c) {
      planes[c] = new short[count];
      for (var i = 0; i < count; ++i)
        planes[c][i] = file.PixelData[i * file.Channels + c];
    }

    return FuifEncoder.Encode(planes, file.Width, file.Height, 8);
  }
}
