using System;
using System.IO;
using System.Text;

namespace FileFormat.Btpc.Codec;

/// <summary>
/// Encodes BTPC 5 bitstreams as the reference cbtpc does: six levels, binary-tree prediction,
/// zero trees and eight flagword Huffman coders. Grey and RGB; colour is always coded as GRB.
/// </summary>
/// <remarks>Converted from BTPC 5's encode.cpp and macro.cpp (J. A. Robinson, IJG-style licence).</remarks>
internal sealed class BtpcEncoder {

  public const int Levels = 6;

  private readonly int _rows;
  private readonly int _cols;
  private readonly int _xmax;
  private readonly int _ymax;
  private readonly int _components;
  private readonly byte[][] _planes;
  private readonly byte[] _scratch;
  private readonly byte[] _predictors;
  private readonly byte[] _ridge;
  private readonly int[] _squareRange = new int[Levels + 1];
  private readonly int[] _diamondRange = new int[Levels + 1];

  /// <param name="planes">Grey, or G, R, B planes of <paramref name="rows"/> by <paramref name="cols"/> pels.</param>
  private BtpcEncoder(byte[][] planes, int rows, int cols) {
    this._rows = rows;
    this._cols = cols;
    this._components = planes.Length;
    this._ymax = ((rows + (1 << Levels) - 1) >> Levels) << Levels;
    this._xmax = ((cols + (1 << (Levels + 1)) - 1) >> (Levels + 1)) << (Levels + 1);
    var size = this._xmax * this._ymax;
    this._planes = new byte[3][];
    for (var k = 0; k < this._components; ++k) {
      // Pad by repeating the last pel of each row, then the last row.
      var padded = new byte[size];
      for (var y = 0; y < this._ymax; ++y) {
        var sy = Math.Min(y, rows - 1);
        Array.Copy(planes[k], sy * cols, padded, y * this._xmax, cols);
        Array.Fill(padded, planes[k][sy * cols + cols - 1], y * this._xmax + cols, this._xmax - cols);
      }

      this._planes[k] = padded;
    }

    if (this._components == 1)
      this._planes[1] = this._planes[2] = this._planes[0];

    this._scratch = new byte[size];
    this._predictors = new byte[size];
    Array.Fill(this._predictors, (byte)255);
    this._ridge = new byte[size];
  }

  /// <summary>Encodes a whole file: header and bitstream.</summary>
  public static byte[] Encode(byte[][] planes, int rows, int cols, int quality, string comment) {
    var encoder = new BtpcEncoder(planes, rows, cols);
    return encoder._Encode(quality, comment);
  }

  private byte[] _Encode(int quality, string comment) {
    var comps = this._components;
    var minValue = new int[3];
    var maxValue = new int[3];
    for (var k = 0; k < comps; ++k) {
      var plane = this._planes[k];
      int min = 256, max = -1;
      for (var y = 0; y < this._rows; ++y)
        for (var x = 0; x < this._cols; ++x) {
          int v = plane[y * this._xmax + x];
          if (v < min) min = v;
          if (v > max) max = v;
        }

      minValue[k] = min;
      maxValue[k] = max;
    }

    var bilevel = quality == 100 && this._FromBilevel(minValue[0]);
    var colour = comps == 1 ? 'M' : 'G';
    int overallMin = minValue[0], overallMax = maxValue[0];
    for (var k = 1; k < comps; ++k) {
      overallMax = Math.Max(overallMax, maxValue[k]);
      overallMin = Math.Min(overallMin, minValue[k]);
    }

    if (bilevel) {
      overallMin = 0;
      overallMax = 1;
      colour = comps == 1 ? 'B' : 'C';
    }

    var spacing = new int[2 * Levels + 1];
    CalculateSpacings(overallMax - overallMin, quality, spacing);

    using var output = new MemoryStream();
    var header = comps == 1
      ? $"btpc 5.a1{Levels}{BtpcDecoder.CoderCount}{colour}0\n{this._rows}\n{this._cols}\n"
      : $"btpc 5.a3{Levels}{BtpcDecoder.CoderCount}{colour}\n{this._rows}\n{this._cols}\n";
    output.Write(Encoding.ASCII.GetBytes(header));
    output.Write(Encoding.Latin1.GetBytes(comment ?? ""));
    output.WriteByte(0);
    for (var i = 1; i <= 2 * Levels; ++i)
      output.WriteByte((byte)spacing[i]);

    for (var k = 0; k < comps; ++k) {
      output.WriteByte((byte)minValue[k]);
      output.WriteByte((byte)maxValue[k]);
    }

    output.WriteByte((byte)overallMin);
    output.WriteByte((byte)overallMax);

    for (var k = 0; k < comps; ++k)
      this._EncodePlane(k, spacing, overallMin, overallMax);

    var bits = new BtpcBitWriter();
    var coders = new BtpcFlagwordCoder[BtpcDecoder.CoderCount];
    for (var i = 0; i < coders.Length; ++i)
      coders[i] = new();

    this._CodeTrees(bits, coders, spacing);
    bits.Flush(output);
    return output.ToArray();
  }

