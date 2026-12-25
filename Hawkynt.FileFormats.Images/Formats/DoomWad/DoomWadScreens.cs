using System;
using FileFormat.Core;

namespace FileFormat.DoomWad;

/// <summary>Hexen's start-up screen: a 640x480 picture in sixteen colours, stored as VGA bit planes.</summary>
/// <remarks>
/// The <c>STARTUP</c> lump is 48 bytes of palette — sixteen colours of three 6-bit VGA DAC values —
/// and then four planes of 640x480 bits, plane n giving bit n of each pixel's colour, the leftmost
/// pixel in the most significant bit of each byte.
/// </remarks>
internal static class DoomWadScreens {

  public const int PlanarWidth = 640;
  public const int PlanarHeight = 480;

  private const int _PALETTE_SIZE = 16 * 3;
  private const int _PLANE_SIZE = PlanarWidth * PlanarHeight / 8;

  /// <summary>The size of a <c>STARTUP</c> lump.</summary>
  public const int PlanarLumpSize = _PALETTE_SIZE + 4 * _PLANE_SIZE;

  public static bool IsPlanar(string name, ReadOnlySpan<byte> data)
    => data.Length == PlanarLumpSize && name.Equals("STARTUP", StringComparison.OrdinalIgnoreCase);

  public static RawImage Planar(ReadOnlySpan<byte> data) {
    if (data.Length < PlanarLumpSize)
      throw new ArgumentException($"A planar start-up screen is {PlanarLumpSize} bytes.", nameof(data));

    var palette = new byte[_PALETTE_SIZE];
    for (var i = 0; i < _PALETTE_SIZE; ++i) {
      var value = data[i] & 0x3F;
      palette[i] = (byte)(value << 2 | value >> 4);
    }

    var pixels = new byte[PlanarWidth * PlanarHeight];
    var planes = data[_PALETTE_SIZE..];
    for (var i = 0; i < pixels.Length; ++i) {
      var shift = 7 - (i & 7);
      var at = i >> 3;
      pixels[i] = (byte)(
        (planes[at] >> shift & 1)
        | (planes[_PLANE_SIZE + at] >> shift & 1) << 1
        | (planes[2 * _PLANE_SIZE + at] >> shift & 1) << 2
        | (planes[3 * _PLANE_SIZE + at] >> shift & 1) << 3);
    }

    return new() { Width = PlanarWidth, Height = PlanarHeight, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 16 };
  }
}
