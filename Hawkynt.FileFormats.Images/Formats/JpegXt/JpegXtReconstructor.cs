using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.JpegXt;

/// <summary>A reconstructed JPEG XT layer: interleaved samples at the precision its specification states.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Channels">One for grey, three for colour.</param>
/// <param name="Bits">Bits per integer sample; sixteen for half-float output.</param>
/// <param name="IsHalfFloat">Whether each sample is the bit pattern of an IEEE 754 binary16 value.</param>
/// <param name="Samples">The samples, row by row, channels interleaved.</param>
internal sealed record JpegXtPlane(int Width, int Height, int Channels, int Bits, bool IsHalfFloat, ushort[] Samples);

/// <summary>
/// Merges a legacy layer with its residual layer the way the integer profile of ISO/IEC 18477
/// does (part 3 Annex C, parts 6 and 8, profile C of part 7, and alpha by part 9).
/// </summary>
/// <remarks>
/// <para>
/// The legacy picture is reconstructed with four fractional bits, colour-converted with thirteen-bit
/// fixed-point factors, rounded to an integer and sent through the base lookup table (L); the
/// residual is reconstructed by the same inverse DCT or by plain dequantisation (DCT bypass), sent
/// through its own table (Q), colour-converted (R) and, where output clamps, through a second
/// table (R2) that also drops its fraction; the two are added around the output's mid level. Output
/// either clamps to its range or, for lossless coding, wraps around it; half-float output keeps
/// two's-complement integers internally and turns them into sign-and-magnitude bit patterns at the
/// end.
/// </para>
/// <para>
/// Every rounding point follows the reference software of ISO/IEC 18477-5 (studied as a
/// specification, not copied), since lossless coding depends on the decoder repeating the
/// encoder's arithmetic exactly. See SPEC.md for the formulas.
/// </para>
/// </remarks>
internal static class JpegXtReconstructor {

  private const int _ColorBits = 4;
  private const int _FixBits = 13;

  private static long _Fix(double x) => (long)(x * (1 << _FixBits) + 0.5);

  /// <summary>YCbCr to RGB, as the specification rounds its factors.</summary>
  private static readonly long[] _YCbCrToRgb = [
    _Fix(1.0), _Fix(0.0), _Fix(1.40200),
    _Fix(1.0), -_Fix(0.3441362861), -_Fix(0.7141362859),
    _Fix(1.0), _Fix(1.772), _Fix(0.0),
  ];

  private static readonly long[] _IdentityMatrix = [_Fix(1.0), 0, 0, 0, _Fix(1.0), 0, 0, 0, _Fix(1.0)];

  /// <summary>Tables a merging specification can refer to by index.</summary>
  internal sealed class Namespace {
    public Dictionary<int, JpegXtToneTable> Tones { get; } = [];
    public Dictionary<int, JpegXtCurve> Curves { get; } = [];
  }