  /// <summary>Quantizer spacings for all bands from the quality; all 1 for lossless.</summary>
  internal static void CalculateSpacings(int dynamicRange, int quality, int[] spacing) {
    var bands = 2 * Levels;
    var top = (100 - quality) / 2 * dynamicRange / 255;
    if (top == 0) {
      for (var i = 1; i <= bands; ++i)
        spacing[i] = 1;

      return;
    }

    if (top >= 40)
      top += top - 25 + 3 * (top - 40);
    else if (top > 25)
      top += top - 25;

    spacing[bands] = top;
    for (var i = bands - 1; i >= 1; --i)
      spacing[i] = (int)(spacing[i + 1] * 0.8 + 0.6666);
  }

  /// <summary>When the picture has only two values over all components, maps them to 0 and 1.</summary>
  private bool _FromBilevel(int firstMin) {
    var first = firstMin;
    var second = -1;
    for (var k = 0; k < this._components; ++k)
      foreach (var v in this._planes[k])
        if (second < 0) {
          if (v != first)
            second = v;
        } else if (v != first && v != second)
          return false;

    if (second < first)
      first = second;

    for (var k = 0; k < this._components; ++k) {
      var plane = this._planes[k];
      for (var i = 0; i < plane.Length; ++i)
        plane[i] = (byte)(plane[i] == first ? 0 : 1);
    }

    return true;
  }

  private void _EncodePlane(int comp, int[] spacing, int minValue, int maxValue) {
    var plane = this._planes[comp];
    var step = 1 << Levels;
    for (var y = 0; y < this._ymax; y += step)
      for (var x = 0; x < this._xmax; x += step)
        this._scratch[y * this._xmax + x] = plane[y * this._xmax + x];

    var band = 1;
    for (var level = Levels; level > 0; --level, band += 2)
      this._EncodeLevel(plane, level, spacing[band], spacing[band + 1], minValue, maxValue, comp);

    // The plane now carries quantizer codes, with the low-pass pels kept.
    Array.Copy(this._scratch, plane, plane.Length);
  }

