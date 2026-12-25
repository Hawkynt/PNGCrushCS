using System;

namespace FileFormat.Codecs.Snow;

/// <summary>
/// Snow's two integer lifting wavelets, the 9/7 (type 0) and the 5/3 (type 1), in both directions.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/snow_dwt.c</c> and <c>snow_dwt.h</c>, copyright (C) 2004-2010
/// Michael Niedermayer and others, LGPL-2.1-or-later.
/// <para/>
/// The inverse works on 16-bit samples exactly as FFmpeg's does: every lifting step is computed in
/// 32 bits and stored back truncated to 16, which is part of what the decoded picture is. The forward
/// transform, used only by the encoder, is FFmpeg's 32-bit one; for the 5/3 wavelet the two are exact
/// inverses, which is what makes lossless Snow lossless.
/// <para/>
/// Coefficients sit in place in the Mallat layout: at level <c>L</c> (0 finest) the transform covers
/// <c>width &gt;&gt; L</c> by <c>height &gt;&gt; L</c> samples spaced <c>stride &lt;&lt; L</c> apart
/// vertically, low-pass first in each row and in each pair of rows. Edges mirror. Both directions
/// walk rows two at a time with the same staggered schedule FFmpeg uses, so that the order in which
/// a level reads the rows a coarser level has written is FFmpeg's.
/// </remarks>
internal static class SnowWavelet {

  internal const int Dwt97 = 0;
  internal const int Dwt53 = 1;

  /// <summary>Reflects a row index into <c>[0, last]</c> as <c>avpriv_mirror</c> does.</summary>
  private static int _Mirror(int x, int last) {
    if (last == 0)
      return 0;

    while ((uint)x > (uint)last) {
      x = -x;
      if (x < 0)
        x += 2 * last;
    }

    return x;
  }

  // ---------------------------------------------------------------------------------------------
  // Inverse
  // ---------------------------------------------------------------------------------------------

  private struct ComposeState {
    internal int B0, B1, B2, B3, Y;
  }

  /// <summary>Reconstructs samples from coefficients in place.</summary>
  internal static void Inverse(short[] buffer, int width, int height, int stride, int type, int decompositionCount) {
    var temp = new short[width + 2];
    var states = new ComposeState[decompositionCount];

    for (var level = decompositionCount - 1; level >= 0; --level) {
      var h = height >> level;
      var s = stride << level;
      ref var cs = ref states[level];
      if (type == Dwt97) {
        cs.B0 = _Mirror(-3 - 1, h - 1) * s;
        cs.B1 = _Mirror(-3, h - 1) * s;
        cs.B2 = _Mirror(-3 + 1, h - 1) * s;
        cs.B3 = _Mirror(-3 + 2, h - 1) * s;
        cs.Y = -3;
      } else {
        cs.B0 = _Mirror(-1 - 1, h - 1) * s;
        cs.B1 = _Mirror(-1, h - 1) * s;
        cs.Y = -1;
      }
    }

    var support = type == Dwt53 ? 3 : 5;
    for (var y = 0; y < height; y += 4)
      for (var level = decompositionCount - 1; level >= 0; --level) {
        var w = width >> level;
        var h = height >> level;
        var s = stride << level;
        ref var cs = ref states[level];
        while (cs.Y <= Math.Min((y >> level) + support, h)) {
          if (type == Dwt97)
            _Compose97Rows(ref cs, buffer, temp, w, h, s);
          else
            _Compose53Rows(ref cs, buffer, temp, w, h, s);
        }
      }
  }

  private static void _Compose53Rows(ref ComposeState cs, short[] b, short[] temp, int width, int height, int stride) {
    var y = cs.Y;
    var b0 = cs.B0;
    var b1 = cs.B1;
    var b2 = _Mirror(y + 1, height - 1) * stride;
    var b3 = _Mirror(y + 2, height - 1) * stride;

    if ((uint)(y + 1) < (uint)height)
      for (var i = 0; i < width; ++i)
        b[b2 + i] = (short)(b[b2 + i] - ((b[b1 + i] + b[b3 + i] + 2) >> 2));

    if ((uint)y < (uint)height)
      for (var i = 0; i < width; ++i)
        b[b1 + i] = (short)(b[b1 + i] + ((b[b0 + i] + b[b2 + i]) >> 1));

    if ((uint)(y - 1) < (uint)height)
      _HorizontalCompose53(b, b0, temp, width);
    if ((uint)y < (uint)height)
      _HorizontalCompose53(b, b1, temp, width);

    cs.B0 = b2;
    cs.B1 = b3;
    cs.Y += 2;
  }

