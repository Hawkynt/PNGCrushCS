using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.QdvImage;

/// <summary>Reads QDV pictures from bytes, streams, or file paths.</summary>
public static class QdvImageReader {

  public static QdvImageFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("QDV picture not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static QdvImageFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  internal static bool TryLayout(ReadOnlySpan<byte> data, out int width, out int height, out int paletteSize) {
    width = height = paletteSize = 0;
    if (data.Length < QdvImageFile.MinFileSize)
      return false;

    width = BinaryPrimitives.ReadUInt16BigEndian(data);
    height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    var count = (long)width * height;
    if (count < 1 || count > QdvImageFile.MaxPixels)
      return false;

    var compact = (data[4] + 1) * 3;
    paletteSize = data.Length == QdvImageFile.HeaderSize + compact + count ? compact
      : data.Length == QdvImageFile.HeaderSize + QdvImageFile.PaletteSize + count ? QdvImageFile.PaletteSize : 0;
    if (paletteSize == 0)
      return false;
    var colors = paletteSize / 3;
    if (colors < 256)
      foreach (var index in data[(QdvImageFile.HeaderSize + paletteSize)..])
        if (index >= colors)
          return false;
    return true;
  }

  public static QdvImageFile FromSpan(ReadOnlySpan<byte> data) {
    if (!TryLayout(data, out var width, out var height, out var paletteSize))
      throw new InvalidDataException("Invalid QDV dimensions, palette, pixel indices or file length.");
    return new() {
      Width = width,
      Height = height,
      HighestIndex = data[4],
      Palette = data.Slice(QdvImageFile.HeaderSize, paletteSize).ToArray(),
      PixelData = data[(QdvImageFile.HeaderSize + paletteSize)..].ToArray(),
    };
  }

  public static QdvImageFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }
}