  private void _EncodeLevel(byte[] plane, int level, int squareSpacing, int diamondSpacing, int minValue, int maxValue, int comp) {
    var square = new BtpcQuantizer(squareSpacing, maxValue);
    var diamond = new BtpcQuantizer(diamondSpacing, maxValue);
    this._squareRange[level] = square.Range;
    this._diamondRange[level] = diamond.Range;
    var squareRidge = Math.Min(BtpcPredictor.RidgeThreshold(squareSpacing), maxValue);
    var diamondRidge = Math.Min(BtpcPredictor.RidgeThreshold(diamondSpacing), maxValue);

    var xmax = this._xmax;
    var ymax = this._ymax;
    var interval = 1 << level;
    var half = interval >> 1;
    for (var y = half; y < ymax; y += interval) {
      var yplus = y + half;
      var yminus = y - half;
      var y2minus = Math.Max(0, y - interval);
      var y3minus = Math.Max(0, y2minus - half);
      var row = y * xmax;
      var rowPlus = (yplus == ymax ? yminus : yplus) * xmax;
      var rowMinus = yminus * xmax;
      var row2Minus = y2minus * xmax;
      var row3Minus = y3minus * xmax;
      int q = plane[rowMinus], v = q, r = plane[rowPlus];
      for (var x = half; x < xmax; x += interval) {
        var xplus = x + half;
        var xminus = x - half;
        int p = q, s = r, u = v;
        if (xplus != xmax) {
          q = plane[rowMinus + xplus];
          r = plane[rowPlus + xplus];
        }

        var t = yminus == 0 ? p : plane[row2Minus + x];

        var ctx = new BtpcPredictor.Context {
          P = p, Q = q, R = r, S = s,
          RidgeThreshold = squareRidge,
          HOk = x != half && yplus != ymax,
          VOk = y != half && xplus != xmax,
        };
        ctx.HTest = ctx.HOk && p == plane[rowMinus + xminus - interval] && s == plane[rowPlus + xminus - interval];
        ctx.VTest = ctx.VOk && p == plane[row3Minus + xminus] && q == plane[row3Minus + xplus];
        if (ctx.HOk) ctx.HEstimate = plane[row + x - interval];
        if (ctx.VOk) ctx.VEstimate = plane[row2Minus + x];
        v = this._EncodePel(plane, row + x, comp, ctx, square, y >= this._rows || x >= this._cols, minValue, maxValue);

        ctx = new() {
          P = p, Q = t, R = q, S = v,
          RidgeThreshold = diamondRidge,
          HOk = xplus != xmax && yminus != 0,
          VOk = xminus != 0 && yminus != 0,
        };
        ctx.HTest = ctx.HOk && p == plane[row3Minus + xplus] && v == plane[row2Minus + x + interval];
        ctx.VTest = ctx.VOk && p == plane[row2Minus + x - interval] && q == plane[row3Minus + xminus];
        if (ctx.HOk) ctx.HEstimate = plane[row2Minus + xplus];
        if (ctx.VOk) ctx.VEstimate = plane[row2Minus + xminus];
        this._EncodePel(plane, rowMinus + x, comp, ctx, diamond, yminus >= this._rows || x >= this._cols, minValue, maxValue);

        ctx = new() {
          P = u, Q = p, R = v, S = s,
          RidgeThreshold = diamondRidge,
          HOk = xplus != xmax && yminus != 0,
          VOk = xminus != 0 && yminus != 0,
        };
        ctx.HTest = ctx.HOk && u == t && s == q;
        ctx.VTest = ctx.VOk && u == plane[rowMinus + xminus - interval] && p == plane[row2Minus + x - interval];
        if (ctx.HOk) ctx.HEstimate = plane[rowMinus + x];
        if (ctx.VOk) ctx.VEstimate = plane[rowMinus + x - interval];
        this._EncodePel(plane, row + xminus, comp, ctx, diamond, y >= this._rows || xminus >= this._cols, minValue, maxValue);
      }
    }
  }

  /// <summary>Predicts and quantizes one pel, leaving its reconstruction in the plane and its code in scratch.</summary>
  private int _EncodePel(byte[] plane, int at, int comp, in BtpcPredictor.Context ctx, BtpcQuantizer quantizer, bool beyondPicture, int minValue, int maxValue) {
    int predictor = this._predictors[at];
    int ridgePel = this._ridge[at];
    int pel = plane[at];
    if (comp == 0)
      predictor = BtpcPredictor.Choose(ctx);

    int estimate;
    if (predictor == 6) {
      var low = (ctx.P + ctx.R) >> 1;
      var high = (ctx.Q + ctx.S) >> 1;
      if (Math.Abs(pel - low) < Math.Abs(high - pel)) {
        estimate = low;
        ridgePel = 2;
        predictor = 2;
      } else {
        estimate = high;
        ridgePel = 3;
        predictor = 1;
      }
    } else
      estimate = BtpcPredictor.Estimate(predictor, ctx);

    // Padding pels cost nothing: they take the estimate.
    if (beyondPicture)
      pel = estimate;

    var index = quantizer.Index(pel - estimate);
    var code = index < 0 ? index + quantizer.Range : index;
    var reconstructed = Math.Clamp(quantizer.Level(index) + estimate, minValue, maxValue);
    if (comp == 0)
      predictor = BtpcPredictor.Refine(predictor, reconstructed, estimate, ctx);

    plane[at] = (byte)reconstructed;
    this._scratch[at] = (byte)code;
    this._ridge[at] = (byte)ridgePel;
    this._predictors[at] = (byte)predictor;
    return reconstructed;
  }

  // ---- Zero trees and entropy coding ----

