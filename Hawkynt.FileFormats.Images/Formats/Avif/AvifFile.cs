using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Avif;

/// <summary>In-memory representation of an AVIF (AV1 Image File Format) image.</summary>
/// <remarks>
/// Reading covers what AVIF still pictures actually contain: an AV1 key frame, 8 to 12 bits,
/// monochrome or 4:2:0, 4:2:2 or 4:4:4, with an alpha auxiliary item when the file carries one.
/// Writing produces a lossless 4:4:4 key frame with the identity colour matrix, so the file
/// round-trips exactly and other AV1 decoders read it back sample for sample. Anything outside that
/// — inter prediction, film grain, scalability, super-resolution, palette blocks, intra block copy —
/// is refused by name rather than approximated.
/// </remarks>
[FormatMimeType("image/avif", "image/avif-sequence")]
[VerifiedBy(ConformanceOracle.ImageMagick, ConformanceOracle.XnView, ConformanceOracle.IrfanView, ConformanceOracle.AvifDec, ConformanceOracle.FFmpeg)]
public readonly record struct AvifFile
  : IImageFormatReader<AvifFile>, IImageToRawImage<AvifFile>, IImageFromRawImage<AvifFile>, IImageFormatWriter<AvifFile>,
    IMultiImageFileFormat<AvifFile> {

  static string IImageFormatMetadata<AvifFile>.PrimaryExtension => ".avif";
  static string[] IImageFormatMetadata<AvifFile>.FileExtensions => [".avif", ".avifs"];
  static FormatCapability IImageFormatMetadata<AvifFile>.Capabilities => FormatCapability.MultiImage;
  static AvifFile IImageFormatReader<AvifFile>.FromSpan(ReadOnlySpan<byte> data) => AvifReader.FromSpan(data);
  static byte[] IImageFormatWriter<AvifFile>.ToBytes(AvifFile file) => AvifWriter.ToBytes(file);

  static bool? IImageFormatMetadata<AvifFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 12 || header[4] != 0x66 || header[5] != 0x74 || header[6] != 0x79 || header[7] != 0x70)
      return null;
    if (header[8] == (byte)'a' && header[9] == (byte)'v' && header[10] == (byte)'i' && header[11] == (byte)'f')
      return true;
    if (header[8] == (byte)'a' && header[9] == (byte)'v' && header[10] == (byte)'i' && header[11] == (byte)'s')
      return true;
    return null;
  }

  /// <summary>Image width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Image height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>Pixel data, RGB24 or RGBA32 depending on <see cref="HasAlpha"/>.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>Whether the file carried an alpha auxiliary item, making <see cref="PixelData"/> RGBA32.</summary>
  public bool HasAlpha { get; init; }

  /// <summary>Major brand from the ftyp box, "avif" or "avis".</summary>
  public string Brand { get; init; }

  /// <summary>The primary item's coded AV1 bytes, as read from or written to the file.</summary>
  public byte[] RawImageData { get; init; }

  /// <summary>
  /// The frames of an image sequence (<c>avis</c>), in presentation order; empty for a still image.
  /// When present they are the file's pages; the still primary item that sequence files also carry
  /// stays in <see cref="PixelData"/>. Writing a file with frames writes a sequence.
  /// </summary>
  public IReadOnlyList<AvifFrame> Frames { get; init; }

  /// <summary>
  /// Why the file's image sequence was not decoded although its still primary item was — for
  /// example, frames that use AV1 inter prediction. <c>null</c> when there is no such sequence.
  /// </summary>
  public string? SequenceRefusal { get; init; }

  public static int ImageCount(AvifFile file) => file.Frames?.Count is > 0 ? file.Frames.Count : 1;

  public static RawImage ToRawImage(AvifFile file, int index) {
    var count = ImageCount(file);
    if ((uint)index >= (uint)count)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The AVIF file contains {count} image(s).");
    if (file.Frames?.Count is not > 0)
      return ToRawImage(file);

    var frame = file.Frames[index];
    return new() {
      Width = frame.Width,
      Height = frame.Height,
      Format = frame.HasAlpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24,
      PixelData = frame.PixelData[..],
    };
  }

  public static IReadOnlyList<RawImage> ToRawImages(AvifFile file) {
    var result = new RawImage[ImageCount(file)];
    for (var i = 0; i < result.Length; ++i)
      result[i] = ToRawImage(file, i);
    return result;
  }

  public static RawImage ToRawImage(AvifFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = file.HasAlpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  public static AvifFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    // The writer codes three planes. An image with alpha loses it here rather than in the encoder,
    // where the loss would be silent.
    image = image.EnsureFormat(PixelFormat.Rgb24);

    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
      Brand = "avif",
      RawImageData = [],
    };
  }
}
