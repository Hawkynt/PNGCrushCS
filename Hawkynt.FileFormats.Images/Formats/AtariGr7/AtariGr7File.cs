using System;
using FileFormat.Core;

namespace FileFormat.AtariGr7;

/// <summary>In-memory representation of an Atari 8-bit Graphics Mode 7 screen dump (160x96, 2bpp, 4 colors).</summary>
[VerifiedBy(ConformanceOracle.Recoil2Png, ConformanceOracle.IrfanView)]
public readonly record struct AtariGr7File : IImageFormatReader<AtariGr7File>, IImageToRawImage<AtariGr7File>, IImageFromRawImage<AtariGr7File>, IImageFormatWriter<AtariGr7File> {

  /// <summary>Fixed width in pixels.</summary>
  internal const int PixelWidth = 160;

  /// <summary>Fixed height in pixels.</summary>
  internal const int PixelHeight = 96;

  /// <summary>Bytes per scanline row (160 / 4 = 40).</summary>
  internal const int BytesPerRow = 40;

  /// <summary>Bits per pixel.</summary>
  internal const int BitsPerPixel = 2;

  /// <summary>Number of colors.</summary>
  internal const int ColorCount = 4;

  /// <summary>The four colour registers that follow the rows: background, then the three playfields.</summary>
  /// <remarks>
  /// They are a trailer rather than a header, which is why the length of one of these files is four
  /// more than a whole number of rows. A file written without them is the right picture at a length
  /// nothing recognises — the check every reader makes is on that remainder.
  /// </remarks>
  internal const int RegisterCount = 4;

  /// <summary>Exact file size: the 40 x 96 bitmap (3840 bytes) followed by the four colour registers.</summary>
  internal const int FileSize = BytesPerRow * PixelHeight + RegisterCount;

  static string IImageFormatMetadata<AtariGr7File>.PrimaryExtension => ".gr7";
  static string[] IImageFormatMetadata<AtariGr7File>.FileExtensions => [".gr7"];
  static AtariGr7File IImageFormatReader<AtariGr7File>.FromSpan(ReadOnlySpan<byte> data) => AtariGr7Reader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<AtariGr7File>.VideoModes => [
    new("Default", [(160, 96)], [new IntegerRange(2, 4)])
  ];
  static byte[] IImageFormatWriter<AtariGr7File>.ToBytes(AtariGr7File file) => AtariGr7Writer.ToBytes(file);

  /// <summary>Always 160.</summary>
  public int Width => PixelWidth;

  /// <summary>Always 96.</summary>
  public int Height => PixelHeight;

  /// <summary>Indexed pixel data (one byte per pixel, values 0-3). Length = 160 x 96 = 15360.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>RGB palette triplets (3 bytes per entry, 4 entries = 12 bytes).</summary>
  public byte[] Palette { get; init; }

  /// <summary>Default grayscale palette for GR.7 (PF0-PF3).</summary>
  internal static readonly byte[] DefaultPalette = [0, 0, 0, 85, 85, 85, 170, 170, 170, 255, 255, 255];

  /// <summary>Converts this GR.7 screen dump to an Indexed8 raw image (160x96, 4-color palette).</summary>
  public static RawImage ToRawImage(AtariGr7File file) {

    var palette = file.Palette.Length >= ColorCount * 3 ? file.Palette[..(ColorCount * 3)] : DefaultPalette[..];
    var pixelData = new byte[PixelWidth * PixelHeight];
    var srcLen = Math.Min(file.PixelData.Length, pixelData.Length);
    file.PixelData.AsSpan(0, srcLen).CopyTo(pixelData);

    return new() {
      Width = PixelWidth,
      Height = PixelHeight,
      Format = PixelFormat.Indexed8,
      PixelData = pixelData,
      Palette = palette,
      PaletteCount = ColorCount,
    };
  }

  /// <summary>Creates a GR.7 screen dump from an Indexed8 raw image (160x96, max 4 colors).</summary>
  public static AtariGr7File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureIndexedAtMost(ColorCount);
    if (image.Width != PixelWidth || image.Height != PixelHeight)
      throw new ArgumentException($"Expected {PixelWidth}x{PixelHeight} but got {image.Width}x{image.Height}.", nameof(image));

    var pixelData = new byte[PixelWidth * PixelHeight];
    var srcLen = Math.Min(image.PixelData.Length, pixelData.Length);
    image.PixelData.AsSpan(0, srcLen).CopyTo(pixelData);

    var palette = image.Palette != null ? image.Palette[..] : DefaultPalette[..];

    return new() {
      PixelData = pixelData,
      Palette = palette,
    };
  }
}
