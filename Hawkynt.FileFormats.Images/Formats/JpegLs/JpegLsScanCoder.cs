using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.JpegLs;

/// <summary>The JPEG-LS (ITU-T T.87) scan coder: context modelling, regular and run mode, near-lossless reconstruction,
/// limited-length Golomb codes and the bit stuffing of the entropy-coded segment.</summary>
/// <remarks>Written from ITU-T T.87 (06/98) Annex A; the J table is copied from table A.2 (rung 3). Checked sample for
/// sample against CharLS (BSD-3-Clause) through imagecodecs.</remarks>
internal sealed class JpegLsScanCoder {

  /// <summary>T.87 table A.2: the run-length order for each RUNindex.</summary>
  internal static readonly int[] J = [0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 9, 10, 11, 12, 13, 14, 15];

  private const int _RegularContexts = 365;

  internal readonly int MaxVal, Near, T1, T2, T3, Reset, Range, Qbpp, Limit;
  private readonly int _step;
  private readonly int[] _a = new int[_RegularContexts + 2];
  private readonly int[] _b = new int[_RegularContexts];
  private readonly int[] _c = new int[_RegularContexts];
  private readonly int[] _n = new int[_RegularContexts + 2];
  private readonly int[] _nn = new int[2];

  internal JpegLsScanCoder(int maxVal, int near, int t1, int t2, int t3, int reset) {
    if (maxVal < 1 || maxVal > 65535 || near < 0 || near > Math.Min(255, maxVal / 2) || reset < 3)
      throw new InvalidDataException($"JPEG-LS parameters MAXVAL {maxVal}, NEAR {near}, RESET {reset} are not valid.");
    (this.MaxVal, this.Near, this.T1, this.T2, this.T3, this.Reset) = (maxVal, near, t1, t2, t3, reset);
    this._step = 2 * near + 1;
    this.Range = (maxVal + 2 * near) / this._step + 1;
    this.Qbpp = CeilLog2(this.Range);
    var bpp = Math.Max(2, CeilLog2(maxVal + 1));
    this.Limit = 2 * (bpp + Math.Max(8, bpp));
    var initial = Math.Max(2, (this.Range + 32) / 64);
    Array.Fill(this._a, initial);
    Array.Fill(this._n, 1);
  }

  /// <summary>A coder with T.87 C.2.4.1.1 default thresholds for any threshold given as 0.</summary>
  internal static JpegLsScanCoder Create(int maxVal, int near, int t1 = 0, int t2 = 0, int t3 = 0, int reset = 0) {
    var (d1, d2, d3) = DefaultThresholds(maxVal, near);
    return new(maxVal, near, t1 == 0 ? d1 : t1, t2 == 0 ? d2 : t2, t3 == 0 ? d3 : t3, reset == 0 ? 64 : reset);
  }

  /// <summary>T.87 C.2.4.1.1.</summary>
  internal static (int T1, int T2, int T3) DefaultThresholds(int maxVal, int near) {
    static int Clamp(int value, int low, int high) => value > high || value < low ? low : value;
    if (maxVal >= 128) {
      var factor = (Math.Min(maxVal, 4095) + 128) / 256;
      var t1 = Clamp(factor * (3 - 2) + 2 + 3 * near, near + 1, maxVal);
      var t2 = Clamp(factor * (7 - 3) + 3 + 5 * near, t1, maxVal);
      return (t1, t2, Clamp(factor * (21 - 4) + 4 + 7 * near, t2, maxVal));
    } else {
      var factor = 256 / (maxVal + 1);
      var t1 = Clamp(Math.Max(2, 3 / factor + 3 * near), near + 1, maxVal);
      var t2 = Clamp(Math.Max(3, 7 / factor + 5 * near), t1, maxVal);
      return (t1, t2, Clamp(Math.Max(4, 21 / factor + 7 * near), t2, maxVal));
    }
  }