  private static void _HorizontalCompose53(short[] buffer, int at, short[] temp, int width) {
    var b = buffer.AsSpan(at, width);
    var half = width >> 1;
    var w2 = (width + 1) >> 1;
    int x;

    for (x = 0; x < half; ++x) {
      temp[2 * x] = b[x];
      temp[2 * x + 1] = b[x + w2];
    }

    if ((width & 1) != 0)
      temp[2 * x] = b[x];

    b[0] = (short)(temp[0] - ((temp[1] + 1) >> 1));
    for (x = 2; x < width - 1; x += 2) {
      b[x] = (short)(temp[x] - ((temp[x - 1] + temp[x + 1] + 2) >> 2));
      b[x - 1] = (short)(temp[x - 1] + ((b[x - 2] + b[x] + 1) >> 1));
    }

    if ((width & 1) != 0) {
      b[x] = (short)(temp[x] - ((temp[x - 1] + 1) >> 1));
      b[x - 1] = (short)(temp[x - 1] + ((b[x - 2] + b[x] + 1) >> 1));
    } else
      b[x - 1] = (short)(temp[x - 1] + b[x - 2]);
  }

  private static void _Compose97Rows(ref ComposeState cs, short[] b, short[] temp, int width, int height, int stride) {
    var y = cs.Y;
    var b0 = cs.B0;
    var b1 = cs.B1;
    var b2 = cs.B2;
    var b3 = cs.B3;
    var b4 = _Mirror(y + 3, height - 1) * stride;
    var b5 = _Mirror(y + 4, height - 1) * stride;

    if ((uint)(y + 3) < (uint)height)
      for (var i = 0; i < width; ++i)
        b[b4 + i] = (short)(b[b4 + i] - ((3 * (b[b3 + i] + b[b5 + i]) + 4) >> 3));

    if ((uint)(y + 2) < (uint)height)
      for (var i = 0; i < width; ++i)
        b[b3 + i] = (short)(b[b3 + i] - (b[b2 + i] + b[b4 + i]));

    if ((uint)(y + 1) < (uint)height)
      for (var i = 0; i < width; ++i)
        b[b2 + i] = (short)(b[b2 + i] + ((b[b1 + i] + b[b3 + i] + 4 * b[b2 + i] + 8) >> 4));

    if ((uint)y < (uint)height)
      for (var i = 0; i < width; ++i)
        b[b1 + i] = (short)(b[b1 + i] + ((3 * (b[b0 + i] + b[b2 + i])) >> 1));

    if ((uint)(y - 1) < (uint)height)
      _HorizontalCompose97(b, b0, temp, width);
    if ((uint)y < (uint)height)
      _HorizontalCompose97(b, b1, temp, width);

    cs.B0 = b2;
    cs.B1 = b3;
    cs.B2 = b4;
    cs.B3 = b5;
    cs.Y += 2;
  }

  private static void _HorizontalCompose97(short[] buffer, int at, short[] temp, int width) {
    var b = buffer.AsSpan(at, width);
    var w2 = (width + 1) >> 1;
    int x;

    temp[0] = (short)(b[0] - ((3 * b[w2] + 2) >> 2));
    for (x = 1; x < (width >> 1); ++x) {
      temp[2 * x] = (short)(b[x] - ((3 * (b[x + w2 - 1] + b[x + w2]) + 4) >> 3));
      temp[2 * x - 1] = (short)(b[x + w2 - 1] - temp[2 * x - 2] - temp[2 * x]);
    }

    if ((width & 1) != 0) {
      temp[2 * x] = (short)(b[x] - ((3 * b[x + w2 - 1] + 2) >> 2));
      temp[2 * x - 1] = (short)(b[x + w2 - 1] - temp[2 * x - 2] - temp[2 * x]);
    } else
      temp[2 * x - 1] = (short)(b[x + w2 - 1] - 2 * temp[2 * x - 2]);

    b[0] = (short)(temp[0] + ((2 * temp[0] + temp[1] + 4) >> 3));
    for (x = 2; x < width - 1; x += 2) {
      b[x] = (short)(temp[x] + ((4 * temp[x] + temp[x - 1] + temp[x + 1] + 8) >> 4));
      b[x - 1] = (short)(temp[x - 1] + ((3 * (b[x - 2] + b[x])) >> 1));
    }

    if ((width & 1) != 0) {
      b[x] = (short)(temp[x] + ((2 * temp[x] + temp[x - 1] + 4) >> 3));
      b[x - 1] = (short)(temp[x - 1] + ((3 * (b[x - 2] + b[x])) >> 1));
    } else
      b[x - 1] = (short)(temp[x - 1] + 3 * b[x - 2]);
  }

