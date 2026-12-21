using System;
using System.IO;

namespace FileFormat.Codecs.Vssw;

/// <summary>Dequantisation and the inverse wavelet filters of one VSSW plane (SPEC.md §6 and §7).</summary>
internal static class VsswWavelet {

  internal const byte Filter26 = 0x1A;
  internal const byte Filter97Lifting = 0x61;
  internal const byte Filter97Integer = 0x62;
  internal const byte Filter97IntegerAlternate = 0x63;
  internal const byte Filter53Lifting = 0x35;
  internal const byte Filter53Integer = 0x36;

  internal static bool IsKnown(byte filter) => filter is Filter26 or Filter97Lifting or Filter97Integer
    or Filter97IntegerAlternate or Filter53Lifting or Filter53Integer;

  /// <summary>The extra fractional bits a filter's samples carry until reconstruction.</summary>
  internal static int FractionBits(byte filter) => filter == Filter26 ? 0 : 2;

  /// <summary>Single-precision 0.1 widened to double, as the vendor's arithmetic sees it.</summary>
  private const double _TENTH = 0.100000001490116119384765625;

  /// <summary>Single-precision square root of two widened to double.</summary>
  private const double _ROOT_TWO = 1.41421353816986083984375;

  /// <summary>The quantiser step of quality index <paramref name="quality"/> (§6.1).</summary>
  internal static int Step(int quality, int type, byte filter) {
    double gain = quality switch {
      < 1 => 5000.0,
      < 50 => 5000.0 / quality,
      <= 100 => (100 - quality) * 2.0,
      _ => 0.0,
    };
    var scale = type == 1 ? _ROOT_TWO : 1.0;
    return (int)Math.Truncate((gain * _TENTH + 2.0) * scale * (1 << FractionBits(filter)) + 0.5);
  }

  /// <summary>Scales every quantised coefficient back to the transform's range (§6.2).</summary>
  internal static void Dequantise(short[] plane, int count, int type, int step) {
    var bits = 1;
    while (bits < 31 && step >> bits != 0)
      ++bits;
    for (var i = 0; i < count; ++i) {
      int v = plane[i];
      plane[i] = type switch {
        0 => (short)(v == 0 ? 0 : (v - (v < 0 ? 1 : 0)) * step + (step >> 1)),
        1 or 2 => (short)(v * step),
        3 => (short)(v << bits),
        _ => throw new InvalidDataException($"VSSW dequantiser type {type} is not defined."),
      };
    }
  }

  /// <summary>Runs the inverse transform of <paramref name="levels"/> levels over the plane in place.</summary>
  internal static void Inverse(short[] plane, int width, int height, int levels, byte filter) {
    var line = new int[Math.Max(width, height) + 8];
    var output = new int[Math.Max(width, height)];
    for (var level = levels - 1; level >= 0; --level) {
      var w = width >> level;
      var h = height >> level;
      if (filter == Filter26) {
        for (var y = 0; y < h; ++y)
          _Line(plane, y * width, 1, w, filter, false, line, output);
        for (var x = 0; x < w; ++x)
          _Line(plane, x, width, h, filter, true, line, output);
        continue;
      }

      var (lowScale, highScale) = filter switch {
        Filter97Lifting => (775, 1353),
        Filter53Lifting => (512, 2048),
        Filter53Integer => (2048, 512),
        _ => (1024, 1024),
      };
      if (lowScale != 1024)
        _ScaleQuadrant(plane, width, 0, 0, w / 2, h / 2, lowScale);
      if (highScale != 1024)
        _ScaleQuadrant(plane, width, w / 2, h / 2, w / 2, h / 2, highScale);
      for (var x = 0; x < w; ++x)
        _Line(plane, x, width, h, filter, false, line, output);
      for (var y = 0; y < h; ++y)
        _Line(plane, y * width, 1, w, filter, false, line, output);
    }
  }

  private static void _ScaleQuadrant(short[] plane, int stride, int x0, int y0, int w, int h, int scale) {
    for (var y = y0; y < y0 + h; ++y)
      for (var x = x0; x < x0 + w; ++x)
        plane[y * stride + x] = (short)((plane[y * stride + x] * scale + 512) >> 10);
  }

