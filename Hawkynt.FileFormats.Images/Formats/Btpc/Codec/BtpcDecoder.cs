using System;
using System.IO;

namespace FileFormat.Btpc.Codec;

/// <summary>
/// Decodes the BTPC 5 bitstream: a DPCM coded low-pass image, then for each level from the coarsest
/// a square band and two diamond bands of binary-tree predicted, quantized errors.
/// </summary>
/// <remarks>Converted from BTPC 5's decode.cpp and macro.cpp (J. A. Robinson, IJG-style licence).</remarks>
internal sealed class BtpcDecoder {

  public const int CoderCount = 8;
  public const int SquareCoders = 0;
  public const int DiamondCoders = 4;

  private readonly BtpcBitReader _input;
  private readonly BtpcFlagwordCoder[] _coders = new BtpcFlagwordCoder[CoderCount];
  private readonly byte[][] _out;
  private readonly int _xmax;
  private readonly int _ymax;
  private readonly int _components;
  private readonly int[] _clip = new int[768];

  public BtpcDecoder(BtpcBitReader input, byte[][] planes, int xmax, int ymax, int components) {
    this._input = input;
    this._out = planes;
    this._xmax = xmax;
    this._ymax = ymax;
    this._components = components;
    for (var i = 0; i < CoderCount; ++i)
      this._coders[i] = new();
  }

  private void _InitClip(int min, int max) {
    for (var i = -256; i < 512; ++i)
      this._clip[i + 256] = i < min ? min : i < max ? i : max;
  }

  private int _Clip(int value) => this._clip[Math.Clamp(value, -256, 511) + 256];

  public void Decode(int levels, int[] spacing, int minValue, int maxValue) {
    var inc = 1 << levels;
    var o0 = this._out[0];
    for (var y = inc / 2; y < this._ymax; y += inc)
      for (var x = inc / 2; x < this._xmax; x += inc)
        o0[y * this._xmax + x] = 1;

    for (var comp = 0; comp < this._components; ++comp) {
      var plane = this._out[comp];
      this._coders[0].ReadTree(this._input);
      for (var y = 0; y < this._ymax; y += inc)
        for (var x = 0; x < this._xmax; x += inc) {
          var predicted = x != 0 ? plane[y * this._xmax + x - inc] : y != 0 ? plane[(y - inc) * this._xmax + x] : 0;
          plane[y * this._xmax + x] = (byte)(this._coders[0].Get(this._input) + predicted);
        }
    }

    this._InitClip(minValue, maxValue);
    var band = 1;
    for (var level = levels; level > 0; --level, band += 2) {
      this._DecodeLevel(level, spacing[band], spacing[band + 1], maxValue);
      if (this._input.Overrun > 1L << 20)
        throw new InvalidDataException("BTPC data ends long before the image.");
    }
  }

  /// <summary>Reads a tree's top code and the errors it announces; returns them through the out parameters.</summary>
  private void _ReadTopCode(int baseCoder, int range, int[] left, int[] right, out bool leftNext, out bool rightNext) {
    leftNext = rightNext = false;
    Array.Clear(left);
    Array.Clear(right);
    var tc = this._coders[baseCoder + 3].Get(this._input);
    var c0 = this._coders[baseCoder];
    int Signed(BtpcFlagwordCoder coder) {
      var value = coder.Get(this._input);
      if (value <= 2 && this._input.GetBit() != 0)
        value = range - value;

      return value;
    }

    if (this._components == 1) {
      leftNext = (tc & 0x20) != 0;
      rightNext = (tc & 0x10) != 0;
      left[0] = (tc & 0xC) switch { 0x4 => 1, 0x8 => range - 1, 0xC => Signed(c0), _ => 0 };
      right[0] = (tc & 0x3) switch { 0x1 => 1, 0x2 => range - 1, 0x3 => Signed(c0), _ => 0 };
      return;
    }

    leftNext = (tc & 0x80) != 0;
    rightNext = (tc & 0x40) != 0;
    if ((tc & 0x08) != 0) left[0] = Signed(c0);
    if ((tc & 0x10) != 0) left[1] = Signed(this._coders[baseCoder + 1]);
    if ((tc & 0x20) != 0) left[2] = Signed(this._coders[baseCoder + 2]);
    if ((tc & 0x01) != 0) right[0] = Signed(c0);
    if ((tc & 0x02) != 0) right[1] = Signed(this._coders[baseCoder + 1]);
    if ((tc & 0x04) != 0) right[2] = Signed(this._coders[baseCoder + 2]);
  }

