using System;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>Reads JPEG files from bytes, streams, or file paths.</summary>
public static class JpegReader {

  public static JpegFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("JPEG file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static JpegFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static JpegFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static JpegFile FromSpan(ReadOnlySpan<byte> data) => JpegManagedDecoder.Decode(data);

  /// <summary>Decodes a JPEG whose enclosing format defines the chroma components in Cr, Cb order.</summary>
  /// <remarks>Exchanges the chroma planes before RGB conversion; ordinary JFIF uses <see cref="FromSpan(ReadOnlySpan{byte})"/> instead.</remarks>
  public static JpegFile FromSpanWithSwappedChroma(ReadOnlySpan<byte> data) => JpegManagedDecoder.Decode(data, 1, swapChroma: true);

  /// <summary>Decodes a JPEG at a reduced size, which costs a fraction of decoding it whole.</summary>
  /// <param name="data">The JPEG file's bytes.</param>
  /// <param name="scaleDenominator">
  /// 1, 2, 4 or 8: the picture comes back at 1/<paramref name="scaleDenominator"/> of its width and
  /// height, rounded up. The reduction is done by the inverse DCT, so a thumbnail of a large
  /// photograph never exists at full size.
  /// </param>
  /// <returns>The decoded picture. <see cref="JpegFile.RawJpegBytes"/> is only kept for a full-size decode.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="scaleDenominator"/> is not 1, 2, 4 or 8.</exception>
  public static JpegFile FromSpan(ReadOnlySpan<byte> data, int scaleDenominator) => JpegManagedDecoder.Decode(data, scaleDenominator);
}
