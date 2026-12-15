using System;
using System.IO;

namespace FileFormat.Codecs.Msa1;

// Adapted from FFmpeg libavcodec/mss3.c and mss34dsp.c, copyright (c) 2012
// Konstantin Shishkov, LGPL-2.1-or-later. See THIRD-PARTY-NOTICE.FFmpeg.txt.
internal sealed class Msa1Blocks(int width, int height, int quality, bool luma) {
  private readonly Msa1Model[] _types = _Models(5, 5);
  private readonly Msa1Model _fill = new(12);
  private readonly Msa1Model _paletteSize = new(3);
  private readonly Msa1Model _paletteEntry = new(256);
  private readonly Msa1Model _escape = new(256);
  private readonly Msa1Model[] _contexts = _Models(125, 5);
  private readonly Msa1Model _dc = new(12);
  private readonly Msa1Model _ac = new(256);
  private readonly Msa1SignModel _sign = new();
  private readonly Msa1Model _haarLow = new(256);
  private readonly Msa1Model _haarHigh = new(12);
  private readonly int[] _previousDc = new int[width / 8 * (height / 8)];
  private readonly int[] _quant = _Quant(quality, luma);
  private int _lastType = 4;
  private int _fillValue;

  private static Msa1Model[] _Models(int count, int symbols) {
    var models = new Msa1Model[count];
    for (var i = 0; i < count; ++i)
      models[i] = new(symbols);
    return models;
  }

  public void Decode(Msa1RangeReader reader, Span<byte> plane, int stride, int offset, int size, int mx, int my, bool key) {
    var type = this._lastType = reader.Symbol(this._types[this._lastType]);
    switch (type) {
      case 0:
        this._fillValue = unchecked((byte)(this._fillValue + reader.Coefficient(this._fill)));
        for (var y = 0; y < size; ++y)
          plane.Slice(offset + y * stride, size).Fill((byte)this._fillValue);
        break;
      case 1:
        this._DecodePalette(reader, plane, stride, offset, size);
        break;
      case 2:
        for (var y = 0; y < size / 8; ++y)
          for (var x = 0; x < size / 8; ++x)
            this._DecodeDct(reader, plane, stride, offset + y * 8 * stride + x * 8, mx * (size / 8) + x, my * (size / 8) + y);
        break;
      case 3:
        this._DecodeHaar(reader, plane, stride, offset, size);
        break;
      case 4:
        if (key)
          throw new InvalidDataException("MSA1 keyframe contains a skip block.");
        break;
    }
  }

  public void Encode(Msa1RangeWriter writer, ReadOnlySpan<byte> plane, ReadOnlySpan<byte> previous, int stride, int offset, int size) {
    var first = plane[offset];
    var uniform = true;
    var unchanged = !previous.IsEmpty;
    Span<byte> palette = stackalloc byte[4];
    var count = 0;
    for (var y = 0; y < size; ++y) {
      var row = plane.Slice(offset + y * stride, size);
      if (unchanged && !row.SequenceEqual(previous.Slice(offset + y * stride, size)))
        unchanged = false;
      foreach (var sample in row) {
        uniform &= sample == first;
        if (count < 4 && !palette[..count].Contains(sample))
          palette[count++] = sample;
      }
    }
    var type = unchanged ? 4 : uniform ? 0 : 1;
    writer.Symbol(this._types[this._lastType], type);
    this._lastType = type;
    if (type == 4)
      return;
    if (type == 0) {
      writer.Coefficient(this._fill, first - this._fillValue);
      this._fillValue = first;
      return;
    }
    writer.Symbol(this._paletteSize, count - 2);
    for (var i = 0; i < count; ++i)
      writer.Symbol(this._paletteEntry, palette[i]);
    Span<int> top = stackalloc int[16];
    top.Clear();
    for (var y = 0; y < size; ++y) {
      var left = 0;
      var above = 0;
      for (var x = 0; x < size; ++x) {
        var diagonal = above;
        above = top[x];
        var value = plane[offset + y * stride + x];
        var index = palette[..count].IndexOf(value);
        if (index < 0)
          index = 4;
        writer.Symbol(this._contexts[left + above * 5 + diagonal * 25], index);
        if (index == 4)
          writer.Symbol(this._escape, value);
        top[x] = left = index;
      }
    }
  }

  private void _DecodePalette(Msa1RangeReader reader, Span<byte> plane, int stride, int offset, int size) {
    Span<byte> palette = stackalloc byte[4];
    palette.Clear();
    var count = reader.Symbol(this._paletteSize) + 2;
    for (var i = 0; i < count; ++i)
      palette[i] = (byte)reader.Symbol(this._paletteEntry);
    Span<int> top = stackalloc int[16];
    top.Clear();
    for (var y = 0; y < size; ++y) {
      var left = 0;
      var above = 0;
      for (var x = 0; x < size; ++x) {
        var diagonal = above;
        above = top[x];
        var index = reader.Symbol(this._contexts[left + above * 5 + diagonal * 25]);
        plane[offset + y * stride + x] = index == 4 ? (byte)reader.Symbol(this._escape) : palette[index];
        top[x] = left = index;
      }
    }
  }