  // ---------------------------------------------------------------------------------------------
  // Forward
  // ---------------------------------------------------------------------------------------------

  /// <summary>Transforms 32-bit samples into coefficients in place.</summary>
  internal static void Forward(int[] buffer, int width, int height, int stride, int type, int decompositionCount) {
    var temp = new int[width + 2];
    for (var level = 0; level < decompositionCount; ++level)
      if (type == Dwt97)
        _Decompose97(buffer, temp, width >> level, height >> level, stride << level);
      else
        _Decompose53(buffer, temp, width >> level, height >> level, stride << level);
  }

  /// <summary>One lifting step along a row, with the edges mirrored (FFmpeg's <c>lift</c>).</summary>
  private static void _Lift(
    int[] dstArray, int dst, int[] srcArray, int src, int[] refArray, int reference,
    int dstStep, int srcStep, int refStep, int width, int mul, int add, int shift, bool highpass, bool inverse) {
    var mirrorLeft = !highpass;
    var mirrorRight = ((width & 1) != 0) ^ highpass;
    var w = (width >> 1) - 1 + (highpass ? width & 1 : 0);

    if (mirrorLeft) {
      var delta = (mul * 2 * refArray[reference] + add) >> shift;
      dstArray[dst] = inverse ? srcArray[src] - delta : srcArray[src] + delta;
      dst += dstStep;
      src += srcStep;
    }

    for (var i = 0; i < w; ++i) {
      var delta = (mul * (refArray[reference + i * refStep] + refArray[reference + (i + 1) * refStep]) + add) >> shift;
      dstArray[dst + i * dstStep] = inverse ? srcArray[src + i * srcStep] - delta : srcArray[src + i * srcStep] + delta;
    }

    if (mirrorRight) {
      var delta = (mul * 2 * refArray[reference + w * refStep] + add) >> shift;
      dstArray[dst + w * dstStep] = inverse ? srcArray[src + w * srcStep] - delta : srcArray[src + w * srcStep] + delta;
    }
  }

  /// <summary>The 9/7 wavelet's scaled update step (FFmpeg's <c>liftS</c>, forward direction only).</summary>
  private static void _LiftScaled(
    int[] dstArray, int dst, int[] srcArray, int src, int[] refArray, int reference,
    int dstStep, int srcStep, int refStep, int width, int mul, int add, bool highpass) {
    var mirrorLeft = !highpass;
    var mirrorRight = ((width & 1) != 0) ^ highpass;
    var w = (width >> 1) - 1 + (highpass ? width & 1 : 0);

    static int Scaled(int source, int lifted, int add)
      => -((-16 * source + lifted + add / 4 + 1 + (5 << 25)) / (5 * 4) - (1 << 23));

    if (mirrorLeft) {
      dstArray[dst] = Scaled(srcArray[src], mul * 2 * refArray[reference] + add, add);
      dst += dstStep;
      src += srcStep;
    }

    for (var i = 0; i < w; ++i)
      dstArray[dst + i * dstStep] = Scaled(srcArray[src + i * srcStep],
        mul * (refArray[reference + i * refStep] + refArray[reference + (i + 1) * refStep]) + add, add);

    if (mirrorRight)
      dstArray[dst + w * dstStep] = Scaled(srcArray[src + w * srcStep], mul * 2 * refArray[reference + w * refStep] + add, add);
  }

