using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Avx;

/// <summary>Bounded AVX picture operations on payloads whose boundaries are already known.</summary>
internal static class AvxPictureCoding {

  internal static void ExpandPalette(ReadOnlySpan<byte> packed, Span<byte> rgb) {
    if (rgb.Length != 768)
      throw new ArgumentException("AVX RGB24 palette output must have 768 bytes.", nameof(rgb));

    switch (packed.Length) {
      case 768:
        packed.CopyTo(rgb);
        return;
      case 512:
        for (var i = 0; i < 256; ++i) {
          var word = BinaryPrimitives.ReadUInt16LittleEndian(packed[(i * 2)..]);
          var red = word >> 11;
          var green = (word >> 5) & 63;
          var blue = word & 31;
          rgb[i * 3] = (byte)((red << 3) | (red >> 2));
          rgb[i * 3 + 1] = (byte)((green << 2) | (green >> 4));
          rgb[i * 3 + 2] = (byte)((blue << 3) | (blue >> 2));
        }
        return;
      default:
        throw new InvalidDataException("AVX palette must contain 512 RGB565 or 768 RGB24 bytes.");
    }
  }

  /// <summary>Expands one known-length RLE picture, returning the consumed input byte count.</summary>
  internal static int ExpandRle(ReadOnlySpan<byte> packed, Span<byte> output) {
    var read = 0;
    var written = 0;
    while (written < output.Length) {
      if (read == packed.Length)
        throw new InvalidDataException("Truncated AVX RLE picture.");

      var value = packed[read++];
      if (value != 0xFF) {
        output[written++] = value;
        continue;
      }

      if (packed.Length - read < 2)
        throw new InvalidDataException("Truncated AVX RLE escape.");

      value = packed[read++];
      var count = packed[read++];
      if (count == 0)
        throw new NotSupportedException("AVX zero-length RLE escape semantics are unverified.");
      if (count > output.Length - written)
        throw new InvalidDataException("AVX RLE run exceeds its declared output length.");

      output.Slice(written, count).Fill(value);
      written += count;
    }

    return read;
  }

  /// <summary>Applies exactly the supplied skip/copy bytes to an existing index plane.</summary>
  internal static void ApplySkipCopy(ReadOnlySpan<byte> packed, Span<byte> indices, int offset) {
    if ((uint)offset > (uint)indices.Length)
      throw new InvalidDataException("AVX inter picture starts outside the index plane.");

    var read = 0;
    while (read < packed.Length) {
      if (packed.Length - read < 2)
        throw new InvalidDataException("Truncated AVX skip/copy pair.");

      var skip = packed[read++];
      var count = packed[read++];
      if (skip > indices.Length - offset)
        throw new InvalidDataException("AVX skip exceeds the index plane.");

      offset += skip;
      if (count > indices.Length - offset || count > packed.Length - read)
        throw new InvalidDataException("AVX copy exceeds the index plane or input data.");

      for (var i = 0; i < count; ++i) {
        var value = packed[read++];
        if (value != 0)
          indices[offset] = value;
        ++offset;
      }
    }
  }
}
