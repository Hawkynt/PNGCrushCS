using System;
using System.IO;
using System.IO.Compression;

namespace FileFormat.ScientificVolume;

/// <summary>Unpacks volumes kept under gzip, without trusting what the stream claims to hold.</summary>
public static class VolumeGzip {

  /// <summary>The most deflate can shrink data by; a stream that would unpack to more is not one.</summary>
  private const int _LARGEST_RATIO = 1032;

  /// <summary>How much of a stream a detector unpacks to see a header.</summary>
  private const int _PEEK_WINDOW = 64 << 10;

  /// <summary>Whether the bytes open a gzip stream of deflate.</summary>
  public static bool IsGzip(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0x1F && data[1] == 0x8B && data[2] == 8;

  /// <summary>The first bytes of what a stream unpacks to, as many as there are up to <paramref name="count"/>; the bytes themselves where they are no gzip.</summary>
  public static ReadOnlySpan<byte> Peek(ReadOnlySpan<byte> data, int count) {
    if (!IsGzip(data))
      return data;

    var start = new byte[count];
    var length = 0;
    try {
      using var gzip = new GZipStream(new MemoryStream(data[..Math.Min(data.Length, _PEEK_WINDOW)].ToArray(), false), CompressionMode.Decompress);
      length = gzip.ReadAtLeast(start, count, throwOnEndOfStream: false);
    } catch (Exception failure) when (failure is InvalidDataException or IOException) {
      // A detector is handed the first few bytes of a file, so the stream ends where it ends.
    }

    return start.AsSpan(0, length);
  }

  /// <summary>Unpacks a whole stream.</summary>
  /// <exception cref="InvalidDataException">The stream is damaged or would unpack to more than <paramref name="limit"/> bytes.</exception>
  public static byte[] Unpack(ReadOnlySpan<byte> data, long limit = int.MaxValue - 64) {
    limit = Math.Min(limit, (long)data.Length * _LARGEST_RATIO + 1024);
    try {
      using var gzip = new GZipStream(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);
      using var result = new MemoryStream();
      var buffer = new byte[64 << 10];
      while (gzip.Read(buffer) is > 0 and var read) {
        if (result.Length + read > limit)
          throw new InvalidDataException($"The gzip stream unpacks to more than {limit} bytes.");

        result.Write(buffer, 0, read);
      }

      return result.ToArray();
    } catch (IOException failure) {
      throw new InvalidDataException($"The gzip stream does not unpack: {failure.Message}", failure);
    }
  }

  /// <summary>Packs bytes into a gzip stream.</summary>
  public static byte[] Pack(ReadOnlySpan<byte> data) {
    using var result = new MemoryStream();
    using (var gzip = new GZipStream(result, CompressionLevel.SmallestSize, true))
      gzip.Write(data);

    return result.ToArray();
  }
}