  private static void _HorizontalDecompose53(int[] b, int at, int[] temp, int width) {
    var half = width >> 1;
    var w2 = (width + 1) >> 1;
    int x;

    for (x = 0; x < half; ++x) {
      temp[x] = b[at + 2 * x];
      temp[x + w2] = b[at + 2 * x + 1];
    }

    if ((width & 1) != 0)
      temp[x] = b[at + 2 * x];

    _Lift(b, at + w2, temp, w2, temp, 0, 1, 1, 1, width, -1, 0, 1, true, false);
    _Lift(b, at, temp, 0, b, at + w2, 1, 1, 1, width, 1, 2, 2, false, false);
  }

  private static void _Decompose53(int[] buffer, int[] temp, int width, int height, int stride) {
    var b0 = _Mirror(-2 - 1, height - 1) * stride;
    var b1 = _Mirror(-2, height - 1) * stride;

    for (var y = -2; y < height; y += 2) {
      var b2 = _Mirror(y + 1, height - 1) * stride;
      var b3 = _Mirror(y + 2, height - 1) * stride;

      if ((uint)(y + 1) < (uint)height)
        _HorizontalDecompose53(buffer, b2, temp, width);
      if ((uint)(y + 2) < (uint)height)
        _HorizontalDecompose53(buffer, b3, temp, width);

      if ((uint)(y + 1) < (uint)height)
        for (var i = 0; i < width; ++i)
          buffer[b2 + i] -= (buffer[b1 + i] + buffer[b3 + i]) >> 1;

      if ((uint)y < (uint)height)
        for (var i = 0; i < width; ++i)
          buffer[b1 + i] += (buffer[b0 + i] + buffer[b2 + i] + 2) >> 2;

      b0 = b2;
      b1 = b3;
    }
  }

  private static void _HorizontalDecompose97(int[] b, int at, int[] temp, int width) {
    var w2 = (width + 1) >> 1;

    _Lift(temp, w2, b, at + 1, b, at, 1, 2, 2, width, 3, 0, 1, true, true);
    _LiftScaled(temp, 0, b, at, temp, w2, 1, 2, 1, width, 1, 8, false);
    _Lift(b, at + w2, temp, w2, temp, 0, 1, 1, 1, width, 1, 0, 0, true, false);
    _Lift(b, at, temp, 0, b, at + w2, 1, 1, 1, width, 3, 4, 3, false, false);
  }

  private static void _Decompose97(int[] buffer, int[] temp, int width, int height, int stride) {
    var b0 = _Mirror(-4 - 1, height - 1) * stride;
    var b1 = _Mirror(-4, height - 1) * stride;
    var b2 = _Mirror(-4 + 1, height - 1) * stride;
    var b3 = _Mirror(-4 + 2, height - 1) * stride;

    for (var y = -4; y < height; y += 2) {
      var b4 = _Mirror(y + 3, height - 1) * stride;
      var b5 = _Mirror(y + 4, height - 1) * stride;

      if ((uint)(y + 3) < (uint)height)
        _HorizontalDecompose97(buffer, b4, temp, width);
      if ((uint)(y + 4) < (uint)height)
        _HorizontalDecompose97(buffer, b5, temp, width);

      if ((uint)(y + 3) < (uint)height)
        for (var i = 0; i < width; ++i)
          buffer[b4 + i] -= (3 * (buffer[b3 + i] + buffer[b5 + i])) >> 1;

      if ((uint)(y + 2) < (uint)height)
        for (var i = 0; i < width; ++i)
          buffer[b3 + i] = (16 * 4 * buffer[b3 + i] - 4 * (buffer[b2 + i] + buffer[b4 + i]) + 8 * 5 + (5 << 27)) / (5 * 16) - (1 << 23);

      if ((uint)(y + 1) < (uint)height)
        for (var i = 0; i < width; ++i)
          buffer[b2 + i] += buffer[b1 + i] + buffer[b3 + i];

      if ((uint)y < (uint)height)
        for (var i = 0; i < width; ++i)
          buffer[b1 + i] += (3 * (buffer[b0 + i] + buffer[b2 + i]) + 4) >> 3;

      b0 = b2;
      b1 = b3;
      b2 = b4;
      b3 = b5;
    }
  }
}
