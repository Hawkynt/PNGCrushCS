using System;
using System.Threading.Tasks;
using FileFormat.Core;

namespace ViewerBench;

/// <summary>Synthetic pictures with the statistics of a photograph rather than of a test pattern.</summary>
/// <remarks>
/// What matters for timing is how a codec sees the picture: a flat colour or a clean gradient
/// compresses to almost nothing and decodes in no time, which would flatter every decoder. A photo
/// has smooth areas, edges and texture at several scales plus sensor noise, so this mixes broad
/// colour fields, mid-frequency structure and per-pixel noise. A camera JPEG of it lands at a
/// realistic two to six bytes per ten pixels.
/// </remarks>
internal static class Photo {

  internal static RawImage Create(int width, int height, int seed, bool alpha = false) {
    var channels = alpha ? 4 : 3;
    var pixels = new byte[width * height * channels];
    var phase = seed * 0.6180339887;
    var fx = 2.0 * Math.PI / width;
    var fy = 2.0 * Math.PI / height;

    Parallel.For(0, height, y => {
      var row = y * width * channels;
      var vy = y * fy;
      var hash = (uint)(seed * 2654435761u) ^ (uint)(y * 40503);
      for (var x = 0; x < width; ++x) {
        var vx = x * fx;
        hash ^= hash << 13;
        hash ^= hash >> 17;
        hash ^= hash << 5;
        var noise = (int)(hash & 15) - 8;

        var broad = Math.Sin(vx * 1.3 + phase) + Math.Cos(vy * 0.9 - phase);
        var detail = Math.Sin(vx * 23 + vy * 17 + phase * 3) * Math.Cos(vy * 31 - vx * 7);
        var edge = ((x * 7 / width + y * 5 / height + seed) & 1) == 0 ? 18 : -18;

        var r = 128 + broad * 50 + detail * 30 + edge + noise;
        var g = 120 + Math.Sin(vx * 2.1 - phase) * 55 + detail * 25 + noise;
        var b = 110 + Math.Cos(vy * 1.7 + phase * 2) * 60 - detail * 20 - edge + noise;

        var o = row + x * channels;
        pixels[o] = _Clamp(r);
        pixels[o + 1] = _Clamp(g);
        pixels[o + 2] = _Clamp(b);
        if (alpha)
          pixels[o + 3] = (byte)(x < width / 8 || y < height / 8 ? 96 : 255);
      }
    });

    return new() {
      Width = width,
      Height = height,
      Format = alpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24,
      PixelData = pixels,
    };
  }

  /// <summary>A box-filtered RGB reduction, the way a camera makes its embedded preview.</summary>
  internal static RawImage Downscale(RawImage source, int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y) {
      var top = y * source.Height / height;
      var bottom = Math.Max(top + 1, (y + 1) * source.Height / height);
      for (var x = 0; x < width; ++x) {
        var left = x * source.Width / width;
        var right = Math.Max(left + 1, (x + 1) * source.Width / width);
        long r = 0, g = 0, b = 0, n = 0;
        for (var sy = top; sy < bottom; sy += 4)
          for (var sx = left; sx < right; sx += 4) {
            var o = (sy * source.Width + sx) * 3;
            r += source.PixelData[o];
            g += source.PixelData[o + 1];
            b += source.PixelData[o + 2];
            ++n;
          }

        var d = (y * width + x) * 3;
        pixels[d] = (byte)(r / n);
        pixels[d + 1] = (byte)(g / n);
        pixels[d + 2] = (byte)(b / n);
      }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static byte _Clamp(double value) => (byte)Math.Clamp((int)value, 0, 255);
}
