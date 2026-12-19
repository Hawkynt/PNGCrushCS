using System;

namespace FileFormat.Nie;

/// <summary>Assembles NIE file bytes from pixel data.</summary>
public static class NieWriter {

  public static byte[] ToBytes(NieFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var pixelDataSize = file.Width * file.Height * file.BytesPerPixel;
    var result = new byte[NieFile.HeaderSize + pixelDataSize];
    NieFile.MagicBytes.CopyTo(result, 0);
    NieConfiguration.Write(result.AsSpan(4, 12), file.PixelConfig, file.Width, file.Height);
    file.PixelData.AsSpan(0, Math.Min(file.PixelData.Length, pixelDataSize)).CopyTo(result.AsSpan(NieFile.HeaderSize));
    return result;
  }
}
