using System;

namespace FileFormat.Avif.Codec;

/// <summary>The horizontal upscaling of AV1 7.16 behind CDEF.</summary>
internal static class Av1SuperResolution {

  private const int _SCALE_BITS = 14;
  private const int _SCALE_MASK = (1 << _SCALE_BITS) - 1;
  private const int _EXTRA_BITS = 8;
  private const int _TAPS = 8;
  private const int _FILTER_BITS = 7;

  /// <summary>Returns the frame widened to <paramref name="upscaledWidth"/> luma samples.</summary>
  public static Av1DecodedFrame Apply(Av1DecodedFrame source, Av1SequenceHeader seq, int upscaledWidth) {
    var result = new Av1DecodedFrame(seq, upscaledWidth, source.Height);
    var maxSample = (1 << source.BitDepth) - 1;
    var filter = Av1InterTables.UpscaleFilter;
    for (var plane = 0; plane < source.NumPlanes; ++plane) {
      var from = source.Widths[plane];
      var to = result.Widths[plane];
      var step = ((from << _SCALE_BITS) + to / 2) / to;
      var error = to * step - (from << _SCALE_BITS);
      var start = ((-((to - from) << (_SCALE_BITS - 1)) + to / 2) / to + (1 << (_EXTRA_BITS - 1)) - error / 2) & _SCALE_MASK;

      // Samples of the last blocks beyond the visible width take part.
      var lastX = ((source.MiCols * 4) >> source.SubX[plane]) - 1;
      for (var y = 0; y < source.Heights[plane]; ++y) {
        var input = source.Planes[plane].AsSpan(y * source.Strides[plane], lastX + 1);
        var output = result.Planes[plane].AsSpan(y * result.Strides[plane], to);
        for (var x = 0; x < output.Length; ++x) {
          var position = -(1 << _SCALE_BITS) + start + x * step;
          var first = (position >> _SCALE_BITS) - (_TAPS / 2 - 1);
          var row = ((position & _SCALE_MASK) >> _EXTRA_BITS) * _TAPS;
          var sum = 0;
          for (var k = 0; k < _TAPS; ++k)
            sum += input[Math.Clamp(first + k, 0, lastX)] * filter[row + k];
          output[x] = (short)Math.Clamp((sum + (1 << (_FILTER_BITS - 1))) >> _FILTER_BITS, 0, maxSample);
        }
      }
    }

    return result;
  }
}
