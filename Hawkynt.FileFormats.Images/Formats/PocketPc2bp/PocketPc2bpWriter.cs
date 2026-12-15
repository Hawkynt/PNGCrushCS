using System;
using System.Buffers.Binary;

namespace FileFormat.PocketPc2bp;

/// <summary>Assembles Pocket PC 2bp bitmap file bytes.</summary>
public static class PocketPc2bpWriter {

  public static byte[] ToBytes(PocketPc2bpFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width is < 1 or > ushort.MaxValue || file.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException($"PocketPc2bp: a picture must be 1 to 65535 pixels each way, not {file.Width}x{file.Height}.", nameof(file));

    var pixelBytes = ((long)file.Width + 7) / 8 * file.Height;
    if (file.PixelData.Length < pixelBytes)
      throw new ArgumentException($"A {file.Width}x{file.Height} picture needs {pixelBytes} bytes of pixel data, not {file.PixelData.Length}.", nameof(file));

    var result = new byte[PocketPc2bpFile.HeaderSize + (int)pixelBytes];
    BinaryPrimitives.WriteInt32LittleEndian(result, file.Width);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), file.Height);
    file.PixelData.AsSpan(0, (int)pixelBytes).CopyTo(result.AsSpan(PocketPc2bpFile.HeaderSize));
    return result;
  }
}
