using System;

namespace FileFormat.Codecs.Aslc;

/// <summary>The median predictor (with the +128 residual bias of the codec's SSE path) and its inverse.</summary>
internal static class AslcPlanes {

  private static byte _Predict(byte left, byte top, byte topLeft) {
    var high = Math.Max(left, top);
    var low = Math.Min(left, top);
    if (topLeft >= high)
      return low;
    if (topLeft <= low)
      return high;
    return (byte)(left + top - topLeft);
  }

  /// <summary>Rebuilds a plane (row-major, <paramref name="width"/> wide) from its residuals.</summary>
  internal static void Reconstruct(ReadOnlySpan<byte> residuals, Span<byte> plane, int width, int height) {
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var left = x > 0 ? plane[y * width + x - 1] : (byte)0;
        var top = y > 0 ? plane[(y - 1) * width + x] : (byte)0;
        var topLeft = x > 0 && y > 0 ? plane[(y - 1) * width + x - 1] : (byte)0;
        plane[y * width + x] = (byte)(_Predict(left, top, topLeft) - residuals[y * width + x] + 128);
      }
  }

  /// <summary>Residuals of a plane, the inverse of <see cref="Reconstruct"/>.</summary>
  internal static void Residuals(ReadOnlySpan<byte> plane, Span<byte> residuals, int width, int height) {
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var left = x > 0 ? plane[y * width + x - 1] : (byte)0;
        var top = y > 0 ? plane[(y - 1) * width + x] : (byte)0;
        var topLeft = x > 0 && y > 0 ? plane[(y - 1) * width + x - 1] : (byte)0;
        residuals[y * width + x] = (byte)(_Predict(left, top, topLeft) - plane[y * width + x] + 128);
      }
  }
}
