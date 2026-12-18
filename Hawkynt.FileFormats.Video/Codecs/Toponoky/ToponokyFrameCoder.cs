using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// The picture side of Toponoky: colour transform, prediction and the residual coder for each of the
/// three coding paths, over the 24-bit DIB the VfW codec was handed.
/// </summary>
/// <remarks>
/// Written from <c>toponoky-format.md</c>. Every path is decoded; the two lossless paths are encoded.
/// Decoding builds the vendor's output DIB (bottom-up B,G,R rows padded to four bytes) and reads
/// the picture out of it, which is what makes the lossy path without resampling come out as the
/// vendor's does: that path writes its pixels as one unpadded run and leaves the last bytes zero.
/// </remarks>
internal sealed class ToponokyFrameCoder {

  /// <summary>
  /// The most pixels a frame may have — 4096x4096. Decoding such a frame holds three 32-bit planes
  /// and two copies of the picture, well inside the allocation limit.
  /// </summary>
  internal const long MAX_PIXELS = 1L << 24;

  private readonly int _width;
  private readonly int _height;
  private readonly bool _bottomUp;
  private readonly int _stride;
  private readonly ToponokyConfiguration _configuration;

  private ToponokyFrameCoder(int width, int height, bool bottomUp, ToponokyConfiguration configuration) {
    this._width = width;
    this._height = height;
    this._bottomUp = bottomUp;
    this._stride = (3 * width + 3) & ~3;
    this._configuration = configuration;
  }

  /// <summary>
  /// Checks a geometry against a configuration and builds the coder. A negative
  /// <paramref name="height"/> is a top-down DIB, whose rows the codec walks top row first.
  /// </summary>
  public static ToponokyFrameCoder For(int width, int height, ToponokyConfiguration configuration, string codecName) {
    var rows = Math.Abs((long)height);
    if (width <= 0 || rows == 0)
      throw new InvalidDataException($"{codecName} cannot code a {width}x{height} picture.");
    if (width * rows > MAX_PIXELS)
      throw new NotSupportedException(
        $"A {width}x{rows} {codecName} frame has {width * rows} pixels, more than the {MAX_PIXELS} this implementation allows.");

    var chromaWidth = configuration is { Lossy: true, Resample: true } ? (width + 1) / 2 : width;
    if (chromaWidth * rows <= 2)
      throw new NotSupportedException(
        $"{codecName} cannot code a {width}x{rows} picture: a plane of {chromaWidth * rows} sample(s) gets a block length of zero, "
        + "on which the vendor codec divides by zero. Planes need at least three samples.");
    if (configuration is { Lossy: false, Fast: false } && width == 1)
      throw new NotSupportedException(
        $"{codecName} slow lossless cannot code a picture one pixel wide: the vendor's block count wraps around and it crashes.");

    return new(width, (int)rows, height > 0, configuration);
  }

  // ============================================================================================
  // Decoding
  // ============================================================================================

  /// <summary>Decodes one packet to <see cref="PixelFormat.Rgb24"/>, top row first.</summary>
  public RawImage Decode(ReadOnlySpan<byte> packet) {
    var reader = new ToponokyBitReader(packet);
    var dib = new byte[this._stride * this._height];
    if (this._configuration.Lossy)
      this._DecodeLossy(ref reader, dib);
    else
      this._DecodeLossless(ref reader, dib);

    return this._ToRgb24(dib);
  }

  private void _DecodeLossless(ref ToponokyBitReader reader, byte[] dib) {
    var (width, height) = (this._width, this._height);
    var count = width * height;
    var planes = new int[3][];
    var slow = !this._configuration.Fast;
    var geometry = slow ? _BlockGeometry.Of(width, height) : default;
    var modes = slow ? new byte[geometry.Blocks] : [];
    for (var p = 0; p < 3; ++p) {
      if (slow)
        ToponokyModeTable.Decode(ref reader, modes);

      var plane = new int[count];
      ToponokyResidualCoder.Decode(ref reader, plane);
      if (slow)
        _ReconstructAdaptive(plane, width, height, modes, geometry);
      else
        _ReconstructMed(plane, width, height, 1);

      planes[p] = plane;
    }

    // Inverse of the reversible colour transform, in buffer-row order.
    var (y, u, v) = (planes[0], planes[1], planes[2]);
    for (var row = 0; row < height; ++row)
      for (int x = 0, i = row * width, at = row * this._stride; x < width; ++x, ++i, at += 3) {
        var g = y[i] - (u[i] + v[i]) / 4;
        dib[at] = (byte)(v[i] + g);
        dib[at + 1] = (byte)g;
        dib[at + 2] = (byte)(u[i] + g);
      }
  }

