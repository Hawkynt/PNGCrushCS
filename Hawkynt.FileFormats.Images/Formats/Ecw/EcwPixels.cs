using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.Ecw;

/// <summary>Turns bands into pixels and pixels into bands.</summary>
internal static class EcwPixels {

  // As in JPEG.
  private const float _RED_OF_CR = 1.402f;
  private const float _GREEN_OF_CB = -0.34414f;
  private const float _GREEN_OF_CR = -0.71414f;
  private const float _BLUE_OF_CB = 1.772f;

  private const int _OPAQUE_FROM = 128;

  /// <summary>Puts bands together again: one or three colours, and opacity when there is one band more.</summary>
  public static RawImage Read(EcwFile file, ReadOnlySpan<int> bands, bool isYCbCr) {
    var isDeep = false;
    var sources = new EcwSynthesis[bands.Length];
    var rows = new float[bands.Length][];
    var largest = new float[bands.Length];
    for (var i = 0; i < sources.Length; ++i) {
      var depth = file.DepthOf(bands[i]);
      isDeep |= depth > 8;
      largest[i] = (1 << depth) - 1;
      sources[i] = EcwSynthesis.Start(file, bands[i]);
      rows[i] = new float[file.Width];
    }

    var sampleSize = isDeep ? 2 : 1;
    var pixels = new byte[checked(file.Width * file.Height * bands.Length * sampleSize)];
    var target = pixels.AsSpan();
    for (var y = 0; y < file.Height; ++y) {
      for (var i = 0; i < sources.Length; ++i)
        sources[i].Next(rows[i]);

      if (isYCbCr)
        _ToRgb(rows[0], rows[1], rows[2]);

      for (var i = 0; i < rows.Length; ++i) {
        if (bands[i] == file.AlphaBand)
          _MakeMask(rows[i], largest[i]);

        _Store(rows[i], largest[i], target, i, rows.Length, isDeep);
      }

      target = target[(file.Width * bands.Length * sampleSize)..];
    }

    return new() {
      Width = file.Width,
      Height = file.Height,
      PixelData = pixels,
      Format = (bands.Length, isDeep) switch {
        (1, false) => PixelFormat.Gray8,
        (1, true) => PixelFormat.Gray16,
        (2, false) => PixelFormat.GrayAlpha16,
        (2, true) => PixelFormat.GrayAlpha32,
        (3, false) => PixelFormat.Rgb24,
        (3, true) => PixelFormat.Rgb48,
        (_, false) => PixelFormat.Rgba32,
        _ => PixelFormat.Rgba64,
      },
    };
  }

  private static void _ToRgb(Span<float> first, Span<float> second, Span<float> third) {
    second = second[..first.Length];
    third = third[..first.Length];
    for (var x = 0; x < first.Length; ++x) {
      var (y, cb, cr) = (first[x], second[x], third[x]);
      first[x] = y + _RED_OF_CR * cr;
      second[x] = y + _GREEN_OF_CB * cb + _GREEN_OF_CR * cr;
      third[x] = y + _BLUE_OF_CB * cb;
    }
  }

  /// <summary>Opacity is packed like any band, but the original programs give only its two ends.</summary>
  private static void _MakeMask(Span<float> row, float largest) {
    foreach (ref var value in row)
      value = 2 * value >= largest ? largest : 0;
  }

  private static void _Store(ReadOnlySpan<float> row, float largest, Span<byte> target, int offset, int stride, bool isDeep) {
    var full = isDeep ? ushort.MaxValue : byte.MaxValue;
    for (var x = 0; x < row.Length; ++x, offset += stride) {
      var value = Math.Clamp(MathF.Round(row[x]), 0, largest);
      if (largest != full)
        value = MathF.Round(value * full / largest);

      if (isDeep)
        BinaryPrimitives.WriteUInt16BigEndian(target[(2 * offset)..], (ushort)value);
      else
        target[offset] = (byte)value;
    }
  }

  /// <summary>Takes a picture apart into bands.</summary>
  public static (float[][] Planes, EcwColourModel Model, bool HasAlpha) Take(RawImage image) {
    var isGrey = image.Format is PixelFormat.Gray8 or PixelFormat.Gray10 or PixelFormat.Gray16 or PixelFormat.GrayF16 or PixelFormat.GrayF32;
    var rgba = isGrey ? null : image.ToRgba32();
    var hasAlpha = false;
    for (var i = 3; i < rgba?.Length && !hasAlpha; i += 4)
      hasAlpha = rgba[i] < _OPAQUE_FROM;

    var planes = new float[isGrey ? 1 : hasAlpha ? 4 : 3][];
    for (var i = 0; i < planes.Length; ++i)
      planes[i] = new float[image.Width * image.Height];

    if (isGrey) {
      var grey = image.EnsureFormat(PixelFormat.Gray8).PixelData;
      for (var i = 0; i < planes[0].Length; ++i)
        planes[0][i] = grey[i];

      return (planes, EcwColourModel.Greyscale, false);
    }

    for (int i = 0, offset = 0; i < planes[0].Length; ++i, offset += 4) {
      float red = rgba![offset], green = rgba[offset + 1], blue = rgba[offset + 2];
      var y = 0.299f * red + 0.587f * green + 0.114f * blue;
      planes[0][i] = y;
      planes[1][i] = (blue - y) / _BLUE_OF_CB;
      planes[2][i] = (red - y) / _RED_OF_CR;
      if (hasAlpha)
        planes[3][i] = rgba[offset + 3] < _OPAQUE_FROM ? 0 : byte.MaxValue;
    }

    return (planes, EcwColourModel.YCbCr, hasAlpha);
  }
}
