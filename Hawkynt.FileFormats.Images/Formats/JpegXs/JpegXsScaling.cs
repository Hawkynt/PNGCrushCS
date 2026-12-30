using System;
using System.Threading.Tasks;

namespace FileFormat.JpegXs;

/// <summary>Between coefficients and samples: DC level, scaling and the output curve (Annex G).</summary>
internal static class JpegXsScaling {

  private const int _Chunk = 1 << 16;

  public static ushort[] ToSamples(int[] plane, int depth, JpegXsHeader header) {
    var result = new ushort[plane.Length];
    _Chunks(plane.Length, (start, end) => {
      var source = plane.AsSpan(start, end - start);
      var target = result.AsSpan(start, end - start);
      switch (header.Curve.Kind) {
        case 1:
          _Quadratic(source, target, header.WaveletBits, depth, header.Curve);
          break;
        case 2:
          _Extended(source, target, header.WaveletBits, depth, header.Curve);
          break;
        default:
          _Linear(source, target, header.WaveletBits, depth);
          break;
      }
    });
    return result;
  }

  /// <summary>The forward way of the linear curve, the only one the writer uses.</summary>
  public static int[] ToCoefficients(ushort[] samples, int depth, int waveletBits) {
    var result = new int[samples.Length];
    var shift = waveletBits - depth;
    var middle = 1 << (waveletBits - 1);
    _Chunks(samples.Length, (start, end) => {
      for (var i = start; i < end; ++i)
        result[i] = (samples[i] << shift) - middle;
    });
    return result;
  }

  private static void _Chunks(int length, Action<int, int> action)
    => Parallel.For(0, (length + _Chunk - 1) / _Chunk, i => action(i * _Chunk, Math.Min(length, (i + 1) * _Chunk)));

  private static void _Linear(ReadOnlySpan<int> source, Span<ushort> target, int bits, int depth) {
    var shift = bits - depth;
    var offset = (1 << (bits - 1)) + (1 << shift >> 1);
    var highest = (1 << depth) - 1;
    for (var i = 0; i < target.Length; ++i)
      target[i] = (ushort)Math.Clamp(source[i] + offset >> shift, 0, highest);
  }

  private static void _Quadratic(ReadOnlySpan<int> source, Span<ushort> target, int bits, int depth, JpegXsCurve curve) {
    var shift = 2 * bits - depth;
    var round = 1L << shift >> 1;
    var highest = (1L << depth) - 1;
    for (var i = 0; i < target.Length; ++i) {
      long value = Math.Clamp(source[i] + (1 << (bits - 1)), 0, (1 << bits) - 1);
      target[i] = (ushort)Math.Clamp((value * value + round >> shift) + curve.Offset, 0, highest);
    }
  }

  /// <summary>Two squares joined by a line.</summary>
  private static void _Extended(ReadOnlySpan<int> source, Span<ushort> target, int bits, int depth, JpegXsCurve curve) {
    long low = curve.Threshold1, high = curve.Threshold2;
    var slope = bits - curve.Exponent;
    var half = 1L << (slope - 1);
    var square = low * low;
    var lowBase = square + (low << slope) + half * half;
    var highBase = square + (high << slope) - half * half;
    var shift = 2 * bits - depth;
    var round = 1L << shift >> 1;
    var highest = (1L << depth) - 1;
    var limit = (1L << bits) - 1;
    for (var i = 0; i < target.Length; ++i) {
      var value = source[i] + (1L << (bits - 1));
      if (value < low) {
        value = Math.Clamp(low + half - value, 0, limit);
        value = lowBase - value * value;
      } else if (value < high)
        value = (value << slope) + square;
      else {
        value = Math.Clamp(value - high + half, 0, limit);
        value = highBase + value * value;
      }

      target[i] = (ushort)Math.Clamp(value + round >> shift, 0, highest);
    }
  }
}
