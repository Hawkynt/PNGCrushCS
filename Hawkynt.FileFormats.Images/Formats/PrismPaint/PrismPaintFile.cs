using System;
using FileFormat.Core;

namespace FileFormat.PrismPaint;

/// <summary>In-memory representation of an Atari Falcon Prism Paint (.pnt/.tpi) indexed image.</summary>
public readonly record struct PrismPaintFile : IImageFormatReader<PrismPaintFile>, IImageToRawImage<PrismPaintFile>, IImageFromRawImage<PrismPaintFile>, IImageFormatWriter<PrismPaintFile> {

  /// <summary>The four letters every one of these begins with.</summary>
  internal static ReadOnlySpan<byte> Signature => "PNT\0"u8;

  /// <summary>
  /// Where the picture's size sits, as two big-endian words with the plane count after them.
  /// </summary>
  /// <remarks>
  /// The size used to be read from the file's first four bytes, which are the signature: a real file
  /// came back 20048 by 84 because that is what PNT reads as two little-endian words.
  /// </remarks>
  internal const int WidthOffset = 8;

  internal const int HeightOffset = 10;

  internal const int PlanesOffset = 12;

  /// <summary>Where the palette begins, whatever precedes it.</summary>
  internal const int PaletteOffset = 128;

  /// <summary>Bytes one palette entry takes: three words on the 0..1000 scale the VDI uses.</summary>
  internal const int PaletteEntryBytes = 6;

  /// <summary>The largest value a palette channel states.</summary>
  internal const int PaletteChannelMaximum = 1000;

  /// <summary>Size of the dimension header (width u16 LE + height u16 LE).</summary>
  public const int HeaderSize = 4;

  /// <summary>Number of palette entries.</summary>
  public const int PaletteEntryCount = 256;

  /// <summary>Bytes per palette entry in the Falcon format (RRRRRRrr GGGGGGgg 00000000 BBBBBBbb).</summary>
  public const int BytesPerPaletteEntry = 4;

  /// <summary>Size of the raw palette section in bytes.</summary>
  public const int PaletteDataSize = PaletteEntryCount * BytesPerPaletteEntry;

  /// <summary>
  /// The least a file can be: the header, the smallest palette, and a byte of picture.
  /// </summary>
  /// <remarks>
  /// This used to count a Falcon palette of 256 packed entries, which is not what these carry, and
  /// so refused anything under 1029 bytes — a small picture among them.
  /// </remarks>
  public const int MinFileSize = PaletteOffset + 2 * PaletteEntryBytes + 1;

  static string IImageFormatMetadata<PrismPaintFile>.PrimaryExtension => ".pnt";
  static string[] IImageFormatMetadata<PrismPaintFile>.FileExtensions => [".pnt", ".tpi"];
  static PrismPaintFile IImageFormatReader<PrismPaintFile>.FromSpan(ReadOnlySpan<byte> data) => PrismPaintReader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<PrismPaintFile>.VideoModes => [new("Default", [(IntegerRange.Any, IntegerRange.Any)], [new IntegerRange(2, 256)])];
  static byte[] IImageFormatWriter<PrismPaintFile>.ToBytes(PrismPaintFile file) => PrismPaintWriter.ToBytes(file);

  /// <summary>"PNT\0", then a size and one to eight bitplanes; the extension is shared with MacPaint and DeskMate Paint.</summary>
  static bool? IImageFormatMetadata<PrismPaintFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= PlanesOffset + 2
       && header.StartsWith(Signature)
       && ((header[WidthOffset] << 8) | header[WidthOffset + 1]) > 0
       && ((header[HeightOffset] << 8) | header[HeightOffset + 1]) > 0
       && ((header[PlanesOffset] << 8) | header[PlanesOffset + 1]) is >= 1 and <= 8;

  /// <summary>Image width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Image height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>RGB palette (3 bytes per entry, 768 bytes total).</summary>
  public byte[] Palette { get; init; }

  /// <summary>Pixel data (1 byte per pixel, width x height bytes).</summary>
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(PrismPaintFile file) {

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed8,
      PixelData = file.PixelData[..],
      Palette = file.Palette[..],
      PaletteCount = PaletteEntryCount,
    };
  }

  public static PrismPaintFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Indexed8);
    if (image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException($"Dimensions must be positive, got {image.Width}x{image.Height}.", nameof(image));
    if (image.Width > 65535 || image.Height > 65535)
      throw new ArgumentException($"Dimensions must fit in a ushort, got {image.Width}x{image.Height}.", nameof(image));
    if (image.Palette == null || image.Palette.Length < 3)
      throw new ArgumentException("Prism Paint requires an RGB palette.", nameof(image));

    var palette = new byte[PaletteEntryCount * 3];
    image.Palette.AsSpan(0, Math.Min(image.Palette.Length, palette.Length)).CopyTo(palette);

    return new() {
      Width = image.Width,
      Height = image.Height,
      Palette = palette,
      PixelData = image.PixelData[..],
    };
  }
}
