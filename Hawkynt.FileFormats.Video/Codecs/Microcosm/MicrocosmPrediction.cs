using System;

namespace FileFormat.Codecs;

/// <summary>
/// The spatial predictors and the colour transform of Microcosm: the table-driven median-edge
/// predictor in both directions, the adaptive predictor old streams may carry (decoding only), the
/// encoder's choice of table, and the reversible RGB transform.
/// </summary>
/// <remarks>
/// As written down in <c>microcosm-codec-spec.md</c>, sections "Prediction", "Colour transform" and
/// "Predictor table choice". Residuals and reconstruction wrap modulo the sample width, but every
/// neighbour comparison is made on the samples read as signed two's-complement values: that is how the
/// vendor compares them, and it changes the context of every sample at or above half the range.
/// </remarks>
internal static class MicrocosmPrediction {

  /// <summary>For each of the six table bytes in a plane header, the context it holds the choice for.</summary>
  private static readonly int[] _HeaderToContext = [7, 6, 3, 1, 4, 0];

  /// <summary>The table plane version 0x00010000 implies: the classic median-edge predictor.</summary>
  internal static readonly byte[] FixedTable = [3, 2, 0, 2, 0, 3];

  private static byte[]? _cost;

  /// <summary>A sample read as the signed value of its width.</summary>
  internal static int Signed(int value, int bits) => value >= 1 << (bits - 1) ? value - (1 << bits) : value;

  private static int _Context(int a, int b, int c) => (c < b ? 4 : 0) + (c < a ? 2 : 0) + (b < a ? 1 : 0);

  private static int _Candidate(int choice, int a, int b, int c) => choice switch {
    0 => a - c + b,
    1 => c,
    2 => b,
    _ => a,
  };

  private static int[] _Table(ReadOnlySpan<byte> header) {
    var table = new int[8];
    for (var k = 0; k < _HeaderToContext.Length; ++k)
      table[_HeaderToContext[k]] = header[k];
    return table;
  }

  /// <summary>Turns <paramref name="plane"/> into its residuals under the table in header order.</summary>
  public static ushort[] Forward(ReadOnlySpan<ushort> plane, int width, int height, int bits, ReadOnlySpan<byte> header) {
    var mask = (1 << bits) - 1;
    var table = _Table(header);
    var residual = new ushort[plane.Length];
    residual[0] = plane[0];
    for (var x = 1; x < width; ++x)
      residual[x] = (ushort)((plane[x] - plane[x - 1]) & mask);
    for (var y = 1; y < height; ++y) {
      var row = y * width;
      residual[row] = (ushort)((plane[row] - plane[row - width]) & mask);
      for (var x = 1; x < width; ++x) {
        var i = row + x;
        var a = Signed(plane[i - 1], bits);
        var b = Signed(plane[i - width], bits);
        var c = Signed(plane[i - width - 1], bits);
        residual[i] = (ushort)((plane[i] - _Candidate(table[_Context(a, b, c)], a, b, c)) & mask);
      }
    }

    return residual;
  }

  /// <summary>Reconstructs a plane in place from its residuals under the table in header order.</summary>
  public static void Inverse(Span<ushort> plane, int width, int height, int bits, ReadOnlySpan<byte> header) {
    var mask = (1 << bits) - 1;
    var table = _Table(header);
    for (var x = 1; x < width; ++x)
      plane[x] = (ushort)((plane[x] + plane[x - 1]) & mask);
    for (var y = 1; y < height; ++y) {
      var row = y * width;
      plane[row] = (ushort)((plane[row] + plane[row - width]) & mask);
      for (var x = 1; x < width; ++x) {
        var i = row + x;
        var a = Signed(plane[i - 1], bits);
        var b = Signed(plane[i - width], bits);
        var c = Signed(plane[i - width - 1], bits);
        plane[i] = (ushort)((plane[i] + _Candidate(table[_Context(a, b, c)], a, b, c)) & mask);
      }
    }
  }

