using System;
using System.IO;
using System.IO.Compression;
using FileFormat.Codecs.Zstd;

namespace FileFormat.Ktx;

/// <summary>KTX2 supercompression schemes (the header's <c>supercompressionScheme</c>).</summary>
public static class Ktx2SupercompressionScheme {
  public const int None = 0;

  /// <summary>BasisLZ: ETC1S slices sharing codebooks and Huffman tables kept in the supercompression global data.</summary>
  public const int BasisLz = 1;

  /// <summary>Each mip level is one Zstandard frame.</summary>
  public const int Zstandard = 2;

  /// <summary>Each mip level is one zlib (RFC 1950) stream.</summary>
  public const int Zlib = 3;
}

/// <summary>Level-wise inflation and deflation for the KTX2 Zstandard and zlib schemes.</summary>
internal static class Ktx2Supercompression {

  /// <summary>Unpacks one level, insisting on exactly the length the level index announces.</summary>
  public static byte[] Inflate(int scheme, ReadOnlySpan<byte> data, long uncompressedLength) {
    if (uncompressedLength < 0 || uncompressedLength > Array.MaxLength)
      throw new InvalidDataException($"KTX2 level announces {uncompressedLength} uncompressed bytes, more than can be held.");

    var expected = (int)uncompressedLength;
    switch (scheme) {
      case Ktx2SupercompressionScheme.Zstandard:
        return ZstdCodec.Decompress(data, expected);

      case Ktx2SupercompressionScheme.Zlib: {
        var result = new byte[expected];
        try {
          using var input = new MemoryStream(data.ToArray(), writable: false);
          using var zlib = new ZLibStream(input, CompressionMode.Decompress);
          var total = 0;
          while (total < expected) {
            var read = zlib.Read(result, total, expected - total);
            if (read == 0)
              throw new InvalidDataException($"KTX2 zlib level unpacks to {total} bytes where {expected} were expected.");
            total += read;
          }

          if (zlib.ReadByte() >= 0)
            throw new InvalidDataException($"KTX2 zlib level unpacks to more than the {expected} bytes expected.");
        } catch (InvalidDataException) {
          throw;
        } catch (Exception ex) when (ex is IOException or NotSupportedException) {
          throw new InvalidDataException("KTX2 zlib level is damaged.", ex);
        }

        return result;
      }

      default:
        throw new NotSupportedException($"KTX2 supercompression scheme {scheme} is not a level-wise scheme.");
    }
  }

  /// <summary>Packs one level with the Zstandard or zlib scheme.</summary>
  public static byte[] Deflate(int scheme, ReadOnlySpan<byte> data) {
    switch (scheme) {
      case Ktx2SupercompressionScheme.Zstandard:
        return ZstdCodec.Compress(data, 9);

      case Ktx2SupercompressionScheme.Zlib: {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
          zlib.Write(data);
        return output.ToArray();
      }

      default:
        throw new NotSupportedException($"KTX2 supercompression scheme {scheme} is not a level-wise scheme.");
    }
  }
}