  private void _DecodeLossy(ref ToponokyBitReader reader, byte[] dib) {
    var (width, height) = (this._width, this._height);
    var resample = this._configuration.Resample;
    var chromaWidth = resample ? (width + 1) / 2 : width;
    var luma = new int[width * height];
    var cb = new int[chromaWidth * height];
    var cr = new int[chromaWidth * height];
    ToponokyResidualCoder.Decode(ref reader, luma);
    _ReconstructMed(luma, width, height, this._configuration.LumaStep);
    ToponokyResidualCoder.Decode(ref reader, cb);
    _ReconstructMed(cb, chromaWidth, height, this._configuration.ChromaStep);
    ToponokyResidualCoder.Decode(ref reader, cr);
    _ReconstructMed(cr, chromaWidth, height, this._configuration.ChromaStep);

    if (!resample) {
      // The vendor writes width x height triplets as one run from the start of the buffer, ignoring
      // the row padding; the last height x padding bytes keep the buffer's zeros.
      for (int i = 0, at = 0; i < luma.Length; ++i, at += 3)
        _ToBgr(luma[i], cb[i], cr[i], dib, at);
      return;
    }

    for (var row = 0; row < height; ++row) {
      var at = row * this._stride;
      var lumaRow = row * width;
      var chromaRow = row * chromaWidth;
      for (var k = 0; k < width >> 1; ++k, at += 6) {
        double y0 = luma[lumaRow + 2 * k];
        double y1 = luma[lumaRow + 2 * k + 1];
        double b = cb[chromaRow + k];
        double r = cr[chromaRow + k];
        var blue = b * 1.772;
        var blueGreen = b * 0.344;
        var redGreen = r * 0.714;
        var red = r * 1.402;
        dib[at] = _Clamp(y0 + blue);
        dib[at + 1] = _Clamp((y0 - blueGreen) - redGreen);
        dib[at + 2] = _Clamp(red + y0);
        dib[at + 3] = _Clamp(y1 + blue);
        dib[at + 4] = _Clamp((y1 - blueGreen) - redGreen);
        dib[at + 5] = _Clamp(y1 + red);
      }

      if ((width & 1) != 0)
        _ToBgr(luma[lumaRow + width - 1], cb[chromaRow + chromaWidth - 1], cr[chromaRow + chromaWidth - 1], dib, at);
    }
  }

  /// <summary>One sample's inverse YCbCr, in the vendor's order of double operations.</summary>
  private static void _ToBgr(int luma, int blue, int red, byte[] dib, int at) {
    double y = luma;
    double b = blue;
    double r = red;
    dib[at] = _Clamp(b * 1.772 + y);
    dib[at + 1] = _Clamp((y - b * 0.344) - r * 0.714);
    dib[at + 2] = _Clamp(r * 1.402 + y);
  }

  private static byte _Clamp(double value) => value > 255.0 ? (byte)255 : value < 0.0 ? (byte)0 : (byte)(int)(value + 0.5);

  /// <summary>
  /// Undoes the (quantised) MED prediction in place: <paramref name="step"/> times the residual plus
  /// the prediction from already reconstructed samples. Lossless coding is step 1.
  /// </summary>
  private static void _ReconstructMed(int[] plane, int width, int height, int step) {
    plane[0] *= step;
    for (var x = 1; x < width; ++x)
      plane[x] = plane[x] * step + plane[x - 1];

    for (var y = 1; y < height; ++y) {
      var o = y * width;
      plane[o] = plane[o] * step + plane[o - width];
      for (var x = 1; x < width; ++x)
        plane[o + x] = plane[o + x] * step + _Med(plane[o + x - 1], plane[o + x - width], plane[o + x - width - 1]);
    }
  }

