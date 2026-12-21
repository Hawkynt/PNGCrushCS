using System;

namespace FileFormat.Codecs.Vssv;

/// <summary>Spatial and motion-compensated prediction of the macroblock layer (SPEC.md §3.5 to §3.7).</summary>
internal static class VssvPrediction {

  /// <summary>Partition sizes by mode: 16x16, 16x8, 8x16, 8x8, 8x4, 4x8, 4x4.</summary>
  internal static readonly (int Width, int Height)[] Partitions = [(16, 16), (16, 8), (8, 16), (8, 8), (8, 4), (4, 8), (4, 4)];

  internal const int Median = -1;
  private const int _LEFT = 0;
  private const int _ABOVE = 1;
  private const int _ABOVE_RIGHT = 2;
  private const int _ABOVE_LEFT = 3;

  /// <summary>Which candidate predicts block k of a partition mode; everything not listed takes the median.</summary>
  private static readonly sbyte[][] _Selector = _BuildSelector();

  private static sbyte[][] _BuildSelector() {
    var table = new sbyte[16][];
    for (var k = 0; k < table.Length; ++k) {
      table[k] = new sbyte[7];
      table[k].AsSpan().Fill(Median);
    }
    table[0][1] = _LEFT;
    table[0][2] = _ABOVE;
    table[1][1] = _ABOVE_RIGHT;
    table[1][2] = _LEFT;
    table[1][4] = _LEFT;
    table[3][4] = _LEFT;
    table[4][5] = _ABOVE;
    table[5][4] = _LEFT;
    table[5][5] = _ABOVE;
    table[6][5] = _ABOVE;
    table[7][4] = _LEFT;
    table[7][5] = _ABOVE;
    return table;
  }

  internal static int Selector(int block, int mode) => _Selector[block][mode];

  private static int _Median(int a, int b, int c) {
    if (c < a)
      return a < b ? a : b < c ? c : b;
    return c < b ? c : b < a ? a : b;
  }

  /// <summary>
  /// Predicts the vector of a block at 4x4-grid position (<paramref name="gx"/>, <paramref name="gy"/>)
  /// that is <paramref name="width4"/> grid cells wide, from the vector field of the current frame.
  /// </summary>
  internal static (int X, int Y) PredictVector((int X, int Y)[] field, int fieldWidth, int gx, int gy, int width4, int selector) {
    (int X, int Y) a, b, c, d;
    if (gx == 0 && gy == 0)
      a = b = c = d = (0, 0);
    else if (gx == 0) {
      var row = (gy - 1) * fieldWidth;
      a = field[row + width4 - 1];
      b = field[row];
      c = width4 == fieldWidth - 1 ? field[row + 1] : a;
      d = a;
    } else if (gy == 0)
      a = b = c = d = field[gx - 1];
    else {
      var up = (gy - 1) * fieldWidth;
      a = field[gy * fieldWidth + gx - 1];
      b = field[up + gx];
      c = gx + width4 < fieldWidth - 1 ? field[up + gx + width4] : field[up + gx + width4 - 1];
      d = field[up + gx - 1];
    }

    return selector switch {
      _LEFT => a,
      _ABOVE => b,
      _ABOVE_RIGHT => c,
      _ABOVE_LEFT => d,
      _ => (_Median(a.X, b.X, c.X), _Median(a.Y, b.Y, c.Y)),
    };
  }

