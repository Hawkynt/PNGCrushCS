using System;

namespace FileFormat.Codecs.Vssv;

/// <summary>A decoded 4:2:0 picture at the coded (macroblock-padded) size.</summary>
internal sealed class VssvPicture {

  internal readonly int Width;
  internal readonly int Height;
  internal readonly byte[] Luma;
  internal readonly byte[] Cb;
  internal readonly byte[] Cr;

  internal VssvPicture(int width, int height) {
    this.Width = width;
    this.Height = height;
    this.Luma = new byte[width * height];
    this.Cb = new byte[(width / 2) * (height / 2)];
    this.Cr = new byte[this.Cb.Length];
  }

  internal int ChromaWidth => this.Width / 2;

  internal int ChromaHeight => this.Height / 2;

  internal VssvPicture Clone() {
    var copy = new VssvPicture(this.Width, this.Height);
    this.Luma.CopyTo(copy.Luma, 0);
    this.Cb.CopyTo(copy.Cb, 0);
    this.Cr.CopyTo(copy.Cr, 0);
    return copy;
  }

  /// <summary>
  /// The vendor's MMX conversion to BGR24 (SPEC.md §4), cropped to <paramref name="width"/> x
  /// <paramref name="height"/> and written top row first.
  /// </summary>
  internal byte[] ToBgr24(int width, int height) {
    var pixels = new byte[width * height * 3];
    var chromaWidth = this.ChromaWidth;
    for (var y = 0; y < height; ++y) {
      var o = y * width * 3;
      var lumaRow = y * this.Width;
      var chromaRow = (y >> 1) * chromaWidth;
      for (var x = 0; x < width; ++x, o += 3) {
        var l = (Math.Max(this.Luma[lumaRow + x] - 16, 0) * 76608) >> 16;
        var u = (this.Cb[chromaRow + (x >> 1)] - 128) * 8;
        var v = (this.Cr[chromaRow + (x >> 1)] - 128) * 8;
        pixels[o] = Clamp(l + ((u * 16591) >> 16));
        pixels[o + 1] = Clamp(l + ((u * -3218) >> 16) + ((v * -6686) >> 16));
        pixels[o + 2] = Clamp(l + ((v * 13123) >> 16));
      }
    }
    return pixels;
  }

  internal static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}

/// <summary>The display-only smoothing across the transform-block grid (SPEC.md §3.10).</summary>
internal static class VssvDeblocking {

  /// <summary>Strengths at or below this leave the picture untouched.</summary>
  private const int _THRESHOLD = 10;

  internal static void Apply(VssvPicture picture, int strength) {
    if (strength <= _THRESHOLD)
      return;
    _Plane(picture.Luma, picture.Width, picture.Height, strength, 8);
    _Plane(picture.Cb, picture.ChromaWidth, picture.ChromaHeight, strength, 4);
    _Plane(picture.Cr, picture.ChromaWidth, picture.ChromaHeight, strength, 4);
  }

  private static void _Plane(byte[] plane, int width, int height, int strength, int n) {
    var limit = 2 * strength - 16;
    var close = (strength + 5) >> 2;
    var half = n / 2;
    for (var by = 0; by < height / n - 1; ++by) {
      var y0 = half + by * n;
      for (var bx = 0; bx < width / n - 1; ++bx) {
        var x0 = half + bx * n;
        for (var k = 0; k < n; ++k)
          _Run(plane, y0 * width + x0 + k, width, n, limit, close);
        for (var k = 0; k < n; ++k)
          _Run(plane, (y0 + k) * width + x0, 1, n, limit, close);
      }
    }
  }

  private static int _Near(int a, int b, int close) => Math.Abs(a - b) < close ? a : b;

  /// <summary>Filters the run of <paramref name="n"/> samples from <paramref name="start"/> across its centre edge, at most twice.</summary>
  private static void _Run(byte[] p, int start, int step, int n, int limit, int close) {
    if (n == 8) {
      for (var pass = 0; pass < 2; ++pass) {
        int v0 = p[start], v1 = p[start + step], v2 = p[start + 2 * step], v3 = p[start + 3 * step];
        int v4 = p[start + 4 * step], v5 = p[start + 5 * step], v6 = p[start + 6 * step], v7 = p[start + 7 * step];
        var d = Math.Abs(v3 - v4);
        if (!(Math.Abs(v3 - v2) < d && Math.Abs(v4 - v5) < d && d < limit))
          return;
        var n3 = (_Near(v5, v3, close) + v4 + v3 + v2 + 2) >> 2;
        var n4 = (_Near(v2, v4, close) + v4 + v5 + v3 + 2) >> 2;
        var n2 = (_Near(n4, v2, close) + _Near(n3, v2, close) + v2 + _Near(v1, v2, close) + 2) >> 2;
        var n1 = (_Near(n3, v1, close) + _Near(n2, v1, close) + v1 + _Near(v0, v1, close) + 2) >> 2;
        var n5 = (_Near(n3, v5, close) + _Near(n4, v5, close) + v5 + _Near(v6, v5, close) + 2) >> 2;
        var n6 = (_Near(n4, v6, close) + _Near(n5, v6, close) + v6 + _Near(v7, v6, close) + 2) >> 2;
        p[start + step] = (byte)n1;
        p[start + 2 * step] = (byte)n2;
        p[start + 3 * step] = (byte)n3;
        p[start + 4 * step] = (byte)n4;
        p[start + 5 * step] = (byte)n5;
        p[start + 6 * step] = (byte)n6;
      }
    } else {
      for (var pass = 0; pass < 2; ++pass) {
        int v0 = p[start], v1 = p[start + step], v2 = p[start + 2 * step], v3 = p[start + 3 * step];
        var d = Math.Abs(v1 - v2);
        if (!(Math.Abs(v1 - v0) < d && Math.Abs(v2 - v3) < d && d < limit))
          return;
        p[start + step] = (byte)((_Near(v3, v1, close) + v2 + v1 + v0 + 2) >> 2);
        p[start + 2 * step] = (byte)((_Near(v0, v2, close) + v2 + v3 + v1 + 2) >> 2);
      }
    }
  }
}
