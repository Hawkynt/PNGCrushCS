using System;
using System.IO;

namespace FileFormat.Defcon5;

/// <summary>Decodes a square-painted Defcon 5 picture payload into row-major palette indices.</summary>
public static class Defcon5Picture {

  /// <summary>Decodes only the picture commands, without a palette update or audio prefix.</summary>
  public static byte[] DecodeIndices(ReadOnlySpan<byte> data, int width, int height, ReadOnlySpan<byte> squareSizes) {
    // Limit untrusted geometry before allocating. The coded offset is only 16 bits.
    const int maxPixels = 16 * 1024 * 1024;
    if (width <= 0 || height <= 0 || (long)width * height > maxPixels)
      throw new InvalidDataException("Defcon 5 picture dimensions are outside the supported raster bound.");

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

          var offset = (high << 8) | _Next(data, ref position);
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

  private static byte _Next(ReadOnlySpan<byte> data, ref int position) {
    if (position >= data.Length)
      throw new InvalidDataException("Defcon 5 picture commands are truncated.");

    return data[position++];
  }
}