  /// <summary>
  /// Half-pel luma motion compensation of a <paramref name="width"/> x <paramref name="height"/> block
  /// at half-pel position (<paramref name="hx"/>, <paramref name="hy"/>), edges clamped, into
  /// <paramref name="target"/> at <paramref name="offset"/> with row pitch <paramref name="pitch"/>.
  /// </summary>
  internal static void CompensateLuma(byte[] source, int planeWidth, int planeHeight, int hx, int hy, int width, int height,
    int[] target, int offset, int pitch) {
    var ix = hx >> 1;
    var iy = hy >> 1;
    var fx = hx & 1;
    var fy = hy & 1;
    Span<int> columns = stackalloc int[width + 1];
    for (var i = 0; i <= width; ++i)
      columns[i] = Math.Clamp(ix + i, 0, planeWidth - 1);
    for (var j = 0; j < height; ++j) {
      var r0 = Math.Clamp(iy + j, 0, planeHeight - 1) * planeWidth;
      var r1 = Math.Clamp(iy + j + 1, 0, planeHeight - 1) * planeWidth;
      var o = offset + j * pitch;
      for (var i = 0; i < width; ++i) {
        int a = source[r0 + columns[i]];
        target[o + i] = (fx, fy) switch {
          (0, 0) => a,
          (1, 0) => (a + source[r0 + columns[i + 1]] + 1) >> 1,
          (0, _) => (a + source[r1 + columns[i]] + 1) >> 1,
          _ => (a + source[r1 + columns[i]] + source[r0 + columns[i + 1]] + source[r1 + columns[i + 1]] + 2) >> 2,
        };
      }
    }
  }

  /// <summary>Quarter-pel chroma motion compensation with bilinear weights, edges clamped.</summary>
  internal static void CompensateChroma(byte[] source, int planeWidth, int planeHeight, int px, int py, int width, int height,
    int[] target, int offset, int pitch) {
    var ix = px >> 2;
    var iy = py >> 2;
    var fx = px & 3;
    var fy = py & 3;
    var w00 = (4 - fx) * (4 - fy);
    var w10 = fx * (4 - fy);
    var w01 = (4 - fx) * fy;
    var w11 = fx * fy;
    Span<int> columns = stackalloc int[width + 1];
    for (var i = 0; i <= width; ++i)
      columns[i] = Math.Clamp(ix + i, 0, planeWidth - 1);
    for (var j = 0; j < height; ++j) {
      var r0 = Math.Clamp(iy + j, 0, planeHeight - 1) * planeWidth;
      var r1 = Math.Clamp(iy + j + 1, 0, planeHeight - 1) * planeWidth;
      var o = offset + j * pitch;
      for (var i = 0; i < width; ++i)
        target[o + i] = fx == 0 && fy == 0
          ? source[r0 + columns[i]]
          : (w00 * source[r0 + columns[i]] + w10 * source[r0 + columns[i + 1]] + w01 * source[r1 + columns[i]]
            + w11 * source[r1 + columns[i + 1]] + 8) >> 4;
    }
  }

  /// <summary>
  /// Reads the intra edges of the block at (<paramref name="x"/>, <paramref name="y"/>): the row above
  /// and the column to the left, 128 at the picture's top and left border.
  /// </summary>
  internal static void Edges(byte[] plane, int planeWidth, int x, int y, int n, Span<int> top, Span<int> left) {
    for (var i = 0; i < n; ++i) {
      top[i] = y == 0 ? 128 : plane[(y - 1) * planeWidth + x + i];
      left[i] = x == 0 ? 128 : plane[(y + i) * planeWidth + x - 1];
    }
  }

  /// <summary>The eight spatial predictions of an n x n block (n = 16 luma, 8 chroma) into <paramref name="target"/>, row pitch n.</summary>
  internal static void Intra(int mode, ReadOnlySpan<int> top, ReadOnlySpan<int> left, int n, Span<int> target) {
    var half = n / 2;
    var dc = 0;
    if (mode == 4) {
      for (var i = 0; i < n; ++i)
        dc += top[i] + left[i];
      dc = (dc + n) >> (n == 16 ? 5 : 4);
    }

    for (var y = 0; y < n; ++y)
      for (var x = 0; x < n; ++x)
        target[y * n + x] = mode switch {
          0 => top[x],
          1 => left[y],
          2 => (x < half) == (y < half) ? (left[y] + top[x] + 1) >> 1 : y < half ? top[x] : left[y],
          3 => (left[y] + top[x] + 1) >> 1,
          4 => dc,
          5 => y < half ? top[x] : left[y],
          6 => x < half ? left[y] : top[y],
          _ => (top[x] * (n - y) + left[y] * (n - x) + ((2 * n - x - y + 1) >> 1)) / (2 * n - x - y),
        };
  }
}

