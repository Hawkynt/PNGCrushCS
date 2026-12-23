using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Nitro2D;

/// <summary>Turns pictures into DS colour indices and back: index 0 is transparent, as the DS draws it.</summary>
internal static class NitroPixels {

  /// <summary>A picture as colour indices with its palette.</summary>
  /// <param name="BitDepth">4 when sixteen palette entries suffice, else 8.</param>
  /// <param name="Width">Width, padded to whole tiles.</param>
  /// <param name="Height">Height, padded to whole tiles.</param>
  /// <param name="Indices">One index per pixel, row by row; 0 where the picture is transparent or padded.</param>
  /// <param name="Colors">The palette, BGR555, entry 0 unused black.</param>
  public readonly record struct Indexed(int BitDepth, int Width, int Height, byte[] Indices, ushort[] Colors);

  /// <summary>
  /// Reduces a picture to DS indices: pixels under half opacity become index 0, the opaque colours,
  /// narrowed to BGR555, fill the remaining entries — exactly when there are at most 15 (4-bit) or 255
  /// (8-bit) of them, by median cut otherwise.
  /// </summary>
  public static Indexed Index(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException("The picture has no pixels.", nameof(image));

    var rgba = image.EnsureFormat(PixelFormat.Rgba32).PixelData;
    var width = image.Width + 7 & ~7;
    var height = image.Height + 7 & ~7;
    var indices = new byte[checked(width * height)];

    var colors = new List<ushort> { 0 };
    var lookup = new Dictionary<ushort, byte>();
    var exact = true;
    for (var y = 0; y < image.Height && exact; ++y)
    for (var x = 0; x < image.Width; ++x) {
      var p = (y * image.Width + x) * 4;
      if (rgba[p + 3] < 128)
        continue;

      var color = NitroG2d.FromRgb(rgba[p], rgba[p + 1], rgba[p + 2]);
      if (!lookup.TryGetValue(color, out var index)) {
        if (colors.Count == 256) {
          exact = false;
          break;
        }

        index = (byte)colors.Count;
        lookup[color] = index;
        colors.Add(color);
      }

      indices[y * width + x] = index;
    }

    if (!exact) {
      var opaque = new List<int>();
      for (var i = 0; i < image.Width * image.Height; ++i)
        if (rgba[i * 4 + 3] >= 128)
          opaque.Add(i);

      var bgra = new byte[opaque.Count * 4];
      for (var i = 0; i < opaque.Count; ++i) {
        var p = opaque[i] * 4;
        (bgra[i * 4], bgra[i * 4 + 1], bgra[i * 4 + 2], bgra[i * 4 + 3]) = (rgba[p + 2], rgba[p + 1], rgba[p], 255);
      }

      var quantized = ColorQuantizer.Quantize(bgra, opaque.Count, 255);
      colors = [0];
      for (var i = 0; i < quantized.Count; ++i)
        colors.Add(NitroG2d.FromRgb(quantized.Palette[i * 3], quantized.Palette[i * 3 + 1], quantized.Palette[i * 3 + 2]));

      Array.Clear(indices);
      for (var i = 0; i < opaque.Count; ++i)
        indices[opaque[i] / image.Width * width + opaque[i] % image.Width] = (byte)(quantized.Indices[i] + 1);
    }

    var depth = colors.Count <= 16 ? 4 : 8;
    var palette = new ushort[1 << depth];
    colors.CopyTo(palette);
    return new(depth, width, height, indices, palette);
  }

  /// <summary>Cuts row-ordered indices into 8×8 tiles, left to right and top to bottom.</summary>
  public static byte[] ToTiles(byte[] indices, int width, int height) {
    var tiles = new byte[indices.Length];
    var tilesX = width / 8;
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      tiles[((y / 8 * tilesX + x / 8) << 6) + (y & 7) * 8 + (x & 7)] = indices[y * width + x];

    return tiles;
  }

  /// <summary>The RGB palette for an indexed picture: the NCLR colours from <paramref name="first"/> on, or a grey ramp.</summary>
  public static byte[] Palette(NclrFile? palette, int first, int count) {
    var rgb = new byte[count * 3];
    for (var i = 0; i < count; ++i) {
      if (palette == null) {
        var grey = (byte)(i * 255 / (count - 1));
        rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = grey;
      } else if (first + i < palette.Colors.Length)
        (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = NitroG2d.ToRgb(palette.Colors[first + i]);
    }

    return rgb;
  }

  /// <summary>Writes the colour at <paramref name="index"/> of the palette, black when the palette is shorter.</summary>
  public static void Put(Span<byte> rgba, NclrFile? palette, int index) {
    if (palette != null && index < palette.Colors.Length)
      (rgba[0], rgba[1], rgba[2]) = NitroG2d.ToRgb(palette.Colors[index]);
    else
      rgba[0] = rgba[1] = rgba[2] = 0;

    rgba[3] = 255;
  }

  /// <summary>
  /// The width NitroPaint gives a character sheet whose stored size it cannot use: 32 tiles when the
  /// count is a multiple of 32, else the wider side of the squarest factor pair.
  /// </summary>
  public static int GuessTilesX(int tiles) {
    if (tiles <= 0)
      return 1;

    if (tiles % 32 == 0)
      return 32;

    var width = 1;
    for (var i = 1; i < tiles && (long)i * i <= tiles; ++i)
      if (tiles % i == 0)
        width = i;

    var height = tiles / width;
    return Math.Max(width, height);
  }
}
