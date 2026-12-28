using System;
using System.IO;

namespace FileFormat.SunRaster;

/// <summary>Reads Sun Raster files from bytes, streams, or file paths.</summary>
public static class SunRasterReader {

  public static SunRasterFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Sun Raster file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static SunRasterFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static SunRasterFile FromSpan(ReadOnlySpan<byte> data) {

    if (data.Length < SunRasterHeader.StructSize)
      throw new InvalidDataException("Data too small for a valid Sun Raster file.");

    var span = data;
    var header = SunRasterHeader.ReadFrom(span);

    if (header.Magic != SunRasterHeader.MagicValue)
      throw new InvalidDataException("Invalid Sun Raster magic number.");

    var width = header.Width;
    var height = header.Height;
    var depth = header.Depth;
    var type = header.Type;
    var mapType = header.MapType;
    var mapLength = header.MapLength;

    var offset = SunRasterHeader.StructSize;
    if (mapLength < 0 || mapLength > data.Length - offset)
      throw new InvalidDataException($"The Sun Raster colour map is said to have {mapLength} bytes, more than the file.");

    // Read colormap
    byte[]? palette = null;
    var paletteColorCount = 0;
    if (mapLength > 0 && mapType == 1) {
      // RGB colormap: R[n], G[n], B[n] stored as three consecutive planes
      paletteColorCount = mapLength / 3;
      palette = new byte[paletteColorCount * 3];
      for (var i = 0; i < paletteColorCount; ++i) {
        palette[i * 3] = data[offset + i];                          // R
        palette[i * 3 + 1] = data[offset + paletteColorCount + i];  // G
        palette[i * 3 + 2] = data[offset + paletteColorCount * 2 + i]; // B
      }

      offset += mapLength;
    } else if (mapLength > 0) {
      // Raw or no colormap, skip
      offset += mapLength;
    }

    // Read pixel data
    var remainingBytes = data.Length - offset;
    var rasterType = (SunRasterType)type;

    // A run paints at most 256 bytes from three and stored rows are what they are, so a header stating
    // more than that of the data states a size the picture does not have. Allocated as stated, ten
    // kilobytes asked for two gigabytes. A file that is cut off keeps being read as far as it goes.
    var room = (rasterType == SunRasterType.ByteEncoded ? 256L : 2L) * remainingBytes + (1 << 20);
    if (width <= 0 || height <= 0 || depth <= 0 || ((Int128)width * depth + 15) / 16 * 2 * height > room)
      throw new InvalidDataException($"The Sun Raster states {width} x {height} at {depth} bits, more than its {remainingBytes} bytes of pixels can hold.");

    var rawPixelData = new byte[remainingBytes];
    data.Slice(offset, remainingBytes).CopyTo(rawPixelData.AsSpan(0));

    // Rows are padded to 16-bit (2-byte) boundary
    var bytesPerRow = (width * depth + 7) / 8;
    var paddedBytesPerRow = (bytesPerRow + 1) & ~1; // pad to 2-byte boundary
    var expectedSize = paddedBytesPerRow * height;

    byte[] pixelData;
    if (rasterType == SunRasterType.ByteEncoded)
      pixelData = SunRasterRleCompressor.Decompress(rawPixelData, expectedSize);
    else {
      pixelData = new byte[expectedSize];
      rawPixelData.AsSpan(0, Math.Min(rawPixelData.Length, expectedSize)).CopyTo(pixelData.AsSpan(0));
    }

    var colorMode = _DetectColorMode(depth, palette, paletteColorCount);

    return new SunRasterFile {
      Width = width,
      Height = height,
      Depth = depth,
      Type = rasterType,
      ColorMode = colorMode,
      PixelData = pixelData,
      Palette = palette,
      PaletteColorCount = paletteColorCount
    };
    }

  public static SunRasterFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static SunRasterColorMode _DetectColorMode(int depth, byte[]? palette, int paletteColorCount) {
    if (depth == 1)
      return SunRasterColorMode.Monochrome;

    if (depth == 8 && palette != null && paletteColorCount > 0)
      return SunRasterColorMode.Palette8;

    if (depth == 24)
      return SunRasterColorMode.Rgb24;

    if (depth == 32)
      return SunRasterColorMode.Rgb32;

    return SunRasterColorMode.Original;
  }
}
