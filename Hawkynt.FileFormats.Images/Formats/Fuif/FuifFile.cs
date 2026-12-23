using System;
using FileFormat.Core;
using FileFormat.Fuif.Codec;

namespace FileFormat.Fuif;

/// <summary>A FUIF (Free Universal Image Format) picture by Cloudinary: "FUIF" or, animated, "FUAF".</summary>
/// <remarks>
/// MANIAC-coded channels under a chain of reversible transforms (YCoCg, palette, squeeze...). The
/// reader undoes the transforms; the writer stores 8-bit grey, grey+alpha, RGB or RGBA losslessly.
/// See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x46, 0x55, 0x49, 0x46])]
[FormatMagicBytes([0x46, 0x55, 0x41, 0x46])]
public readonly record struct FuifFile : IImageFormatReader<FuifFile>, IImageToRawImage<FuifFile>, IImageFromRawImage<FuifFile>,
  IImageFormatWriter<FuifFile>, IImageInfoReader<FuifFile> {

  static string IImageFormatMetadata<FuifFile>.PrimaryExtension => ".fuif";
  static string[] IImageFormatMetadata<FuifFile>.FileExtensions => [".fuif"];
  static FuifFile IImageFormatReader<FuifFile>.FromSpan(ReadOnlySpan<byte> data) => FuifReader.FromSpan(data);
  static byte[] IImageFormatWriter<FuifFile>.ToBytes(FuifFile file) => FuifWriter.ToBytes(file);

  public int Width { get; init; }

  /// <summary>Height of one frame; animations are stored as a vertical strip of frames.</summary>
  public int Height { get; init; }

  /// <summary>1 grey, 2 grey+alpha, 3 RGB, 4 RGBA (CMYK files are converted to RGB when read).</summary>
  public int Channels { get; init; }

  /// <summary>Bits per sample, 1 to 15.</summary>
  public int BitDepth { get; init; }

  public int FrameCount { get; init; }

  /// <summary>The transforms the file applied, in order.</summary>
  public string[] Transforms { get; init; }

  /// <summary>First frame, interleaved samples: one byte each up to 8 bits, else two bytes big-endian.</summary>
  public byte[] PixelData { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var h = FuifDecoder.ReadHeader(header.ToArray());
      var channels = Math.Min(h.Channels, 4);
      return new(h.Width, h.Height / h.Frames, channels * (h.BitDepth <= 8 ? 8 : 16), channels switch {
        1 => "Grey", 2 => "GreyAlpha", 3 => "RGB", _ => "RGBA",
      }, "FUIF", h.Frames);
    } catch (Exception) {
      return null;
    }
  }

  public static RawImage ToRawImage(FuifFile file) {
    var deep = file.BitDepth > 8;
    var format = (file.Channels, deep) switch {
      (1, false) => PixelFormat.Gray8,
      (2, false) => PixelFormat.GrayAlpha16,
      (3, false) => PixelFormat.Rgb24,
      (4, false) => PixelFormat.Rgba32,
      (1, true) => PixelFormat.Gray16,
      (2, true) => PixelFormat.GrayAlpha32,
      (3, true) => PixelFormat.Rgb48,
      _ => PixelFormat.Rgba64,
    };

    // Scale to the full 8- or 16-bit range.
    var max = (1 << file.BitDepth) - 1;
    var target = deep ? 65535 : 255;
    var pixels = file.PixelData[..];
    if (max != target) {
      if (deep)
        for (var i = 0; i < pixels.Length; i += 2) {
          var v = (pixels[i] << 8 | pixels[i + 1]) * target / max;
          pixels[i] = (byte)(v >> 8);
          pixels[i + 1] = (byte)v;
        }
      else
        for (var i = 0; i < pixels.Length; ++i)
          pixels[i] = (byte)(pixels[i] * target / max);
    }

    return new() { Width = file.Width, Height = file.Height, Format = format, PixelData = pixels };
  }

  public static FuifFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    RawImage converted;
    int channels;
    switch (image.Format) {
      case PixelFormat.Gray8:
        (converted, channels) = (image, 1);
        break;
      case PixelFormat.GrayAlpha16:
        (converted, channels) = (image, 2);
        break;
      case PixelFormat.Rgb24:
        (converted, channels) = (image, 3);
        break;
      default:
        (converted, channels) = (image.EnsureFormat(PixelFormat.Rgba32), 4);
        break;
    }

    return new() {
      Width = image.Width,
      Height = image.Height,
      Channels = channels,
      BitDepth = 8,
      FrameCount = 1,
      Transforms = [],
      PixelData = converted.PixelData[..],
    };
  }
}