  /// <summary>
  /// Reconstructs a plane of version 0x00010001 in place: per sample the candidate with the smallest
  /// running error sum in one of three contexts. No known encoder writes it.
  /// </summary>
  public static void InverseAdaptive(Span<ushort> plane, int width, int height, int bits) {
    var mask = (1 << bits) - 1;
    Span<uint> errors = stackalloc uint[12];
    Span<long> candidates = stackalloc long[4];
    for (var x = 1; x < width; ++x)
      plane[x] = (ushort)((plane[x] + plane[x - 1]) & mask);
    for (var y = 1; y < height; ++y) {
      var row = y * width;
      plane[row] = (ushort)((plane[row] + plane[row - width]) & mask);
      for (var x = 1; x < width; ++x) {
        var i = row + x;
        var a = Signed(plane[i - 1], bits);
        var b = Signed(plane[i - width], bits);
        var c = Signed(plane[i - width - 1], bits);
        var context = c < b ? (b < a ? 1 : 2) : (c < a ? 0 : 2);
        var sums = errors.Slice(context * 4, 4);
        var best = 0;
        for (var k = 1; k < 4; ++k)
          if (sums[k] < sums[best])
            best = k;

        // The gradient stays untruncated for the error sums; only the prediction wraps.
        candidates[0] = (long)b - c + a;
        candidates[1] = c;
        candidates[2] = b;
        candidates[3] = a;
        var value = (int)((plane[i] + candidates[best]) & mask);
        plane[i] = (ushort)value;
        long sample = Signed(value, bits);
        for (var k = 0; k < 4; ++k) {
          var distance = Math.Abs(sample - candidates[k]);
          sums[k] = sums[k] < uint.MaxValue - distance ? (uint)(sums[k] + distance) : uint.MaxValue;
        }
      }
    }
  }

  /// <summary>
  /// The encoder's table: per context, the candidate with the smallest summed cost over all samples
  /// off the first row and column (first on ties), returned in header order.
  /// </summary>
  public static byte[] ChooseTable(ReadOnlySpan<ushort> plane, int width, int height, int bits) {
    var cost = _cost ??= _BuildCost();
    var mask = (1 << bits) - 1;
    var sums = new long[8 * 4];
    for (var y = 1; y < height; ++y) {
      var row = y * width;
      for (var x = 1; x < width; ++x) {
        var i = row + x;
        var sample = Signed(plane[i], bits);
        var a = Signed(plane[i - 1], bits);
        var b = Signed(plane[i - width], bits);
        var c = Signed(plane[i - width - 1], bits);
        var at = _Context(a, b, c) * 4;
        var gradient = Signed((a - c + b) & mask, bits);
        sums[at] += cost[Math.Abs(sample - gradient) & mask];
        sums[at + 1] += cost[Math.Abs(sample - c) & mask];
        sums[at + 2] += cost[Math.Abs(sample - b) & mask];
        sums[at + 3] += cost[Math.Abs(sample - a) & mask];
      }
    }

    var header = new byte[_HeaderToContext.Length];
    for (var k = 0; k < header.Length; ++k) {
      var at = _HeaderToContext[k] * 4;
      var best = 0;
      for (var j = 1; j < 4; ++j)
        if (sums[at + j] < sums[at + best])
          best = j;
      header[k] = (byte)best;
    }

    return header;
  }

  /// <summary>
  /// The vendor's cost of a difference d: sixteen times log2(d + 1), plus a half, truncated to a byte
  /// (the vendor converts with the FPU set to chop). No entry lies near a rounding boundary, so double
  /// precision reproduces the vendor table.
  /// </summary>
  private static byte[] _BuildCost() {
    var table = new byte[65536];
    var ln2 = Math.Log(2.0);
    for (var d = 0; d < table.Length; ++d)
      table[d] = unchecked((byte)(int)(Math.Log(d + 1.0) / ln2 * 16.0 + 0.5));
    return table;
  }

  /// <summary>R, G, B to the three transformed planes.</summary>
  public static (int P0, int P1, int P2) ForwardColour(int r, int g, int b, int bits) {
    var mask = (1 << bits) - 1;
    var p1 = (r - b) & mask;
    var p2 = (b - g + (Signed(p1, bits) >> 1)) & mask;
    var p0 = (g + (Signed(p2, bits) >> 1)) & mask;
    return (p0, p1, p2);
  }

  /// <summary>The three transformed planes back to R, G, B.</summary>
  public static (int R, int G, int B) InverseColour(int p0, int p1, int p2, int bits) {
    var mask = (1 << bits) - 1;
    var g = (p0 - (Signed(p2, bits) >> 1)) & mask;
    var b = (p2 - (Signed(p1, bits) >> 1) + g) & mask;
    var r = (p1 + b) & mask;
    return (r, g, b);
  }
}
