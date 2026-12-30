using System;
using System.IO;
using System.Threading.Tasks;
using FileFormat.Core;

namespace FileFormat.JpegXs;

/// <summary>The transforms between components (Annex F).</summary>
internal static class JpegXsColor {

  /// <summary>The position a component is registered at when it sits in the second column or row of a Bayer cell.</summary>
  private const ushort _HalfPeriod = 0x8000;

  public static void Inverse(int[][] planes, JpegXsHeader header) {
    switch (header.ColorTransform) {
      case JpegXsColorTransform.Reversible:
        _InverseReversible(planes[0], planes[1], planes[2], header.Width, header.Height);
        break;
      case JpegXsColorTransform.StarTetrix:
        _Tetrix(planes, header, 1);
        _Rotate(planes);
        break;
    }
  }

  public static void Forward(int[][] planes, JpegXsHeader header) {
    switch (header.ColorTransform) {
      case JpegXsColorTransform.Reversible:
        _ForwardReversible(planes[0], planes[1], planes[2]);
        break;
      case JpegXsColorTransform.StarTetrix:
        _Rotate(planes);
        _Tetrix(planes, header, -1);
        break;
    }
  }

  private static void _InverseReversible(int[] first, int[] second, int[] third, int width, int height) => Parallel.For(0, height, y => {
    var a = first.AsSpan(y * width, width);
    var b = second.AsSpan(y * width, width);
    var c = third.AsSpan(y * width, width);
    for (var x = 0; x < a.Length; ++x) {
      var green = a[x] - (b[x] + c[x] >> 2);
      a[x] = green + c[x];
      c[x] = green + b[x];
      b[x] = green;
    }
  });

  /// <summary>R, G, B become luma, blue − green and red − green.</summary>
  private static void _ForwardReversible(int[] first, int[] second, int[] third) {
    for (var i = 0; i < first.Length; ++i) {
      int red = first[i], green = second[i], blue = third[i];
      first[i] = red + 2 * green + blue >> 2;
      second[i] = blue - green;
      third[i] = red - green;
    }
  }

  /// <summary>The registered positions of the four components for every arrangement, X and Y in turn.</summary>
  private static ReadOnlySpan<byte> _Registered(RawCfaPattern pattern) => pattern switch {
    RawCfaPattern.Rggb => [0, 0, 1, 0, 0, 1, 1, 1],
    RawCfaPattern.Bggr => [1, 1, 1, 0, 0, 1, 0, 0],
    RawCfaPattern.Grbg => [1, 0, 0, 0, 1, 1, 0, 1],
    _ => [0, 1, 0, 0, 1, 1, 1, 0],
  };

  /// <summary>What the CRG marker says for an arrangement.</summary>
  public static ushort[] Registration(RawCfaPattern pattern) {
    var result = new ushort[8];
    for (var i = 0; i < result.Length; ++i)
      result[i] = (ushort)(_Registered(pattern)[i] * _HalfPeriod);
    return result;
  }

  /// <summary>The Bayer arrangement a CRG marker stands for.</summary>
  /// <exception cref="InvalidDataException">The positions are not those of a Bayer cell.</exception>
  public static RawCfaPattern Pattern(ushort[] registration) {
    foreach (var pattern in Enum.GetValues<RawCfaPattern>())
      if (registration.AsSpan().SequenceEqual(Registration(pattern)))
        return pattern;

    throw new InvalidDataException("The JPEG XS component registration is not that of a Bayer mosaic.");
  }

  /// <summary>Where in a cell a component sits.</summary>
  /// <remarks>
  /// The green samples decide: the components follow the cell row by row, mirrored when green comes
  /// first. The conformance streams keep to this for BGGR and GBRG too, where the registration
  /// names the places of red and blue the other way round.
  /// </remarks>
  private static (int Right, int Down) _Place(RawCfaPattern pattern, int component)
    => (pattern is RawCfaPattern.Rggb or RawCfaPattern.Bggr ? component & 1 : 1 - (component & 1), component >> 1);

  /// <summary>Puts the four planes of a Bayer picture back into the mosaic they were taken from.</summary>
  public static ushort[] Mosaic(ushort[][] planes, int width, int height, RawCfaPattern pattern) {
    var mosaic = new ushort[4 * width * height];
    for (var i = 0; i < 4; ++i) {
      var plane = planes[i];
      var (right, down) = _Place(pattern, i);
      Parallel.For(0, height, y => {
        var source = plane.AsSpan(y * width, width);
        var target = mosaic.AsSpan((2 * y + down) * 2 * width, 2 * width);
        for (var x = 0; x < source.Length; ++x)
          target[2 * x + right] = source[x];
      });
    }

    return mosaic;
  }

