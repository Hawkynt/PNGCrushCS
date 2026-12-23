using System;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Brunsli;

/// <summary>A Brunsli file: a JPEG repacked losslessly, which unpacks to the original bytes exactly.</summary>
/// <remarks>
/// Brunsli (Google, 2019) keeps a JPEG's quantized coefficients and every byte of its framing, and
/// replaces the Huffman coding with context-modelled ANS and arithmetic coding, typically saving a
/// fifth. Reading rebuilds the original JPEG, kept in <see cref="JpegBytes"/>, and decodes that with
/// the package's JPEG reader. A file Brunsli cannot model is stored whole as a "fallback" stream.
/// See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x0A, 0x04, 0x42, 0xD2, 0xD5, 0x4E])]
[FormatMimeType("image/x-brunsli")]
public readonly record struct BrunsliFile :
  IImageFormatReader<BrunsliFile>, IImageToRawImage<BrunsliFile>, IImageFromRawImage<BrunsliFile>, IImageFormatWriter<BrunsliFile>,
  IImageInfoReader<BrunsliFile> {

  static string IImageFormatMetadata<BrunsliFile>.PrimaryExtension => ".brn";
  static string[] IImageFormatMetadata<BrunsliFile>.FileExtensions => [".brn"];
  static BrunsliFile IImageFormatReader<BrunsliFile>.FromSpan(ReadOnlySpan<byte> data) => BrunsliReader.FromSpan(data);
  static byte[] IImageFormatWriter<BrunsliFile>.ToBytes(BrunsliFile file) => BrunsliWriter.ToBytes(file);

  static bool? IImageFormatMetadata<BrunsliFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => BrunsliDecoder.HasSignature(header) ? true : null;

  /// <summary>The JPEG the stream holds, byte for byte as it was before packing.</summary>
  public byte[] JpegBytes { get; init; }

  /// <summary>Whether the JPEG was stored verbatim rather than repacked.</summary>
  public bool IsFallback { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Decodes the held JPEG.</summary>
  public static RawImage ToRawImage(BrunsliFile file) {
    ArgumentNullException.ThrowIfNull(file.JpegBytes);
    return JpegFile.ToRawImage(JpegReader.FromSpan(file.JpegBytes));
  }

  /// <summary>Encodes the picture as a JPEG with the package's JPEG writer; packing happens on write.</summary>
  public static BrunsliFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var jpeg = JpegWriter.ToBytes(JpegFile.FromRawImage(image));
    return FromJpeg(jpeg);
  }

  /// <summary>Wraps existing JPEG bytes, which are packed losslessly on write.</summary>
  public static BrunsliFile FromJpeg(byte[] jpeg) {
    ArgumentNullException.ThrowIfNull(jpeg);
    var header = BrunsliJpegParser.ParseHeader(jpeg);
    return new() { JpegBytes = jpeg, Width = header?.Width ?? 0, Height = header?.Height ?? 0 };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (BrunsliDecoder.ReadHeader(header) is not { } info)
      return null;

    var colorMode = info.Components switch {
      1 => "Grayscale",
      3 => "YCbCr",
      4 => "CMYK",
      _ => null,
    };
    return new(info.Width, info.Height, 8 * info.Components, colorMode, info.IsFallback ? "Brunsli (stored JPEG)" : "Brunsli");
  }
}
