using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Cgbi;

/// <summary>An Apple CgBI ("iPhone-optimised") PNG: a PNG with a leading CgBI chunk, raw-deflate IDAT and premultiplied BGRA.</summary>
/// <remarks>
/// Shares the PNG signature and the <c>.png</c> name with ordinary PNG files, so it is told apart only
/// by the CgBI chunk at offset 12 and is checked before PNG. Ordinary PNG reading is not touched:
/// the CgBI file is rebuilt as a standard PNG stream (CgBI dropped, the IDAT data given back its
/// zlib wrapper) and handed to the PNG reader. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(50)]
public readonly record struct CgbiFile : IImageFormatReader<CgbiFile>, IImageToRawImage<CgbiFile>, IImageFromRawImage<CgbiFile>,
  IImageFormatWriter<CgbiFile>, IImageInfoReader<CgbiFile> {

  // Plain ".png" belongs to PNG: claiming it would make every PNG on disk a shared-extension
  // lookup. Real CgBI files are found by their signature whatever they are called.
  static string IImageFormatMetadata<CgbiFile>.PrimaryExtension => ".cgbi.png";
  static string[] IImageFormatMetadata<CgbiFile>.FileExtensions => [".cgbi.png"];
  static CgbiFile IImageFormatReader<CgbiFile>.FromSpan(ReadOnlySpan<byte> data) => CgbiReader.FromSpan(data);
  static byte[] IImageFormatWriter<CgbiFile>.ToBytes(CgbiFile file) => CgbiWriter.ToBytes(file);
  static bool? IImageFormatMetadata<CgbiFile>.MatchesSignature(ReadOnlySpan<byte> header) => CgbiReader.IsCgbi(header) ? true : null;
  static ImageInfo? IImageInfoReader<CgbiFile>.ReadImageInfo(ReadOnlySpan<byte> header) => CgbiReader.ReadImageInfo(header);

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>RGB or RGBA (stored as BGR or premultiplied BGRA).</summary>
  public PngColorType ColorType { get; init; }

  /// <summary>The CgBI chunk's four bytes, whose meaning Apple never published; kept as they are.</summary>
  public byte[] Flags { get; init; }

  /// <summary>The stored samples row by row without filter bytes: B, G, R (and premultiplied A).</summary>
  public byte[] PixelData { get; init; }

  /// <summary>Ancillary chunks other than CgBI and iDOT, in file order, each with whether it came before IDAT.</summary>
  public IReadOnlyList<(PngChunk Chunk, bool BeforeIdat)> Chunks { get; init; }

  /// <summary>The bytes per pixel of the stored samples.</summary>
  public int BytesPerPixel => this.ColorType == PngColorType.RGBA ? 4 : 3;

  /// <summary>Swaps blue and red and un-premultiplies as stb_image does: <c>(c·255 + a/2) / a</c>, alpha 0 left alone.</summary>
  public static RawImage ToRawImage(CgbiFile file) {
    var source = file.PixelData;
    var target = new byte[source.Length];
    if (file.ColorType == PngColorType.RGBA)
      for (var i = 0; i < source.Length; i += 4) {
        int b = source[i], g = source[i + 1], r = source[i + 2], a = source[i + 3];
        if (a != 0) {
          var half = a / 2;
          r = (r * 255 + half) / a;
          g = (g * 255 + half) / a;
          b = (b * 255 + half) / a;
        }

        target[i] = (byte)r;
        target[i + 1] = (byte)g;
        target[i + 2] = (byte)b;
        target[i + 3] = (byte)a;
      }
    else
      for (var i = 0; i < source.Length; i += 3) {
        target[i] = source[i + 2];
        target[i + 1] = source[i + 1];
        target[i + 2] = source[i];
      }

    return new() {
      Width = file.Width, Height = file.Height, PixelData = target,
      Format = file.ColorType == PngColorType.RGBA ? PixelFormat.Rgba32 : PixelFormat.Rgb24,
    };
  }

  /// <summary>Premultiplies and swaps as pincrush does (<c>c·a / 255</c>), always as RGBA, flags as Apple's tools set them.</summary>
  /// <remarks>Premultiplication loses colour where alpha is small; fully transparent pixels lose it entirely.</remarks>
  public static CgbiFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException($"A CgBI PNG of {image.Width}x{image.Height} cannot be stored.", nameof(image));

    var rgba = image.ToRgba32();
    var bgra = new byte[image.Width * image.Height * 4];
    var translucent = false;
    for (var i = 0; i < bgra.Length; i += 4) {
      int r = rgba[i], g = rgba[i + 1], b = rgba[i + 2], a = rgba[i + 3];
      bgra[i] = (byte)(b * a / 0xFF);
      bgra[i + 1] = (byte)(g * a / 0xFF);
      bgra[i + 2] = (byte)(r * a / 0xFF);
      bgra[i + 3] = (byte)a;
      translucent |= a != 0xFF;
    }

    return new() {
      Width = image.Width, Height = image.Height, ColorType = PngColorType.RGBA,
      Flags = [0x50, 0x00, 0x20, translucent ? (byte)0x02 : (byte)0x06],
      PixelData = bgra, Chunks = [],
    };
  }
}
