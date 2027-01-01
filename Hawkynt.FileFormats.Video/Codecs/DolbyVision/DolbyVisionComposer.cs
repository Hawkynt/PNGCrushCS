using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading.Tasks;
using FileFormat.Core;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>Composes the layers of a picture by its metadata.</summary>
/// <remarks>
/// The steps are in <c>SPEC.md</c>: bring all components to the size of the picture, reshape them, add the residual of the
/// enhancement layer, and turn the signal into BT.2100 PQ.
/// </remarks>
internal static class DolbyVisionComposer {

  /// <summary>From the cone responses of Hunt, Pointer and Estévez to the primaries of BT.2020.</summary>
  private static readonly double[] _ConeToBt2020 = [
    3.064396767855625, -2.165961226711146, 0.1015574148869036,
    -0.65613130540261551, 1.7855694129834121, -0.12943951030147041,
    0.017360633500538487, -0.047244531564539943, 1.0298894699757705,
  ];

  private static readonly RawImageColorInfo _Bt2100Pq = new() {
    Range = RawColorRange.Full,
    Primaries = RawColorPrimaries.Bt2020,
    Transfer = RawTransferCharacteristic.Smpte2084,
    Matrix = RawMatrixCoefficients.Identity,
  };

  /// <summary>Composes a picture as RGB of sixteen bits a component.</summary>
  /// <param name="baseLayer">The decoded base layer.</param>
  /// <param name="baseLocation">Where its chroma samples lie.</param>
  /// <param name="enhancement">The decoded enhancement layer, or null where there is none.</param>
  /// <param name="enhancementLocation">Where the chroma samples of that layer lie.</param>
  /// <param name="rpu">The metadata of the picture.</param>
  internal static RawImage Compose(
    RawImage baseLayer, RawChromaLocation baseLocation, RawImage? enhancement, RawChromaLocation enhancementLocation, DolbyVisionRpu rpu) {
    var width = baseLayer.Width;
    var height = baseLayer.Height;
    var depth = DolbyVisionPlane.Describe(baseLayer.Format).Depth;
    if (depth != rpu.BaseBitDepth)
      throw new NotSupportedException($"The Dolby Vision metadata is made for a base layer of {rpu.BaseBitDepth} bits, and this one has {depth}.");

    var residuals = rpu.Mapping.NeedsEnhancementLayer ? rpu.Mapping.Residuals : null;
    var upper = residuals == null ? null : _OpenEnhancement(enhancement, enhancementLocation, width, height, rpu);
    var planes = DolbyVisionPlane.Open(baseLayer, width, height, baseLocation);
    var curves = Array.ConvertAll(rpu.Mapping.Curves, curve => new _Curve(curve, depth));
    var toCone = _Multiply(_ConeToBt2020, rpu.Colour.ToCone);
    var pixels = new byte[checked(width * height * 6)];

    Parallel.For(0, height, () => new _Rows(width), (y, _, rows) => {
      for (var i = 0; i < 3; ++i) {
        planes[i].ReadRow(y, rows.Layer(i));
        upper?[i].ReadRow(y, rows.Layer(3 + i));
      }

      _Reshape(rows, curves);
      if (residuals != null)
        for (var i = 0; i < 3; ++i)
          _AddResidual(rows.Signal(i), rows.Layer(3 + i), residuals[i]);

      _WriteRow(rows, rpu.Colour, toCone, pixels.AsSpan(y * width * 6, width * 6));
      return rows;
    }, static rows => rows.Dispose());

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb48, PixelData = pixels, ColorInfo = _Bt2100Pq };
  }

  private static DolbyVisionPlane[] _OpenEnhancement(
    RawImage? layer, RawChromaLocation location, int width, int height, DolbyVisionRpu rpu) {
    if (layer == null)
      throw new NotSupportedException(
        "This Dolby Vision picture needs its enhancement layer, and the stream does not carry it. Where it is a track of its own, "
        + "open both with DolbyVisionVideoDecoder.CreateDualTrack.");

    if (DolbyVisionPlane.Describe(layer.Format).Depth != rpu.EnhancementBitDepth)
      throw new NotSupportedException(
        $"The Dolby Vision metadata is made for an enhancement layer of {rpu.EnhancementBitDepth} bits, and this one holds {layer.Format} samples.");

    return layer.Width == width && layer.Height == height || layer.Width == (width + 1) / 2 && layer.Height == (height + 1) / 2
      ? DolbyVisionPlane.Open(layer, width, height, location)
      : throw new NotSupportedException(
        $"A Dolby Vision enhancement layer of {layer.Width}x{layer.Height} samples over a base layer of {width}x{height} is neither of its size nor of half of it.");
  }

  private static void _Reshape(_Rows rows, _Curve[] curves) {
    for (var i = 0; i < 3; ++i)
      curves[i].Clamp(rows.Layer(i));

    for (var i = 0; i < 3; ++i)
      curves[i].Apply(rows.Layer(i), rows.Layer(0), rows.Layer(1), rows.Layer(2), rows.Signal(i));
  }

  private static void _AddResidual(Span<float> signal, ReadOnlySpan<float> codes, DolbyVisionResidual residual) {
    var slope = (float)residual.Slope;
    var threshold = (float)residual.Threshold;
    var maximum = (float)residual.Maximum;
    for (var x = 0; x < signal.Length; ++x) {
      var code = MathF.Floor(codes[x] + 0.5f) - residual.Offset;
      if (code == 0)
        continue;

      var size = Math.Min((Math.Abs(code) - 0.5f) * slope + threshold, maximum);
      signal[x] = Math.Clamp(signal[x] + (code < 0 ? -size : size), 0, 1);
    }
  }

  private static void _WriteRow(_Rows rows, DolbyVisionColour colour, double[] toCone, Span<byte> target) {
    var m = Array.ConvertAll(colour.ToNonlinear, static value => (float)value);
    var n = Array.ConvertAll(toCone, static value => (float)value);
    var (o0, o1, o2) = ((float)colour.Offsets[0], (float)colour.Offsets[1], (float)colour.Offsets[2]);
    var s0 = rows.Signal(0);
    var s1 = rows.Signal(1);
    var s2 = rows.Signal(2);
    for (var x = 0; x < s0.Length; ++x) {
      var (a, b, c) = (s0[x] - o0, s1[x] - o1, s2[x] - o2);
      var l = DolbyVisionTransfer.ToLight(m[0] * a + m[1] * b + m[2] * c);
      var k = DolbyVisionTransfer.ToLight(m[3] * a + m[4] * b + m[5] * c);
      var s = DolbyVisionTransfer.ToLight(m[6] * a + m[7] * b + m[8] * c);
      var pixel = target.Slice(x * 6, 6);
      for (var i = 0; i < 3; ++i) {
        var code = DolbyVisionTransfer.ToCode(n[3 * i] * l + n[3 * i + 1] * k + n[3 * i + 2] * s);
        BinaryPrimitives.WriteUInt16BigEndian(pixel[(2 * i)..], (ushort)(code * 65535f + 0.5f));
      }
    }
  }

  private static double[] _Multiply(double[] first, double[] second) {
    var result = new double[9];
    for (var row = 0; row < 3; ++row)
      for (var column = 0; column < 3; ++column)
        for (var i = 0; i < 3; ++i)
          result[3 * row + column] += first[3 * row + i] * second[3 * i + column];
    return result;
  }

  /// <summary>The rows one thread works on: three components of each layer, and the composed signal.</summary>
  private sealed class _Rows(int width) : IDisposable {

    private readonly float[] _buffer = ArrayPool<float>.Shared.Rent(9 * width);

    internal Span<float> Layer(int index) => this._buffer.AsSpan(index * width, width);

    internal Span<float> Signal(int component) => this.Layer(6 + component);

    public void Dispose() => ArrayPool<float>.Shared.Return(this._buffer);
  }

  /// <summary>A curve ready to apply: pivots scaled to the signal, factors in single precision.</summary>
  private sealed class _Curve {

    private readonly float _scale;
    private readonly float[] _pivots;
    private readonly float[][] _factors;
    private readonly bool[] _isRegression;

    internal _Curve(DolbyVisionCurve curve, int depth) {
      this._scale = 1f / (1 << depth);
      this._pivots = Array.ConvertAll(curve.Pivots, pivot => pivot * this._scale);
      this._isRegression = Array.ConvertAll(curve.Pieces, static piece => piece.Polynomial == null);
      this._factors = Array.ConvertAll(curve.Pieces, static piece => {
        if (piece.Polynomial is { } polynomial)
          return Array.ConvertAll(polynomial, static value => (float)value);

        // The constant, then seven factors for each of three orders; those a piece leaves out are zero.
        var factors = new float[1 + 3 * 7];
        factors[0] = (float)piece.Constant;
        for (var order = 0; order < piece.Regression.Length; ++order)
          for (var i = 0; i < 7; ++i)
            factors[1 + 7 * order + i] = (float)piece.Regression[order][i];
        return factors;
      });
    }

    /// <summary>Scales a row of codes to the signal and keeps it between the first and the last pivot.</summary>
    internal void Clamp(Span<float> codes) {
      var (low, high) = (this._pivots[0], Math.Max(this._pivots[0], this._pivots[^1]));
      foreach (ref var code in codes)
        code = Math.Clamp(code * this._scale, low, high);
    }

    internal void Apply(
      ReadOnlySpan<float> own, ReadOnlySpan<float> first, ReadOnlySpan<float> second, ReadOnlySpan<float> third, Span<float> target) {
      for (var x = 0; x < target.Length; ++x) {
        var value = own[x];
        var piece = 0;
        while (piece < this._factors.Length - 1 && value >= this._pivots[piece + 1])
          ++piece;

        var f = this._factors[piece];
        target[x] = Math.Clamp(
          this._isRegression[piece] ? _Regress(f, first[x], second[x], third[x]) : (f[2] * value + f[1]) * value + f[0], 0, 1);
      }
    }

    private static float _Regress(float[] f, float a, float b, float c) {
      var (ab, ac, bc) = (a * b, a * c, b * c);
      var abc = ab * c;
      var (a2, b2, c2, ab2, ac2, bc2, abc2) = (a * a, b * b, c * c, ab * ab, ac * ac, bc * bc, abc * abc);
      return f[0]
        + f[1] * a + f[2] * b + f[3] * c + f[4] * ab + f[5] * ac + f[6] * bc + f[7] * abc
        + f[8] * a2 + f[9] * b2 + f[10] * c2 + f[11] * ab2 + f[12] * ac2 + f[13] * bc2 + f[14] * abc2
        + f[15] * a2 * a + f[16] * b2 * b + f[17] * c2 * c + f[18] * ab2 * ab + f[19] * ac2 * ac + f[20] * bc2 * bc + f[21] * abc2 * abc;
    }
  }
}
