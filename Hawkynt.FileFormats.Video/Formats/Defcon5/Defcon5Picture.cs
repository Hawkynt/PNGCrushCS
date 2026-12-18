using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Defcon5;

/// <summary>Decodes a square-painted Defcon 5 picture payload into row-major palette indices.</summary>
public static class Defcon5Picture {

  /// <summary>Decodes only the picture commands, without a palette update or audio prefix.</summary>
  public static byte[] DecodeIndices(ReadOnlySpan<byte> data, int width, int height, ReadOnlySpan<byte> squareSizes) {
    ValidateGeometry(width, height);

    var pixels = new byte[width * height];
    var position = 0;
    foreach (var size in squareSizes) {
      if (size == 0)
        throw new InvalidDataException("Defcon 5 picture contains a zero square size.");

      while (true) {
        var colour = _Next(data, ref position);
        if (colour == 0)
          break;

        while (true) {
          var high = _Next(data, ref position);
          if (high == 255)
            break;

          // The stored offset counts pixel pairs from the start of the raster.
          var offset = ((high << 8) | _Next(data, ref position)) * 2;
          var x = offset % width;
          var y = offset / width;
          if (x + size > width || y + size > height)
            throw new InvalidDataException("Defcon 5 picture square runs outside the raster.");

          for (var row = 0; row < size; ++row)
            pixels.AsSpan(offset + row * width, size).Fill(colour);
        }
      }
    }

    for (var i = 0; i < pixels.Length; ++i)
      if (pixels[i] == 0)
        pixels[i] = _Next(data, ref position);

    if (position != data.Length)
      throw new InvalidDataException("Defcon 5 picture has unconsumed bytes.");

    return pixels;
  }

  internal static void ValidateGeometry(int width, int height) {
    const int maxPixels = 16 * 1024 * 1024;
    if (width <= 0 || height <= 0 || (long)width * height > maxPixels)
      throw new InvalidDataException("Defcon 5 picture dimensions are outside the supported raster bound.");
  }

  // A video packet's palette block: the first entry and the entry count (16-bit little endian),
  // then VGA RGB triples. On disk the range comes from the file header instead.
  internal static int ReadPaletteLength(ReadOnlySpan<byte> data) {
    if (data.Length < 4)
      throw new InvalidDataException("Defcon 5 palette range is truncated.");
    var start = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    if (start > 256 || count > 256 - start)
      throw new InvalidDataException("Defcon 5 palette exceeds 256 entries.");
    var length = 4 + count * 3;
    if (length > data.Length)
      throw new InvalidDataException("Defcon 5 palette entries are truncated.");
    return length;
  }

  private static byte _Next(ReadOnlySpan<byte> data, ref int position) {
    if (position >= data.Length)
      throw new InvalidDataException("Defcon 5 picture commands are truncated.");

    return data[position++];
  }
}
