using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Developing corrections from the embedded Phase One sensor calibration directory.</summary>
/// <remarks>Rung 1: LibRaw phase_one_correct/phase_one_flat_field and RawSpeed IiqDecoder.
/// Unprocessed CFA samples are never modified. The calibrated copy is black-subtracted. Entries are located from the
/// calibration header as LibRaw does: relative to its start and possibly past the length the raw directory gives it;
/// an entry outside the file is skipped. The defect repair is an approximation (a same-colour 5×5 average), not
/// LibRaw's gradient and DNG SDK column repair, so developed output can differ from LibRaw's at defect positions.</remarks>
internal static class PhaseOneCalibration {
  internal static ushort[]? Apply(ReadOnlySpan<byte> block, ushort[] samples, int width, int height, byte[] pattern,
    int splitColumn, int splitRow, int black, short[]? rowBlack, short[]? columnBlack) {
    if (block.Length < 12)
      throw new InvalidDataException("Truncated Phase One calibration header.");
    var little = block.StartsWith("II"u8);
    if (!little && !block.StartsWith("MM"u8))
      throw new InvalidDataException("Invalid Phase One calibration byte order.");
    var at = _U32(block[8..], little);
    if (at > block.Length - 8L)
      throw new InvalidDataException("Invalid Phase One calibration directory.");
    var count = _U32(block[(int)at..], little);
    if (count > 2048 || at + 8L + count * 12L > block.Length)
      throw new InvalidDataException("Truncated Phase One calibration directory.");

    ushort[]? result = null;
    var quadrantApplied = false;
    for (var i = 0; i < count; ++i) {
      var entry = block[((int)at + 8 + i * 12)..];
      var tag = _U32(entry, little);
      var length = _U32(entry[4..], little);
      var offset = _U32(entry[8..], little);
      if (tag is not (0x400 or 0x401 or 0x40b or 0x410 or 0x416 or 0x41a or 0x41e or 0x431))
        continue;
      if ((long)offset + length > block.Length)
        continue;
      // LibRaw applies the first quadrant multipliers only, and the combined quadrant curve only without them.
      if (tag == 0x41e && quadrantApplied)
        continue;
      if (tag == 0x431 && (quadrantApplied || splitColumn <= 0 || splitColumn >= width || splitRow <= 0 || splitRow >= height))
        continue;
      if (tag is 0x41e or 0x431)
        quadrantApplied = true;

      if (result == null) {
        result = new ushort[samples.Length];
        for (var y = 0; y < height; ++y)
          for (var x = 0; x < width; ++x) {
            var value = samples[y * width + x] - black;
            if (rowBlack != null)
              value += rowBlack[y * 2 + (x >= splitColumn ? 1 : 0)];
            if (columnBlack != null)
              value += columnBlack[x * 2 + (y >= splitRow ? 1 : 0)];
            result[y * width + x] = _Clamp(value);
          }
      }

      var payload = block.Slice((int)offset, (int)length);
      switch (tag) {
        case 0x400:
          _Defects(payload, little, result, width, height, pattern);
          break;
        case 0x401:
        case 0x40b:
        case 0x410:
        case 0x416:
          _FlatField(payload, little, result, width, height, pattern, tag == 0x40b, tag == 0x401);
          break;
        case 0x41a:
          if (payload.Length < 16)
            throw new InvalidDataException("Truncated Phase One polynomial calibration.");
          // LibRaw evaluates num = num * i + poly[j] for j = 3..0: the fourth float is the cubic term.
          var a = _Float(payload, little);
          var b = _Float(payload[4..], little);
          var c = _Float(payload[8..], little);
          var d = _Float(payload[12..], little);
          for (var p = 0; p < result.Length; ++p) {
            var v = (float)result[p];
            result[p] = _Clamp(((d * v + c) * v + b) * v + a + v);
          }
          break;
        case 0x41e:
          if (payload.Length < 76)
            throw new InvalidDataException("Truncated Phase One quadrant gains.");
          float[] gains = [1 + _Float(payload[16..], little), 1 + _Float(payload[40..], little),
            1 + _Float(payload[56..], little), 1 + _Float(payload[72..], little)];
          for (var y = 0; y < height; ++y)
            for (var x = 0; x < width; ++x)
              result[y * width + x] = _Clamp(result[y * width + x] * gains[(y >= splitRow ? 2 : 0) + (x >= splitColumn ? 1 : 0)]);
          break;
        case 0x431:
          if (payload.Length < 140)
            throw new InvalidDataException("Truncated Phase One combined quadrant calibration.");
          var xs = new double[9];
          xs[^1] = 65535;
          for (var p = 1; p < 8; ++p) {
            xs[p] = _U32(payload[((p - 1) * 4)..], little);
            if (xs[p] <= xs[p - 1] || xs[p] >= 65535)
              throw new InvalidDataException("Invalid Phase One quadrant spline abscissae.");
          }
          for (var q = 0; q < 4; ++q) {
            var ys = new double[9];
            ys[^1] = 65535;
            for (var p = 1; p < 8; ++p)
              ys[p] = Math.Floor(xs[p] * _U32(payload[(28 + (q * 7 + p - 1) * 4)..], little) / 10000);
            var curve = _Spline(xs, ys);
            for (var y = q < 2 ? 0 : splitRow; y < (q < 2 ? splitRow : height); ++y)
              for (var x = (q & 1) == 0 ? 0 : splitColumn; x < ((q & 1) == 0 ? splitColumn : width); ++x)
                result[y * width + x] = curve[result[y * width + x]];
          }
          break;
      }
    }
    return result;
  }

