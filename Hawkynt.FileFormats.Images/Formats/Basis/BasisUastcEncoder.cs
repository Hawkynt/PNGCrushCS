using System;
using System.IO;
using static FileFormat.Basis.BasisUastcTables;

namespace FileFormat.Basis;

/// <summary>
/// A small, deterministic UASTC LDR 4x4 encoder: solid blocks become mode 8; every other block tries one subset
/// with one plane (mode 0 for RGB, 10 for RGBA, 4-bit weights) and with two planes, each component in turn
/// taking the second (mode 6 for RGB, 11 for RGBA, 2-bit weights), and keeps the least squared error.
/// Endpoints come from each plane's principal axis, refined by least squares; every texel then takes the
/// weight nearest to it. The bit packing is
/// <c>pack_uastc</c> from basis_universal's <c>encoder/basisu_uastc_enc.cpp</c> (Apache-2.0). Transcoder hints (BC1,
/// ETC1, ETC2 alpha) carry neutral values: they only steer transcoding to other GPU formats, not RGBA decoding.
/// </summary>
internal static class BasisUastcEncoder {

  private const int _MODE_RGB = 0;
  private const int _MODE_RGBA = 10;
  private const int _MODE_SOLID = 8;
  private const int _MODE_RGB_DUAL = 6;
  private const int _MODE_RGBA_DUAL = 11;
  private const int _REFINE_PASSES = 3;

  // Per endpoint range: the BISE values ordered by the 8-bit endpoint they stand for.
  private static readonly (byte Unquant, byte Value)[][] _SortedLevels = _BuildSortedLevels();

  /// <summary>Encodes an RGBA32 image into UASTC blocks, row by row, edge texels repeated into partial blocks.</summary>
  public static byte[] EncodeImage(ReadOnlySpan<byte> rgba, int width, int height) {
    if (width <= 0 || height <= 0)
      throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
    if (rgba.Length < (long)width * height * 4)
      throw new ArgumentException("Pixel buffer is shorter than width * height * 4.", nameof(rgba));

    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;
    var output = new byte[blocksX * blocksY * 16];
    Span<byte> texels = stackalloc byte[64];
    for (var by = 0; by < blocksY; ++by)
    for (var bx = 0; bx < blocksX; ++bx) {
      for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x) {
        var sx = Math.Min(bx * 4 + x, width - 1);
        var sy = Math.Min(by * 4 + y, height - 1);
        rgba.Slice((sy * width + sx) * 4, 4).CopyTo(texels[((y * 4 + x) * 4)..]);
      }

      EncodeBlock(texels, output.AsSpan((by * blocksX + bx) * 16, 16));
    }

