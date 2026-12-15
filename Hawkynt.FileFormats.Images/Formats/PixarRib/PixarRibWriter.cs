using System;
using System.Buffers.Binary;

namespace FileFormat.PixarRib;

/// <summary>Assembles Pixar RIB texture file bytes.</summary>
public static class PixarRibWriter {

  public static byte[] ToBytes(PixarRibFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width is < 1 or > ushort.MaxValue || file.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException($"PixarRib: a picture must be 1 to 65535 pixels each way, not {file.Width}x{file.Height}.", nameof(file));

    var pixelBytes = (long)file.Width * file.Height * 3;
    if (file.PixelData.Length < pixelBytes)
      throw new ArgumentException($"A {file.Width}x{file.Height} picture needs {pixelBytes} bytes of pixel data, not {file.PixelData.Length}.", nameof(file));

    var result = new byte[PixarRibFile.HeaderSize + (int)pixelBytes];
    BinaryPrimitives.WriteInt32LittleEndian(result, file.Width);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), file.Height);
    file.PixelData.AsSpan(0, (int)pixelBytes).CopyTo(result.AsSpan(PixarRibFile.HeaderSize));
    return result;
  }
}
