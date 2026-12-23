using System;
using System.IO;

namespace FileFormat.Brunsli;

/// <summary>Packs JPEG files into Brunsli.</summary>
public static class BrunsliWriter {

  /// <summary>Packs the file's JPEG; one Brunsli cannot model is stored whole instead.</summary>
  public static byte[] ToBytes(BrunsliFile file) {
    ArgumentNullException.ThrowIfNull(file.JpegBytes);
    return Pack(file.JpegBytes);
  }

  /// <summary>Packs a JPEG, checking that it unpacks to the same bytes; falls back to storing it whole.</summary>
  public static byte[] Pack(byte[] jpeg) {
    ArgumentNullException.ThrowIfNull(jpeg);
    var packed = TryPack(jpeg);
    return packed ?? Wrap(jpeg);
  }

  /// <summary>Packs a JPEG, or returns null when Brunsli cannot represent it exactly.</summary>
  public static byte[]? TryPack(byte[] jpeg) {
    ArgumentNullException.ThrowIfNull(jpeg);
    var model = BrunsliJpegParser.Parse(jpeg);
    if (model == null)
      return null;

    var packed = BrunsliEncoder.Encode(model);
    if (packed == null)
      return null;

    // The reference rejects some streams only while rebuilding; checking here never ships one.
    try {
      return BrunsliReader.ToJpeg(packed).AsSpan().SequenceEqual(jpeg) ? packed : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Stores any bytes as a fallback stream; readers hand them back unchanged.</summary>
  public static byte[] Wrap(byte[] jpeg) {
    ArgumentNullException.ThrowIfNull(jpeg);
    return BrunsliEncoder.EncodeFallback(jpeg);
  }
}
