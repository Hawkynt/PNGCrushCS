using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Vqc;

/// <summary>VQC coefficient entropy coding and three-level lifting transform.</summary>
// Adapted from FFmpeg libavcodec/vqcdec.c, Copyright (C) 2022 Peter Ross.
// LGPL-2.1-or-later; see THIRD-PARTY-NOTICE.Vqc.txt.
internal static class VqcCoding {
  internal static int FrameSize(int width, int height) {
    var pixels = (long)width * height;
    if (width < 32 || height < 4 || width % 32 != 0 || height % 4 != 0 || pixels > 16777216)
      throw new NotSupportedException($"VQC geometry {width}x{height} is unsupported; width must be a multiple of 32, height a multiple of 4, and at most 16777216 pixels.");
    return (int)(pixels * 3 / 2);
  }

  private static int _Scale(int exponent) => exponent is >= 1 and <= 4 ? 1 << exponent : 1;
  private static int _Bias(int exponent) => exponent is >= 1 and <= 5 ? 1 << exponent : 0;

  private static short _Expand(int index, int band, int seed) {
    var scale = _Scale((seed >> (19 - band * 3)) & 7);
    return (short)(band == 0 ? 2 * index * scale
      : index * scale + Math.Sign(index) * _Bias((seed >> (10 - band * 3)) & 7));
  }

