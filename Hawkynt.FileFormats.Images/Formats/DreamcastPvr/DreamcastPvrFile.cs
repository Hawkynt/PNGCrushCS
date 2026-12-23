using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DreamcastPvr;

/// <summary>In-memory representation of a Sega Dreamcast / Naomi PVR texture: an optional GBIX chunk and a PVRT chunk.</summary>
/// <remarks>
/// Shares the .pvr extension with PowerVR SDK v3 textures (<c>PVR\x03</c>), which keep their own
/// format; this one is told apart by its GBIX or PVRT chunk. All fields are little-endian. See SPEC.md.
/// </remarks>
public readonly record struct DreamcastPvrFile
  : IImageFormatReader<DreamcastPvrFile>, IImageToRawImage<DreamcastPvrFile>,
    IImageFromRawImage<DreamcastPvrFile>, IImageFormatWriter<DreamcastPvrFile> {

  static string IImageFormatMetadata<DreamcastPvrFile>.PrimaryExtension => ".pvr";
  static string[] IImageFormatMetadata<DreamcastPvrFile>.FileExtensions => [".pvr"];
  static DreamcastPvrFile IImageFormatReader<DreamcastPvrFile>.FromSpan(ReadOnlySpan<byte> data) => DreamcastPvrReader.FromSpan(data);
  static DreamcastPvrFile IImageFormatReader<DreamcastPvrFile>.FromFile(FileInfo file) => DreamcastPvrReader.FromFile(file);
  static byte[] IImageFormatWriter<DreamcastPvrFile>.ToBytes(DreamcastPvrFile file) => DreamcastPvrWriter.ToBytes(file);
  static bool? IImageFormatMetadata<DreamcastPvrFile>.MatchesSignature(ReadOnlySpan<byte> header) => DreamcastPvrReader.FindPvrt(header) >= 0 ? true : null;

  /// <summary>Whether a GBIX chunk precedes the texture.</summary>
  public bool HasGlobalIndex { get; init; }

  /// <summary>The GBIX global index.</summary>
  public uint GlobalIndex { get; init; }

  /// <summary>The texel format, or for palettized data the palette's entry format.</summary>
  public DreamcastPvrPixelFormat PixelFormat { get; init; }

  /// <summary>The layout of the texels.</summary>
  public DreamcastPvrDataFormat DataFormat { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>The texture data as stored: VQ codebook, smaller levels (smallest first, with padding), then the full-size level.</summary>
  public byte[] Data { get; init; }

  /// <summary>For palettized data, the palette from the .pvp beside the file as RGBA; otherwise <c>null</c>.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>Decodes the full-size level to RGBA.</summary>
  /// <remarks>Palettized data with no .pvp beside it is drawn with a grey ramp, as PuyoTools does.</remarks>
  public static RawImage ToRawImage(DreamcastPvrFile file) {
    var (codebook, mipmaps, main) = DreamcastPvrCodec.Layout(file.DataFormat, file.Width, file.Height);
    var data = file.Data.AsSpan();
    var texels = DreamcastPvrCodec.Untile(file.DataFormat, data[..(int)codebook], data.Slice((int)(codebook + mipmaps), (int)main), file.Width, file.Height);
    var rgba = new byte[file.Width * file.Height * 4];

    var bits = DreamcastPvrCodec.IndexBits(file.DataFormat);
    if (bits == 0) {
      DreamcastPvrCodec.DecodeTexels(file.PixelFormat, texels, file.Width, file.Height, rgba);
    } else {
      var entries = 1 << bits;
      var palette = file.Palette;
      if (palette == null || palette.Length < entries * 4) {
        palette = new byte[entries * 4];
        for (var i = 0; i < entries; ++i) {
          palette[i * 4] = palette[i * 4 + 1] = palette[i * 4 + 2] = (byte)(i * 0xFF / entries);
          palette[i * 4 + 3] = 0xFF;
        }
      }

      for (var i = 0; i < texels.Length; ++i)
        palette.AsSpan(texels[i] * 4, 4).CopyTo(rgba.AsSpan(i * 4));
    }

    return new() { Width = file.Width, Height = file.Height, Format = Core.PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Builds a texture without mipmaps: twiddled when both sides are powers of two, a rectangle otherwise.</summary>
  /// <remarks>
  /// The texel format is RGB565 for an opaque picture, ARGB1555 when every alpha is nought or full,
  /// and ARGB4444 otherwise. A GBIX chunk with an index of nought is written, as the game tools do.
  /// </remarks>
  public static DreamcastPvrFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 0xFFFF || image.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A Dreamcast PVR of {image.Width}x{image.Height} cannot be stored.", nameof(image));

    var rgba = image.ToRgba32();
    var opaque = true;
    var binary = true;
    for (var i = 3; i < rgba.Length; i += 4) {
      opaque &= rgba[i] == 0xFF;
      binary &= rgba[i] is 0 or 0xFF;
    }

    var pixelFormat = opaque ? DreamcastPvrPixelFormat.Rgb565 : binary ? DreamcastPvrPixelFormat.Argb1555 : DreamcastPvrPixelFormat.Argb4444;
    var twiddled = DreamcastPvrCodec.IsPowerOfTwo(image.Width) && DreamcastPvrCodec.IsPowerOfTwo(image.Height);
    var dataFormat = !twiddled ? DreamcastPvrDataFormat.Rectangle
      : image.Width == image.Height ? DreamcastPvrDataFormat.SquareTwiddled : DreamcastPvrDataFormat.RectangleTwiddled;

    var data = new byte[image.Width * image.Height * 2];
    for (var y = 0; y < image.Height; ++y)
      for (var x = 0; x < image.Width; ++x) {
        var at = (y * image.Width + x) * 4;
        int r = rgba[at], g = rgba[at + 1], b = rgba[at + 2], a = rgba[at + 3];
        var value = pixelFormat switch {
          DreamcastPvrPixelFormat.Rgb565 => (r >> 3) << 11 | (g >> 2) << 5 | b >> 3,
          DreamcastPvrPixelFormat.Argb1555 => (a >> 7) << 15 | (r >> 3) << 10 | (g >> 3) << 5 | b >> 3,
          _ => (a >> 4) << 12 | (r >> 4) << 8 | (g >> 4) << 4 | b >> 4,
        };
        var index = twiddled ? DreamcastPvrCodec.Twiddle(x, y, image.Width, image.Height) : y * image.Width + x;
        data[index * 2] = (byte)value;
        data[index * 2 + 1] = (byte)(value >> 8);
      }

    return new() {
      HasGlobalIndex = true,
      PixelFormat = pixelFormat,
      DataFormat = dataFormat,
      Width = image.Width,
      Height = image.Height,
      Data = data,
    };
  }
}
