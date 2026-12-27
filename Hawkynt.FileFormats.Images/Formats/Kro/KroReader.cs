using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Kro;

/// <summary>Reads KOLOR Raw (KRO) version 1 files.</summary>
public static class KroReader {

  public static KroFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("KRO file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static KroFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static KroFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static KroFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < KroFile.HeaderSize)
      throw new InvalidDataException("Data too small for a KRO header.");
    if (!KroFile.HasSignature(data))
      throw new InvalidDataException("Not a KRO version 1 file.");
    if (!TryReadHeader(data, out var width, out var height, out var depth, out var channels, out var payload))
      throw new InvalidDataException("Invalid KRO header: dimensions, depth or band count out of range.");
    if (data.Length - KroFile.HeaderSize < payload)
      throw new InvalidDataException($"KRO raster truncated: {payload} bytes declared, {data.Length - KroFile.HeaderSize} present.");

    // Trailing bytes are ignored, as GDAL does.
    return new() {
      Width = width,
      Height = height,
      Depth = depth,
      Channels = channels,
      PixelData = data.Slice(KroFile.HeaderSize, (int)payload).ToArray(),
    };
  }

  /// <summary>Reads and checks the four header integers; the payload must fit one managed array together with the header.</summary>
  internal static bool TryReadHeader(ReadOnlySpan<byte> header, out int width, out int height, out int depth, out int channels, out long payload) {
    width = BinaryPrimitives.ReadInt32BigEndian(header[4..]);
    height = BinaryPrimitives.ReadInt32BigEndian(header[8..]);
    depth = BinaryPrimitives.ReadInt32BigEndian(header[12..]);
    channels = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
    payload = 0;
    if (width <= 0 || height <= 0 || channels <= 0 || depth is not (8 or 16 or 32))
      return false;

    // Bits a pixel are reported as an int, so a band count that overflows them is no picture either.
    var row = (long)width * channels * (depth / 8);
    if (row > int.MaxValue || (long)depth * channels > int.MaxValue)
      return false;

    payload = row * height;
    return payload <= Array.MaxLength - KroFile.HeaderSize;
  }
}
