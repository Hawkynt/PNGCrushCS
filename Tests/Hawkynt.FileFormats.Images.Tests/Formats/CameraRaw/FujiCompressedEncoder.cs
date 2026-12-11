using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace FileFormat.CameraRaw.Tests;

/// <summary>Writes Fujifilm's compressed sensor stream, lossless or lossy, X-Trans or Bayer, so the decoder can be fed files whose samples are known.</summary>
/// <remarks>
/// The coder is the decoder run the other way: the same eighteen line buffers, the same six passes, the
/// same predictions and gradient contexts, and at every coded position the residual is chosen from the
/// sample it should produce instead of read. Lossless streams reproduce the samples exactly; a lossy
/// one reproduces what its quantiser allows, and <see cref="Encode"/> returns those samples so the
/// test can hold the decoder to them.
/// </remarks>
internal static class FujiCompressedEncoder {

  private const int _R0 = 0, _R1 = 1, _R2 = 2, _R3 = 3, _R4 = 4;
  private const int _G0 = 5, _G1 = 6, _G2 = 7, _G3 = 8, _G4 = 9, _G5 = 10, _G6 = 11, _G7 = 12;
  private const int _B0 = 13, _B1 = 14, _B2 = 15, _B3 = 16, _B4 = 17;
  private const int _BlockSize = 0x300;