  private void _CodeTrees(BtpcBitWriter bits, BtpcFlagwordCoder[] coders, int[] spacing) {
    var rows = this._ymax;
    var cols = this._xmax;
    var pyr = this._planes;
    var scratch = this._scratch;
    var comps = this._components;

    // DPCM of the low-pass pels.
    var step = 1 << Levels;
    for (var comp = 0; comp < comps; ++comp) {
      var plane = pyr[comp];
      for (var y = 0; y < rows; y += step)
        for (var x = 0; x < cols; x += step) {
          var predicted = x != 0 ? plane[y * cols + x - step] : y != 0 ? plane[(y - step) * cols + x] : 0;
          var symbol = (byte)(plane[y * cols + x] - predicted);
          scratch[y * cols + x] = symbol;
          coders[0].Increment(symbol);
        }

      coders[0].BuildTree();
      coders[0].WriteTree(bits);
      for (var y = 0; y < rows; y += step)
        for (var x = 0; x < cols; x += step)
          coders[0].Put(bits, scratch[y * cols + x]);

      coders[0].Reset();
    }

    // Tree flags: two bits per component, 0 below a tree's end, 1 a tree's end, 2 ordinary.
    Array.Fill(scratch, (byte)(comps == 1 ? 2 : 0x2A));
    byte At(int y, int x) => scratch[y * cols + x];
    void Set(int y, int x, int value) => scratch[y * cols + x] = (byte)value;
    bool Zero(int comp, int y, int x) => pyr[comp][y * cols + x] == 0;

    for (int y = 0, odd = 0; y < rows; ++y, odd ^= 1)
      for (var x = odd != 0 ? 0 : 1; x < cols; x += 2) {
        int flags = At(y, x);
        if (Zero(0, y, x))
          flags = (flags & 0x3C) | 1;

        if (comps > 1 && Zero(1, y, x))
          flags = (flags & 0x33) | 4;

        if (comps > 1 && Zero(2, y, x))
          flags = (flags & 0x0F) | 0x10;

        Set(y, x, flags);
      }

    for (var y = 1; y < rows; y += 2)
      for (var x = 1; x < cols; x += 2)
        for (var k = 0; k < comps; ++k) {
          var shift = 2 * k;
          var mask = 3 << shift;
          var end = 1 << shift;
          if ((At(y - 1, x) & mask) == end && (At(y, x - 1) & mask) == end) {
            Set(y, x, (At(y, x) & ~mask & 0x3F) | end);
            Set(y - 1, x, At(y - 1, x) & ~mask & 0x3F);
            Set(y, x - 1, At(y, x - 1) & ~mask & 0x3F);
          }
        }

    // The reference merges trees only up to spacing 2*levels (2, 4, 8 for six levels); kept for identical output.
    for (var i = 2; i <= 2 * Levels; i *= 2) {
      var twice = i << 1;
      var halfI = i >> 1;
      for (int y = 0, odd = 0; y < rows; y += i, odd ^= 1) {
        var leftChild = odd != 0 ? halfI : -halfI;
        for (var x = odd != 0 ? 0 : i; x < cols; x += twice)
          for (var k = 0; k < comps; ++k) {
            var shift = 2 * k;
            var mask = 3 << shift;
            var end = 1 << shift;
            int cy = y + halfI, cx1 = x + leftChild, cx2 = x + leftChild + i;
            if ((At(cy, cx1) & mask) == end && Zero(k, cy, cx1) && (At(cy, cx2) & mask) == end && Zero(k, cy, cx2)) {
              Set(y, x, (At(y, x) & ~mask & 0x3F) | end);
              Set(cy, cx1, At(cy, cx1) & ~mask & 0x3F);
              Set(cy, cx2, At(cy, cx2) & ~mask & 0x3F);
            }
          }
      }

      for (var y = i; y < rows; y += twice)
        for (var x = i; x < cols; x += twice)
          for (var k = 0; k < comps; ++k) {
            var shift = 2 * k;
            var mask = 3 << shift;
            var end = 1 << shift;
            if ((At(y - i, x) & mask) == end && Zero(k, y - i, x) && (At(y, x - i) & mask) == end && Zero(k, y, x - i)) {
              Set(y, x, (At(y, x) & ~mask & 0x3F) | end);
              Set(y - i, x, At(y - i, x) & ~mask & 0x3F);
              Set(y, x - i, At(y, x - i) & ~mask & 0x3F);
            }
          }
    }

    // Tree ends in the finest band become ordinary again: the decoder needs no flag there.
    for (int y = 0, odd = 0; y < rows; ++y, odd ^= 1)
      for (var x = odd != 0 ? 0 : 1; x < cols; x += 2) {
        int flags = At(y, x);
        if ((flags & 1) != 0) flags ^= 3;
        if ((flags & 4) != 0) flags ^= 0xC;
        if ((flags & 0x10) != 0) flags ^= 0x30;
        Set(y, x, flags);
      }

    for (var level = Levels; level > 0; --level) {
      var hoffset = 1 << (level - 1);
      var offset = 1 << level;
      for (var pass = 0; pass <= 1; ++pass) {
        var put = pass == 1;
        for (var y = hoffset; y < rows; y += offset)
          for (var x = hoffset; x < cols; x += 2 * offset) {
            var sendRight = x + offset < cols;
            this._TopCode(bits, coders, BtpcDecoder.SquareCoders, put, sendRight, this._squareRange[level], y, x, y, x + offset);
            if (put)
              this._Ridge(bits, y, x);

            this._TopCode(bits, coders, BtpcDecoder.DiamondCoders, put, true, this._diamondRange[level], y - hoffset, x, y, x - hoffset);
            if (put) {
              this._Ridge(bits, y - hoffset, x);
              this._Ridge(bits, y, x - hoffset);
              if (sendRight)
                this._Ridge(bits, y, x + offset);
            }

            this._TopCode(bits, coders, BtpcDecoder.DiamondCoders, put, true, this._diamondRange[level], y - hoffset, x + offset, y, x + hoffset);
            if (put) {
              this._Ridge(bits, y - hoffset, x + offset);
              this._Ridge(bits, y, x + hoffset);
            }
          }

        if (!put)
          foreach (var coder in coders) {
            coder.BuildTree();
            coder.WriteTree(bits);
          }
      }

      foreach (var coder in coders)
        coder.Reset();
    }
  }

