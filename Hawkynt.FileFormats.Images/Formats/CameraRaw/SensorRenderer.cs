using System;
using System.Threading.Tasks;

namespace FileFormat.CameraRaw;

/// <summary>Turns a <see cref="CameraRawSensor"/> into a viewable sRGB picture.</summary>
/// <remarks>
/// The steps are the ones every raw developer takes, kept deliberately plain: take the black level
/// off and scale to the white point, apply the camera's white balance, fill in the two colours each
/// photosite did not see from its neighbours of those colours, take the camera's primaries to sRGB
/// where the file says what they are, and encode with the sRGB curve.
/// <para/>
/// The interpolation asks only which colour sits where, through <see cref="CameraRawSensor.ColorAt"/>,
/// so it serves a 2×2 Bayer cell and Fujifilm's 6×6 X-Trans cell alike — a Bayer-only demosaic
/// would read an X-Trans mosaic as if every second row were red and blue, and colour it wrongly
/// everywhere. Each missing colour is the mean of the same-coloured photosites in the 3×3
/// neighbourhood, widening to 5×5 where X-Trans leaves a 3×3 window without one.
/// </remarks>
internal static class SensorRenderer {

  /// <summary>Linear sRGB (D65) to CIE XYZ, IEC 61966-2-1.</summary>
  private static readonly float[] _SrgbToXyz = [
    0.4124564f, 0.3575761f, 0.1804375f,
    0.2126729f, 0.7151522f, 0.0721750f,
    0.0193339f, 0.1191920f, 0.9503041f,
  ];

  /// <summary>Renders the sensor's picture area as RGB24.</summary>
  public static (int Width, int Height, byte[] Rgb) Render(CameraRawSensor sensor) {
    ArgumentNullException.ThrowIfNull(sensor);
    if (sensor.Width <= 0 || sensor.Height <= 0)
      throw new ArgumentException("The sensor has no samples to render.", nameof(sensor));

    if ((long)sensor.Width * sensor.Height * sensor.Channels > sensor.Samples.Length)
      throw new ArgumentException("The sensor states more samples than it holds.", nameof(sensor));

    var (left, top, width, height) = sensor.Crop;
    var linear = sensor.Channels == 1
      ? Demosaic(sensor, Normalise(sensor, left, top, width, height), left, top, width, height)
      : Linear(sensor, left, top, width, height);

    if (sensor.FujiLayoutWidth > 0)
      (linear, width, height) = FujiSuperCcd.Rotate(linear, width, height, sensor.FujiLayoutWidth);

    var matrix = sensor.ColorMatrix is { Length: >= 9 } cameraFromXyz ? CameraToSrgb(cameraFromXyz) : null;
    return (width, height, Encode(linear, matrix));
  }

  /// <summary>The size <see cref="Render"/> produces, worked out from the geometry alone.</summary>
  public static (int Width, int Height) OutputSize(CameraRawSensor sensor) {
    var (_, _, width, height) = sensor.Crop;
    return sensor.FujiLayoutWidth > 0 ? FujiSuperCcd.OutputSize(width, height, sensor.FujiLayoutWidth) : (width, height);
  }

  /// <summary>
  /// The matrix taking the camera's primaries to linear sRGB, from DNG's ColorMatrix (XYZ to camera).
  /// </summary>
  /// <remarks>
  /// sRGB to camera is ColorMatrix × (sRGB to XYZ). Each row is normalised to sum to one so that a
  /// white-balanced neutral stays neutral, which is how dcraw and LibRaw prepare the same matrix,
  /// and the result is inverted to go the other way.
  /// </remarks>
  internal static float[]? CameraToSrgb(float[] xyzToCamera) {
    var cameraFromSrgb = new double[9];
    for (var r = 0; r < 3; ++r) {
      for (var c = 0; c < 3; ++c) {
        var sum = 0.0;
        for (var k = 0; k < 3; ++k)
          sum += xyzToCamera[r * 3 + k] * _SrgbToXyz[k * 3 + c];
        cameraFromSrgb[r * 3 + c] = sum;
      }

      var rowSum = cameraFromSrgb[r * 3] + cameraFromSrgb[r * 3 + 1] + cameraFromSrgb[r * 3 + 2];
      if (Math.Abs(rowSum) < 1e-9)
        return null;

      for (var c = 0; c < 3; ++c)
        cameraFromSrgb[r * 3 + c] /= rowSum;
    }

    var inverse = _Invert3(cameraFromSrgb);
    if (inverse == null)
      return null;

    var result = new float[9];
    for (var i = 0; i < 9; ++i)
      result[i] = (float)inverse[i];

    return result;
  }

  private static double[]? _Invert3(double[] m) {
    var det = m[0] * (m[4] * m[8] - m[5] * m[7])
              - m[1] * (m[3] * m[8] - m[5] * m[6])
              + m[2] * (m[3] * m[7] - m[4] * m[6]);
    if (Math.Abs(det) < 1e-12)
      return null;

    var inv = 1.0 / det;
    return [
      (m[4] * m[8] - m[5] * m[7]) * inv, (m[2] * m[7] - m[1] * m[8]) * inv, (m[1] * m[5] - m[2] * m[4]) * inv,
      (m[5] * m[6] - m[3] * m[8]) * inv, (m[0] * m[8] - m[2] * m[6]) * inv, (m[2] * m[3] - m[0] * m[5]) * inv,
      (m[3] * m[7] - m[4] * m[6]) * inv, (m[1] * m[6] - m[0] * m[7]) * inv, (m[0] * m[4] - m[1] * m[3]) * inv,
    ];
  }