  /// <summary>Takes a mosaic apart into its four planes.</summary>
  public static ushort[][] Split(ushort[] mosaic, int width, int height, RawCfaPattern pattern) {
    var planes = new ushort[4][];
    for (var i = 0; i < 4; ++i) {
      var plane = planes[i] = new ushort[width * height];
      var (right, down) = _Place(pattern, i);
      Parallel.For(0, height, y => {
        var source = mosaic.AsSpan((2 * y + down) * 2 * width, 2 * width);
        var target = plane.AsSpan(y * width, width);
        for (var x = 0; x < target.Length; ++x)
          target[x] = source[2 * x + right];
      });
    }

    return planes;
  }

  /// <summary>The steps of Star-Tetrix between the planes in coded order: average, delta, luma and the two differences.</summary>
  /// <param name="direction">1 to undo the transform, −1 to apply it.</param>
  private static void _Tetrix(int[][] planes, JpegXsHeader header, int direction) {
    // While the transform runs, the components stand two places further, cyclically.
    int[] deltaX = new int[4], deltaY = new int[4], componentAt = new int[4];
    var pattern = Pattern(header.Registration!);
    for (var i = 0; i < 4; ++i) {
      (deltaX[i], deltaY[i]) = _Place(pattern, (i + 2) & 3);
      componentAt[2 * deltaY[i] + deltaX[i]] = i;
    }

    int width = header.Width, height = header.Height;
    var weight1 = 1 << header.TetrixExponent1;
    var weight2 = 1 << header.TetrixExponent2;
    var tetrix = new Tetrix(planes, width, height, header.TetrixReach == 3, deltaX, deltaY, componentAt);

    // A step reads only components that it does not write, so its lines are independent.
    void Step(int component, Func<int, int, int> change) => Parallel.For(0, height, y => {
      var line = planes[component].AsSpan(y * width, width);
      for (var x = 0; x < line.Length; ++x)
        line[x] += direction * change(x, y);
    });

    Action[] steps = [
      () => Step(0, (x, y) => -(tetrix.Diagonal(0, x, y) >> 3)),
      () => Step(3, (x, y) => tetrix.Diagonal(3, x, y) >> 2),
      () => Step(0, (x, y) => -(weight2 * tetrix.Beside(0, x, y) + weight1 * tetrix.Upright(0, x, y) >> 3)),
      () => Step(3, (x, y) => -(weight2 * tetrix.Upright(3, x, y) + weight1 * tetrix.Beside(3, x, y) >> 3)),
      () => Step(1, (x, y) => tetrix.Beside(1, x, y) + tetrix.Upright(1, x, y) >> 2),
      () => Step(2, (x, y) => tetrix.Beside(2, x, y) + tetrix.Upright(2, x, y) >> 2),
    ];
    if (direction < 0)
      Array.Reverse(steps);
    foreach (var step in steps)
      step();
  }

  private static void _Rotate(int[][] planes) {
    (planes[0], planes[2]) = (planes[2], planes[0]);
    (planes[1], planes[3]) = (planes[3], planes[1]);
  }

  /// <summary>Reaches the neighbours of a sample in the mosaic the four planes form.</summary>
  private readonly record struct Tetrix(
    int[][] Planes, int Width, int Height, bool WithinPair, int[] DeltaX, int[] DeltaY, int[] ComponentAt) {

    public int Beside(int component, int x, int y) => this._At(component, x, y, -1, 0) + this._At(component, x, y, 1, 0);
    public int Upright(int component, int x, int y) => this._At(component, x, y, 0, -1) + this._At(component, x, y, 0, 1);
    public int Diagonal(int component, int x, int y)
      => this._At(component, x, y, -1, -1) + this._At(component, x, y, 1, -1) + this._At(component, x, y, -1, 1) + this._At(component, x, y, 1, 1);

    private int _At(int component, int x, int y, int right, int down) {
      var column = 2 * x + this.DeltaX[component];
      var row = 2 * y + this.DeltaY[component];
      if (column + right < 0 || column + right >= 2 * this.Width)
        right = -right;
      if (row + down < 0 || row + down >= 2 * this.Height || this.WithinPair && (row + down) >> 1 != y)
        down = -down;

      column += right;
      row += down;
      return this.Planes[this.ComponentAt[(row & 1) * 2 + (column & 1)]][(row >> 1) * this.Width + (column >> 1)];
    }
  }
}