  /// <summary>One 1-D inverse over a strided line whose low half precedes its high half.</summary>
  private static void _Line(short[] plane, int start, int stride, int n, byte filter, bool columns26, int[] work, int[] output) {
    if (n < 2)
      return;
    var m = n / 2;
    switch (filter) {
      case Filter26:
        _Inverse26(plane, start, stride, m, columns26, work, output);
        break;
      case Filter97Integer or Filter97IntegerAlternate:
        _Inverse97Integer(plane, start, stride, m, work, output);
        break;
      case Filter53Integer:
        _Inverse53Integer(plane, start, stride, m, work, output);
        break;
      case Filter97Lifting:
        _Lifting(plane, start, stride, n, work, true);
        return;
      case Filter53Lifting:
        _Lifting(plane, start, stride, n, work, false);
        return;
    }

    for (var i = 0; i < n; ++i)
      plane[start + i * stride] = (short)output[i];
  }

  // Padded copies: A at work[2 .. m+3], B at work[m+6 ..], two guard cells either side.
  private const int _PAD = 2;

  private static void _Split(short[] plane, int start, int stride, int m, int[] work, out int a, out int b) {
    a = _PAD;
    b = m + 2 * _PAD + _PAD;
    for (var i = 0; i < m; ++i) {
      work[a + i] = plane[start + i * stride];
      work[b + i] = plane[start + (m + i) * stride];
    }
  }

  private static void _Inverse26(short[] plane, int start, int stride, int m, bool columns, int[] work, int[] output) {
    _Split(plane, start, stride, m, work, out var a, out var b);
    // With a single low sample the vendor reads an unset cell for A[-1]; the replicated A[0] is used.
    work[a - 1] = m > 1 ? work[a + 1] : work[a];
    work[a + m] = work[a + m - 1];
    for (var i = 0; i < m; ++i) {
      var low = work[a + i];
      var d = ((work[a + i - 1] - work[a + i + 1] + 4) >> 3) + work[b + i];
      if (columns) {
        output[2 * i] = (low + d + 1) >> 1;
        output[2 * i + 1] = (low - d + 1) >> 1;
      } else {
        output[2 * i] = low + d;
        output[2 * i + 1] = low - d;
      }
    }
  }

  private static void _Inverse97Integer(short[] plane, int start, int stride, int m, int[] work, int[] output) {
    if (m < 3)
      throw new NotSupportedException("The VSSW 9/7 integer filter needs at least six samples on a line.");
    _Split(plane, start, stride, m, work, out var a, out var b);
    work[a - 1] = work[a + 1];
    work[a + m] = work[a + m - 1];
    work[a - 2] = work[a + 2];
    work[a + m + 1] = work[a + m - 2];
    work[b - 1] = work[b];
    work[b + m] = work[b + m - 2];
    work[b - 2] = work[b + 1];
    work[b + m + 1] = work[b + m - 3];
    for (var i = 0; i < m; ++i) {
      int A(int k) => work[a + i + k];
      int B(int k) => work[b + i + k];
      output[2 * i] = (16 * A(0) - 5 * (A(-1) + A(1) - 17 * A(0)) - 3 * (B(1) + B(-2) - 16 * (B(0) + B(-1))) + 64) >> 7;
      var s = 12 * (A(0) + A(1)) + 3 * B(-1) - 24 * B(0) + 3 * B(1) - B(-2) + 2 * B(0) - B(2);
      output[2 * i + 1] = (-13 * (A(0) + A(1)) + 2 * (5 * s - 8 * (A(-1) + A(2))) + 128) >> 8;
    }
  }

