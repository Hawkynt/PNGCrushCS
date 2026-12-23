using System;
using FileFormat.Core;

namespace FileFormat.Gd;

/// <summary>A libgd <c>.gd</c> image: GD 1.x palette, GD 2.x palette or GD 2.x truecolour.</summary>
/// <remarks>
/// Big-endian throughout. Alpha is libgd's seven-bit value, 0 opaque and 127 transparent, and is
/// converted to eight bits with libgd's own PNG rule so a picture reads as <c>gdtopng</c> shows it.
/// See SPEC.md.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("image/x-gd")]
public readonly record struct GdFile : IImageFormatReader<GdFile>, IImageToRawImage<GdFile>, IImageFromRawImage<GdFile>,
  IImageFormatWriter<GdFile>, IImageInfoReader<GdFile> {

  static string IImageFormatMetadata<GdFile>.PrimaryExtension => ".gd";
  static string[] IImageFormatMetadata<GdFile>.FileExtensions => [".gd"];
  static GdFile IImageFormatReader<GdFile>.FromSpan(ReadOnlySpan<byte> data) => GdReader.FromSpan(data);
  static byte[] IImageFormatWriter<GdFile>.ToBytes(GdFile file) => GdWriter.ToBytes(file);
  static bool? IImageFormatMetadata<GdFile>.MatchesSignature(ReadOnlySpan<byte> header) => GdReader.MatchesGd2Header(header);
  static ImageInfo? IImageInfoReader<GdFile>.ReadImageInfo(ReadOnlySpan<byte> header) => GdReader.ReadImageInfo(header);

  /// <summary>libgd's largest alpha, which is fully transparent.</summary>
  public const int AlphaMax = 127;

  /// <summary>The number of palette entries every palette file stores, used or not.</summary>
  public const int PaletteEntries = 256;

  /// <summary>Which of the three layouts the file uses.</summary>
  public GdVariant Variant { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Whether the pixels are ARGB dwords rather than palette indices.</summary>
  public bool IsTrueColor => this.Variant == GdVariant.Gd2TrueColor;

  /// <summary>The palette colours in use as the file states them (palette files only).</summary>
  public int ColorsTotal { get; init; }

  /// <summary>The transparent palette index or ARGB colour exactly as stored. -1 is none; so is a palette index outside the colours in use (GD 1.x writes 257).</summary>
  public int Transparent { get; init; }

  /// <summary>The 256 stored palette entries as R, G, B, alpha (alpha seven-bit; nought in GD 1.x).</summary>
  public byte[] Palette { get; init; }

  /// <summary>One index per pixel for palette files; four bytes A, R, G, B per pixel for truecolour files.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>libgd's conversion from its seven-bit alpha to PNG alpha (gd_png.c).</summary>
  public static byte ToEightBitAlpha(int gdAlpha) => (byte)(255 - ((gdAlpha << 1) + (gdAlpha >> 6)));

  /// <summary>libgd's conversion from PNG alpha to its seven-bit alpha (gd_png.c).</summary>
  public static byte ToGdAlpha(int alpha) => (byte)(AlphaMax - (alpha >> 1));

  /// <summary>The transparent palette index in effect, or -1, after libgd's bound check.</summary>
  public int TransparentIndex => !this.IsTrueColor && this.Transparent >= 0 && this.Transparent < this.ColorsTotal ? this.Transparent : -1;

  public static RawImage ToRawImage(GdFile file) {
    var width = file.Width;
    var height = file.Height;
    var pixels = file.PixelData;
    if (file.IsTrueColor) {
      var rgba = new byte[width * height * 4];
      for (var i = 0; i < width * height; ++i) {
        var at = i * 4;
        var argb = pixels[at] << 24 | pixels[at + 1] << 16 | pixels[at + 2] << 8 | pixels[at + 3];
        rgba[at] = pixels[at + 1];
        rgba[at + 1] = pixels[at + 2];
        rgba[at + 2] = pixels[at + 3];
        rgba[at + 3] = file.Transparent != -1 && argb == file.Transparent ? (byte)0 : ToEightBitAlpha(pixels[at] & AlphaMax);
      }

      return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
    }

    // Every stored entry is a colour libgd will draw; an index past the stated count still names one.
    var count = Math.Max(1, file.ColorsTotal);
    foreach (var index in pixels)
      count = Math.Max(count, index + 1);

    var palette = new byte[count * 3];
    var alpha = new byte[count];
    var transparentIndex = file.TransparentIndex;
    var translucent = false;
    for (var i = 0; i < count; ++i) {
      palette[i * 3] = file.Palette[i * 4];
      palette[i * 3 + 1] = file.Palette[i * 4 + 1];
      palette[i * 3 + 2] = file.Palette[i * 4 + 2];
      alpha[i] = i == transparentIndex ? (byte)0 : ToEightBitAlpha(file.Palette[i * 4 + 3] & AlphaMax);
      translucent |= alpha[i] != 255;
    }

    return new() {
      Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels[..],
      Palette = palette, PaletteCount = count, AlphaTable = translucent ? alpha : null,
    };
  }

  /// <summary>Writes a GD 2.x palette file for an indexed picture of up to 256 colours and a truecolour file otherwise.</summary>
  /// <remarks>Alpha is quantised to libgd's seven bits, so only 0 and 255 survive exactly.</remarks>
  public static GdFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 0xFFFF || image.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A GD image of {image.Width}x{image.Height} cannot be stored.", nameof(image));

    if (image.Format == PixelFormat.Indexed8 && image.Palette is { } sourcePalette && image.PaletteCount is > 0 and <= PaletteEntries) {
      var palette = new byte[PaletteEntries * 4];
      for (var i = 0; i < image.PaletteCount; ++i) {
        palette[i * 4] = sourcePalette[i * 3];
        palette[i * 4 + 1] = sourcePalette[i * 3 + 1];
        palette[i * 4 + 2] = sourcePalette[i * 3 + 2];
        palette[i * 4 + 3] = image.AlphaTable is { } table && i < table.Length ? ToGdAlpha(table[i]) : (byte)0;
      }

      return new() {
        Variant = GdVariant.Gd2Palette, Width = image.Width, Height = image.Height,
        ColorsTotal = image.PaletteCount, Transparent = -1, Palette = palette,
        PixelData = image.PixelData.AsSpan(0, image.Width * image.Height).ToArray(),
      };
    }

    var rgba = image.ToRgba32();
    var argb = new byte[image.Width * image.Height * 4];
    for (var i = 0; i < argb.Length; i += 4) {
      argb[i] = ToGdAlpha(rgba[i + 3]);
      argb[i + 1] = rgba[i];
      argb[i + 2] = rgba[i + 1];
      argb[i + 3] = rgba[i + 2];
    }

    return new() { Variant = GdVariant.Gd2TrueColor, Width = image.Width, Height = image.Height, Transparent = -1, Palette = [], PixelData = argb };
  }
}