  internal static int CeilLog2(int value) {
    var bits = 0;
    while ((1 << bits) < value)
      ++bits;
    return bits;
  }

  private int _Quantize(int d) {
    if (d <= -this.T3) return -4;
    if (d <= -this.T2) return -3;
    if (d <= -this.T1) return -2;
    if (d < -this.Near) return -1;
    if (d <= this.Near) return 0;
    if (d < this.T1) return 1;
    if (d < this.T2) return 2;
    if (d < this.T3) return 3;
    return 4;
  }

  internal static int Predict(int ra, int rb, int rc)
    => rc >= Math.Max(ra, rb) ? Math.Min(ra, rb) : rc <= Math.Min(ra, rb) ? Math.Max(ra, rb) : ra + rb - rc;

  private int _Clamp(int value) => value < 0 ? 0 : value > this.MaxVal ? this.MaxVal : value;

  private int _Reconstruct(int predicted, int error) {
    var value = predicted + error * this._step;
    if (value < -this.Near)
      value += this.Range * this._step;
    else if (value > this.MaxVal + this.Near)
      value -= this.Range * this._step;
    return this._Clamp(value);
  }

  private int _ReduceError(int error) {
    // Quantize for near-lossless, then take the error modulo RANGE into [-(RANGE-1)/2, RANGE/2] (T.87 A.4.4/A.4.5).
    if (this.Near > 0)
      error = error > 0 ? (error + this.Near) / this._step : -((this.Near - error) / this._step);
    if (error < 0)
      error += this.Range;
    if (error >= (this.Range + 1) / 2)
      error -= this.Range;
    return error;
  }

  private void _UpdateRegular(int q, int error) {
    var a = this._a[q] + Math.Abs(error);
    var b = this._b[q] + error * this._step;
    var n = this._n[q];
    if (n == this.Reset) {
      a >>= 1;
      b >>= 1;
      n >>= 1;
    }

    ++n;
    this._a[q] = a;
    this._n[q] = n;
    if (b + n <= 0) {
      b += n;
      if (b <= -n)
        b = -n + 1;
      if (this._c[q] > -128)
        --this._c[q];
    } else if (b > 0) {
      b -= n;
      if (b > 0)
        b = 0;
      if (this._c[q] < 127)
        ++this._c[q];
    }

    this._b[q] = b;
  }

  private int _K(int q) {
    var k = 0;
    while ((this._n[q] << k) < this._a[q] && k < 24)
      ++k;
    return k;
  }

  // ------------------------------------------------------------------------------------------------
  // Decoding
  // ------------------------------------------------------------------------------------------------

  /// <summary>Reads the stuffed entropy-coded segment.</summary>
  internal sealed class BitInput(byte[] data, int start, int end) {
    private int _position = start;
    private ulong _buffer;
    private int _bits;
    private int _previous;

    private void _Fill() {
      while (this._bits <= 56) {
        int value, width;
        if (this._position < end) {
          value = data[this._position++];
          width = this._previous == 0xFF ? 7 : 8;
          this._previous = value;
        } else {
          value = 0;
          width = 8;
        }

        this._buffer |= (ulong)(value & ((1 << width) - 1)) << (64 - width - this._bits);
        this._bits += width;
      }
    }

    public int Read(int count) {
      if (count == 0)
        return 0;
      if (this._bits < count)
        this._Fill();
      var value = (int)(this._buffer >> (64 - count));
      this._buffer <<= count;
      this._bits -= count;
      return value;
    }

    public int ReadBit() => this.Read(1);

    /// <summary>Counts zero bits up to the first one bit, which it consumes.</summary>
    public int ReadUnary(int limit) {
      var zeros = 0;
      while (this.ReadBit() == 0)
        if (++zeros > limit)
          throw new InvalidDataException("JPEG-LS code is longer than LIMIT allows.");
      return zeros;
    }

    public bool Overrun => this._position >= end && this._bits < 0;
  }