  /// <summary>Undoes the slow path's block-adaptive prediction in place, region by region.</summary>
  private static void _ReconstructAdaptive(int[] plane, int width, int height, byte[] modes, _BlockGeometry geometry) {
    for (var x = 1; x < width; ++x)
      plane[x] += plane[x - 1];
    for (var y = 1; y < height; ++y)
      plane[y * width] += plane[(y - 1) * width];

    var interiorRight = width - geometry.RightMargin;
    var interiorBottom = height - geometry.BottomMargin;
    for (var y = 1; y < height; ++y)
      for (var x = interiorRight; x < width; ++x)
        plane[y * width + x] += plane[(y - 1) * width + x];

    for (var y = height - 1; y >= interiorBottom; --y)
      for (var x = 1; x < interiorRight; ++x)
        plane[y * width + x] += plane[y * width + x - 1];

    for (var y = 1; y < interiorBottom; ++y)
      for (var x = 1; x < interiorRight; ++x) {
        var o = y * width + x;
        var mode = modes[((y - 1) >> 2) * geometry.Across + ((x - 1) >> 2)];
        plane[o] += _Predict(plane[o - 1], plane[o - width], plane[o - width - 1], plane[o - width + 1], mode);
      }
  }

  /// <summary>The 22 block predictors; a = left, b = up, c = up-left, d = up-right.</summary>
  private static int _Predict(int a, int b, int c, int d, int mode) => mode switch {
    0 => _Med(a, b, c),
    1 => (a + b) / 2,
    2 => (a + d) / 2,
    3 => (a + 3 * b) / 4,
    4 => (a + 3 * d) / 4,
    5 => (c + 3 * (a + b) + d) / 8,
    6 => (a + 3 * (b + c) + d) / 8,
    7 => (a + 3 * (b + d) + c) / 8,
    8 => (5 * c + b + 2 * a) / 8,
    9 => (5 * a + d + 2 * b) / 8,
    10 => (5 * b + c + 2 * d) / 8,
    11 => (a + 5 * b + c + d) / 8,
    12 => (a + 5 * d + b + c) / 8,
    13 => _Med(a, d, c),
    14 => b,
    15 => (a + 3 * b + 2 * (d + c)) / 8,
    16 => (a + 2 * (c + 2 * b) + d) / 8,
    17 => (d + 3 * c + 2 * (a + b)) / 8,
    18 => (d + 3 * b + 2 * (a + c)) / 8,
    19 => (c + 3 * b + 2 * (a + d)) / 8,
    20 => (c + 2 * (a + 2 * b) + d) / 8,
    _ => (d + 3 * a + 2 * (b + c)) / 8,
  };

  /// <summary>The median of a, b and a + b - c.</summary>
  private static int _Med(int a, int b, int c) {
    var p = a + b - c;
    var (lo, hi) = a < b ? (a, b) : (b, a);
    return p < lo ? lo : p > hi ? hi : p;
  }

