using System;

namespace FileFormat.Codecs.Msud;

/// <summary>
/// The MSU Lossless Video Codec's predictors: the key frame's spatial one and the predicted
/// frame's half-sample reference planes. See <c>Codecs/Msud.md</c>.
/// </summary>
internal static class MsudPrediction {

  /// <summary>Samples each phase plane is extended by on every side.</summary>
  internal const int Margin = 48;

  /// <summary>Rebuilds a key-frame plane from its residuals, in place.</summary>
  internal static void Reconstruct(Span<byte> plane, int width, int height) {
    for (var x = 1; x < width; ++x)
      plane[x] = unchecked((byte)(plane[x] + plane[x - 1]));

    for (var y = 1; y < height; ++y) {
      var row = y * width;
      plane[row] = unchecked((byte)(plane[row] + plane[row - width]));
      for (var x = 1; x < width; ++x) {
        var at = row + x;
        plane[at] = unchecked((byte)(plane[at] + Median(plane[at - 1], plane[at - width], plane[at - width - 1])));
      }
    }
  }

  /// <summary>The key-frame residuals of <paramref name="plane"/>.</summary>
  internal static void Residuals(ReadOnlySpan<byte> plane, Span<byte> residuals, int width, int height) {
    residuals[0] = plane[0];
    for (var x = 1; x < width; ++x)
      residuals[x] = unchecked((byte)(plane[x] - plane[x - 1]));

    for (var y = 1; y < height; ++y) {
      var row = y * width;
      residuals[row] = unchecked((byte)(plane[row] - plane[row - width]));
      for (var x = 1; x < width; ++x) {
        var at = row + x;
        residuals[at] = unchecked((byte)(plane[at] - Median(plane[at - 1], plane[at - width], plane[at - width - 1])));
      }
    }
  }

  /// <summary>LOCO-I's median of left, above and their gradient, in byte arithmetic.</summary>
  internal static byte Median(byte left, byte above, byte aboveLeft) {
    var gradient = unchecked((byte)(left + above - aboveLeft));
    if (left < above)
      return gradient <= above ? (left < gradient ? gradient : left) : above;
    return gradient <= left ? (above < gradient ? gradient : above) : left;
  }

  /// <summary>
  /// The four phase planes of a reference plane — whole, horizontal half, vertical half, centre —
  /// each extended by <see cref="Margin"/> samples of replicated edge.
  /// </summary>
  internal static byte[][] Phases(ReadOnlySpan<byte> plane, int width, int height) {
    var horizontal = plane.ToArray();
    var vertical = plane.ToArray();
    var centre = plane.ToArray();
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = y * width + x;
      var right = x < width - 1;
      var down = y < height - 1;
      if (right)
        horizontal[at] = (byte)((plane[at] + plane[at + 1]) >> 1);
      if (down)
        vertical[at] = (byte)((plane[at] + plane[at + width]) >> 1);
      if (right && down)
        centre[at] = (byte)((plane[at] + plane[at + 1] + plane[at + width] + plane[at + width + 1]) >> 2);
      else if (right)
        centre[at] = horizontal[at];
      else if (down)
        centre[at] = vertical[at];
    }

    return [_Extend(plane, width, height), _Extend(horizontal, width, height), _Extend(vertical, width, height), _Extend(centre, width, height)];
  }

  private static byte[] _Extend(ReadOnlySpan<byte> plane, int width, int height) {
    var stride = width + 2 * Margin;
    var extended = new byte[stride * (height + 2 * Margin)];
    for (var y = -Margin; y < height + Margin; ++y) {
      var source = plane.Slice(Math.Clamp(y, 0, height - 1) * width, width);
      var row = extended.AsSpan((y + Margin) * stride, stride);
      row[..Margin].Fill(source[0]);
      source.CopyTo(row[Margin..]);
      row[(Margin + width)..].Fill(source[width - 1]);
    }
    return extended;
  }
}
