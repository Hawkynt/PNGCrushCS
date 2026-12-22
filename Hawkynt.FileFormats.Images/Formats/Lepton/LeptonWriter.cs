using System;
using System.IO;

namespace FileFormat.Lepton;

/// <summary>Writes Lepton files.</summary>
public static class LeptonWriter {

  /// <summary>Compresses the file's JPEG; the result restores it byte for byte.</summary>
  public static byte[] ToBytes(LeptonFile file) {
    if (file.JpegBytes is not { Length: > 0 } jpeg)
      throw new ArgumentException("Lepton file holds no JPEG to compress.", nameof(file));

    return LeptonCodec.Compress(jpeg);
  }

  /// <summary>Compresses a baseline or progressive JPEG without decoding its picture.</summary>
  /// <exception cref="NotSupportedException">The JPEG uses a variant Lepton cannot store, or would not restore exactly.</exception>
  public static byte[] FromJpegBytes(byte[] jpeg) {
    ArgumentNullException.ThrowIfNull(jpeg);
    return LeptonCodec.Compress(jpeg);
  }
}