  /// <summary>Black level off, white point to one, white balance applied: one float per photosite.</summary>
  internal static float[] Normalise(CameraRawSensor sensor, int left, int top, int width, int height) {
    var result = new float[width * height];
    var white = sensor.WhiteLevel;
    var balance = sensor.WhiteBalance is { Length: >= 3 } wb && wb[1] > 0
      ? new[] { wb[0] / wb[1], 1f, wb[2] / wb[1] }
      : new[] { 1f, 1f, 1f };

    Parallel.For(0, height, y => {
      var sy = top + y;
      var row = sy * sensor.Width;
      for (var x = 0; x < width; ++x) {
        var sx = left + x;
        var black = sensor.BlackWithDeltasAt(sx, sy);
        var range = Math.Max(1f, white - black);
        var signal = sensor.DevelopedSamples is { } developed ? developed[row + sx] : Math.Max(0f, sensor.Samples[row + sx] - black);
        var value = signal / range;
        result[y * width + x] = value * balance[Math.Clamp(sensor.ColorAt(sx, sy), 0, 2)];
      }
    });

    return result;
  }

  /// <summary>Fills in the two missing colours at every photosite of a normalised mosaic.</summary>
  /// <param name="sensor">Says which colour sits where.</param>
  /// <param name="mono">One normalised float per photosite of the rectangle.</param>
  /// <param name="left">Sensor column of the rectangle's first sample.</param>
  /// <param name="top">Sensor row of the rectangle's first sample.</param>
  /// <param name="w">Width of the rectangle.</param>
  /// <param name="h">Height of the rectangle.</param>
  internal static float[] Demosaic(CameraRawSensor sensor, float[] mono, int left, int top, int w, int h) {
    var rgb = new float[w * h * 3];

    // A sensor without a filter (a monochrome body) has nothing to interpolate.
    if (sensor.CfaWidth <= 0 || sensor.CfaHeight <= 0) {
      for (var i = 0; i < mono.Length; ++i)
        rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = mono[i];

      return rgb;
    }

    Parallel.For(0, h, y => {
      Span<float> sum = stackalloc float[3];
      Span<int> count = stackalloc int[3];
      for (var x = 0; x < w; ++x) {
        var own = sensor.ColorAt(left + x, top + y);
        var at = (y * w + x) * 3;

        for (var radius = 1; radius <= 2; ++radius) {
          sum.Clear();
          count.Clear();
          for (var dy = -radius; dy <= radius; ++dy) {
            var yy = y + dy;
            if (yy < 0 || yy >= h)
              continue;

            for (var dx = -radius; dx <= radius; ++dx) {
              var xx = x + dx;
              if (xx < 0 || xx >= w || (dx == 0 && dy == 0))
                continue;

              var c = sensor.ColorAt(left + xx, top + yy);
              if (c is < 0 or > 2)
                continue;

              sum[c] += mono[yy * w + xx];
              ++count[c];
            }
          }

          var complete = true;
          for (var c = 0; c < 3; ++c)
            if (c != own && count[c] == 0)
              complete = false;

          if (complete || radius == 2) {
            for (var c = 0; c < 3; ++c)
              rgb[at + c] = c == own ? mono[y * w + x] : count[c] == 0 ? 0f : sum[c] / count[c];

            break;
          }
        }
      }
    });

    return rgb;
  }

  /// <summary>Linear data needs no interpolation, only the black level, white point and balance.</summary>
  internal static float[] Linear(CameraRawSensor sensor, int left, int top, int w, int h) {
    var channels = sensor.Channels;
    var rgb = new float[w * h * 3];
    var balance = sensor.WhiteBalance is { Length: >= 3 } wb && wb[1] > 0
      ? new[] { wb[0] / wb[1], 1f, wb[2] / wb[1] }
      : new[] { 1f, 1f, 1f };

    var levels = sensor.BlackLevels;
    Parallel.For(0, h, y => {
      for (var x = 0; x < w; ++x) {
        var source = ((top + y) * sensor.Width + left + x) * channels;
        for (var c = 0; c < 3; ++c) {
          var sample = sensor.Samples[source + Math.Min(c, channels - 1)];
          var black = levels.Length == channels ? levels[Math.Min(c, channels - 1)] : levels.Length > 0 ? levels[0] : 0;
          var range = Math.Max(1, sensor.WhiteLevel - black);
          rgb[(y * w + x) * 3 + c] = Math.Max(0, sample - black) / (float)range * balance[c];
        }
      }
    });

    return rgb;
  }

  /// <summary>Camera primaries to sRGB, then the sRGB curve, eight bits a channel.</summary>
  internal static byte[] Encode(float[] linear, float[]? matrix) {
    var result = new byte[linear.Length];
    Parallel.For(0, linear.Length / 3, i => {
      var r = linear[i * 3];
      var g = linear[i * 3 + 1];
      var b = linear[i * 3 + 2];
      if (matrix != null) {
        var rr = matrix[0] * r + matrix[1] * g + matrix[2] * b;
        var gg = matrix[3] * r + matrix[4] * g + matrix[5] * b;
        var bb = matrix[6] * r + matrix[7] * g + matrix[8] * b;
        (r, g, b) = (rr, gg, bb);
      }

      result[i * 3] = _ToSrgb(r);
      result[i * 3 + 1] = _ToSrgb(g);
      result[i * 3 + 2] = _ToSrgb(b);
    });

    return result;
  }

  private static byte _ToSrgb(float linear) {
    linear = Math.Clamp(linear, 0f, 1f);
    var encoded = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
    return (byte)Math.Clamp((int)(encoded * 255f + 0.5f), 0, 255);
  }
}
