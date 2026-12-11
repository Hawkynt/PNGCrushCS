using System;
using System.IO;

namespace FileFormat.Codecs.Zstd;

/// <summary>Whole-buffer Zstandard (RFC 8878) compression for containers that store a payload as one or more frames.</summary>
/// <remarks>
/// The frame, block, literal and sequence code is the managed implementation from the sibling
/// CompressionWorkbench project (same author, LGPL-3.0-or-later), carried across without its
/// dictionary support and its registry plumbing: nothing that embeds Zstandard here ships a
/// dictionary, and a frame that asks for one is refused rather than decoded against nothing.
/// </remarks>
internal static class ZstdCodec {

  /// <summary>The magic number every Zstandard frame starts with, little-endian.</summary>
  public const uint FrameMagic = ZstdConstants.FrameMagic;

  /// <summary>Decompresses every frame in <paramref name="data"/> and insists on exactly <paramref name="expectedLength"/> bytes.</summary>
  /// <exception cref="InvalidDataException">The data is not Zstandard, is damaged, or unpacks to another length.</exception>
  public static byte[] Decompress(ReadOnlySpan<byte> data, int expectedLength) {
    ArgumentOutOfRangeException.ThrowIfNegative(expectedLength);

    var result = new byte[expectedLength];
    using var input = new MemoryStream(data.ToArray(), writable: false);
    var decompressor = new ZstdDecompressor(input, expectedLength);

    var total = 0;
    while (total < expectedLength) {
      var read = decompressor.Read(result, total, expectedLength - total);
      if (read == 0)
        throw new InvalidDataException($"Zstandard data unpacks to {total} bytes where {expectedLength} were expected.");
      total += read;
    }

    var probe = new byte[1];
    if (decompressor.Read(probe, 0, 1) != 0)
      throw new InvalidDataException($"Zstandard data unpacks to more than the {expectedLength} bytes expected.");

    return result;
  }

  /// <summary>Compresses <paramref name="data"/> into a single Zstandard frame with a content checksum.</summary>
  /// <param name="data">The bytes to compress.</param>
  /// <param name="level">1 (fastest) to 9 (most thorough match search).</param>
  public static byte[] Compress(ReadOnlySpan<byte> data, int level = 3) {
    using var output = new MemoryStream();
    var compressor = new ZstdCompressor(output, level);
    compressor.Write(data);
    compressor.Finish();
    return output.ToArray();
  }
}
