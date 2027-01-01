using System;

namespace FileFormat.Avif.Codec;

/// <summary>
/// The film grain synthesis of AV1 7.18.3. It belongs to the output only; reference frames stay without
/// grain.
/// </summary>
internal static class Av1FilmGrain {

  private const int _LUMA_WIDTH = 82;
  private const int _LUMA_HEIGHT = 73;
  private const int _BORDER = 3;

  /// <summary>Luma rows and columns that share one random offset, and the size of the noise block with
  /// the part that overlaps the next one.</summary>
  private const int _BLOCK = 32;
  private const int _BLOCK_WITH_OVERLAP = 34;

  /// <summary>Returns a copy of the picture with grain; the picture itself is not changed.</summary>
  public static Av1DecodedFrame Apply(Av1DecodedFrame picture, Av1SequenceHeader seq, Av1FilmGrainParams grain) {
    var result = picture.Clone();
    var bitDepth = picture.BitDepth;
    var center = 128 << (bitDepth - 8);
    var min = -center;
    var max = (256 << (bitDepth - 8)) - 1 - center;
    var templates = _Templates(picture, grain, min, max);
    for (var plane = picture.NumPlanes - 1; plane >= 0; --plane) {
      var points = plane == 0 || grain.ChromaScalingFromLuma ? grain.PointsY : plane == 1 ? grain.PointsCb : grain.PointsCr;

      // Chroma scaled by a luma function without points gets no noise, but is still clipped.
      if (points.Length == 0 && (plane == 0 || !grain.ChromaScalingFromLuma))
        continue;

      var noise = _NoiseImage(picture, grain, plane, templates[plane], min, max);
      _AddNoise(picture, result, seq, grain, plane, _ScalingLut(points), noise);
    }

    return result;
  }

  private readonly record struct _Template(int[] Samples, int Width, int Height);

  /// <summary>The generator of AV1 7.18.3.2.</summary>
  private struct _Random(int seed) {
    private int _register = seed;

    public int Next(int bits) {
      var r = this._register;
      var bit = (r ^ (r >> 1) ^ (r >> 3) ^ (r >> 12)) & 1;
      this._register = r = (r >> 1) | (bit << 15);
      return (r >> (16 - bits)) & ((1 << bits) - 1);
    }
  }

  /// <summary>AV1 7.18.3.3: Gaussian noise run through the auto-regressive filter.</summary>
  private static _Template[] _Templates(Av1DecodedFrame picture, Av1FilmGrainParams grain, int min, int max) {
    var shift = 12 - picture.BitDepth + grain.GrainScaleShift;
    var result = new _Template[picture.NumPlanes];
    var luma = _WhiteNoise(_LUMA_WIDTH, _LUMA_HEIGHT, grain.Seed, shift, grain.PointsY.Length > 0);
    result[0] = luma;
    _Filter(luma, grain, grain.ArCoeffsY, min, max, default, 0, 0);
    if (result.Length == 1)
      return result;

    var subX = picture.SubX[1];
    var subY = picture.SubY[1];
    var width = subX != 0 ? 44 : _LUMA_WIDTH;
    var height = subY != 0 ? 38 : _LUMA_HEIGHT;
    for (var plane = 1; plane < 3; ++plane) {
      var used = grain.ChromaScalingFromLuma || (plane == 1 ? grain.PointsCb : grain.PointsCr).Length > 0;
      result[plane] = _WhiteNoise(width, height, grain.Seed ^ (plane == 1 ? 0xB524 : 0x49D8), shift, used);
      if (used)
        _Filter(
          result[plane], grain, plane == 1 ? grain.ArCoeffsCb : grain.ArCoeffsCr, min, max,
          grain.PointsY.Length > 0 ? luma : default, subX, subY);
    }

    return result;
  }

  private static _Template _WhiteNoise(int width, int height, int seed, int shift, bool used) {
    var result = new _Template(new int[width * height], width, height);
    if (!used)
      return result;

    var random = new _Random(seed);
    foreach (ref var sample in result.Samples.AsSpan())
      sample = _Round2(Av1InterTables.GaussianSequence[random.Next(11)], shift);
    return result;
  }

  private static void _Filter(
    _Template template, Av1FilmGrainParams grain, sbyte[] coefficients, int min, int max,
    _Template luma, int subX, int subY) {
    var lag = grain.ArCoeffLag;
    var count = 2 * lag * (lag + 1);
    if (coefficients.Length < count)
      return;

    var (samples, width, height) = template;
    for (var y = _BORDER; y < height; ++y)
      for (var x = _BORDER; x < width - _BORDER; ++x) {
        var sum = 0;
        var at = y * width + x;
        for (var i = 0; i < count; ++i)
          sum += samples[at + (i / (2 * lag + 1) - lag) * width + i % (2 * lag + 1) - lag] * coefficients[i];

        if (luma.Samples != null) {
          var average = 0;
          var lumaAt = (((y - _BORDER) << subY) + _BORDER) * luma.Width + ((x - _BORDER) << subX) + _BORDER;
          for (var i = 0; i <= subY; ++i)
            for (var j = 0; j <= subX; ++j)
              average += luma.Samples[lumaAt + i * luma.Width + j];
          sum += _Round2(average, subX + subY) * coefficients[count];
        }

        samples[at] = Math.Clamp(samples[at] + _Round2(sum, grain.ArCoeffShift), min, max);
      }
  }