  private static int _DecodeValue(BitInput input, int k, int limit, int qbpp) {
    var high = input.ReadUnary(limit);
    if (high >= limit - (qbpp + 1))
      return input.Read(qbpp) + 1;
    return k == 0 ? high : (high << k) + input.Read(k);
  }

  /// <summary>Decodes one component's line given the previous reconstructed line, both with one guard sample at
  /// index 0 and one past the end (T.87 A.2.1 edge rules).</summary>
  internal void DecodeLine(BitInput input, int[] previous, int[] current, int width, ref int runIndex) {
    current[0] = previous[1];
    previous[width + 1] = previous[width];
    var x = 1;
    while (x <= width) {
      int ra = current[x - 1], rb = previous[x], rc = previous[x - 1], rd = previous[x + 1];
      int d1 = rd - rb, d2 = rb - rc, d3 = rc - ra;
      if (Math.Abs(d1) <= this.Near && Math.Abs(d2) <= this.Near && Math.Abs(d3) <= this.Near) {
        x = this._DecodeRun(input, previous, current, x, width, ref runIndex);
        continue;
      }

      int q1 = this._Quantize(d1), q2 = this._Quantize(d2), q3 = this._Quantize(d3);
      var q = 81 * q1 + 9 * q2 + q3;
      var sign = 1;
      if (q < 0) {
        q = -q;
        sign = -1;
      }

      var predicted = this._Clamp(Predict(ra, rb, rc) + sign * this._c[q]);
      var k = this._K(q);
      var mapped = _DecodeValue(input, k, this.Limit, this.Qbpp);
      var error = (mapped & 1) == 0 ? mapped >> 1 : -((mapped + 1) >> 1);
      if (k == 0 && this.Near == 0 && 2 * this._b[q] + this._n[q] - 1 < 0)
        error = -error - 1;
      this._UpdateRegular(q, error);
      current[x] = this._Reconstruct(predicted, sign * error);
      ++x;
    }
  }

  private int _DecodeRun(BitInput input, int[] previous, int[] current, int x, int width, ref int runIndex) {
    var ra = current[x - 1];
    var end = width + 1;
    while (input.ReadBit() == 1) {
      var count = Math.Min(1 << J[runIndex], end - x);
      for (var i = 0; i < count; ++i)
        current[x++] = ra;
      if (count == 1 << J[runIndex] && runIndex < 31)
        ++runIndex;
      if (x == end)
        return x;
    }

    var remainder = J[runIndex] > 0 ? input.Read(J[runIndex]) : 0;
    if (x + remainder >= end)
      throw new InvalidDataException("JPEG-LS run runs past the end of its line.");
    for (var i = 0; i < remainder; ++i)
      current[x++] = ra;

    // Run interruption sample (T.87 A.7.2).
    var rb = previous[x];
    var type = Math.Abs(ra - rb) <= this.Near ? 1 : 0;
    var error = this._DecodeInterruption(input, type, runIndex);
    current[x] = type == 1 ? this._Reconstruct(ra, error) : this._Reconstruct(rb, error * (ra > rb ? -1 : 1));
    if (runIndex > 0)
      --runIndex;
    return x + 1;
  }

  private void _UpdateRun(int type, int error, int emapped) {
    var context = _RegularContexts + type;
    if (error < 0)
      ++this._nn[type];
    this._a[context] += (emapped + 1 - type) >> 1;
    if (this._n[context] == this.Reset) {
      this._a[context] >>= 1;
      this._n[context] >>= 1;
      this._nn[type] >>= 1;
    }

    ++this._n[context];
  }

  // ------------------------------------------------------------------------------------------------
  // Encoding
  // ------------------------------------------------------------------------------------------------

  /// <summary>Writes the entropy-coded segment with T.87 bit stuffing.</summary>
  internal sealed class BitOutput {
    private readonly List<byte> _bytes = [];
    private int _current;
    private int _filled;
    private int _capacity = 8;