  private enum Band { Square, DiamondLeft, DiamondRight }

  private void _DecodeLevel(int level, int squareSpacing, int diamondSpacing, int maxValue) {
    foreach (var coder in this._coders)
      coder.ReadTree(this._input);

    var square = new BtpcQuantizer(squareSpacing, maxValue);
    var diamond = new BtpcQuantizer(diamondSpacing, maxValue);
    var squareRidge = Math.Min(BtpcPredictor.RidgeThreshold(squareSpacing), maxValue);
    var diamondRidge = Math.Min(BtpcPredictor.RidgeThreshold(diamondSpacing), maxValue);

    var xmax = this._xmax;
    var ymax = this._ymax;
    var interval = 1 << level;
    var half = interval >> 1;
    var quarter = half >> 1;
    var comps = this._components;
    int[] p = new int[3], q = new int[3], r = new int[3], s = new int[3], t = new int[3], u = new int[3], v = new int[3];
    int[] a = new int[3], b = new int[3], c = new int[3], d = new int[3];
    var o0 = this._out[0];

    for (var y = half; y < ymax; y += interval) {
      var yplus = y + half;
      var yqplus = y + quarter;
      var yqminus = y - quarter;
      var yminus = y - half;
      var y2minus = Math.Max(0, y - interval);
      var y3minus = Math.Max(0, y2minus - half);
      var rowPlus = (yplus == ymax ? yminus : yplus) * xmax;
      var rowMinus = yminus * xmax;
      var row2Minus = y2minus * xmax;
      var row3Minus = y3minus * xmax;
      var row = y * xmax;

      for (var k = 0; k < comps; ++k) {
        var plane = this._out[k];
        v[k] = q[k] = plane[rowMinus];
        r[k] = plane[rowPlus];
      }

      var leftSibling = true;
      var cdCoder = false;
      var efCoder = false;
      var xminus = 0;
      for (var x = half; x < xmax; x += interval, xminus += interval) {
        var xplus = xminus + interval;
        for (var k = 0; k < comps; ++k) {
          var plane = this._out[k];
          p[k] = q[k];
          s[k] = r[k];
          u[k] = v[k];
          if (xplus != xmax) {
            q[k] = plane[rowMinus + xplus];
            r[k] = plane[rowPlus + xplus];
          }
        }

        if (leftSibling) {
          Array.Clear(a);
          Array.Clear(b);
          cdCoder = efCoder = false;
          if (o0[row + x] != 0)
            this._ReadTopCode(SquareCoders, square.Range, a, b, out cdCoder, out efCoder);

          leftSibling = false;
        } else {
          (a[0], a[1], a[2]) = (b[0], b[1], b[2]);
          cdCoder = efCoder;
          leftSibling = true;
        }

        // Square band: the pel at (x, y) from the corners of its square.
        var predictor = 255;
        for (var k = 0; k < comps; ++k) {
          var plane = this._out[k];
          var ctx = new BtpcPredictor.Context {
            P = p[k], Q = q[k], R = r[k], S = s[k],
            RidgeThreshold = squareRidge,
            HOk = x != half && yplus != ymax,
            VOk = y != half && xplus != xmax,
          };
          ctx.HTest = ctx.HOk && p[k] == plane[rowMinus + xminus - interval] && s[k] == plane[rowPlus + xminus - interval];
          ctx.VTest = ctx.VOk && p[k] == plane[row3Minus + xminus] && q[k] == plane[row3Minus + xplus];
          if (ctx.HOk) ctx.HEstimate = plane[row + x - interval];
          if (ctx.VOk) ctx.VEstimate = plane[row2Minus + x];
          v[k] = this._Pel(k, ref predictor, ctx, a[k], square);
          plane[row + x] = (byte)v[k];
        }

        // Left diamond: (x, y - half). Its children flags go to the next level's squares.
        var cPropagate = false;
        var dPropagate = false;
        Array.Clear(c);
        Array.Clear(d);
        if (cdCoder)
          this._ReadTopCode(DiamondCoders, diamond.Range, c, d, out cPropagate, out dPropagate);

        for (var k = 0; k < comps; ++k)
          t[k] = yminus == 0 ? p[k] : this._out[k][row2Minus + x];

        predictor = 255;
        for (var k = 0; k < comps; ++k) {
          var plane = this._out[k];
          var ctx = new BtpcPredictor.Context {
            P = p[k], Q = t[k], R = q[k], S = v[k],
            RidgeThreshold = diamondRidge,
            HOk = xplus != xmax && yminus != 0,
            VOk = xminus != 0 && yminus != 0,
          };
          ctx.HTest = ctx.HOk && p[k] == plane[row3Minus + xplus] && v[k] == plane[row2Minus + x + interval];
          ctx.VTest = ctx.VOk && p[k] == plane[row2Minus + x - interval] && q[k] == plane[row3Minus + xminus];
          if (ctx.HOk) ctx.HEstimate = plane[row2Minus + xplus];
          if (ctx.VOk) ctx.VEstimate = plane[row2Minus + xminus];
          if (k == 0 && level > 1)
            o0[yqminus * xmax + x - quarter] = (byte)(cPropagate ? 1 : 0);

          plane[rowMinus + x] = (byte)this._Pel(k, ref predictor, ctx, c[k], diamond);
        }

        // Right diamond: (x - half, y).
        predictor = 255;
        for (var k = 0; k < comps; ++k) {
          var plane = this._out[k];
          var ctx = new BtpcPredictor.Context {
            P = u[k], Q = p[k], R = v[k], S = s[k],
            RidgeThreshold = diamondRidge,
            HOk = xplus != xmax && yminus != 0,
            VOk = xminus != 0 && yminus != 0,
          };
          ctx.HTest = ctx.HOk && u[k] == t[k] && s[k] == q[k];
          ctx.VTest = ctx.VOk && u[k] == plane[rowMinus + xminus - interval] && p[k] == plane[row2Minus + x - interval];
          if (ctx.HOk) ctx.HEstimate = plane[rowMinus + x];
          if (ctx.VOk) ctx.VEstimate = plane[rowMinus + x - interval];
          if (k == 0 && level > 1)
            o0[yqplus * xmax + x - quarter] = (byte)(dPropagate ? 1 : 0);

          plane[row + xminus] = (byte)this._Pel(k, ref predictor, ctx, d[k], diamond);
        }
      }
    }
  }

  /// <summary>Predicts one pel, adds its dequantized error and, in the first component, refines the predictor.</summary>
  private int _Pel(int comp, ref int predictor, in BtpcPredictor.Context ctx, int error, BtpcQuantizer quantizer) {
    if (comp == 0)
      predictor = BtpcPredictor.Choose(ctx);

    int estimate;
    if (predictor == 6) {
      // A ridge: one bit says which diagonal pair it follows.
      if (this._input.GetBit() != 0) {
        estimate = (ctx.Q + ctx.S) >> 1;
        predictor = 1;
      } else {
        estimate = (ctx.P + ctx.R) >> 1;
        predictor = 2;
      }
    } else
      estimate = BtpcPredictor.Estimate(predictor, ctx);

    var value = error == 0 ? estimate
      : error > quantizer.OutOfRange(estimate) ? this._Clip(quantizer.Level(error - quantizer.Range) + estimate)
      : this._Clip(quantizer.Level(error) + estimate);

    if (comp == 0)
      predictor = BtpcPredictor.Refine(predictor, value, estimate, ctx);

    return value;
  }
}
