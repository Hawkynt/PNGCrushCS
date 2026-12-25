using System;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>The forward transforms matching <see cref="Rv60Transform"/>, for the encoder.</summary>
/// <remarks>
/// RealVideo 6 defines only its inverse transforms, which are integer approximations of DCTs with
/// slightly unequal row norms. The forward transform here is the exact inverse of that integer
/// matrix, evaluated in double precision, so that quantisation is the only loss.
/// </remarks>
internal sealed class Rv60ForwardTransform {

  private static readonly Rv60ForwardTransform?[] _Cache = new Rv60ForwardTransform?[17];

  private readonly int _size;
  private readonly double[,] _inverse;
  private readonly double _scale;

  private Rv60ForwardTransform(int size) {
    this._size = size;
    var (matrix, shift) = Rv60Transform.Basis(size);
    this._inverse = _Invert(matrix);
    this._scale = Math.Pow(2, 2 * shift);
  }

  internal static Rv60ForwardTransform For(int size) => _Cache[size] ??= new(size);

  /// <summary>Transforms a block of residuals into coefficients at the inverse transform's scale.</summary>
  internal void Apply(ReadOnlySpan<int> residual, Span<double> coefficients) {
    var n = this._size;
    var temp = new double[n * n];
    // C = 2^(2s) · A⁻¹ · R · A⁻ᵀ
    for (var k = 0; k < n; ++k)
      for (var x = 0; x < n; ++x) {
        var sum = 0d;
        for (var y = 0; y < n; ++y)
          sum += this._inverse[k, y] * residual[y * n + x];
        temp[k * n + x] = sum;
      }

    for (var k = 0; k < n; ++k)
      for (var l = 0; l < n; ++l) {
        var sum = 0d;
        for (var x = 0; x < n; ++x)
          sum += temp[k * n + x] * this._inverse[l, x];
        coefficients[k * n + l] = sum * this._scale;
      }
  }

  private static double[,] _Invert(double[,] matrix) {
    var n = matrix.GetLength(0);
    var a = (double[,])matrix.Clone();
    var result = new double[n, n];
    for (var i = 0; i < n; ++i)
      result[i, i] = 1;

    for (var column = 0; column < n; ++column) {
      var pivot = column;
      for (var row = column + 1; row < n; ++row)
        if (Math.Abs(a[row, column]) > Math.Abs(a[pivot, column]))
          pivot = row;

      for (var j = 0; j < n; ++j) {
        (a[column, j], a[pivot, j]) = (a[pivot, j], a[column, j]);
        (result[column, j], result[pivot, j]) = (result[pivot, j], result[column, j]);
      }

      var divisor = a[column, column];
      for (var j = 0; j < n; ++j) {
        a[column, j] /= divisor;
        result[column, j] /= divisor;
      }

      for (var row = 0; row < n; ++row) {
        if (row == column)
          continue;

        var factor = a[row, column];
        for (var j = 0; j < n; ++j) {
          a[row, j] -= factor * a[column, j];
          result[row, j] -= factor * result[column, j];
        }
      }
    }

    return result;
  }
}