    public void Write(int value, int count) {
      for (var bit = count - 1; bit >= 0; --bit) {
        this._current = (this._current << 1) | ((value >> bit) & 1);
        if (++this._filled < this._capacity)
          continue;
        this._bytes.Add((byte)this._current);
        this._capacity = this._current == 0xFF ? 7 : 8;
        this._current = 0;
        this._filled = 0;
      }
    }

    public void WriteZeros(int count) {
      for (var i = 0; i < count; ++i)
        this.Write(0, 1);
    }

    public byte[] Finish() {
      if (this._filled > 0)
        this._bytes.Add((byte)(this._current << (this._capacity - this._filled)));
      if (this._bytes.Count > 0 && this._bytes[^1] == 0xFF)
        this._bytes.Add(0x00);
      return this._bytes.ToArray();
    }
  }

  private static void _EncodeValue(BitOutput output, int value, int k, int limit, int qbpp) {
    var high = value >> k;
    if (high < limit - qbpp - 1) {
      output.WriteZeros(high);
      output.Write(1, 1);
      output.Write(value & ((1 << k) - 1), k);
    } else {
      output.WriteZeros(limit - qbpp - 1);
      output.Write(1, 1);
      output.Write(value - 1, qbpp);
    }
  }

  /// <summary>Encodes one component's line; <paramref name="current"/> holds the source samples and receives the
  /// reconstructed ones (equal for lossless coding).</summary>
  internal void EncodeLine(BitOutput output, int[] previous, int[] current, int width, ref int runIndex) {
    current[0] = previous[1];
    previous[width + 1] = previous[width];
    var x = 1;
    while (x <= width) {
      int ra = current[x - 1], rb = previous[x], rc = previous[x - 1], rd = previous[x + 1];
      int d1 = rd - rb, d2 = rb - rc, d3 = rc - ra;
      if (Math.Abs(d1) <= this.Near && Math.Abs(d2) <= this.Near && Math.Abs(d3) <= this.Near) {
        x = this._EncodeRun(output, previous, current, x, width, ref runIndex);
        continue;
      }

      int q1 = this._Quantize(d1), q2 = this._Quantize(d2), q3 = this._Quantize(d3);
      var q = 81 * q1 + 9 * q2 + q3;
      var sign = 1;
      if (q < 0) {
        q = -q;
        sign = -1;
      }

      var predicted = this._Clamp(Predict(ra, rb, rc) + sign * this._c[q]);
      var error = this._ReduceError(sign * (current[x] - predicted));
      var k = this._K(q);
      int mapped;
      if (k == 0 && this.Near == 0 && 2 * this._b[q] + this._n[q] - 1 < 0)
        mapped = error >= 0 ? 2 * error + 1 : -2 * (error + 1);
      else
        mapped = error >= 0 ? 2 * error : -2 * error - 1;
      _EncodeValue(output, mapped, k, this.Limit, this.Qbpp);
      this._UpdateRegular(q, error);
      current[x] = this._Reconstruct(predicted, sign * error);
      ++x;
    }
  }

  private int _EncodeRun(BitOutput output, int[] previous, int[] current, int x, int width, ref int runIndex) {
    var ra = current[x - 1];
    var end = width + 1;
    var length = 0;
    while (x + length < end && Math.Abs(current[x + length] - ra) <= this.Near)
      ++length;
    for (var i = 0; i < length; ++i)
      current[x + i] = ra;

    var remaining = length;
    while (remaining >= 1 << J[runIndex]) {
      output.Write(1, 1);
      remaining -= 1 << J[runIndex];
      if (runIndex < 31)
        ++runIndex;
    }

    x += length;
    if (x == end) {
      if (remaining > 0)
        output.Write(1, 1);
      return x;
    }

    output.Write(0, 1);
    output.Write(remaining, J[runIndex]);

    var rb = previous[x];
    var type = Math.Abs(ra - rb) <= this.Near ? 1 : 0;
    var predicted = type == 1 ? ra : rb;
    var sign = type == 1 || ra <= rb ? 1 : -1;
    var error = this._ReduceError(sign * (current[x] - predicted));
    this._EncodeInterruption(output, type, error, runIndex);
    current[x] = this._Reconstruct(predicted, sign * error);
    if (runIndex > 0)
      --runIndex;
    return x + 1;
  }