  /// <summary>Reconstructs one layer.</summary>
  /// <param name="frame">The legacy layer.</param>
  /// <param name="residual">The residual layer, or null.</param>
  /// <param name="spec">The merging specification, or null for a plain JPEG layer.</param>
  /// <param name="tables">Lookup tables the specification may name.</param>
  /// <param name="adobeTransform">The Adobe APP14 transform flag of the legacy codestream, or -1.</param>
  public static JpegXtPlane Reconstruct(JpegXtFrame frame, JpegXtFrame? residual, JpegXtSpec? spec, Namespace tables, int adobeTransform) {
    var count = frame.Components.Length;
    if (count is 2 or 4)
      throw new NotSupportedException($"JPEG XT reconstruction of {count} components is not supported.");

    _RequireUnsampled(frame, "legacy");
    if (residual != null) {
      _RequireUnsampled(residual, "residual");
      if (spec == null)
        throw new InvalidDataException("JPEG XT residual layer has no merging specification.");
      if (residual.Components.Length != count || residual.Width != frame.Width || residual.Height != frame.Height)
        throw new InvalidDataException("JPEG XT residual layer does not match the legacy layer's geometry.");
    }

    if (spec != null) {
      if (spec.Unsupported.Count > 0)
        throw new NotSupportedException($"JPEG XT merging uses {spec.Unsupported[0]}; profiles A and B and free-form transformations are not supported.");
      if (frame.Precision != 8)
        throw new InvalidDataException("JPEG XT extension layers require an eight-bit legacy codestream.");
      if (spec.BaseDct == JpegXtDct.Integer)
        throw new NotSupportedException("JPEG XT legacy layer uses the integer-to-integer DCT of ISO/IEC 18477-8, which is not supported.");
      if (residual != null && spec.ResidualDct == JpegXtDct.Integer)
        throw new NotSupportedException("JPEG XT residual layer uses the integer-to-integer DCT of ISO/IEC 18477-8, which is not supported.");
      if (spec.CastToFloat && spec.ResidualBits != 8)
        throw new InvalidDataException("JPEG XT half-float output requires sixteen output bits.");
    }

    var extended = spec != null;
    var hidden = spec?.HiddenBits ?? 0;
    var dctBits = frame.Precision + hidden;
    var maxVal = (1L << dctBits) - 1;
    var dcShift = (maxVal + 1) >> 1;
    var outBits = frame.Precision + (spec?.ResidualBits ?? 0);
    var outMax = (1L << outBits) - 1;
    var outShift = (outMax + 1) >> 1;
    var clamp = !extended || spec!.Clamping;
    var toFloat = spec?.CastToFloat ?? false;

    var lTransform = _BaseTransform(spec, count, adobeTransform);
    var rTransform = JpegXtTransform.Zero;
    long rMax = 0, rDcShift = 0;
    var rBits = 0;
    if (residual != null) {
      rTransform = spec!.ResidualTransform;
      if (rTransform == JpegXtTransform.Undefined)
        rTransform = count == 1 ? JpegXtTransform.Identity : JpegXtTransform.YCbCr;
      if (rTransform is JpegXtTransform.Zero or JpegXtTransform.JpegLs)
        throw new InvalidDataException("JPEG XT residual transformation is invalid.");
      if ((int)rTransform >= 5)
        throw new NotSupportedException("JPEG XT residual uses a free-form transformation, which is not supported.");
      if (count == 1 && rTransform != JpegXtTransform.Identity)
        throw new InvalidDataException("JPEG XT grey residual must use the identity transformation.");

      rBits = rTransform switch {
        JpegXtTransform.Identity => spec.Lossless ? 0 : _ColorBits,
        JpegXtTransform.Rct => 1,
        _ => _ColorBits,
      };
      var residualPrecision = residual.Precision + residual.HiddenBits;
      rMax = (1L << residualPrecision) - 1;
      rDcShift = (rMax + 1) >> 1;
    }

    var cMatrix = _IdentityMatrix;
    if (spec != null && spec.ColorTransform is not (JpegXtTransform.Undefined or JpegXtTransform.Identity)) {
      if ((int)spec.ColorTransform >= 5)
        throw new NotSupportedException("JPEG XT colour transformation is free-form, which is not supported.");
      throw new InvalidDataException("JPEG XT colour transformation is invalid.");
    }

    // Lookup tables, per component.
    var lTables = new int[count][];
    var qTables = new int[count][];
    var r2Tables = new int[count][];
    for (var i = 0; i < count; ++i) {
      if (extended)
        lTables[i] = _Table(tables, spec!.BaseTables?[i], identityE: 1, dctBits, outBits, 0, 0, "base");

      if (residual == null)
        continue;

      var residualPrecision = residual.Precision + residual.HiddenBits;
      var inBits = rBits == 1 ? residualPrecision - rBits : residualPrecision;
      qTables[i] = _Table(tables, spec!.ResidualTables?[i], identityE: 0, inBits, outBits, rBits, rBits, "residual");
      if (spec.Clamping)
        r2Tables[i] = _Table(tables, spec.SecondaryResidualTables?[i], identityE: 0, outBits, outBits, rBits, 0, "secondary residual");
    }

    var width = frame.Width;
    var height = frame.Height;
    var samples = new ushort[(long)width * height * count];

    var baseBlocks = new long[count][];
    var resBlocks = new long[count][];
    for (var i = 0; i < count; ++i) {
      baseBlocks[i] = new long[64];
      resBlocks[i] = new long[64];
    }

    var blocksWide = (width + 7) / 8;
    var blocksHigh = (height + 7) / 8;
    var pinf = (outMax >> 1) - (outMax >> 6) - 1;
    // The most negative finite half float, as the signed integer the merge computes in.
    var minf = (long)(short)_InvertNegatives(pinf | 0x8000);
    var rLimit = ((rMax + 1) << _ColorBits) - 1;
    var r2Limit = ((outMax + 1) << _ColorBits) - 1;

    for (var by = 0; by < blocksHigh; ++by)
    for (var bx = 0; bx < blocksWide; ++bx) {
      for (var i = 0; i < count; ++i) {
        var c = frame.Components[i];
        var offset = (by * c.BlocksWide + bx) * 64;
        JpegXtIdct.Inverse(c.Coefficients.AsSpan(offset, 64), c.Quantizer, _ColorBits, dcShift, baseBlocks[i]);
        if (residual != null)
          _DequantizeResidual(residual.Components[i], by, bx, spec!, rBits, rDcShift, resBlocks[i]);
      }

      var yMax = Math.Min(8, height - by * 8);
      var xMax = Math.Min(8, width - bx * 8);
      for (var y = 0; y < yMax; ++y)
      for (var x = 0; x < xMax; ++x) {
        var p = y * 8 + x;
        long rr = outShift, rg = outShift, rb = outShift;
        long rv, gv = 0, bv = 0;

        if (residual != null) {
          if (count == 3) {
            long ry = resBlocks[0][p], rcb = resBlocks[1][p], rcr = resBlocks[2][p];
            switch (rTransform) {
              case JpegXtTransform.Rct: {
                ry = _Lut(qTables[0], rMax, ry) >> 1;
                rcb = _Lut(qTables[1], rMax, rcb) - (outShift << 1);
                rcr = _Lut(qTables[2], rMax, rcr) - (outShift << 1);
                rg = (ry - ((rcb + rcr) >> 2)) & outMax;
                rr = (rcr + rg) & outMax;
                rb = (rcb + rg) & outMax;
                break;
              }
              case JpegXtTransform.YCbCr: {
                ry = _Lut(qTables[0], rLimit, ry);
                rcb = _Lut(qTables[1], rLimit, rcb) - (outShift << _ColorBits);
                rcr = _Lut(qTables[2], rLimit, rcr) - (outShift << _ColorBits);
                var m = _YCbCrToRgb;
                rr = _FixToIntColor(ry * m[0] + rcb * m[1] + rcr * m[2]);
                rg = _FixToIntColor(ry * m[3] + rcb * m[4] + rcr * m[5]);
                rb = _FixToIntColor(ry * m[6] + rcb * m[7] + rcr * m[8]);
                rr = _Lut(r2Tables[0], r2Limit, rr);
                rg = _Lut(r2Tables[1], r2Limit, rg);
                rb = _Lut(r2Tables[2], r2Limit, rb);
                break;
              }
              default: {
                if (clamp) {
                  rr = _Lut(r2Tables[0], r2Limit, _Lut(qTables[0], rLimit, ry));
                  rg = _Lut(r2Tables[1], r2Limit, _Lut(qTables[1], rLimit, rcb));
                  rb = _Lut(r2Tables[2], r2Limit, _Lut(qTables[2], rLimit, rcr));
                } else {
                  rr = _Lut(qTables[0], rMax, ry);
                  rg = _Lut(qTables[1], rMax, rcb);
                  rb = _Lut(qTables[2], rMax, rcr);
                }
                break;
              }
            }
          } else
            rr = clamp
              ? _Lut(r2Tables[0], r2Limit, _Lut(qTables[0], rLimit, resBlocks[0][p]))
              : _Lut(qTables[0], rMax, resBlocks[0][p]);
        }

        if (count == 3) {
          if (lTransform == JpegXtTransform.YCbCr) {
            var yy = baseBlocks[0][p];
            var cb = baseBlocks[1][p] - (dcShift << _ColorBits);
            var cr = baseBlocks[2][p] - (dcShift << _ColorBits);
            var m = _YCbCrToRgb;
            rv = _FixColorToInt(yy * m[0] + cb * m[1] + cr * m[2]);
            gv = _FixColorToInt(yy * m[3] + cb * m[4] + cr * m[5]);
            bv = _FixColorToInt(yy * m[6] + cb * m[7] + cr * m[8]);
          } else {
            rv = _ColorToInt(baseBlocks[0][p]);
            gv = _ColorToInt(baseBlocks[1][p]);
            bv = _ColorToInt(baseBlocks[2][p]);
          }

          if (extended) {
            rv = _Lut(lTables[0], maxVal, rv);
            gv = _Lut(lTables[1], maxVal, gv);
            bv = _Lut(lTables[2], maxVal, bv);
            var m = cMatrix;
            var rx = _FixToInt(rv * m[0] + gv * m[1] + bv * m[2]);
            var gx = _FixToInt(rv * m[3] + gv * m[4] + bv * m[5]);
            var bx2 = _FixToInt(rv * m[6] + gv * m[7] + bv * m[8]);
            rv = rx + rr - outShift;
            gv = gx + rg - outShift;
            bv = bx2 + rb - outShift;
          }
        } else {
          rv = _ColorToInt(baseBlocks[0][p]);
          if (extended)
            rv = _Lut(lTables[0], maxVal, rv) + rr - outShift;
        }

        rv = _Output(rv, clamp, toFloat, outMax, pinf, minf);
        var at = ((long)(by * 8 + y) * width + bx * 8 + x) * count;
        samples[at] = (ushort)rv;
        if (count == 3) {
          samples[at + 1] = (ushort)_Output(gv, clamp, toFloat, outMax, pinf, minf);
          samples[at + 2] = (ushort)_Output(bv, clamp, toFloat, outMax, pinf, minf);
        }
      }
    }

    return new(width, height, count, toFloat ? 16 : outBits, toFloat, samples);
  }

