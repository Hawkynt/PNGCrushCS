namespace FileFormat.Codecs.RealVideo;

/// <summary>Half-sample block prediction as FFmpeg's <c>hpeldsp</c> forms it for H.263-family codecs.</summary>
/// <remarks>
/// Converted from FFmpeg <c>hpeldsp</c>'s <c>put</c>, <c>put_no_rnd</c> and <c>avg</c> pixel operations
/// and <c>videodsp</c>'s <c>emulated_edge_mc</c>, LGPL-2.1-or-later. A reference read outside the
/// macroblock-aligned plane repeats its edge sample, which is what the emulated edge does: the
/// clamping is per sample, so a block far outside the plane reads the edge row or column throughout.
/// </remarks>
internal static class Rv20MotionCompensation {

  /// <summary>Predicts a <paramref name="size"/>-square block into <paramref name="destination"/>.</summary>
  /// <param name="destination">Where the prediction goes.</param>
  /// <param name="destinationStride">Width of <paramref name="destination"/>.</param>
  /// <param name="destinationX">Left edge of the block in the plane being reconstructed.</param>
  /// <param name="destinationY">Top edge of the block.</param>
  /// <param name="reference">The reference plane.</param>
  /// <param name="stride">Width of the reference plane.</param>
  /// <param name="height">Height of the reference plane.</param>
  /// <param name="sourceX">Left edge of the whole-sample source position.</param>
  /// <param name="sourceY">Top edge of the whole-sample source position.</param>
  /// <param name="halfX">Whether the source is half a sample to the right.</param>
  /// <param name="halfY">Whether the source is half a sample down.</param>
  /// <param name="size">16 or 8.</param>
  /// <param name="rounding">Rounding interpolation (<c>put</c>) or truncating (<c>put_no_rnd</c>).</param>
  /// <param name="average">Average with the prediction already there (<c>avg</c>, always rounding).</param>
  internal static void Predict(
    System.Span<byte> destination, int destinationStride, int destinationX, int destinationY,
    byte[] reference, int stride, int height,
    int sourceX, int sourceY, int halfX, int halfY, int size, bool rounding, bool average = false) {
    var bias1 = rounding ? 1 : 0;
    var bias2 = rounding ? 2 : 1;
    var maxX = stride - 1;
    var maxY = height - 1;
    for (var y = 0; y < size; ++y) {
      var row0 = Clamp(sourceY + y, maxY) * stride;
      var row1 = Clamp(sourceY + y + halfY, maxY) * stride;
      var target = (destinationY + y) * destinationStride + destinationX;
      for (var x = 0; x < size; ++x) {
        var x0 = Clamp(sourceX + x, maxX);
        var x1 = Clamp(sourceX + x + halfX, maxX);
        int value;
        if (halfX == 0 && halfY == 0)
          value = reference[row0 + x0];
        else if (halfY == 0)
          value = (reference[row0 + x0] + reference[row0 + x1] + bias1) >> 1;
        else if (halfX == 0)
          value = (reference[row0 + x0] + reference[row1 + x0] + bias1) >> 1;
        else
          value = (reference[row0 + x0] + reference[row0 + x1] + reference[row1 + x0] + reference[row1 + x1] + bias2) >> 2;

        destination[target + x] = average
          ? (byte)((destination[target + x] + value + 1) >> 1)
          : (byte)value;
      }
    }
  }

  private static int Clamp(int value, int max) => value < 0 ? 0 : value > max ? max : value;
}