/// <summary>Coefficient coding and residual reconstruction of the macroblock layer (SPEC.md §3.8, §3.9).</summary>
internal static class VssvResidual {

  /// <summary>Decodes the levels of one n x n block (n = 8 or 4) into <paramref name="levels"/>, raster order.</summary>
  internal static void Decode(ref VssvRangeDecoder decoder, VssvModels models, int set, int n, scoped Span<int> levels) {
    var scan = n == 8 ? VssvTables.Scan8 : VssvTables.Scan4;
    var neighbours = n == 8 ? VssvTables.Neighbours8 : VssvTables.Neighbours4;
    var classes = n == 8 ? models.Level8[set] : models.Level4[set];
    var magnitudes = n == 8 ? models.Magnitude8[set] : models.Magnitude4[set];
    levels[..(n * n)].Clear();
    Span<bool> flagged = stackalloc bool[n * n];
    foreach (var p in scan) {
      var context = 0;
      foreach (var (position, weight) in neighbours[p])
        if (flagged[position])
          context += weight;

      var kind = decoder.Decode(classes[context][p]);
      if (kind == VssvModels.EndOfBlock)
        break;
      if (kind == 0)
        continue;

      flagged[p] = true;
      var positive = decoder.DecodeBits(1) != 0;
      var magnitude = 1;
      if (kind == 2) {
        var j = decoder.Decode(magnitudes[n == 8 ? VssvTables.MagnitudeClass8[p] : p]);
        magnitude = VssvTables.MagnitudeBase[j] + (VssvTables.MagnitudeBits[j] != 0 ? decoder.DecodeBits(VssvTables.MagnitudeBits[j]) : 0);
      }
      levels[p] = positive ? magnitude : -magnitude;
    }
  }

  /// <summary>Codes the levels of one block; where end of block has no probability left, zeros are written instead.</summary>
  internal static void Encode(VssvRangeEncoder encoder, VssvModels models, int set, int n, ReadOnlySpan<int> levels) {
    var scan = n == 8 ? VssvTables.Scan8 : VssvTables.Scan4;
    var neighbours = n == 8 ? VssvTables.Neighbours8 : VssvTables.Neighbours4;
    var classes = n == 8 ? models.Level8[set] : models.Level4[set];
    var magnitudes = n == 8 ? models.Magnitude8[set] : models.Magnitude4[set];
    var last = -1;
    for (var z = 0; z < n * n; ++z)
      if (levels[scan[z]] != 0)
        last = z;

    Span<bool> flagged = stackalloc bool[n * n];
    for (var z = 0; z < n * n; ++z) {
      int p = scan[z];
      var context = 0;
      foreach (var (position, weight) in neighbours[p])
        if (flagged[position])
          context += weight;

      var model = classes[context][p];
      if (z > last) {
        if (model.Frequencies[Array.IndexOf(model.Symbols, VssvModels.EndOfBlock)] != 0) {
          encoder.Encode(model, VssvModels.EndOfBlock);
          return;
        }
        encoder.Encode(model, 0);
        continue;
      }

      var value = levels[p];
      if (value == 0) {
        encoder.Encode(model, 0);
        continue;
      }

      flagged[p] = true;
      var magnitude = Math.Abs(value);
      encoder.Encode(model, magnitude == 1 ? 1 : 2);
      encoder.EncodeBits(value > 0 ? 1 : 0, 1);
      if (magnitude == 1)
        continue;
      var j = VssvTables.MagnitudeBase.Length - 1;
      while (VssvTables.MagnitudeBase[j] > magnitude)
        --j;
      encoder.Encode(magnitudes[n == 8 ? VssvTables.MagnitudeClass8[p] : p], j);
      if (VssvTables.MagnitudeBits[j] != 0)
        encoder.EncodeBits(magnitude - VssvTables.MagnitudeBase[j], VssvTables.MagnitudeBits[j]);
    }
  }