  private static void _RequireUnsampled(JpegXtFrame frame, string layer) {
    foreach (var c in frame.Components)
      if (c.H != frame.MaxH || c.V != frame.MaxV)
        throw new NotSupportedException($"JPEG XT {layer} layer uses chroma subsampling, which is not supported for reconstruction.");
  }

  private static JpegXtTransform _BaseTransform(JpegXtSpec? spec, int count, int adobeTransform) {
    var stated = spec?.BaseTransform ?? JpegXtTransform.Undefined;
    if (stated != JpegXtTransform.Undefined) {
      if (count == 1)
        throw new InvalidDataException("JPEG XT grey picture states a base transformation.");
      if (stated is JpegXtTransform.Zero or JpegXtTransform.JpegLs or JpegXtTransform.Rct)
        throw new InvalidDataException("JPEG XT base transformation must be YCbCr, identity or free-form.");
      if ((int)stated >= 5)
        throw new NotSupportedException("JPEG XT base uses a free-form transformation, which is not supported.");
      return stated;
    }

    return count == 3 && adobeTransform != 0 ? JpegXtTransform.YCbCr : JpegXtTransform.Identity;
  }

  /// <summary>Builds the lookup table a specification names, or the identity curve when it names none.</summary>
  private static int[] _Table(Namespace tables, int? index, int identityE, int inBits, int outBits, int inFraction, int outFraction, string role) {
    if (index is not { } idx)
      return new JpegXtCurve(0, JpegXtCurve.Identity, identityE, 0, 0, 0, 0).ScaledTable(inBits, outBits, inFraction, outFraction);

    if (tables.Curves.TryGetValue(idx, out var curve))
      return curve.ScaledTable(inBits, outBits, inFraction, outFraction);

    if (!tables.Tones.TryGetValue(idx, out var tone))
      throw new InvalidDataException($"JPEG XT {role} lookup refers to table {idx}, which is not defined.");
    if (outBits + outFraction != 8 + tone.ResidualBits || tone.Values.Length != 1 << inBits || inFraction != 0)
      throw new InvalidDataException($"JPEG XT {role} lookup table {idx} does not fit the precision it is used at.");

    return tone.Values;
  }

