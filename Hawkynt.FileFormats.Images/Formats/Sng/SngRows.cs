using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Png;

namespace FileFormat.Sng;

/// <summary>Turns the data of an <c>IMAGE</c> block into the rows of a PNG.</summary>
internal static class SngRows {

  /// <summary>Samples of a pixel.</summary>
  public static int SamplesOf(PngColorType type) => type switch {
    PngColorType.RGB => 3,
    PngColorType.RGBA => 4,
    PngColorType.GrayscaleAlpha => 2,
    _ => 1,
  };

  /// <summary>Cuts the data into rows, and applies the options as libpng does on writing.</summary>
  /// <param name="significant">The content of <c>sBIT</c>, where there is one.</param>
  public static byte[][] Of(byte[] data, int width, int height, int depth, PngColorType type, IReadOnlySet<string> options, byte[]? significant) {
    var samples = SamplesOf(type);
    var stride = ((long)width * samples * depth + 7) / 8;
    var hasFiller = options.Contains("strip_filler") && depth >= 8 && type is PngColorType.Grayscale or PngColorType.RGB;
    var isUnpacked = depth < 8 && _IsUnpacked(data, width, height, stride, depth);
    var expected = (isUnpacked ? width : hasFiller ? stride / samples * (samples + 1) : stride) * height;
    if (stride > data.Length || data.Length != expected)
      throw new InvalidDataException($"SNG: the pixels take {data.Length} bytes; {width} x {height} need {expected}.");

    if (hasFiller)
      data = _WithoutFiller(data, samples, depth / 8);

    // The bits of a byte that holds one pixel are not swapped.
    var applied = isUnpacked ? options.Where(static o => o != "packswap").ToHashSet() : options;
    var rows = new byte[height][];
    for (var y = 0; y < height; ++y) {
      var row = rows[y] = isUnpacked ? _Packed(data.AsSpan(y * width, width), depth) : data.AsSpan((int)(y * stride), (int)stride).ToArray();
      if (applied.Count > 0)
        _Apply(row, width, depth, type, applied, significant);
    }

    return rows;
  }

  /// <summary>Whether each pixel has a byte of its own. Only for a picture one pixel wide may both be as long.</summary>
  private static bool _IsUnpacked(byte[] data, int width, int height, long stride, int depth)
    => data.Length == (long)width * height && (stride != width || !data.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)((1 << depth) - 1)));

  private static byte[] _Packed(ReadOnlySpan<byte> pixels, int depth) {
    var row = new byte[(pixels.Length * depth + 7) / 8];
    for (var x = 0; x < pixels.Length; ++x)
      _SetSample(row, x, depth, depth == 1 ? Math.Min((int)pixels[x], 1) : pixels[x] & (1 << depth) - 1);

    return row;
  }

  private static byte[] _WithoutFiller(byte[] data, int samples, int bytes) {
    var result = new byte[data.Length / (samples + 1) * samples];
    for (int from = bytes, to = 0; to < result.Length; from += (samples + 1) * bytes, to += samples * bytes)
      data.AsSpan(from, samples * bytes).CopyTo(result.AsSpan(to));

    return result;
  }

  private static int _GetSample(byte[] row, int index, int depth) => depth switch {
    16 => row[index * 2] << 8 | row[index * 2 + 1],
    8 => row[index],
    _ => row[index * depth / 8] >> 8 - depth - index * depth % 8 & (1 << depth) - 1,
  };

  private static void _SetSample(byte[] row, int index, int depth, int value) {
    switch (depth) {
      case 16:
        (row[index * 2], row[index * 2 + 1]) = ((byte)(value >> 8), (byte)value);
        break;
      case 8:
        row[index] = (byte)value;
        break;
      default:
        var shift = 8 - depth - index * depth % 8;
        ref var target = ref row[index * depth / 8];
        target = (byte)(target & ~((1 << depth) - 1 << shift) | value << shift);
        break;
    }
  }

  private static void _Apply(byte[] row, int width, int depth, PngColorType type, IReadOnlySet<string> options, byte[]? significant) {
    var samples = SamplesOf(type);
    var hasAlpha = type is PngColorType.RGBA or PngColorType.GrayscaleAlpha;
    var isGray = type is PngColorType.Grayscale or PngColorType.GrayscaleAlpha;
    var swapsBytes = depth == 16 && options.Contains("swap_endian");
    var widens = type != PngColorType.Palette && options.Contains("shift") && significant?.Length == samples;
    var alphaIsFirst = hasAlpha && options.Contains("swap_alpha");
    var invertsAlpha = hasAlpha && options.Contains("invert_alpha");
    var blueIsFirst = samples >= 3 && options.Contains("bgr");
    var invertsGray = isGray && options.Contains("invert_mono");
    Span<int> pixel = stackalloc int[samples];

    if (options.Contains("packswap") && depth < 8) {
      var swapped = (byte[])row.Clone();
      var perByte = 8 / depth;
      for (var x = 0; x < row.Length * perByte; ++x)
        _SetSample(row, x, depth, _GetSample(swapped, x ^ perByte - 1, depth));
    }

    for (var x = 0; x < width; ++x) {
      for (var s = 0; s < samples; ++s) {
        pixel[s] = _GetSample(row, x * samples + s, depth);
        if (swapsBytes)
          pixel[s] = pixel[s] >> 8 | (pixel[s] & 0xFF) << 8;
        if (widens)
          pixel[s] = _Widened(pixel[s], significant![s], depth);
      }

      if (alphaIsFirst) {
        var alpha = pixel[0];
        pixel[1..].CopyTo(pixel);
        pixel[^1] = alpha;
      }

      if (invertsAlpha)
        pixel[^1] ^= (1 << depth) - 1;
      if (blueIsFirst)
        (pixel[0], pixel[2]) = (pixel[2], pixel[0]);
      if (invertsGray)
        pixel[0] ^= (1 << depth) - 1;

      for (var s = 0; s < samples; ++s)
        _SetSample(row, x * samples + s, depth, pixel[s]);
    }
  }

  /// <summary>Widens a sample by repeating its bits.</summary>
  private static int _Widened(int value, int significant, int depth) {
    if (significant < 1 || significant >= depth)
      return value;

    var result = 0;
    for (var shift = depth - significant; shift > -significant; shift -= significant)
      result |= shift > 0 ? value << shift : value >> -shift;

    return result & (1 << depth) - 1;
  }
}
