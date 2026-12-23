using System;
using System.IO;

namespace FileFormat.Brunsli;

/// <summary>Reads Brunsli files and rebuilds the JPEG they hold.</summary>
public static class BrunsliReader {

  public static BrunsliFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Brunsli file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static BrunsliFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static BrunsliFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <exception cref="InvalidDataException">The data is not a valid Brunsli stream.</exception>
  public static BrunsliFile FromSpan(ReadOnlySpan<byte> data) {
    var model = BrunsliDecoder.Decode(data);
    var isFallback = model.Version == BrunsliJpegData.FallbackVersion;
    var jpeg = BrunsliJpegSerializer.Write(model);
    if (!isFallback)
      return new() { JpegBytes = jpeg, Width = model.Width, Height = model.Height };

    var header = BrunsliJpegParser.ParseHeader(jpeg);
    return new() { JpegBytes = jpeg, IsFallback = true, Width = header?.Width ?? 0, Height = header?.Height ?? 0 };
  }

  /// <summary>Rebuilds the original JPEG file without decoding its pixels.</summary>
  public static byte[] ToJpeg(ReadOnlySpan<byte> data) => FromSpan(data).JpegBytes;
}