  private RawImage _ToRgb24(byte[] dib) {
    var output = new byte[this._width * this._height * 3];
    for (var row = 0; row < this._height; ++row) {
      var source = (this._bottomUp ? this._height - 1 - row : row) * this._stride;
      var target = row * this._width * 3;
      for (var x = 0; x < this._width; ++x, source += 3, target += 3) {
        output[target] = dib[source + 2];
        output[target + 1] = dib[source + 1];
        output[target + 2] = dib[source];
      }
    }

    return new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = output };
  }

  // ============================================================================================
  // Encoding
  // ============================================================================================

  /// <summary>Codes one <see cref="PixelFormat.Rgb24"/> picture on the configured lossless path.</summary>
  public byte[] Encode(RawImage picture) {
    if (this._configuration.Lossy)
      throw new InvalidOperationException("Only the lossless paths are encoded.");

    var (width, height) = (this._width, this._height);
    var count = width * height;
    var pixels = picture.PixelData;
    var y = new int[count];
    var u = new int[count];
    var v = new int[count];
    for (var row = 0; row < height; ++row) {
      var source = (this._bottomUp ? height - 1 - row : row) * width * 3;
      for (int x = 0, i = row * width; x < width; ++x, ++i, source += 3) {
        int r = pixels[source], g = pixels[source + 1], b = pixels[source + 2];
        y[i] = g + ((b - g) + (r - g)) / 4;
        u[i] = r - g;
        v[i] = b - g;
      }
    }

    var writer = new ToponokyBitWriter(count * 3 + 64);
    var residuals = new int[count];
    var slow = !this._configuration.Fast;
    var geometry = slow ? _BlockGeometry.Of(width, height) : default;
    var modes = slow ? new byte[geometry.Blocks] : [];
    foreach (var plane in (ReadOnlySpan<int[]>)[y, u, v]) {
      if (slow) {
        _ChooseModes(plane, width, modes, geometry);
        ToponokyModeTable.Encode(writer, modes);
        _AdaptiveResiduals(plane, residuals, width, height, modes, geometry);
      } else
        _MedResiduals(plane, residuals, width, height);

      ToponokyResidualCoder.Encode(writer, residuals);
    }

    return writer.Finish();
  }

  private static void _MedResiduals(int[] plane, int[] residuals, int width, int height) {
    residuals[0] = plane[0];
    for (var x = 1; x < width; ++x)
      residuals[x] = plane[x] - plane[x - 1];

    for (var y = 1; y < height; ++y) {
      var o = y * width;
      residuals[o] = plane[o] - plane[o - width];
      for (var x = 1; x < width; ++x)
        residuals[o + x] = plane[o + x] - _Med(plane[o + x - 1], plane[o + x - width], plane[o + x - width - 1]);
    }
  }

  /// <summary>
  /// The vendor's predictor choice per 4x4 block: the smallest sum of absolute errors, blocks in
  /// raster order. A later predictor with an equal sum wins when it has been chosen for more
  /// blocks so far than the current pick.
  /// </summary>
  private static void _ChooseModes(int[] plane, int width, byte[] modes, _BlockGeometry geometry) {
    const int predictors = ToponokyModeTable.PREDICTORS;
    Span<int> usage = stackalloc int[predictors];
    Span<int> errors = stackalloc int[predictors];
    usage.Clear();
    for (int j = 0, block = 0; j < geometry.Down; ++j)
      for (var i = 0; i < geometry.Across; ++i, ++block) {
        errors.Clear();
        for (var dy = 0; dy < 4; ++dy)
          for (var dx = 0; dx < 4; ++dx) {
            var o = (1 + 4 * j + dy) * width + 1 + 4 * i + dx;
            int value = plane[o], a = plane[o - 1], b = plane[o - width], c = plane[o - width - 1], d = plane[o - width + 1];
            for (var m = 0; m < predictors; ++m)
              errors[m] += Math.Abs(value - _Predict(a, b, c, d, m));
          }

        var best = 0;
        for (var m = 1; m < predictors; ++m)
          if (errors[m] < errors[best])
            best = m;

        for (var m = best + 1; m < predictors; ++m)
          if (errors[m] == errors[best] && usage[best] < usage[m])
            best = m;

        ++usage[best];
        modes[block] = (byte)best;
      }
  }

  /// <summary>The slow path's residuals, region by region as <see cref="_ReconstructAdaptive"/> undoes them.</summary>
  private static void _AdaptiveResiduals(int[] plane, int[] residuals, int width, int height, byte[] modes, _BlockGeometry geometry) {
    residuals[0] = plane[0];
    for (var x = 1; x < width; ++x)
      residuals[x] = plane[x] - plane[x - 1];
    for (var y = 1; y < height; ++y)
      residuals[y * width] = plane[y * width] - plane[(y - 1) * width];

    var interiorRight = width - geometry.RightMargin;
    var interiorBottom = height - geometry.BottomMargin;
    for (var y = 1; y < height; ++y)
      for (var x = interiorRight; x < width; ++x)
        residuals[y * width + x] = plane[y * width + x] - plane[(y - 1) * width + x];

    for (var y = interiorBottom; y < height; ++y)
      for (var x = 1; x < interiorRight; ++x)
        residuals[y * width + x] = plane[y * width + x] - plane[y * width + x - 1];

    for (var y = 1; y < interiorBottom; ++y)
      for (var x = 1; x < interiorRight; ++x) {
        var o = y * width + x;
        var mode = modes[((y - 1) >> 2) * geometry.Across + ((x - 1) >> 2)];
        residuals[o] = plane[o] - _Predict(plane[o - 1], plane[o - width], plane[o - width - 1], plane[o - width + 1], mode);
      }
  }

  /// <summary>The slow path's 4x4 block grid and the margins left over to its right and bottom.</summary>
  private readonly record struct _BlockGeometry(int Across, int Down, int RightMargin, int BottomMargin) {

    public int Blocks => this.Across * this.Down;

    public static _BlockGeometry Of(int width, int height) {
      // Block (i, j) covers columns 1+4i..4+4i and rows 1+4j..4+4j. Width 1, where the vendor's
      // unsigned count wraps, is refused before this is reached.
      var across = (width - 2) >> 2;
      var down = (height - 1) >> 2;
      return new(across, down, width - 4 * across - 1, height - 4 * down - 1);
    }
  }
}
