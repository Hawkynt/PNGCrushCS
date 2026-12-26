using System;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>
/// RealVideo 6 motion compensation: a six-tap quarter-sample luma filter and a bilinear eighth-sample
/// chroma filter, converted from FFmpeg's <c>libavcodec/rv60dec.c</c> (LGPL-2.1-or-later).
/// </summary>
/// <remarks>
/// Reads outside the reference repeat its nearest edge sample. FFmpeg does that by copying the block
/// into a padded scratch buffer when a vector reaches past the picture; reading every sample through a
/// clamped coordinate gives the same samples, so the block is always gathered that way here.
/// </remarks>
internal static class Rv60MotionCompensation {

  internal static void Luma(
    byte[] destination, int destinationOffset, int destinationStride,
    byte[] reference, int referenceStride, int planeWidth, int planeHeight,
    int x, int y, int width, int height, int vectorX, int vectorY) {
    var dx = vectorX >> 2;
    var cx = vectorX & 3;
    var dy = vectorY >> 2;
    var cy = vectorY & 3;

    // The source block with the filter's reach: two samples before and three after, each way.
    const int border = 2;
    var sourceWidth = width + 5;
    var sourceHeight = height + 5;
    Span<byte> source = stackalloc byte[sourceWidth * sourceHeight];
    var left = x + dx - border;
    var top = y + dy - border;
    for (var j = 0; j < sourceHeight; ++j) {
      var row = Math.Clamp(top + j, 0, planeHeight - 1) * referenceStride;
      for (var i = 0; i < sourceWidth; ++i)
        source[j * sourceWidth + i] = reference[row + Math.Clamp(left + i, 0, planeWidth - 1)];
    }

    var origin = border * sourceWidth + border;
    if (cx == 0 && cy == 0) {
      for (var j = 0; j < height; ++j)
        source.Slice(origin + j * sourceWidth, width).CopyTo(destination.AsSpan(destinationOffset + j * destinationStride));
    } else if (cy == 0)
      _Filter(destination, destinationOffset, destinationStride, source, origin, sourceWidth, width, height, cx, 1);
    else if (cx == 0)
      _Filter(destination, destinationOffset, destinationStride, source, origin, sourceWidth, width, height, cy, sourceWidth);
    else if (cx != 3 || cy != 3) {
      var temp = new byte[width * (height + 5)];
      _Filter(temp, 0, width, source, origin - 2 * sourceWidth, sourceWidth, width, height + 5, cx, 1);
      Span<byte> tempSpan = temp;
      _Filter(destination, destinationOffset, destinationStride, tempSpan, 2 * width, width, width, height, cy, width);
    } else {
      for (var j = 0; j < height; ++j)
        for (var i = 0; i < width; ++i) {
          var at = origin + j * sourceWidth + i;
          destination[destinationOffset + j * destinationStride + i] =
            (byte)((source[at] + source[at + 1] + source[at + sourceWidth] + source[at + sourceWidth + 1] + 2) >> 2);
        }
    }
  }

  /// <summary>One of the three six-tap phases, along <paramref name="step"/>.</summary>
  private static void _Filter(
    byte[] destination, int destinationOffset, int destinationStride,
    ReadOnlySpan<byte> source, int sourceOffset, int sourceStride, int width, int height, int phase, int step) {
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = sourceOffset + y * sourceStride + x;
        int a = source[at - 2 * step], b = source[at - step], c = source[at], d = source[at + step];
        int e = source[at + 2 * step], f = source[at + 3 * step];
        var value = phase switch {
          1 => (a - 5 * b + 52 * c + 20 * d - 5 * e + f + 32) >> 6,
          2 => (a - 5 * b + 20 * c + 20 * d - 5 * e + f + 16) >> 5,
          _ => (a - 5 * b + 20 * c + 52 * d - 5 * e + f + 32) >> 6,
        };
        destination[destinationOffset + y * destinationStride + x] = (byte)Math.Clamp(value, 0, 255);
      }
  }

  internal static void Chroma(
    byte[] destination, int destinationOffset, int destinationStride,
    byte[] reference, int referenceStride, int planeWidth, int planeHeight,
    int x, int y, int width, int height, int lumaVectorX, int lumaVectorY) {
    var vectorX = lumaVectorX / 2;
    var vectorY = lumaVectorY / 2;
    var dx = vectorX >> 2;
    var cx = vectorX & 3;
    var dy = vectorY >> 2;
    var cy = vectorY & 3;

    var sourceWidth = width + 1;
    var sourceHeight = height + 1;
    Span<byte> source = stackalloc byte[sourceWidth * sourceHeight];
    var left = x + dx;
    var top = y + dy;
    for (var j = 0; j < sourceHeight; ++j) {
      var row = Math.Clamp(top + j, 0, planeHeight - 1) * referenceStride;
      for (var i = 0; i < sourceWidth; ++i)
        source[j * sourceWidth + i] = reference[row + Math.Clamp(left + i, 0, planeWidth - 1)];
    }

    if (cx == 0 && cy == 0) {
      for (var j = 0; j < height; ++j)
        source.Slice(j * sourceWidth, width).CopyTo(destination.AsSpan(destinationOffset + j * destinationStride));
      return;
    }

    if (cx > 0 && cy > 0) {
      // RealPlayer's own decoder treats the (3, 3) phase as (3, 2), and streams are coded against it.
      if (cx == 3 && cy == 3)
        cy = 2;

      var a = (4 - cx) * (4 - cy);
      var b = cx * (4 - cy);
      var c = (4 - cx) * cy;
      var d = cx * cy;
      for (var j = 0; j < height; ++j)
        for (var i = 0; i < width; ++i) {
          var at = j * sourceWidth + i;
          destination[destinationOffset + j * destinationStride + i] = (byte)(
            (a * source[at] + b * source[at + 1] + c * source[at + sourceWidth] + d * source[at + sourceWidth + 1] + 8) >> 4);
        }

      return;
    }

    var weight = (4 - cx) * (4 - cy);
    var other = cx * (4 - cy) + (4 - cx) * cy;
    var step = cy > 0 ? sourceWidth : 1;
    for (var j = 0; j < height; ++j)
      for (var i = 0; i < width; ++i) {
        var at = j * sourceWidth + i;
        destination[destinationOffset + j * destinationStride + i] = (byte)((weight * source[at] + other * source[at + step] + 8) >> 4);
      }
  }
}