  private void _Ridge(BtpcBitWriter bits, int y, int x) {
    var ridge = this._ridge[y * this._xmax + x];
    if (ridge != 0)
      bits.PutBit(ridge - 2);
  }

  /// <summary>
  /// Codes a sibling pair: a top code saying which children continue and which values are non-zero,
  /// then the non-zero values, with a sign bit for those within two of either end of the range.
  /// </summary>
  private void _TopCode(BtpcBitWriter bits, BtpcFlagwordCoder[] coders, int baseCoder, bool put, bool sendRight, int range, int ly, int lx, int ry, int rx) {
    var cols = this._xmax;
    int flags = this._scratch[ly * cols + lx];
    int rightFlags = sendRight ? this._scratch[ry * cols + rx] : 0;
    if ((flags & 0x3F) == 0)
      return;

    var send = new int[3];
    var rightSend = new int[3];
    var comps = this._components;
    for (var k = 0; k < comps; ++k) {
      send[k] = this._planes[k][ly * cols + lx];
      rightSend[k] = sendRight ? this._planes[k][ry * cols + rx] : 0;
    }

    int topCode;
    if (comps != 1) {
      topCode = 0;
      if ((flags & 0x2A) != 0) topCode |= 0x80;
      if ((rightFlags & 0x2A) != 0) topCode |= 0x40;
      if (send[0] != 0) topCode |= 0x08;
      if (send[1] != 0) topCode |= 0x10;
      if (send[2] != 0) topCode |= 0x20;
      if (rightSend[0] != 0) topCode |= 0x01;
      if (rightSend[1] != 0) topCode |= 0x02;
      if (rightSend[2] != 0) topCode |= 0x04;
    } else {
      topCode = (((flags & 2) != 0 ? 2 : 0) | ((rightFlags & 2) != 0 ? 1 : 0)) << 4;
      topCode |= _GreyValue(ref send[0], range) << 2;
      topCode |= _GreyValue(ref rightSend[0], range);
    }

    void Value(int coder, int value) {
      if (value == 0)
        return;

      var sign = -1;
      if (value >= range - 2) {
        value = range - value;
        sign = 1;
      } else if (value <= 2)
        sign = 0;

      if (put) {
        coders[baseCoder + coder].Put(bits, value);
        if (sign >= 0)
          bits.PutBit(sign);
      } else
        coders[baseCoder + coder].Increment(value);
    }

    if (put)
      coders[baseCoder + 3].Put(bits, topCode);
    else
      coders[baseCoder + 3].Increment(topCode);

    for (var k = 0; k < 3; ++k)
      Value(k, send[k]);

    if (!sendRight)
      return;

    for (var k = 0; k < 3; ++k)
      Value(k, rightSend[k]);
  }

  /// <summary>Grey top codes carry +1 and -1 themselves (1 and 2); 3 means the value follows.</summary>
  private static int _GreyValue(ref int value, int range) {
    if (value == 0)
      return 0;

    if (value == 1) {
      value = 0;
      return 1;
    }

    if (value == range - 1) {
      value = 0;
      return 2;
    }

    return 3;
  }
}