  private static void _Inverse53Integer(short[] plane, int start, int stride, int m, int[] work, int[] output) {
    if (m < 2)
      throw new NotSupportedException("The VSSW 5/3 integer filter needs at least four samples on a line.");
    _Split(plane, start, stride, m, work, out var a, out var b);
    work[a - 1] = work[a + 1];
    work[a + m] = work[a + m - 1];
    work[b - 1] = work[b];
    work[b + m] = work[b + m - 2];
    for (var i = 0; i < m; ++i) {
      var low = work[a + i];
      var high = work[b + i];
      output[2 * i] = (low + high + work[b + i - 1]) >> 1;
      output[2 * i + 1] = ((low + work[a + i + 1] + work[b + i - 1] + work[b + i + 1] - 2 * high) >> 2) - high;
    }
  }

  /// <summary>The 16-bit lifting forms of filters 0x61 (9/7) and 0x35 (5/3), sequential and in place.</summary>
  private static void _Lifting(short[] plane, int start, int stride, int n, int[] work, bool nineSeven) {
    var m = n / 2;
    var s = work.AsSpan(0, n);
    for (var i = 0; i < m; ++i) {
      s[2 * i] = plane[start + i * stride];
      s[2 * i + 1] = plane[start + (m + i) * stride];
    }

    static int T(int v) => (short)v;
    if (nineSeven) {
      s[0] = T(s[0] - ((113 * s[1]) >> 7));
      for (var k = 2; k <= n - 2; k += 2)
        s[k] = T(s[k] - ((113 * (s[k - 1] + s[k + 1])) >> 8));
      for (var k = 1; k <= n - 3; k += 2)
        s[k] = T(s[k] - ((113 * (s[k - 1] + s[k + 1])) >> 7));
      s[n - 1] = T(s[n - 1] - ((113 * s[n - 2]) >> 6));
      s[0] = T(s[0] + ((27 * s[1]) >> 8));
      for (var k = 2; k <= n - 2; k += 2)
        s[k] = T(s[k] + ((27 * (s[k - 1] + s[k + 1])) >> 9));
      for (var k = 1; k <= n - 3; k += 2)
        s[k] = T(s[k] + ((203 * (s[k - 1] + s[k + 1])) >> 7));
      s[n - 1] = T(s[n - 1] + ((203 * s[n - 2]) >> 6));
    } else {
      for (var k = 2; k <= n - 2; k += 2)
        s[k] = T(s[k] - ((s[k - 1] + s[k + 1]) >> 2));
      for (var k = 1; k <= n - 3; k += 2)
        s[k] = T(s[k] + ((s[k - 1] + s[k + 1]) >> 1));
      s[n - 1] = T(s[n - 1] + s[n - 2]);
    }

    for (var k = 0; k < n; ++k)
      plane[start + k * stride] = (short)s[k];
  }

  /// <summary>
  /// The analysis matching filter 0x1A's synthesis, in floating point for a lossy writer: per level from
  /// the finest, columns (sum and difference) then rows (mean and half difference), with the high band
  /// predicted from the neighbouring low samples exactly as the synthesis adds it back.
  /// </summary>
  internal static void Forward26(double[] plane, int width, int height, int levels) {
    var low = new double[Math.Max(width, height)];
    var high = new double[Math.Max(width, height)];
    for (var level = 0; level < levels; ++level) {
      var w = width >> level;
      var h = height >> level;
      for (var x = 0; x < w; ++x)
        _Forward26Line(plane, x, width, h, true, low, high);
      for (var y = 0; y < h; ++y)
        _Forward26Line(plane, y * width, 1, w, false, low, high);
    }
  }

  private static void _Forward26Line(double[] plane, int start, int stride, int n, bool columns, double[] low, double[] high) {
    var m = n / 2;
    for (var i = 0; i < m; ++i) {
      var even = plane[start + 2 * i * stride];
      var odd = plane[start + (2 * i + 1) * stride];
      var scale = columns ? 1.0 : 0.5;
      low[i] = (even + odd) * scale;
      high[i] = (even - odd) * scale;
    }

    for (var i = 0; i < m; ++i) {
      var previous = low[i > 0 ? i - 1 : Math.Min(1, m - 1)];
      var next = low[Math.Min(i + 1, m - 1)];
      plane[start + i * stride] = low[i];
      plane[start + (m + i) * stride] = high[i] - (previous - next) / 8.0;
    }
  }
}
