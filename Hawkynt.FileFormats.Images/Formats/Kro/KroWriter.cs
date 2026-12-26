using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Kro;

/// <summary>Writes KOLOR Raw (KRO) version 1 files, always with the uppercase magic.</summary>
public static class KroWriter {

  public static byte[] ToBytes(KroFile file) {
    if (file.Width <= 0 || file.Height <= 0 || file.Channels <= 0)
      throw new InvalidDataException("A KRO raster needs a positive width, height and band count.");
    if (file.Depth is not (8 or 16 or 32))
      throw new InvalidDataException($"KRO holds 8, 16 or 32-bit samples, not {file.Depth}.");

    var payload = (long)file.Width * file.Height * file.Channels * (file.Depth / 8);
    if (payload > Array.MaxLength - KroFile.HeaderSize || (long)file.Width * file.Channels * (file.Depth / 8) > int.MaxValue)
      throw new InvalidDataException("KRO raster too large.");
    if (file.PixelData is null || file.PixelData.Length != payload)
      throw new InvalidDataException($"KRO raster needs {payload} bytes of samples, got {file.PixelData?.Length ?? 0}.");

    var bytes = new byte[KroFile.HeaderSize + payload];
    "KRO"u8.CopyTo(bytes);
    bytes[3] = 1;
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), file.Width);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), file.Height);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(12), file.Depth);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), file.Channels);
    file.PixelData.CopyTo(bytes, KroFile.HeaderSize);
    return bytes;
  }
}
