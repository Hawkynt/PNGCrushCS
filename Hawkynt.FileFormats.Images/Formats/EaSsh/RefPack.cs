using System;
using System.IO;

namespace FileFormat.EaSsh;

/// <summary>EA's RefPack (QFS) LZ77 decompressor.</summary>
/// <remarks>
/// Converted from Gibbed.RefPack's <c>Decompression.cs</c> (zlib licence); see THIRD-PARTY-NOTICE.EaSsh.txt.
/// A big-endian header word <c>x0FB</c> with flags — <c>0x8000</c> four-byte sizes, <c>0x0100</c> a
/// compressed size follows — then the uncompressed size, then opcodes: a short, medium or long
/// back-reference each carrying up to three literals before it, a run of 4 to 112 literals, and a
/// stop code carrying up to three final literals.
/// </remarks>
internal static class RefPack {

  /// <summary>The most a RefPack stream can expand: a 4-byte long copy yields at most 1028 bytes.</summary>
  private const int _MAX_RATIO = 257;

  /// <summary>Whether the data opens with a RefPack header.</summary>
  public static bool IsCompressed(ReadOnlySpan<byte> data) => data.Length >= 5 && (data[0] & 0x3E) == 0x10 && data[1] == 0xFB;

  public static byte[] Decompress(ReadOnlySpan<byte> input) {
    if (!IsCompressed(input))
      throw new InvalidDataException("Data is not RefPack compressed.");

    var isLong = (input[0] & 0x80) != 0;
    var hasCompressedSize = (input[0] & 0x01) != 0;
    var sizeBytes = isLong ? 4 : 3;
    var at = 2 + (hasCompressedSize ? sizeBytes : 0);
    if (at + sizeBytes > input.Length)
      throw new InvalidDataException("RefPack header is truncated.");

    long size = 0;
    for (var i = 0; i < sizeBytes; ++i)
      size = size << 8 | input[at++];

    if (size > (long)input.Length * _MAX_RATIO)
      throw new InvalidDataException($"RefPack declares {size} bytes, more than {input.Length} compressed bytes can hold.");

    var output = new byte[size];
    var written = 0;
    while (true) {
      if (at >= input.Length)
        throw new InvalidDataException("RefPack stream ends without a stop code.");

      var prefix = input[at++];
      int literal;
      int copy = 0, distance = 0;
      var stop = false;
      if (prefix < 0x80) {
        var b1 = _Next(input, ref at);
        literal = prefix & 0x03;
        copy = ((prefix & 0x1C) >> 2) + 3;
        distance = ((prefix & 0x60) << 3 | b1) + 1;
      } else if (prefix < 0xC0) {
        var b1 = _Next(input, ref at);
        var b2 = _Next(input, ref at);
        literal = b1 >> 6;
        copy = (prefix & 0x3F) + 4;
        distance = ((b1 & 0x3F) << 8 | b2) + 1;
      } else if (prefix < 0xE0) {
        var b1 = _Next(input, ref at);
        var b2 = _Next(input, ref at);
        var b3 = _Next(input, ref at);
        literal = prefix & 0x03;
        copy = ((prefix & 0x0C) << 6 | b3) + 5;
        distance = (((prefix & 0x10) << 4 | b1) << 8 | b2) + 1;
      } else if (prefix < 0xFC)
        literal = ((prefix & 0x1F) + 1) * 4;
      else {
        literal = prefix & 0x03;
        stop = true;
      }

      if (literal > 0) {
        if (at + literal > input.Length || written + literal > output.Length)
          throw new InvalidDataException("RefPack literal runs past the end of the data.");

        input.Slice(at, literal).CopyTo(output.AsSpan(written));
        at += literal;
        written += literal;
      }

      if (copy > 0) {
        if (distance > written || written + copy > output.Length)
          throw new InvalidDataException("RefPack back-reference reaches outside the data.");

        // Byte by byte: a reference may overlap what it is writing.
        for (var i = 0; i < copy; ++i)
          output[written + i] = output[written - distance + i];

        written += copy;
      }

      if (stop)
        break;
    }

    if (written != output.Length)
      throw new InvalidDataException($"RefPack produced {written} of the {output.Length} bytes it declared.");

    return output;
  }

  private static byte _Next(ReadOnlySpan<byte> input, ref int at)
    => at < input.Length ? input[at++] : throw new InvalidDataException("RefPack opcode is truncated.");
}