  /// <summary>Reconstructs a residual block: the inverse DCT, or spatial dequantisation with optional noise shaping.</summary>
  private static void _DequantizeResidual(JpegXtComponent c, int by, int bx, JpegXtSpec spec, int rBits, long dcShift, long[] target) {
    var block = c.Coefficients.AsSpan((by * c.BlocksWide + bx) * 64, 64);
    if (spec.ResidualDct != JpegXtDct.Bypass) {
      JpegXtIdct.Inverse(block, c.Quantizer, rBits, dcShift, target);
      return;
    }

    long quant = c.Quantizer[63];
    if (rBits > 1)
      quant <<= rBits;

    // Two-by-two cells: with noise shaping, samples within one step of the cell mean become the mean.
    for (var y = 0; y < 64; y += 16)
    for (var x = 0; x < 8; x += 2) {
      long average = 0;
      if (spec.NoiseShaping)
        for (var dy = 0; dy < 16; dy += 8)
        for (var dx = 0; dx < 2; ++dx)
          average += block[x + dx + y + dy] * quant;

      average = (average + 2) >> 2;
      for (var dy = 0; dy < 16; dy += 8)
      for (var dx = 0; dx < 2; ++dx) {
        var v = block[x + dx + y + dy] * quant;
        if (spec.NoiseShaping && v > average - quant && v < average + quant)
          v = average;
        target[x + dx + y + dy] = v + dcShift;
      }
    }
  }

