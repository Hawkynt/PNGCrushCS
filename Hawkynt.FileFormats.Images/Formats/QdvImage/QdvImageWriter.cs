using System;
using System.Buffers.Binary;

namespace FileFormat.QdvImage;

/// <summary>Assembles a QDV picture: the size, the palette, then a byte a pixel.</summary>
public static class QdvImageWriter {

  public static byte[] ToBytes(QdvImageFile file) {
    var pixels = file.PixelData;
    var palette = file.Palette;
    var count = (long)file.Width * file.Height;
    if (file.Width is < 1 or > ushort.MaxValue || file.Height is < 1 or > ushort.MaxValue
        || count > QdvImageFile.MaxPixels || pixels is null || pixels.Length != count
        || palette is null || (palette.Length != QdvImageFile.PaletteSize && palette.Length != (file.HighestIndex + 1) * 3))
      throw new ArgumentException("Invalid QDV dimensions, palette or pixel count.", nameof(file));
    foreach (var index in pixels)
      if (index >= palette.Length / 3)
        throw new ArgumentException("QDV palette index out of range.", nameof(file));

    var result = new byte[QdvImageFile.HeaderSize + palette.Length + pixels.Length];
    BinaryPrimitives.WriteUInt16BigEndian(result, (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2), (ushort)file.Height);
    result[4] = file.HighestIndex;
    palette.CopyTo(result, QdvImageFile.HeaderSize);
    pixels.CopyTo(result, QdvImageFile.HeaderSize + palette.Length);
    return result;
  }
}