  private ref struct _Reader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _byte;
    private int _bit;
    internal int Read(int count) {
      var value = 0;
      for (var i = 0; i < count; ++i) {
        if (this._byte >= this._data.Length)
          throw new InvalidDataException("Truncated VQC coefficient stream.");
        value = (value << 1) | ((this._data[this._byte] >> (7 - this._bit)) & 1);
        if (++this._bit == 8) {
          this._bit = 0;
          ++this._byte;
        }
      }
      return value;
    }
  }

  private sealed class _Writer {
    private readonly List<byte> _bytes = [];
    private int _bit;
    private int _value;
    internal void Write(int value, int count) {
      for (var i = count - 1; i >= 0; --i) {
        this._value = (this._value << 1) | ((value >> i) & 1);
        if (++this._bit == 8) {
          this._bytes.Add((byte)this._value);
          this._bit = this._value = 0;
        }
      }
    }
    internal byte[] Finish() {
      if (this._bit != 0)
        this._bytes.Add((byte)(this._value << (8 - this._bit)));
      return this._bytes.ToArray();
    }
  }

  private static sbyte[] _ReadVectors(ReadOnlySpan<byte> data, int length) {
    var result = new sbyte[length];
    var reader = new _Reader(data);
    for (var start = 0; start < length; start += 32) {
      result[start] = unchecked((sbyte)reader.Read(8));
      result[start + 1] = unchecked((sbyte)reader.Read(8));
      var offset = 2;
      while (true) {
        var prefix = reader.Read(2);
        if (prefix == 2)
          break;
        // The reference decoder stops before the last index of the final group.
        if (start + offset >= length - 1)
          return result;
        var skip = 0;
        var value = 0;
        switch (prefix) {
          case 0:
            skip = 1;
            break;
          case 1:
            skip = 3 + reader.Read(2);
            break;
          default:
            var code = reader.Read(2);
            if (code < 2)
              value = code == 0 ? 1 : -1;
            else {
              code = ((code - 2) << 2) | reader.Read(2);
              value = code switch {
                0 => 2, 1 => 3, 2 => 4, 3 => unchecked((sbyte)reader.Read(8)),
                4 => -2, 5 => -3, 6 => -4, _ => (reader.Read(6) ^ 32) - 32,
              };
            }
            break;
        }
        var count = skip == 0 ? 1 : skip;
        if (offset + count > 32)
          throw new InvalidDataException("VQC coefficient run crosses its group.");
        if (skip == 0)
          result[start + offset] = (sbyte)value;
        offset += count;
      }
    }
    return result;
  }

  private static byte[] _WriteVectors(ReadOnlySpan<sbyte> vectors, bool variant2) {
    var writer = new _Writer();
    writer.Write(10, 8);
    writer.Write(0, 8);
    writer.Write(variant2 ? 1 : 0, 8);
    writer.Write(0, 8);
    writer.Write(0, 24);
    for (var start = 0; start < vectors.Length; start += 32) {
      var group = vectors.Slice(start, 32);
      writer.Write(group[0], 8);
      writer.Write(group[1], 8);
      var last = start + 32 == vectors.Length ? 30 : 31;
      while (last >= 2 && group[last] == 0)
        --last;
      for (var i = 2; i <= last; ++i) {
        var value = group[i];
        if (value == 0) {
          var run = 1;
          while (run < 6 && i + run <= last && group[i + run] == 0)
            ++run;
          if (run >= 3)
            writer.Write(run + 1, 4);
          else
            writer.Write(0, 2 * run);
          i += run - 1;
        } else if (value is 1 or -1)
          writer.Write(value == 1 ? 12 : 13, 4);
        else if (value is >= 2 and <= 4)
          writer.Write(56 + value - 2, 6);
        else if (value is >= -4 and <= -2)
          writer.Write(60 - value - 2, 6);
        else if (value is >= -32 and <= 31) {
          writer.Write(63, 6);
          writer.Write(value, 6);
        } else {
          writer.Write(59, 6);
          writer.Write(value, 8);
        }
      }
      writer.Write(2, 2);
    }
    return writer.Finish();
  }

  private static int _BandStart(int width, int band) => band == 0 ? 0 : width >> (4 - band);
  private static int _BandCount(int band) => band < 2 ? 2 : 1 << band;

  private static void _Load(ReadOnlySpan<sbyte> vectors, Span<short> coefficients, int width, int seed) {
    for (var group = 0; group < width / 16; ++group) {
      var offset = group * 32;
      for (var band = 0; band < 4; ++band) {
        var count = _BandCount(band);
        var position = _BandStart(width, band) + group * count;
        for (var row = 0; row < 2; ++row)
          for (var i = 0; i < count; ++i)
            coefficients[row * width + position + i] = _Expand(vectors[offset++], band, seed);
      }
    }
    for (var i = 0; i < width; ++i) {
      var a = coefficients[i];
      var b = coefficients[width + i];
      coefficients[i] = unchecked((short)(a - b));
      coefficients[width + i] = unchecked((short)(a + b));
    }
  }

  private static void _Lift(ReadOnlySpan<short> low, ReadOnlySpan<short> high, Span<short> output) {
    var n = low.Length;
    var even = low[0] + (high[0] >> 1);
    for (var i = 0; i < n - 1; ++i) {
      output[i * 2] = unchecked((short)even);
      even = low[i + 1] + ((high[i] + high[i + 1]) >> 1);
      output[i * 2 + 1] = unchecked((short)(((output[i * 2] + even) >> 1) - 2 * high[i]));
    }
    output[^2] = unchecked((short)even);
    output[^1] = unchecked((short)(low[^1] + ((high[^2] - 2 * high[^1]) >> 2) - high[^1]));
  }

  private static byte _EdgeClip(int value) => (byte)(value < -128 ? 255 : value > 127 ? 0 : value + 128);

  private static void _LiftFinal(ReadOnlySpan<short> low, ReadOnlySpan<short> high, Span<byte> output) {
    var even = low[0] + (high[0] >> 1);
    for (var i = 0; i < low.Length - 1; ++i) {
      output[2 * i] = (byte)Math.Clamp(even + 128, 0, 255);
      var next = low[i + 1] + ((high[i] + high[i + 1]) >> 1);
      output[2 * i + 1] = (byte)Math.Clamp(((even + next) >> 1) - 2 * high[i] + 128, 0, 255);
      even = next;
    }
    output[^2] = _EdgeClip(even);
    output[^1] = _EdgeClip(low[^1] + ((high[^2] - 2 * high[^1]) >> 2) - high[^1]);
  }

  private static void _DecodeStrip(ReadOnlySpan<sbyte> vectors, Span<byte> output, int width, int seed,
    Span<short> work, Span<short> temp) {
    var coefficients = work[..(2 * width)];
    _Load(vectors, coefficients, width, seed);
    var first = temp[..(width / 4)];
    var second = temp.Slice(width / 4, width / 2);
    for (var row = 0; row < 2; ++row) {
      var c = coefficients.Slice(row * width, width);
      _Lift(c[..(width / 8)], c.Slice(width / 8, width / 8), first);
      _Lift(first, c.Slice(width / 4, width / 4), second);
      _LiftFinal(second, c[(width / 2)..], output.Slice(row * width, width));
    }
  }

  internal static byte[] Decode(ReadOnlySpan<byte> packet, int width, int height) {
    if (packet.Length < 7)
      throw new InvalidDataException("Truncated VQC frame header.");
    if (((packet[0] >> 1) & 7) != 5)
      throw new NotSupportedException("VQC subversion other than 5 is unsupported.");
    if ((packet[0] >> 4) != 0 || (packet[2] >> 1) != 0 || packet[3] != 0)
      throw new NotSupportedException("VQC gamma or contrast metadata is unsupported.");
    var seed = packet[4] | (packet[5] << 8) | (packet[6] << 16);
    var size = FrameSize(width, height);
    var vectors = _ReadVectors(packet[7..], size);
    var result = new byte[size];
    var work = new short[2 * width];
    var temp = new short[width];
    var luma = width * height;
    var cursor = 0;
    for (var y = 0; y < height; y += 4) {
      _DecodeStrip(vectors.AsSpan(cursor, 2 * width), result.AsSpan(y * width, 2 * width), width, seed, work, temp);
      cursor += 2 * width;
      _DecodeStrip(vectors.AsSpan(cursor, width), result.AsSpan(luma + y * width / 4, width), width / 2, seed, work, temp);
      cursor += width;
      _DecodeStrip(vectors.AsSpan(cursor, 2 * width), result.AsSpan((y + 2) * width, 2 * width), width, seed, work, temp);
      cursor += 2 * width;
      _DecodeStrip(vectors.AsSpan(cursor, width), result.AsSpan(luma + luma / 4 + y * width / 4, width), width / 2, seed, work, temp);
      cursor += width;
    }
    return result;
  }

  // Invert the lifting equations approximately; integer quantisation is intentionally lossy.
  private static void _Analyse(ReadOnlySpan<short> input, Span<short> low, Span<short> high) {
    var n = low.Length;
    for (var i = 0; i < n - 1; ++i)
      high[i] = (short)((((input[2 * i] + input[2 * i + 2]) >> 1) - input[2 * i + 1]) / 2);
    high[^1] = (short)((input[^2] - input[^1] - high[^2] / 4) / 2);
    low[0] = (short)(input[0] - (high[0] >> 1));
    for (var i = 1; i < n; ++i)
      low[i] = (short)(input[2 * i] - ((high[i - 1] + high[i]) >> 1));
  }

  private static void _EncodeStrip(ReadOnlySpan<byte> input, Span<sbyte> vectors, int width,
    Span<short> work, Span<short> temp) {
    var coefficients = work[..(2 * width)];
    var rowSamples = temp[..width];
    var half = temp.Slice(width, width / 2);
    var quarter = temp.Slice(width + width / 2, width / 4);
    for (var row = 0; row < 2; ++row) {
      var c = coefficients.Slice(row * width, width);
      for (var i = 0; i < width; ++i)
        rowSamples[i] = (short)(input[row * width + i] - 128);
      _Analyse(rowSamples, half, c[(width / 2)..]);
      _Analyse(half, quarter, c.Slice(width / 4, width / 4));
      _Analyse(quarter, c[..(width / 8)], c.Slice(width / 8, width / 8));
    }
    for (var i = 0; i < width; ++i) {
      var a = coefficients[i];
      var b = coefficients[width + i];
      coefficients[i] = (short)((a + b) / 2);
      coefficients[width + i] = (short)((b - a) / 2);
    }
    for (var group = 0; group < width / 16; ++group) {
      var offset = group * 32;
      for (var band = 0; band < 4; ++band) {
        var count = _BandCount(band);
        var position = _BandStart(width, band) + group * count;
        for (var row = 0; row < 2; ++row)
          for (var i = 0; i < count; ++i) {
            var value = coefficients[row * width + position + i];
            vectors[offset++] = (sbyte)Math.Clamp(band == 0 ? value / 2 : value, -128, 127);
          }
      }
    }
  }

  internal static byte[] Encode(ReadOnlySpan<byte> planes, int width, int height, bool variant2) {
    var size = FrameSize(width, height);
    if (planes.Length < size)
      throw new InvalidDataException("Truncated VQC source planes.");
    var vectors = new sbyte[size];
    var work = new short[2 * width];
    var temp = new short[2 * width];
    var luma = width * height;
    var cursor = 0;
    for (var y = 0; y < height; y += 4) {
      _EncodeStrip(planes.Slice(y * width, 2 * width), vectors.AsSpan(cursor, 2 * width), width, work, temp);
      cursor += 2 * width;
      _EncodeStrip(planes.Slice(luma + y * width / 4, width), vectors.AsSpan(cursor, width), width / 2, work, temp);
      cursor += width;
      _EncodeStrip(planes.Slice((y + 2) * width, 2 * width), vectors.AsSpan(cursor, 2 * width), width, work, temp);
      cursor += 2 * width;
      _EncodeStrip(planes.Slice(luma + luma / 4 + y * width / 4, width), vectors.AsSpan(cursor, width), width / 2, work, temp);
      cursor += width;
    }
    return _WriteVectors(vectors, variant2);
  }
}