  private int _InterruptionK(int type) {
    var context = _RegularContexts + type;
    var temp = this._a[context] + (this._n[context] >> 1) * type;
    var k = 0;
    while ((this._n[context] << k) < temp && k < 24)
      ++k;
    return k;
  }

  /// <summary>T.87 A.7.2: one run interruption error in context 365 + <paramref name="type"/>.</summary>
  private int _DecodeInterruption(BitInput input, int type, int runIndex) {
    var context = _RegularContexts + type;
    var k = this._InterruptionK(type);
    var emapped = _DecodeValue(input, k, this.Limit - J[runIndex] - 1, this.Qbpp);
    var value = emapped + type;
    var map = (value & 1) != 0;
    var magnitude = (value + (map ? 1 : 0)) / 2;
    var error = (k != 0 || 2 * this._nn[type] >= this._n[context]) == map ? -magnitude : magnitude;
    this._UpdateRun(type, error, emapped);
    return error;
  }

  private void _EncodeInterruption(BitOutput output, int type, int error, int runIndex) {
    var context = _RegularContexts + type;
    var k = this._InterruptionK(type);
    var map = k == 0 && error > 0 && 2 * this._nn[type] < this._n[context]
      || error < 0 && 2 * this._nn[type] >= this._n[context]
      || error < 0 && k != 0;
    var emapped = 2 * Math.Abs(error) - type - (map ? 1 : 0);
    _EncodeValue(output, emapped, k, this.Limit - J[runIndex] - 1, this.Qbpp);
    this._UpdateRun(type, error, emapped);
  }

  // ------------------------------------------------------------------------------------------------
  // Sample interleaving (T.87 A.8): the components of a pixel are coded together; a pixel starts a run only where
  // every component's gradients are within NEAR, and a run continues while every component matches Ra.
  // ------------------------------------------------------------------------------------------------

  private (int Q, int Sign) _Context(int ra, int rb, int rc, int rd) {
    var q = 81 * this._Quantize(rd - rb) + 9 * this._Quantize(rb - rc) + this._Quantize(rc - ra);
    return q < 0 ? (-q, -1) : (q, 1);
  }

  internal void DecodeSampleLine(BitInput input, int[][] previous, int[][] current, int width, ref int runIndex) {
    var count = previous.Length;
    for (var c = 0; c < count; ++c) {
      current[c][0] = previous[c][1];
      previous[c][width + 1] = previous[c][width];
    }

    Span<int> qs = stackalloc int[4];
    Span<int> signs = stackalloc int[4];
    var x = 1;
    while (x <= width) {
      var flat = true;
      for (var c = 0; c < count; ++c) {
        (qs[c], signs[c]) = this._Context(current[c][x - 1], previous[c][x], previous[c][x - 1], previous[c][x + 1]);
        flat &= qs[c] == 0;
      }

      if (!flat) {
        for (var c = 0; c < count; ++c) {
          var q = qs[c];
          var predicted = this._Clamp(Predict(current[c][x - 1], previous[c][x], previous[c][x - 1]) + signs[c] * this._c[q]);
          var k = this._K(q);
          var mapped = _DecodeValue(input, k, this.Limit, this.Qbpp);
          var error = (mapped & 1) == 0 ? mapped >> 1 : -((mapped + 1) >> 1);
          if (k == 0 && this.Near == 0 && 2 * this._b[q] + this._n[q] - 1 < 0)
            error = -error - 1;
          this._UpdateRegular(q, error);
          current[c][x] = this._Reconstruct(predicted, signs[c] * error);
        }

        ++x;
        continue;
      }

      var end = width + 1;
      var interrupted = true;
      while (input.ReadBit() == 1) {
        var run = Math.Min(1 << J[runIndex], end - x);
        for (var i = 0; i < run; ++i, ++x)
          for (var c = 0; c < count; ++c)
            current[c][x] = current[c][x - 1];
        if (run == 1 << J[runIndex] && runIndex < 31)
          ++runIndex;
        if (x == end) {
          interrupted = false;
          break;
        }
      }

      if (!interrupted)
        continue;
      var remainder = J[runIndex] > 0 ? input.Read(J[runIndex]) : 0;
      if (x + remainder >= end)
        throw new InvalidDataException("JPEG-LS run runs past the end of its line.");
      for (var i = 0; i < remainder; ++i, ++x)
        for (var c = 0; c < count; ++c)
          current[c][x] = current[c][x - 1];

      for (var c = 0; c < count; ++c) {
        int ra = current[c][x - 1], rb = previous[c][x];
        var error = this._DecodeInterruption(input, 0, runIndex);
        current[c][x] = this._Reconstruct(rb, error * (ra > rb ? -1 : 1));
      }

      if (runIndex > 0)
        --runIndex;
      ++x;
    }
  }