  /// <summary>Encodes a sensor.</summary>
  /// <param name="samples">Width × height samples, each below 2^bits.</param>
  /// <param name="width">A multiple of 24, at least 768.</param>
  /// <param name="height">A multiple of 6.</param>
  /// <param name="xTrans">X-Trans (6×6 cell) or Bayer (2×2).</param>
  /// <param name="pattern">The cell, row-major.</param>
  /// <param name="bits">12, 14 or 16.</param>
  /// <param name="qBases">Null for lossless; for lossy, the quantiser of each group of six rows.</param>
  /// <returns>The stream, header first, and the samples it decodes to.</returns>
  internal static (byte[] Stream, ushort[] Decoded) Encode(ushort[] samples, int width, int height, bool xTrans, byte[] pattern, int bits, byte[]? qBases = null) {
    if (width % 24 != 0 || width < _BlockSize || height % 6 != 0)
      throw new ArgumentException("The compressed stream needs a width that is a multiple of 24 (at least 768) and a height that is a multiple of 6.");

    var blocks = (width + _BlockSize - 1) / _BlockSize;
    var lines = height / 6;
    var qStep = (lines + 0xF) & ~0xF;
    var decoded = new ushort[samples.Length];
    var blockData = new byte[blocks][];
    for (var block = 0; block < blocks; ++block) {
      var stripeWidth = block + 1 == blocks ? width - _BlockSize * block : _BlockSize;
      var stripe = new Stripe(xTrans, pattern, bits, width, qBases != null);
      blockData[block] = stripe.Encode(samples, decoded, block, stripeWidth, lines, qBases);
    }

    var stream = new List<byte>();
    var header = new byte[16];
    BinaryPrimitives.WriteUInt16BigEndian(header, 0x4953);
    header[2] = (byte)(qBases == null ? 1 : 0);
    header[3] = (byte)(xTrans ? 16 : 0);
    header[4] = (byte)bits;
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(5), (ushort)height);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(7), (ushort)(blocks * _BlockSize));
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(9), (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(11), _BlockSize);
    header[13] = (byte)blocks;
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(14), (ushort)lines);
    stream.AddRange(header);

    var sizes = new byte[(4 * blocks + 0xF) & ~0xF];
    for (var block = 0; block < blocks; ++block)
      BinaryPrimitives.WriteUInt32BigEndian(sizes.AsSpan(block * 4), (uint)blockData[block].Length);
    stream.AddRange(sizes);

    if (qBases != null)
      for (var block = 0; block < blocks; ++block) {
        var list = new byte[qStep];
        qBases.AsSpan(0, lines).CopyTo(list);
        stream.AddRange(list);
      }

    foreach (var data in blockData)
      stream.AddRange(data);

    return (stream.ToArray(), decoded);
  }

  private sealed class QTable {
    public sbyte[] Table = [];
    public int QBase;
    public int MaxGrad;
    public int GradMultiplier;
    public int TotalValues;
    public int RawBits;
  }

  private enum EvenKind { Coded, Interpolated, CodedUnlessMultipleOfFour, InterpolatedAtTwoModFour }

  private sealed class Stripe {
    private readonly bool _xTrans;
    private readonly byte[] _pattern;
    private readonly int _bits;
    private readonly int _width;
    private readonly bool _lossy;
    private readonly int _lineWidth;
    private readonly int _stride;
    private readonly int _maxValue;
    private readonly ushort[] _lines;
    private readonly int[] _target;
    private int _maxBits;
    private readonly QTable[] _q = [new(), new(), new(), new()];
    private readonly int[][] _grad1 = new int[6][];
    private readonly int[][] _grad2 = new int[6][];
    private readonly int[][][] _lossy1 = new int[6][][];
    private readonly int[][][] _lossy2 = new int[6][][];
    private readonly FujiRafBuilder.BitWriter _writer = new();

    public Stripe(bool xTrans, byte[] pattern, int bits, int width, bool lossy) {
      this._xTrans = xTrans;
      this._pattern = pattern;
      this._bits = bits;
      this._width = width;
      this._lossy = lossy;
      this._lineWidth = xTrans ? _BlockSize * 2 / 3 : _BlockSize >> 1;
      this._stride = this._lineWidth + 2;
      this._maxValue = (1 << bits) - 1;
      this._lines = new ushort[18 * this._stride];
      this._target = new int[18 * this._stride];
      for (var i = 0; i < 6; ++i) {
        this._grad1[i] = new int[41];
        this._grad2[i] = new int[41];
        this._lossy1[i] = [new int[5], new int[5], new int[5]];
        this._lossy2[i] = [new int[5], new int[5], new int[5]];
      }

      var size = 2 << bits;
      if (!lossy) {
        this._MainTable(0, size);
        this._MainGrads();
      } else {
        this._LossyTables(size);
        for (var k = 0; k < 3; ++k) {
          var maxDiff = Math.Max(2, (this._q[k + 1].TotalValues + 0x20) >> 6);
          for (var set = 0; set < 6; ++set) {
            Array.Fill(this._lossy1[set][k], maxDiff);
            Array.Fill(this._lossy2[set][k], 1);
          }
        }
      }
    }

    public byte[] Encode(ushort[] samples, ushort[] decoded, int block, int stripeWidth, int totalLines, byte[]? qBases) {
      var current = -1;
      for (var line = 0; line < totalLines; ++line) {
        if (qBases != null && (line == 0 || qBases[line] != current)) {
          this._MainTable(qBases[line], 2 << this._bits);
          this._MainGrads();
          current = qBases[line];
        }

        // What each line position should hold; -1 where no photosite lands.
        Array.Fill(this._target, -1);
        this._Visit(block, line, stripeWidth, (raw, at) => {
          if (this._target[at] >= 0 && this._target[at] != samples[raw])
            throw new InvalidOperationException("Two photosites share one line position.");

          this._target[at] = samples[raw];
        });

        if (this._xTrans) {
          this._Pass(_R2, EvenKind.Interpolated, _G2, EvenKind.Coded, 0);
          this._Extend(_R2, _R4);
          this._Extend(_G2, _G7);
          this._Pass(_G3, EvenKind.Coded, _B2, EvenKind.Interpolated, 1);
          this._Extend(_G2, _G7);
          this._Extend(_B2, _B4);
          this._Pass(_R3, EvenKind.CodedUnlessMultipleOfFour, _G4, EvenKind.Interpolated, 2);
          this._Extend(_R2, _R4);
          this._Extend(_G2, _G7);
          this._Pass(_G5, EvenKind.Coded, _B3, EvenKind.InterpolatedAtTwoModFour, 0);
          this._Extend(_G2, _G7);
          this._Extend(_B2, _B4);
          this._Pass(_R4, EvenKind.InterpolatedAtTwoModFour, _G6, EvenKind.Coded, 1);
          this._Extend(_R2, _R4);
          this._Extend(_G2, _G7);
          this._Pass(_G7, EvenKind.Interpolated, _B4, EvenKind.CodedUnlessMultipleOfFour, 2);
          this._Extend(_G2, _G7);
          this._Extend(_B2, _B4);
        } else {
          this._Pass(_R2, EvenKind.Coded, _G2, EvenKind.Coded, 0);
          this._Extend(_R2, _R4);
          this._Extend(_G2, _G7);
          this._Pass(_G3, EvenKind.Coded, _B2, EvenKind.Coded, 1);
          this._Extend(_G2, _G7);
          this._Extend(_B2, _B4);
          this._Pass(_R3, EvenKind.Coded, _G4, EvenKind.Coded, 2);
          this._Extend(_R2, _R4);
          this._Extend(_G2, _G7);
          this._Pass(_G5, EvenKind.Coded, _B3, EvenKind.Coded, 0);
          this._Extend(_G2, _G7);
          this._Extend(_B2, _B4);
          this._Pass(_R4, EvenKind.Coded, _G6, EvenKind.Coded, 1);
          this._Extend(_R2, _R4);
          this._Extend(_G2, _G7);
          this._Pass(_G7, EvenKind.Coded, _B4, EvenKind.Coded, 2);
          this._Extend(_G2, _G7);
          this._Extend(_B2, _B4);
        }

        this._Copy(_R3, _R0);
        this._Copy(_R4, _R1);
        this._Copy(_G6, _G0);
        this._Copy(_G7, _G1);
        this._Copy(_B3, _B0);
        this._Copy(_B4, _B1);

        this._Visit(block, line, stripeWidth, (raw, at) => decoded[raw] = this._lines[at]);

        this._Clear(_R2, 3);
        this._Clear(_G2, 6);
        this._Clear(_B2, 3);
      }

      return this._writer.ToArray();
    }

    /// <summary>Every photosite of a group with the line position it is held at.</summary>
    private void _Visit(int block, int line, int stripeWidth, Action<int, int> visit) {
      var start = _BlockSize * block + 6 * this._width * line;
      for (var row = 0; row < 6; ++row)
        for (var pixel = 0; pixel < stripeWidth; ++pixel) {
          int colour, index;
          if (this._xTrans) {
            colour = this._pattern[row * 6 + pixel % 6];
            var third = pixel % 3;
            index = (((pixel * 2 / 3) & 0x7FFFFFFE) | (third & 1)) + (third >> 1);
          } else {
            colour = this._pattern[(row & 1) * 2 + (pixel & 1)];
            index = pixel >> 1;
          }

          var lineIndex = colour switch { 0 => _R2 + (row >> 1), 2 => _B2 + (row >> 1), _ => _G2 + row };
          visit(start + row * this._width + pixel, lineIndex * this._stride + 1 + index);
        }
    }

    private void _Copy(int from, int to) => Array.Copy(this._lines, from * this._stride, this._lines, to * this._stride, this._stride);

    private void _Clear(int first, int count) {
      Array.Clear(this._lines, first * this._stride, count * this._stride);
      var at = first * this._stride;
      this._lines[at] = this._lines[at - this._stride + 1];
      this._lines[at + this._lineWidth + 1] = this._lines[at - this._stride + this._lineWidth];
    }

    private void _Extend(int first, int last) {
      for (var i = first; i <= last; ++i) {
        var at = i * this._stride;
        this._lines[at] = this._lines[at - this._stride + 1];
        this._lines[at + this._lineWidth + 1] = this._lines[at - this._stride + this._lineWidth];
      }
    }

    private void _Pass(int lineA, EvenKind kindA, int lineB, EvenKind kindB, int set) {
      var width = this._lineWidth;
      var baseA = lineA * this._stride + 1;
      var baseB = lineB * this._stride + 1;
      int even = 0, odd = 1;
      while (even < width || odd < width) {
        if (even < width) {
          this._Even(baseA, even, kindA, set);
          this._Even(baseB, even, kindB, set);
          even += 2;
        }

        if (even > 8) {
          this._Odd(baseA + odd, 3 + set);
          this._Odd(baseB + odd, 3 + set);
          odd += 2;
        }
      }
    }

    private void _Even(int lineBase, int position, EvenKind kind, int set) {
      var at = lineBase + position;
      var coded = kind switch {
        EvenKind.Coded => true,
        EvenKind.Interpolated => false,
        EvenKind.CodedUnlessMultipleOfFour => (position & 3) != 0,
        _ => (position & 3) != 2,
      };

      int rb = this._lines[at - this._stride];
      int rc = this._lines[at - this._stride - 1];
      int rd = this._lines[at - this._stride + 1];
      int rf = this._lines[at - 2 * this._stride];
      var diffRcRb = Math.Abs(rc - rb);
      var diffRfRb = Math.Abs(rf - rb);
      var diffRdRb = Math.Abs(rd - rb);
      int sum;
      if (diffRcRb > diffRfRb && diffRcRb > diffRdRb)
        sum = rf + rd + 2 * rb;
      else if (diffRdRb > diffRcRb && diffRdRb > diffRfRb)
        sum = rf + rc + 2 * rb;
      else
        sum = rd + rc + 2 * rb;

      if (!coded) {
        if (this._target[at] >= 0 && this._target[at] != sum >> 2)
          throw new InvalidOperationException("A photosite falls on a position the stream interpolates.");

        this._lines[at] = (ushort)(sum >> 2);
        return;
      }

      var (q, g1, g2) = this._Context(diffRfRb + diffRcRb, set);
      var grad = q.GradMultiplier * q.Table[this._maxValue + rb - rf] + q.Table[this._maxValue + rc - rb];
      this._lines[at] = this._Code(q, g1, g2, grad, sum >> 2, this._target[at]);
    }

    private void _Odd(int at, int set) {
      int ra = this._lines[at - 1];
      int rb = this._lines[at - this._stride];
      int rc = this._lines[at - this._stride - 1];
      int rd = this._lines[at - this._stride + 1];
      int rg = this._lines[at + 1];
      var (q, g1, g2) = this._Context(Math.Abs(rb - rc) + Math.Abs(rc - ra), set);
      var grad = q.GradMultiplier * q.Table[this._maxValue + rb - rc] + q.Table[this._maxValue + rc - ra];
      var interpolation = (rb > rc && rb > rd) || (rb < rc && rb < rd) ? (rg + ra + 2 * rb) >> 2 : (ra + rg) >> 1;
      this._lines[at] = this._Code(q, g1, g2, grad, interpolation, this._target[at]);
    }

    private (QTable, int[], int[]) _Context(int activity, int set) {
      for (var i = 1; this._q[0].QBase >= i && i < 4; ++i)
        if (activity <= this._q[i].MaxGrad)
          return (this._q[i], this._lossy1[set][i - 1], this._lossy2[set][i - 1]);

      return (this._q[0], this._grad1[set], this._grad2[set]);
    }

    /// <summary>What the decoder makes of a residual.</summary>
    private int _Reconstruct(QTable q, int grad, int interpolation, int residual) {
      var step = 2 * q.QBase + 1;
      var value = grad < 0 ? interpolation - residual * step : interpolation + residual * step;
      if (value < -q.QBase)
        value += q.TotalValues * step;
      else if (value > q.QBase + this._maxValue)
        value -= q.TotalValues * step;

      return value >= 0 ? Math.Min(value, this._maxValue) : 0;
    }

    /// <summary>Chooses the residual that lands nearest the target, writes it, and returns what the decoder will hold.</summary>
    private ushort _Code(QTable q, int[] g1, int[] g2, int grad, int interpolation, int target) {
      var step = 2 * q.QBase + 1;
      var best = 0;
      if (target >= 0) {
        var delta = target - interpolation;
        if (grad < 0)
          delta = -delta;

        var guess = (int)Math.Round(delta / (double)step);
        var bestError = int.MaxValue;
        foreach (var shift in (int[])[0, -q.TotalValues, q.TotalValues])
          for (var nudge = -1; nudge <= 1; ++nudge) {
            var residual = guess + shift + nudge;
            var code = residual >= 0 ? 2 * residual : -2 * residual - 1;
            if (code < 0 || code >= q.TotalValues)
              continue;

            var error = Math.Abs(this._Reconstruct(q, grad, interpolation, residual) - target);
            if (error < bestError) {
              (bestError, best) = (error, residual);
            }
          }
      }

      var unsigned = best >= 0 ? 2 * best : -2 * best - 1;
      var gradient = Math.Abs(grad);
      var decBits = 0;
      if (g2[gradient] < g1[gradient])
        while (decBits <= 14 && (g2[gradient] << ++decBits) < g1[gradient]) { }

      var escape = this._maxBits - q.RawBits - 1;
      if (unsigned >> decBits < escape) {
        this._writer.Write(0, unsigned >> decBits);
        this._writer.Write(1, 1);
        this._writer.Write(unsigned & ((1 << decBits) - 1), decBits);
      } else {
        for (var i = 0; i < escape; ++i)
          this._writer.Write(0, 1);
        this._writer.Write(1, 1);
        this._writer.Write(unsigned - 1, q.RawBits);
      }

      g1[gradient] += Math.Abs(best);
      if (g2[gradient] == 0x40) {
        g1[gradient] >>= 1;
        g2[gradient] >>= 1;
      }

      ++g2[gradient];
      return (ushort)this._Reconstruct(q, grad, interpolation, best);
    }

    private void _MainGrads() {
      var maxDiff = Math.Max(2, (this._q[0].TotalValues + 0x20) >> 6);
      for (var set = 0; set < 6; ++set) {
        Array.Fill(this._grad1[set], maxDiff);
        Array.Fill(this._grad2[set], 1);
      }
    }

    private void _MainTable(int qBase, int size) {
      var q = this._q[0];
      q.Table = new sbyte[size];
      var maxValue = this._maxValue + 1;
      int[] points = [qBase, 3 * qBase + 0x12, 5 * qBase + 0x43, 7 * qBase + 0x114, this._maxValue];
      if (points[1] >= maxValue || points[1] < qBase + 1)
        points[1] = qBase + 1;
      if (points[2] < points[1] || points[2] >= maxValue)
        points[2] = points[1];
      if (points[3] < points[2] || points[3] >= maxValue)
        points[3] = points[2];

      _Setup(q.Table, points);
      q.QBase = qBase;
      q.TotalValues = (points[4] + 2 * qBase) / (2 * qBase + 1) + 1;
      q.RawBits = _Log2Ceil(q.TotalValues);
      q.GradMultiplier = 9;
      this._maxBits = 4 * _Log2Ceil(points[4] + 1);
    }

    private void _LossyTables(int size) {
      var max = this._maxValue;
      (int QBase, int MaxGrad, int P1, int P2, int P3)[] specs = [(0, 5, 0x12, 0x43, 0x114), (1, 6, 0x15, 0x48, 0x11B), (2, 7, 0x18, 0x4D, 0x122)];
      for (var k = 0; k < 3; ++k) {
        var (qBase, maxGrad, p1, p2, p3) = specs[k];
        var q = this._q[k + 1];
        q.Table = new sbyte[size];
        q.QBase = qBase;
        q.MaxGrad = maxGrad;
        q.GradMultiplier = 3;
        q.TotalValues = (max + 2 * qBase) / (2 * qBase + 1) + 1;
        q.RawBits = _Log2Ceil(q.TotalValues);
        var a = max >= p1 ? p1 : qBase + 1;
        var b = max >= p2 ? p2 : a;
        var c = max >= p3 ? p3 : b;
        _Setup(q.Table, [qBase, a, b, c, max]);
      }

      this._q[0].QBase = -1;
    }

    private static void _Setup(sbyte[] table, int[] p) {
      var i = 0;
      for (var v = -p[4]; v <= p[4]; ++v, ++i)
        table[i] = (sbyte)(v <= -p[3] ? -4 : v <= -p[2] ? -3 : v <= -p[1] ? -2 : v < -p[0] ? -1 : v <= p[0] ? 0 : v < p[1] ? 1 : v < p[2] ? 2 : v < p[3] ? 3 : 4);
    }

    private static int _Log2Ceil(int value) {
      var result = 0;
      if (value-- != 0)
        do
          ++result;
        while ((value >>= 1) != 0);

      return result;
    }
  }
}