  private static long _Lut(int[]? table, long max, long x) {
    if (table == null)
      return x;

    var index = x < 0 ? 0 : x > max ? max : x;
    return table[Math.Min(index, table.Length - 1)];
  }

  private static long _Output(long v, bool clamp, bool toFloat, long outMax, long pinf, long minf) {
    if (clamp) {
      if (toFloat)
        return _InvertNegatives(v > pinf ? pinf : v < minf ? minf : v);
      return v < 0 ? 0 : v > outMax ? outMax : v;
    }

    return toFloat ? _InvertNegatives(v) : v & outMax;
  }

  /// <summary>Turns a sixteen-bit two's-complement value into the sign-and-magnitude pattern of a half float, and back.</summary>
  private static long _InvertNegatives(long x) {
    var w = (short)x;
    return (ushort)(short)(((w >> 15) & 0x7FFF) ^ w);
  }

  private static long _FixColorToInt(long x) => (x + (1L << (_FixBits + _ColorBits - 1))) >> (_FixBits + _ColorBits);
  private static long _FixToIntColor(long x) => (x + (1L << (_FixBits - 1))) >> _FixBits;
  private static long _FixToInt(long x) => (x + (1L << (_FixBits - 1))) >> _FixBits;
  private static long _ColorToInt(long x) => (x + (1L << (_ColorBits - 1))) >> _ColorBits;
}
