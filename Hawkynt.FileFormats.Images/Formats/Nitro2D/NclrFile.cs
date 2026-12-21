using System;
using FileFormat.Core;

namespace FileFormat.Nitro2D;

/// <summary>A Nintendo DS NITRO-System colour palette (NCLR): BGR555 colours for the 2D graphics files.</summary>
/// <remarks>
/// Read on its own it is drawn as a swatch, sixteen colours to a row, one pixel per colour; any
/// picture given to it becomes a palette of its pixels in reading order. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x52, 0x4C, 0x43, 0x4E, 0xFF, 0xFE])]
[FormatMimeType("image/x-nintendo-nclr")]
public sealed record NclrFile
  : IImageFormatReader<NclrFile>, IImageToRawImage<NclrFile>, IImageFromRawImage<NclrFile>, IImageFormatWriter<NclrFile> {

  /// <summary>The file magic as read: "NCLR" (stored back to front).</summary>
  public const string Magic = "NCLR";

  /// <summary>Colours drawn to a row of the swatch.</summary>
  public const int SwatchWidth = 16;

  /// <summary>The most colours a palette file is written with: sixteen extended palettes of 256.</summary>
  public const int MaxColors = 4096;

  static string IImageFormatMetadata<NclrFile>.PrimaryExtension => ".nclr";
  static string[] IImageFormatMetadata<NclrFile>.FileExtensions => [".nclr"];
  static NclrFile IImageFormatReader<NclrFile>.FromSpan(ReadOnlySpan<byte> data) => NclrReader.FromSpan(data);
  static byte[] IImageFormatWriter<NclrFile>.ToBytes(NclrFile file) => NclrWriter.ToBytes(file);

  static bool? IImageFormatMetadata<NclrFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => NitroG2d.HasMagic(header, Magic) ? true : null;

  static VideoMode[] IImageFormatMetadata<NclrFile>.VideoModes => [
    new("Palette swatch", [(SwatchWidth, new IntegerRange(1, MaxColors / SwatchWidth))]),
  ];

  /// <summary>The header version; 0x0100 in the files of the NITRO tools.</summary>
  public ushort Version { get; init; } = 0x0100;

  /// <summary>The bit depth the palette is meant for: 4 (sixteen-colour palettes) or 8.</summary>
  public int BitDepth { get; init; } = 4;

  /// <summary>Whether the colours are extended palettes (several 256-colour palettes for 8-bit graphics).</summary>
  public bool Extended { get; init; }

  /// <summary>The colours as stored, BGR555, palettes laid out at their numbers when the file is compressed.</summary>
  public ushort[] Colors { get; init; } = [];

  /// <summary>The palette numbers a PCMP section lists, or <c>null</c> when the colours are stored whole.</summary>
  public ushort[]? PaletteIds { get; init; }

  /// <summary>
  /// The colour data length the PLTT header gave when it disagrees with the colours stored, written
  /// back as it was; <c>null</c> to write the true length.
  /// </summary>
  /// <remarks>
  /// Some files of the NITRO tools store 0x200 minus the length, and compressed palettes from the G2D
  /// converter give the length of the palettes left out instead of those kept (NitroPaint calls it the
  /// G2D bug). Readers ignore the field, so it is kept only to write such files back unchanged.
  /// </remarks>
  public uint? StoredDataSize { get; init; }

  /// <summary>The colours as RGB triplets.</summary>
  public byte[] ToRgb() {
    var rgb = new byte[this.Colors.Length * 3];
    for (var i = 0; i < this.Colors.Length; ++i)
      (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = NitroG2d.ToRgb(this.Colors[i]);

    return rgb;
  }

  /// <summary>Draws the swatch: one pixel per colour, sixteen to a row; cells past the last colour are transparent.</summary>
  public static RawImage ToRawImage(NclrFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var count = Math.Max(1, file.Colors.Length);
    var height = (count + SwatchWidth - 1) / SwatchWidth;
    var rgba = new byte[SwatchWidth * height * 4];
    for (var i = 0; i < file.Colors.Length; ++i) {
      (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]) = NitroG2d.ToRgb(file.Colors[i]);
      rgba[i * 4 + 3] = 255;
    }

    return new() { Width = SwatchWidth, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Takes the pixels in reading order as the colours, narrowed to BGR555.</summary>
  public static NclrFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var count = (long)image.Width * image.Height;
    if (count is < 1 or > MaxColors)
      throw new ArgumentException($"A palette holds 1 to {MaxColors} colours, the picture has {count} pixels.", nameof(image));

    var rgba = image.EnsureFormat(PixelFormat.Rgba32).PixelData;
    var colors = new ushort[count];
    for (var i = 0; i < colors.Length; ++i)
      colors[i] = NitroG2d.FromRgb(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);

    return FromColors(colors);
  }

  /// <summary>A palette of the given colours, for 4-bit graphics when there are no more than sixteen.</summary>
  public static NclrFile FromColors(ushort[] colors) {
    ArgumentNullException.ThrowIfNull(colors);
    return new() { BitDepth = colors.Length <= 16 ? 4 : 8, Colors = colors[..] };
  }
}