    return output;
  }

  /// <summary>Encodes 16 RGBA texels (row-major) into one 16-byte UASTC block.</summary>
  public static void EncodeBlock(ReadOnlySpan<byte> texels, Span<byte> block) {
    block[..16].Clear();
    if (_IsSolid(texels)) {
      _PackSolid(texels, block);
      return;
    }

    var opaque = true;
    for (var i = 0; i < 16 && opaque; ++i)
      opaque = texels[i * 4 + 3] == 255;

    var comps = opaque ? 3 : 4;

    // One plane: every component follows the same weights.
    var mode = opaque ? _MODE_RGB : _MODE_RGBA;
    Span<byte> endpoints = stackalloc byte[8];
    Span<byte> weights = stackalloc byte[32];
    var bestError = _FitSubset(texels, comps, ModeEndpointRanges[mode], ModeWeightBits[mode], endpoints, weights);
    var bestMode = mode;
    var bestCcs = 0;

    // Two planes: one component (the "ccs") gets weights of its own, which is what a block holding two
    // independent gradients needs.
    var dualMode = opaque ? _MODE_RGB_DUAL : _MODE_RGBA_DUAL;
    Span<byte> dualEndpoints = stackalloc byte[8];
    Span<byte> dualWeights = stackalloc byte[32];
    Span<byte> planeTexels = stackalloc byte[64];
    Span<byte> planeEndpoints = stackalloc byte[8];
    Span<byte> planeWeights = stackalloc byte[16];
    Span<int> channels = stackalloc int[4];
    for (var ccs = 0; ccs < comps && bestError > 0; ++ccs) {
      long error = 0;
      for (var plane = 0; plane < 2; ++plane) {
        // Gather the plane's components into the leading channels, fit them, scatter the endpoints back.
        var count = 0;
        for (var c = 0; c < comps; ++c)
          if ((c == ccs) == (plane == 1))
            channels[count++] = c;

        planeTexels.Clear();
        for (var i = 0; i < 16; ++i)
          for (var k = 0; k < count; ++k)
            planeTexels[i * 4 + k] = texels[i * 4 + channels[k]];

        error += _FitSubset(planeTexels, count, ModeEndpointRanges[dualMode], ModeWeightBits[dualMode], planeEndpoints, planeWeights);
        for (var k = 0; k < count; ++k) {
          dualEndpoints[channels[k] * 2] = planeEndpoints[k * 2];
          dualEndpoints[channels[k] * 2 + 1] = planeEndpoints[k * 2 + 1];
        }

        for (var i = 0; i < 16; ++i)
          dualWeights[i * 2 + plane] = planeWeights[i];
      }

      if (error < bestError) {
        bestError = error;
        bestMode = dualMode;
        bestCcs = ccs;
        dualEndpoints.CopyTo(endpoints);
        dualWeights.CopyTo(weights);
      }
    }

    _Pack(bestMode, comps, endpoints, weights, bestCcs, block);
  }

  private static bool _IsSolid(ReadOnlySpan<byte> texels) {
    for (var i = 1; i < 16; ++i)
      if (texels[i * 4] != texels[0] || texels[i * 4 + 1] != texels[1] || texels[i * 4 + 2] != texels[2] || texels[i * 4 + 3] != texels[3])
        return false;
    return true;
  }

  // Mode 8: the colour, then the ETC1 hint (differential, table 0, selector 0, the colour in 5:5:5).
  private static void _PackSolid(ReadOnlySpan<byte> texels, Span<byte> block) {
    var bitOffset = 0;
    _WriteBits(block, ref bitOffset, ModeHuffCodes[_MODE_SOLID * 2], (int)ModeHuffCodes[_MODE_SOLID * 2 + 1]);
    for (var c = 0; c < 4; ++c)
      _WriteBits(block, ref bitOffset, texels[c], 8);

    _WriteBits(block, ref bitOffset, 1, 1);
    _WriteBits(block, ref bitOffset, 0, 3);
    _WriteBits(block, ref bitOffset, 0, 2);
    for (var c = 0; c < 3; ++c)
      _WriteBits(block, ref bitOffset, (uint)((texels[c] * 31 + 127) / 255), 5);
  }

  // Chooses the endpoints (BISE values, low/high interleaved per component) and weights for a one-subset block.
  private static long _FitSubset(ReadOnlySpan<byte> texels, int comps, int range, int weightBits, Span<byte> endpoints, Span<byte> weights) {
    Span<double> mean = stackalloc double[4];
    for (var i = 0; i < 16; ++i)
      for (var c = 0; c < comps; ++c)
        mean[c] += texels[i * 4 + c];
    for (var c = 0; c < comps; ++c)
      mean[c] /= 16;

    Span<double> axis = stackalloc double[4];
    _PrincipalAxis(texels, comps, mean, axis);

    var tMin = double.MaxValue;
    var tMax = double.MinValue;
    for (var i = 0; i < 16; ++i) {
      var t = 0.0;
      for (var c = 0; c < comps; ++c)
        t += (texels[i * 4 + c] - mean[c]) * axis[c];
      tMin = Math.Min(tMin, t);
      tMax = Math.Max(tMax, t);
    }

    Span<double> low = stackalloc double[4];
    Span<double> high = stackalloc double[4];
    for (var c = 0; c < comps; ++c) {
      low[c] = mean[c] + axis[c] * tMin;
      high[c] = mean[c] + axis[c] * tMax;
    }

    Span<byte> candidate = stackalloc byte[8];
    Span<byte> candidateWeights = stackalloc byte[16];
    var bestError = long.MaxValue;
    for (var pass = 0; pass <= _REFINE_PASSES; ++pass) {
      for (var c = 0; c < comps; ++c) {
        candidate[c * 2] = _Quantize(low[c], range);
        candidate[c * 2 + 1] = _Quantize(high[c], range);
      }

      var error = _AssignWeights(texels, comps, range, weightBits, candidate, candidateWeights);
      if (error < bestError) {
        bestError = error;
        candidate[..(comps * 2)].CopyTo(endpoints);
        candidateWeights.CopyTo(weights);
      }

      if (error == 0 || !_LeastSquares(texels, comps, weightBits, candidateWeights, low, high))
        break;
    }

    return bestError;
  }

  // Power iteration on the covariance matrix; falls back to the luminance-ish diagonal for flat blocks.
  private static void _PrincipalAxis(ReadOnlySpan<byte> texels, int comps, ReadOnlySpan<double> mean, Span<double> axis) {
    Span<double> cov = stackalloc double[16];
    for (var i = 0; i < 16; ++i)
      for (var a = 0; a < comps; ++a)
        for (var b = 0; b < comps; ++b)
          cov[a * 4 + b] += (texels[i * 4 + a] - mean[a]) * (texels[i * 4 + b] - mean[b]);

    for (var c = 0; c < comps; ++c)
      axis[c] = 1;

    Span<double> next = stackalloc double[4];
    for (var iteration = 0; iteration < 8; ++iteration) {
      var length = 0.0;
      for (var a = 0; a < comps; ++a) {
        next[a] = 0;
        for (var b = 0; b < comps; ++b)
          next[a] += cov[a * 4 + b] * axis[b];
        length += next[a] * next[a];
      }

      if (length < 1e-12)
        break;

      length = Math.Sqrt(length);
      for (var c = 0; c < comps; ++c)
        axis[c] = next[c] / length;
    }

    var norm = 0.0;
    for (var c = 0; c < comps; ++c)
      norm += axis[c] * axis[c];
    norm = Math.Sqrt(norm);
    for (var c = 0; c < comps; ++c)
      axis[c] /= norm;
  }

  // Gives each texel the weight whose interpolated colour is nearest; returns the summed squared error.
  private static long _AssignWeights(ReadOnlySpan<byte> texels, int comps, int range, int weightBits, ReadOnlySpan<byte> endpoints, Span<byte> weights) {
    var levels = 1 << weightBits;
    var table = WeightTable(weightBits);
    var unquant = Unquant[range];
    Span<int> colors = stackalloc int[32 * 4];
    for (var level = 0; level < levels; ++level)
      for (var c = 0; c < comps; ++c)
        colors[level * 4 + c] = Interpolate(unquant[endpoints[c * 2]], unquant[endpoints[c * 2 + 1]], table[level], false);

    long total = 0;
    for (var i = 0; i < 16; ++i) {
      var best = int.MaxValue;
      var bestLevel = 0;
      for (var level = 0; level < levels; ++level) {
        var error = 0;
        for (var c = 0; c < comps; ++c) {
          var d = texels[i * 4 + c] - colors[level * 4 + c];
          error += d * d;
        }

        if (error < best) {
          best = error;
          bestLevel = level;
        }
      }

      weights[i] = (byte)bestLevel;
      total += best;
    }

    return total;
  }

  // Solves for the endpoints that best reproduce the texels under the given weights; false when degenerate.
  private static bool _LeastSquares(ReadOnlySpan<byte> texels, int comps, int weightBits, ReadOnlySpan<byte> weights, Span<double> low, Span<double> high) {
    var table = WeightTable(weightBits);
    double aa = 0, ab = 0, bb = 0;
    Span<double> ax = stackalloc double[4];
    Span<double> bx = stackalloc double[4];
    for (var i = 0; i < 16; ++i) {
      var w = table[weights[i]] / 64.0;
      var a = 1 - w;
      aa += a * a;
      ab += a * w;
      bb += w * w;
      for (var c = 0; c < comps; ++c) {
        ax[c] += a * texels[i * 4 + c];
        bx[c] += w * texels[i * 4 + c];
      }
    }

    var det = aa * bb - ab * ab;
    if (Math.Abs(det) < 1e-9)
      return false;

    for (var c = 0; c < comps; ++c) {
      low[c] = (bb * ax[c] - ab * bx[c]) / det;
      high[c] = (aa * bx[c] - ab * ax[c]) / det;
    }

    return true;
  }

  // The BISE value of the range whose 8-bit endpoint is nearest to the wanted value (ties go to the lower one).
  private static byte _Quantize(double value, int range) {
    var target = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
    var levels = _SortedLevels[range];
    var best = levels[0];
    foreach (var level in levels)
      if (Math.Abs(level.Unquant - target) < Math.Abs(best.Unquant - target))
        best = level;
    return best.Value;
  }

  // pack_uastc for the one-subset modes: 0 and 10 (one plane), 6 and 11 (two planes, weights interleaved per texel).
  private static void _Pack(int mode, int comps, ReadOnlySpan<byte> endpointsIn, ReadOnlySpan<byte> weightsIn, int ccs, Span<byte> block) {
    var planes = ModePlanes[mode];
    Span<byte> endpoints = stackalloc byte[8];
    Span<byte> weights = stackalloc byte[32];
    endpointsIn[..(comps * 2)].CopyTo(endpoints);
    weightsIn[..(16 * planes)].CopyTo(weights);

    var weightBits = ModeWeightBits[mode];

    // The anchor (texel 0) weight's top bit is implied zero in each plane: where it is set, invert that
    // plane's weights and swap the endpoints of the components the plane drives.
    for (var plane = 0; plane < planes; ++plane) {
      if ((weights[plane] & (1 << (weightBits - 1))) == 0)
        continue;

      for (var i = 0; i < 16; ++i)
        weights[i * planes + plane] = (byte)((1 << weightBits) - 1 - weights[i * planes + plane]);
      for (var c = 0; c < comps; ++c)
        if (planes == 1 || (c == ccs ? 1 : 0) == plane)
          (endpoints[c * 2], endpoints[c * 2 + 1]) = (endpoints[c * 2 + 1], endpoints[c * 2]);
    }

    var bitOffset = 0;
    _WriteBits(block, ref bitOffset, ModeHuffCodes[mode * 2], (int)ModeHuffCodes[mode * 2 + 1]);

    if (ModeHasBc1Hint0[mode] != 0)
      _WriteBits(block, ref bitOffset, 0, 1);
    if (ModeHasBc1Hint1[mode] != 0)
      _WriteBits(block, ref bitOffset, 0, 1);

    // ETC1 flip, differential, the two intensity tables, then the bias where the mode has one.
    _WriteBits(block, ref bitOffset, 0, 1);
    _WriteBits(block, ref bitOffset, 1, 1);
    _WriteBits(block, ref bitOffset, 0, 3);
    _WriteBits(block, ref bitOffset, 0, 3);
    if (ModeHasEtc1Bias[mode] != 0)
      _WriteBits(block, ref bitOffset, 0, 5);

    // ETC2 EAC alpha hint: table 0, multiplier 1 (pack_uastc requires a non-zero multiplier).
    if (ModeHasAlpha[mode] != 0)
      _WriteBits(block, ref bitOffset, 1 << 4, 8);

    if (planes == 2)
      _WriteBits(block, ref bitOffset, (uint)ccs, 2);

    var totalValues = comps * 2;
    var range = ModeEndpointRanges[mode];
    var epBits = BiseRanges[range * 3];
    var epTrits = BiseRanges[range * 3 + 1];
    var epQuints = BiseRanges[range * 3 + 2];

    Span<uint> bitValues = stackalloc uint[18];
    Span<uint> tqValues = stackalloc uint[8];
    var totalTq = 0;
    uint tqAccum = 0;
    uint tqMul = 1;
    for (var i = 0; i < totalValues; ++i) {
      uint val = endpoints[i];
      bitValues[i] = val & ((1u << epBits) - 1);
      var tq = val >> epBits;
      if (epTrits != 0) {
        tqAccum += tq * tqMul;
        tqMul *= 3;
        if (tqMul == 243) {
          tqValues[totalTq++] = tqAccum;
          tqAccum = 0;
          tqMul = 1;
        }
      } else if (epQuints != 0) {
        tqAccum += tq * tqMul;
        tqMul *= 5;
        if (tqMul == 125) {
          tqValues[totalTq++] = tqAccum;
          tqAccum = 0;
          tqMul = 1;
        }
      }
    }

    for (var i = 0; i < totalTq; ++i)
      _WriteBits(block, ref bitOffset, tqValues[i], epTrits != 0 ? 8 : 7);

    if (tqMul > 1) {
      var bits = epTrits != 0
        ? tqMul switch { 3 => 2, 9 => 4, 27 => 5, _ => 7 }
        : tqMul == 5 ? 3 : 5;
      _WriteBits(block, ref bitOffset, tqAccum, bits);
    }

    for (var i = 0; i < totalValues; ++i)
      _WriteBits(block, ref bitOffset, bitValues[i], epBits);

    for (var i = 0; i < 16 * planes; ++i)
      _WriteBits(block, ref bitOffset, weights[i], i / planes == 0 ? weightBits - 1 : weightBits);

    if (bitOffset > 128)
      throw new InvalidDataException("UASTC block overflowed 128 bits.");
  }

  // uastc_write_bits: LSB-first into the block.
  private static void _WriteBits(Span<byte> buffer, ref int bitOffset, uint code, int codeSize) {
    while (codeSize > 0) {
      var byteBitOffset = bitOffset & 7;
      var bitsToWrite = Math.Min(codeSize, 8 - byteBitOffset);
      buffer[bitOffset >> 3] |= (byte)(code << byteBitOffset);
      code >>= bitsToWrite;
      codeSize -= bitsToWrite;
      bitOffset += bitsToWrite;
    }
  }

  private static (byte Unquant, byte Value)[][] _BuildSortedLevels() {
    var result = new (byte, byte)[TotalAstcRanges][];
    for (var range = 0; range < TotalAstcRanges; ++range) {
      var levels = Levels(range);
      var entries = new (byte Unquant, byte Value)[levels];
      for (var v = 0; v < levels; ++v)
        entries[v] = (Unquant[range][v], (byte)v);
      Array.Sort(entries, static (a, b) => a.Unquant != b.Unquant ? a.Unquant.CompareTo(b.Unquant) : a.Value.CompareTo(b.Value));
      result[range] = entries;
    }

    return result;
  }
}