  internal void EncodeSampleLine(BitOutput output, int[][] previous, int[][] current, int width, ref int runIndex) {
    var count = previous.Length;
    for (var c = 0; c < count; ++c) {
      current[c][0] = previous[c][1];
      previous[c][width + 1] = previous[c][width];
    }

    Span<int> qs = stackalloc int[4];
    Span<int> signs = stackalloc int[4];
    var x = 1;
    while (x <= width) {
      var flat = true;
      for (var c = 0; c < count; ++c) {
        (qs[c], signs[c]) = this._Context(current[c][x - 1], previous[c][x], previous[c][x - 1], previous[c][x + 1]);
        flat &= qs[c] == 0;
      }

      if (!flat) {
        for (var c = 0; c < count; ++c) {
          var q = qs[c];
          var predicted = this._Clamp(Predict(current[c][x - 1], previous[c][x], previous[c][x - 1]) + signs[c] * this._c[q]);
          var error = this._ReduceError(signs[c] * (current[c][x] - predicted));
          var k = this._K(q);
          var mapped = k == 0 && this.Near == 0 && 2 * this._b[q] + this._n[q] - 1 < 0
            ? error >= 0 ? 2 * error + 1 : -2 * (error + 1)
            : error >= 0 ? 2 * error : -2 * error - 1;
          _EncodeValue(output, mapped, k, this.Limit, this.Qbpp);
          this._UpdateRegular(q, error);
          current[c][x] = this._Reconstruct(predicted, signs[c] * error);
        }

        ++x;
        continue;
      }

      var end = width + 1;
      var length = 0;
      while (x + length < end) {
        var near = true;
        for (var c = 0; c < count && near; ++c)
          near = Math.Abs(current[c][x + length] - current[c][x - 1]) <= this.Near;
        if (!near)
          break;
        ++length;
      }

      for (var i = 0; i < length; ++i)
        for (var c = 0; c < count; ++c)
          current[c][x + i] = current[c][x - 1];
      var remaining = length;
      while (remaining >= 1 << J[runIndex]) {
        output.Write(1, 1);
        remaining -= 1 << J[runIndex];
        if (runIndex < 31)
          ++runIndex;
      }

      x += length;
      if (x == end) {
        if (remaining > 0)
          output.Write(1, 1);
        continue;
      }

      output.Write(0, 1);
      output.Write(remaining, J[runIndex]);
      for (var c = 0; c < count; ++c) {
        int ra = current[c][x - 1], rb = previous[c][x];
        var sign = ra > rb ? -1 : 1;
        var error = this._ReduceError(sign * (current[c][x] - rb));
        this._EncodeInterruption(output, 0, error, runIndex);
        current[c][x] = this._Reconstruct(rb, sign * error);
      }

      if (runIndex > 0)
        --runIndex;
      ++x;
    }
  }
}