  /// <summary>AV1 7.18.3.4, with one entry more for the interpolation above 8 bits.</summary>
  private static int[] _ScalingLut((byte Value, byte Scaling)[] points) {
    var result = new int[257];
    if (points.Length == 0)
      return result;

    result.AsSpan(0, points[0].Value).Fill(points[0].Scaling);
    for (var i = 0; i < points.Length - 1; ++i) {
      var deltaX = points[i + 1].Value - points[i].Value;
      var delta = (points[i + 1].Scaling - points[i].Scaling) * ((65536 + (deltaX >> 1)) / deltaX);
      for (var x = 0; x < deltaX; ++x)
        result[points[i].Value + x] = points[i].Scaling + ((x * delta + 32768) >> 16);
    }

    result.AsSpan(points[^1].Value).Fill(points[^1].Scaling);
    return result;
  }

  /// <summary>The first half of AV1 7.18.3.5: blocks cut from the template at random offsets, blended
  /// where they overlap.</summary>
  private static int[] _NoiseImage(
    Av1DecodedFrame picture, Av1FilmGrainParams grain, int plane, _Template template, int min, int max) {
    var subX = picture.SubX[plane];
    var subY = picture.SubY[plane];
    var width = picture.Widths[plane];
    var height = picture.Heights[plane];
    var blockWidth = _BLOCK >> subX;
    var blockHeight = _BLOCK >> subY;
    var columns = _BLOCK_WITH_OVERLAP >> subX;
    var rows = _BLOCK_WITH_OVERLAP >> subY;
    var stripeWidth = width + _BLOCK_WITH_OVERLAP;
    var stripe = new int[stripeWidth * rows];
    var previous = new int[stripe.Length];
    var result = new int[width * height];
    for (var number = 0; number * blockHeight < height; ++number) {
      var random = new _Random(
        grain.Seed ^ (((number * 37 + 178) & 255) << 8) ^ ((number * 173 + 105) & 255));
      for (var x = 0; x < width; x += blockWidth) {
        var offset = random.Next(8);
        var offsetX = subX != 0 ? 6 + (offset >> 4) : 9 + (offset >> 4) * 2;
        var offsetY = subY != 0 ? 6 + (offset & 15) : 9 + (offset & 15) * 2;
        for (var i = 0; i < rows; ++i)
          for (var j = 0; j < columns; ++j) {
            var g = template.Samples[(offsetY + i) * template.Width + offsetX + j];
            ref var target = ref stripe[i * stripeWidth + x + j];
            if (grain.Overlap && x > 0 && j < 2 >> subX)
              g = _Blend(target, g, j, subX, min, max);
            target = g;
          }
      }

      var top = number * blockHeight;
      for (var i = 0; i < Math.Min(blockHeight, height - top); ++i) {
        var line = result.AsSpan((top + i) * width, width);
        stripe.AsSpan(i * stripeWidth, width).CopyTo(line);
        if (!grain.Overlap || number == 0 || i >= 2 >> subY)
          continue;

        var old = previous.AsSpan((i + blockHeight) * stripeWidth, width);
        for (var x = 0; x < line.Length; ++x)
          line[x] = _Blend(old[x], line[x], i, subY, min, max);
      }

      (stripe, previous) = (previous, stripe);
    }

    return result;
  }

  private static int _Blend(int old, int fresh, int position, int subsampled, int min, int max) {
    var (oldWeight, freshWeight) = subsampled != 0 ? (23, 22) : position == 0 ? (27, 17) : (17, 27);
    return Math.Clamp(_Round2(old * oldWeight + fresh * freshWeight, 5), min, max);
  }

  /// <summary>The second half of AV1 7.18.3.5: noise scaled by the brightness under it.</summary>
  private static void _AddNoise(
    Av1DecodedFrame picture, Av1DecodedFrame result, Av1SequenceHeader seq, Av1FilmGrainParams grain,
    int plane, int[] lut, int[] noise) {
    var bitDepth = picture.BitDepth;
    var depthShift = bitDepth - 8;
    var maxSample = (1 << bitDepth) - 1;
    var low = grain.ClipToRestrictedRange ? 16 << depthShift : 0;
    var high = !grain.ClipToRestrictedRange
      ? maxSample
      : (plane == 0 || seq.MatrixCoefficients == Av1MatrixCoefficients.Identity ? 235 : 240) << depthShift;
    var (lumaMult, mult, offset) = plane == 1
      ? (grain.CbLumaMult - 128, grain.CbMult - 128, (grain.CbOffset - 256) << depthShift)
      : (grain.CrLumaMult - 128, grain.CrMult - 128, (grain.CrOffset - 256) << depthShift);

    var subX = picture.SubX[plane];
    var width = picture.Widths[plane];
    for (var y = 0; y < picture.Heights[plane]; ++y) {
      var source = picture.Planes[plane].AsSpan(y * picture.Strides[plane], width);
      var target = result.Planes[plane].AsSpan(y * result.Strides[plane], width);
      var luma = picture.Planes[0].AsSpan((y << picture.SubY[plane]) * picture.Strides[0], picture.Width);
      for (var x = 0; x < source.Length; ++x) {
        int index = source[x];
        if (plane > 0) {
          int average = luma[x << subX];
          if (subX != 0)
            average = (average + luma[Math.Min((x << 1) + 1, luma.Length - 1)] + 1) >> 1;
          index = grain.ChromaScalingFromLuma
            ? average
            : Math.Clamp(((average * lumaMult + index * mult) >> 6) + offset, 0, maxSample);
        }

        var entry = index >> depthShift;
        var scale = lut[entry];
        if (depthShift > 0 && entry < 255)
          scale += _Round2((lut[entry + 1] - scale) * (index - (entry << depthShift)), depthShift);
        target[x] = (short)Math.Clamp(source[x] + _Round2(scale * noise[y * width + x], grain.ScalingShift), low, high);
      }
    }
  }

  private static int _Round2(int value, int shift) => shift == 0 ? value : (value + (1 << (shift - 1))) >> shift;
}
