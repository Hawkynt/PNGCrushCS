using System;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.Lepton;

/// <summary>Reads Lepton files from bytes, streams, or file paths.</summary>
public static class LeptonReader {

  public static LeptonFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Lepton file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static LeptonFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static LeptonFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static LeptonFile FromSpan(ReadOnlySpan<byte> data) => FromJpeg(LeptonCodec.Decompress(data));

  /// <summary>Restores only the original JPEG bytes, without decoding the picture.</summary>
  /// <param name="data">The Lepton file.</param>
  /// <param name="arithmetic">
  /// The predictor arithmetic for files that do not record it: Dropbox's scalar build and early
  /// lepton_jpeg_rust releases wrote such files, and they decode correctly only with the matching
  /// choice. Files that record it ignore this.
  /// </param>
  public static byte[] ToJpegBytes(ReadOnlySpan<byte> data, LeptonArithmetic arithmetic = LeptonArithmetic.SixteenBit)
    => LeptonCodec.Decompress(data, arithmetic);

  internal static LeptonFile FromJpeg(byte[] jpegBytes) {
    var jpeg = JpegReader.FromBytes(jpegBytes);
    return new() {
      Width = jpeg.Width,
      Height = jpeg.Height,
      IsProgressive = _IsProgressive(jpegBytes),
      JpegBytes = jpegBytes,
      Jpeg = jpeg,
    };
  }

  private static bool _IsProgressive(ReadOnlySpan<byte> jpeg) {
    for (var i = 2; i + 1 < jpeg.Length; ++i)
      if (jpeg[i] == 0xFF && jpeg[i + 1] is 0xC0 or 0xC1)
        return false;
      else if (jpeg[i] == 0xFF && jpeg[i + 1] == 0xC2)
        return true;
    return false;
  }
}
