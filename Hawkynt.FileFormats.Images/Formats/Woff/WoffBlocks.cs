using System;
using System.IO;

namespace FileFormat.Woff;

/// <summary>What WOFF 1.0 and 2.0 do alike: unpacking a block of a stated size, and the two blocks after the font.</summary>
internal static class WoffBlocks {

  private const int _FirstChunk = 1 << 16;

  /// <summary>A part of a file, which has to lie inside it.</summary>
  public static ReadOnlyMemory<byte> Part(ReadOnlyMemory<byte> file, uint offset, uint length, string what)
    => offset <= (uint)file.Length && length <= (uint)file.Length - offset
      ? file.Slice((int)offset, (int)length)
      : throw new InvalidDataException($"The {what} is stated at {offset} for {length} bytes, past the end of a file of {file.Length}.");

  /// <summary>Unpacks a stream that has to give exactly as many bytes as stated.</summary>
  /// <remarks>Room is made as the bytes come, so a size that is a lie costs no more memory than the data is worth.</remarks>
  public static byte[] Unpack(Stream packed, uint length, string what) {
    if (length > Array.MaxLength)
      throw new InvalidDataException($"The {what} is stated to unpack to {length} bytes, more than can be held.");

    var result = new byte[Math.Min(length, _FirstChunk)];
    var at = 0;
    try {
      while (at < (int)length) {
        if (at == result.Length)
          Array.Resize(ref result, (int)Math.Min(length, 2L * result.Length));

        var read = packed.Read(result, at, result.Length - at);
        if (read == 0)
          throw new InvalidDataException($"The {what} unpacks to {at} bytes and not the {length} stated.");

        at += read;
      }

      if (packed.ReadByte() >= 0)
        throw new InvalidDataException($"The {what} unpacks to more than the {length} bytes stated.");
    } catch (InvalidOperationException ex) {
      // This is how BrotliStream says that its data is damaged.
      throw new InvalidDataException($"The {what} is damaged: {ex.Message}", ex);
    }

    return result;
  }

  /// <summary>The length with the padding to the next multiple of four.</summary>
  public static int Padded(int length) => checked((length + 3) & ~3);
}