  /// <summary>Dequantises and inverse transforms one block of levels into a residual, raster order.</summary>
  internal static void Reconstruct(ReadOnlySpan<int> levels, int n, int quantiser, Span<int> residual) {
    var shift = VssvTables.DequantiserShift[quantiser];
    long scale = VssvTables.DequantiserScale[quantiser];
    Span<int> block = stackalloc int[n * n];
    for (var i = 0; i < n * n; ++i)
      block[i] = (short)(levels[i] << shift);

    Span<int> line = stackalloc int[n];
    for (var r = 0; r < n; ++r)
      _Transform(block.Slice(r * n, n), 1, n, 0x200, 10);
    for (var c = 0; c < n; ++c) {
      for (var r = 0; r < n; ++r)
        line[r] = block[r * n + c];
      _Transform(line, 1, n, 0x2000, 14);
      for (var r = 0; r < n; ++r) {
        var v = line[r];
        var a = scale * v + (v > 0 ? 0x80000 : -0x80000);
        residual[r * n + c] = (short)(a / (1 << 20));
      }
    }
  }

  /// <summary>One in-place inverse transform of n = 8 or 4 entries, each result rounded, shifted and cut to 16 bits.</summary>
  private static void _Transform(Span<int> x, int stride, int n, int round, int shift) {
    if (n == 8) {
      int x0 = x[0], x1 = x[stride], x2 = x[2 * stride], x3 = x[3 * stride];
      int x4 = x[4 * stride], x5 = x[5 * stride], x6 = x[6 * stride], x7 = x[7 * stride];
      var e0 = (x0 + x4) * 1448;
      var e1 = (x0 - x4) * 1448;
      var e2 = x2 * 1892 + x6 * 784;
      var e3 = x2 * 784 - x6 * 1892;
      var o0 = x1 * 2009 + x3 * 1703 + x5 * 1138 + x7 * 400;
      var o1 = x1 * 1703 - x3 * 400 - x5 * 2009 - x7 * 1138;
      var o2 = x1 * 1138 - x3 * 2009 + x5 * 400 + x7 * 1703;
      var o3 = x1 * 400 - x3 * 1138 + x5 * 1703 - x7 * 2009;
      int a0 = e0 + e2, a1 = e1 + e3, a2 = e1 - e3, a3 = e0 - e2;
      x[0] = (short)((a0 + o0 + round) >> shift);
      x[stride] = (short)((a1 + o1 + round) >> shift);
      x[2 * stride] = (short)((a2 + o2 + round) >> shift);
      x[3 * stride] = (short)((a3 + o3 + round) >> shift);
      x[4 * stride] = (short)((a3 - o3 + round) >> shift);
      x[5 * stride] = (short)((a2 - o2 + round) >> shift);
      x[6 * stride] = (short)((a1 - o1 + round) >> shift);
      x[7 * stride] = (short)((a0 - o0 + round) >> shift);
    } else {
      int x0 = x[0], x1 = x[stride], x2 = x[2 * stride], x3 = x[3 * stride];
      var e0 = (x0 + x2) * 2048;
      var e1 = (x0 - x2) * 2048;
      var o0 = x1 * 2676 + x3 * 1108;
      var o1 = x1 * 1108 - x3 * 2676;
      x[0] = (short)((e0 + o0 + round) >> shift);
      x[stride] = (short)((e1 + o1 + round) >> shift);
      x[2 * stride] = (short)((e1 - o1 + round) >> shift);
      x[3 * stride] = (short)((e0 - o0 + round) >> shift);
    }
  }
}
