using System;

namespace FileFormat.Gim;

/// <summary>One picture of a GIM file: an image block and the palette block beside it, as stored.</summary>
public sealed record GimPicture {

  /// <summary>How the pixels are encoded.</summary>
  public GimPixelFormat PixelFormat { get; init; }

  /// <summary>Visible width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Visible height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>Whether the pixels are in the PSP GE 16-byte × 8-row swizzled order.</summary>
  public bool Swizzled { get; init; }

  /// <summary>The byte multiple each stored row is padded to.</summary>
  public int PitchAlignment { get; init; } = 16;

  /// <summary>The row multiple the stored height is padded to.</summary>
  public int HeightAlignment { get; init; } = 1;

  /// <summary>The first level of the first frame, exactly as stored (swizzled if <see cref="Swizzled"/>), padded rows included.</summary>
  public byte[] PixelData { get; init; } = [];

  /// <summary>How the palette entries are encoded; meaningful only when <see cref="Palette"/> is not empty.</summary>
  public GimPixelFormat PaletteFormat { get; init; } = GimPixelFormat.Rgba8888;

  /// <summary>The stored palette entries, or empty when the picture has no palette.</summary>
  public byte[] Palette { get; init; } = [];

  /// <summary>Bits each stored pixel takes.</summary>
  public int BitsPerPixel => BitsOf(this.PixelFormat);

  /// <summary>Bytes in one stored row: the visible width rounded up to <see cref="PitchAlignment"/>.</summary>
  public int Stride => StrideOf(this.PixelFormat, this.Width, this.PitchAlignment);

  /// <summary>Rows stored: the visible height rounded up to <see cref="HeightAlignment"/>.</summary>
  public int StoredRows => RoundUp(this.Height, this.HeightAlignment);

  internal static int BitsOf(GimPixelFormat format) => format switch {
    GimPixelFormat.Rgba5650 or GimPixelFormat.Rgba5551 or GimPixelFormat.Rgba4444 or GimPixelFormat.Index16 => 16,
    GimPixelFormat.Rgba8888 or GimPixelFormat.Index32 => 32,
    GimPixelFormat.Index4 or GimPixelFormat.Dxt1 or GimPixelFormat.Dxt1Ext => 4,
    GimPixelFormat.Index8 or GimPixelFormat.Dxt3 or GimPixelFormat.Dxt3Ext or GimPixelFormat.Dxt5 or GimPixelFormat.Dxt5Ext => 8,
    _ => throw new NotSupportedException($"GIM pixel format 0x{(ushort)format:X4} is not a known format."),
  };

  internal static bool IsKnown(GimPixelFormat format) => format is >= GimPixelFormat.Rgba5650 and <= GimPixelFormat.Dxt5
    or GimPixelFormat.Dxt1Ext or GimPixelFormat.Dxt3Ext or GimPixelFormat.Dxt5Ext;

  internal static bool IsDxt(GimPixelFormat format) => format is GimPixelFormat.Dxt1 or GimPixelFormat.Dxt3 or GimPixelFormat.Dxt5
    or GimPixelFormat.Dxt1Ext or GimPixelFormat.Dxt3Ext or GimPixelFormat.Dxt5Ext;

  internal static bool IsIndexed(GimPixelFormat format) => format is >= GimPixelFormat.Index4 and <= GimPixelFormat.Index32;

  internal static int StrideOf(GimPixelFormat format, int width, int alignment)
    => RoundUp((int)(((long)width * BitsOf(format) + 7) / 8), alignment);

  internal static int RoundUp(int value, int multiple) => multiple <= 1 ? value : (value + multiple - 1) / multiple * multiple;
}