  private static ushort[] _Spline(double[] x, double[] y) {
    // Natural cubic spline, solved by tridiagonal elimination, with fixed endpoints.
    var n = x.Length;
    var second = new double[n];
    var rhs = new double[n];
    for (var i = 1; i < n - 1; ++i) {
      var left = x[i] - x[i - 1];
      var right = x[i + 1] - x[i];
      var denominator = 2 * (left + right) - left * second[i - 1];
      second[i] = right / denominator;
      rhs[i] = (6 * ((y[i + 1] - y[i]) / right - (y[i] - y[i - 1]) / left) - left * rhs[i - 1]) / denominator;
    }
    for (var i = n - 2; i > 0; --i)
      second[i] = rhs[i] - second[i] * second[i + 1];
    var result = new ushort[65536];
    var k = 0;
    for (var v = 0; v < result.Length; ++v) {
      while (k < n - 2 && v > x[k + 1])
        ++k;
      var h = x[k + 1] - x[k];
      var a = (x[k + 1] - v) / h;
      var b = (v - x[k]) / h;
      result[v] = _Clamp(a * y[k] + b * y[k + 1] + ((a * a * a - a) * second[k] + (b * b * b - b) * second[k + 1]) * h * h / 6 + 0.5);
    }
    return result;
  }

  private static void _Defects(ReadOnlySpan<byte> data, bool little, ushort[] image, int width, int height, byte[] pattern) {
    if ((data.Length & 7) != 0)
      throw new InvalidDataException("Truncated Phase One defect record.");
    var defects = new HashSet<int>();
    var columns = new HashSet<int>();
    for (var at = 0; at < data.Length; at += 8) {
      var x = _U16(data[at..], little);
      var y = _U16(data[(at + 2)..], little);
      var type = _U16(data[(at + 4)..], little);
      if (x >= width)
        continue;
      if (type is 131 or 137)
        columns.Add(x);
      else if (type == 129 && y < height)
        defects.Add(y * width + x);
    }

    void Repair(int x, int y) {
      var color = pattern[(y & 1) * 2 + (x & 1)];
      var sum = 0;
      var count = 0;
      for (var dy = -2; dy <= 2; ++dy)
        for (var dx = -2; dx <= 2; ++dx) {
          var xx = x + dx;
          var yy = y + dy;
          if ((dx == 0 && dy == 0) || (uint)xx >= width || (uint)yy >= height ||
              pattern[(yy & 1) * 2 + (xx & 1)] != color || columns.Contains(xx) || defects.Contains(yy * width + xx))
            continue;
          sum += image[yy * width + xx];
          ++count;
        }
      if (count != 0)
        image[y * width + x] = (ushort)((sum + count / 2) / count);
    }

    foreach (var column in columns)
      for (var row = 0; row < height; ++row)
        Repair(column, row);
    foreach (var pixel in defects)
      if (!columns.Contains(pixel % width))
        Repair(pixel % width, pixel / width);
  }

  private static void _FlatField(ReadOnlySpan<byte> data, bool little, ushort[] image, int width, int height, byte[] pattern, bool chroma, bool floating) {
    if (data.Length < 16)
      throw new InvalidDataException("Truncated Phase One flat-field header.");
    var left = _U16(data, little);
    var top = _U16(data[2..], little);
    var w = _U16(data[4..], little);
    var h = _U16(data[6..], little);
    var dx = _U16(data[8..], little);
    var dy = _U16(data[10..], little);
    if (w == 0 || h == 0 || dx == 0 || dy == 0)
      return;
    var columns = (w + dx - 1) / dx;
    var rows = (h + dy - 1) / dy;
    var channels = chroma ? 2 : 1;
    var size = floating ? 4 : 2;
    var values = (long)columns * rows * channels;
    if (values * size > data.Length - 16 || values > 1 << 24)
      throw new InvalidDataException("Truncated or oversized Phase One flat-field grid.");
    var grid = new float[(int)values];
    for (var i = 0; i < grid.Length; ++i) {
      var cell = data[(16 + i * size)..];
      grid[i] = floating ? _Float(cell, little) : _U16(cell, little) / 32768f;
    }
    for (var y = (int)top; y < Math.Min(height, top + h - dy); ++y) {
      var row = (y - top) / dy;
      var fy = (y - top) % dy / (float)dy;
      for (var x = (int)left; x < Math.Min(width, left + w - dx); ++x) {
        var color = chroma ? pattern[(y & 1) * 2 + (x & 1)] : 0;
        if (color == 1)
          continue;
        var col = (x - left) / dx;
        var fx = (x - left) % dx / (float)dx;
        var a = (row * columns + col) * channels + color / 2;
        var b = a + columns * channels;
        var upper = grid[a] + (grid[a + channels] - grid[a]) * fx;
        var lower = grid[b] + (grid[b + channels] - grid[b]) * fx;
        image[y * width + x] = _Clamp(image[y * width + x] * (upper + (lower - upper) * fy));
      }
    }
  }

  private static ushort _Clamp(double value) => (ushort)Math.Clamp(value, 0, ushort.MaxValue);
  private static ushort _U16(ReadOnlySpan<byte> data, bool little) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);
  private static uint _U32(ReadOnlySpan<byte> data, bool little) => little ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);
  private static float _Float(ReadOnlySpan<byte> data, bool little) {
    var value = BitConverter.Int32BitsToSingle((int)_U32(data, little));
    return float.IsFinite(value) ? value : throw new InvalidDataException("Non-finite Phase One calibration value.");
  }
}
