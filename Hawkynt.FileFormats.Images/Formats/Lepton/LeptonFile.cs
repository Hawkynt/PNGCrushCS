using System;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Lepton;

/// <summary>A Dropbox Lepton file: a JPEG recompressed losslessly, restored to the identical bytes on reading.</summary>
/// <remarks>
/// The picture is the stored JPEG's, decoded by this package's JPEG reader; <see cref="JpegBytes"/>
/// is the original file exactly as it was compressed. Writing compresses <see cref="JpegBytes"/>,
/// or, for a file made from pixels, a baseline JPEG the JPEG writer produces from them.
/// </remarks>
[FormatMagicBytes([0xCF, 0x84, 0x01])]
[FormatMimeType("image/x-lepton")]
public readonly record struct LeptonFile : IImageFormatReader<LeptonFile>, IImageToRawImage<LeptonFile>, IImageFromRawImage<LeptonFile>,
  IImageFormatWriter<LeptonFile>, IImageInfoReader<LeptonFile> {

  static string IImageFormatMetadata<LeptonFile>.PrimaryExtension => ".lep";
  static string[] IImageFormatMetadata<LeptonFile>.FileExtensions => [".lep"];
  static LeptonFile IImageFormatReader<LeptonFile>.FromSpan(ReadOnlySpan<byte> data) => LeptonReader.FromSpan(data);
  static byte[] IImageFormatWriter<LeptonFile>.ToBytes(LeptonFile file) => LeptonWriter.ToBytes(file);

  /// <summary>Version 1 and a baseline (Z) or progressive (X) type byte follow the signature.</summary>
  static bool? IImageFormatMetadata<LeptonFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < 4 ? null : LeptonCodec.HasSignature(header);

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Whether the stored JPEG is progressive.</summary>
  public bool IsProgressive { get; init; }

  /// <summary>The original JPEG, byte for byte.</summary>
  public byte[] JpegBytes { get; init; }

  /// <summary>The stored JPEG, decoded.</summary>
  public JpegFile Jpeg { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!LeptonCodec.HasSignature(header))
      return null;

    try {
      var jpeg = LeptonCodec.ReadJpegHeader(header);
      return new(jpeg.Width, jpeg.Height, jpeg.ComponentCount * 8, jpeg.ComponentCount == 1 ? "Grayscale" : "YCbCr",
        jpeg.Progressive == true ? "Lepton (progressive JPEG)" : "Lepton (baseline JPEG)");
    } catch (Exception exception) when (exception is System.IO.InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static RawImage ToRawImage(LeptonFile file) => JpegFile.ToRawImage(file.Jpeg);

  public static LeptonFile FromRawImage(RawImage image) {
    var jpeg = JpegFile.FromRawImage(image);
    var bytes = JpegWriter.ToBytes(jpeg);
    return LeptonReader.FromJpeg(bytes);
  }
}