  private void _DecodeHaar(Msa1RangeReader reader, Span<byte> plane, int stride, int offset, int size) {
    Span<int> block = stackalloc int[256];
    var half = size / 2;
    var scale = 17 - 7 * quality / 50;
    for (var y = 0; y < size; ++y)
      for (var x = 0; x < size; ++x)
        block[y * size + x] = scale * (x < half && y < half ? reader.Symbol(this._haarLow) : reader.Coefficient(this._haarHigh));
    for (var y = 0; y < half; ++y)
      for (var x = 0; x < half; ++x) {
        var a = block[y * size + x];
        var b = block[y * size + x + half];
        var c = block[(y + half) * size + x];
        var d = block[(y + half) * size + x + half];
        var at = offset + y * 2 * stride + x * 2;
        plane[at] = _Clip(a - b - c + d);
        plane[at + stride] = _Clip(a - b + c - d);
        plane[at + 1] = _Clip(a + b - c - d);
        plane[at + stride + 1] = _Clip(a + b + c + d);
      }
  }

  private static readonly int[] _Zigzag = [
    0,1,8,16,9,2,3,10,17,24,32,25,18,11,4,5,
    12,19,26,33,40,48,41,34,27,20,13,6,7,14,21,28,
    35,42,49,56,57,50,43,36,29,22,15,23,30,37,44,51,
    58,59,52,45,38,31,39,46,53,60,61,54,47,55,62,63,
  ];

  private void _DecodeDct(Msa1RangeReader reader, Span<byte> plane, int stride, int offset, int bx, int by) {
    Span<int> block = stackalloc int[64];
    block.Clear();
    var dcStride = width / 8;
    var at = by * dcStride + bx;
    var dc = reader.Coefficient(this._dc);
    if (bx != 0 && by != 0) {
      var left = this._previousDc[at - 1];
      var top = this._previousDc[at - dcStride];
      var diagonal = this._previousDc[at - dcStride - 1];
      dc += Math.Abs(top - diagonal) <= Math.Abs(left - diagonal) ? left : top;
    } else if (bx != 0)
      dc += this._previousDc[at - 1];
    else if (by != 0)
      dc += this._previousDc[at - dcStride];
    this._previousDc[at] = dc;
    block[0] = unchecked(dc * this._quant[0]);
    var pos = 1;
    while (pos < 64) {
      var symbol = reader.Symbol(this._ac);
      if (symbol == 0)
        break;
      if (symbol == 0xF0) {
        pos += 16;
        if (pos > 64)
          throw new InvalidDataException("MSA1 AC zero run exceeds block.");
        continue;
      }
      pos += symbol >> 4;
      var length = symbol & 15;
      if (length == 0 || pos >= 64)
        throw new InvalidDataException("MSA1 invalid AC run.");
      var sign = reader.Sign(this._sign);
      var magnitude = length == 1 ? 1 : (1 << (length - 1)) + reader.Bits(length - 1);
      var zigzag = _Zigzag[pos++];
      block[zigzag] = (sign == 0 ? -magnitude : magnitude) * this._quant[zigzag];
    }
    for (var i = 0; i < 8; ++i)
      _Transform(block[(i * 8)..], 1, false);
    for (var i = 0; i < 8; ++i)
      _Transform(block[i..], 8, true);
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        plane[offset + y * stride + x] = _Clip(block[y * 8 + x] + 128);
  }

  private static byte _Clip(int value) => (byte)Math.Clamp(value, 0, 255);

  private static int[] _Quant(int quality, bool luma) {
    int[] table = luma ? [
      16,11,10,16,24,40,51,61,12,12,14,19,26,58,60,55,
      14,13,16,24,40,57,69,56,14,17,22,29,51,87,80,62,
      18,22,37,56,68,109,103,77,24,35,55,64,81,104,113,92,
      49,64,78,87,103,121,120,101,72,92,95,98,112,100,103,99,
    ] : [
      17,18,24,47,99,99,99,99,18,21,26,66,99,99,99,99,
      24,26,56,99,99,99,99,99,47,66,99,99,99,99,99,99,
      99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,
      99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,
    ];
    for (var i = 0; i < 64; ++i)
      table[i] = quality >= 50 ? (table[i] * (200 - 2 * quality) + 50) / 100 : (5000 * table[i] / quality + 50) / 100;
    return table;
  }

  // The reference transform is modulo 2^32 before each arithmetic right shift.
  private static void _Transform(Span<int> b, int s, bool column) {
    unchecked {
      var t0 = -39409 * b[7*s] - 58980 * b[s];
      var t1 = 39410 * b[s] - 58980 * b[7*s];
      var t2 = -33410 * b[5*s] - 167963 * b[3*s];
      var t3 = 33410 * b[3*s] - 167963 * b[5*s];
      var t4 = b[3*s] + b[7*s];
      var t5 = b[s] + b[5*s];
      var t6 = 77062 * t4 + 51491 * t5;
      var t7 = 77062 * t5 - 51491 * t4;
      var t8 = 35470 * b[2*s] - 85623 * b[6*s];
      var t9 = 35470 * b[6*s] + 85623 * b[2*s];
      var bias = column ? 32 * 65536 : 8192;
      var a = (b[0] - b[4*s]) * 65536 + bias;
      var z = (b[0] + b[4*s]) * 65536 + bias;
      var shift = column ? 22 : 13;
      b[0] = (t1 + t6 + t9 + z) >> shift;
      b[s] = (t3 + t7 + t8 + a) >> shift;
      b[2*s] = (t2 + t6 - t8 + a) >> shift;
      b[3*s] = (t0 + t7 - t9 + z) >> shift;
      b[4*s] = (-t0 - t7 - t9 + z) >> shift;
      b[5*s] = (-t2 - t6 - t8 + a) >> shift;
      b[6*s] = (-t3 - t7 + t8 + a) >> shift;
      b[7*s] = (-t1 - t6 + t9 + z) >> shift;
    }
  }
}
