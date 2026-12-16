using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Codecs;

// RGB conversion and inverse lookup adapted from FFmpeg motionpixels_tablegen.h,
// copyright (c) 2009 Reimar Döffinger, LGPL-2.1-or-later.
internal static class MotionPixelsCoding {
  internal record struct Yuv(int Y, int V, int U);
  internal static readonly Yuv[] Inverse = _BuildInverse();

  internal static int OffsetBits(int width, int height, bool avi = false) {
    var area = width * height;
    return avi ? area == 1 ? 1 : BitOperations.Log2((uint)(area - 1)) + 1 : BitOperations.Log2((uint)area) + 1;
  }

  internal static bool IsAviCompression(uint compression) => (compression >> 16) is 0x3169 or 0x3269;

  internal static void ValidateSize(int width, int height) {
    if (width <= 0 || height <= 0 || (long)width * height > 32 * 1024 * 1024)
      throw new NotSupportedException($"Motion Pixels frame dimensions {width}x{height} are outside the supported allocation limit.");
  }

  internal static int Pack(Yuv p, bool clip = true) {
    var r = (1000 * p.Y + 701 * p.V) / 1000;
    var g = (1000 * p.Y - 357 * p.V - 172 * p.U) / 1000;
    var b = (1000 * p.Y + 886 * p.U) / 1000;
    if (!clip && ((uint)r > 31 || (uint)g > 31 || (uint)b > 31))
      return 32768;
    return (Math.Clamp(r, 0, 31) << 10) | (Math.Clamp(g, 0, 31) << 5) | Math.Clamp(b, 0, 31);
  }

  internal static byte Expand(int v) => (byte)((v << 3) | (v >> 2));

  private static Yuv[] _BuildInverse() {
    var result = new Yuv[32768];
    for (var y = 0; y <= 31; ++y)
      for (var v = -31; v <= 31; ++v)
        for (var u = -31; u <= 31; ++u) {
          var p = new Yuv(y, v, u);
          var rgb = Pack(p, false);
          if (rgb < result.Length && result[rgb] == default)
            result[rgb] = p;
        }

    for (var start = 0; start < result.Length; start += 32)
      for (var i = 0; i < 31; ++i) {
        for (var j = 31; j > i; --j)
          if (result[start + j] == default)
            result[start + j] = result[start + j - 1];
        for (var j = 0; j < 31 - i; ++j)
          if (result[start + j] == default)
            result[start + j] = result[start + j + 1];
      }
    return result;
  }

  internal static int Gradient(int current, int symbol, ref int scale, int min, int max) {
    var next = Math.Clamp(current + (symbol - 7) * scale, min, max);
    scale = symbol is 0 or 14 ? 2 : 1;
    return next;
  }

  // Unlike HuffYUV, a short final word remains in file order. Do not silently pad a truncated field.
  internal ref struct Reader {
    private readonly ReadOnlySpan<byte> _data;
    private long _position;

    internal Reader(ReadOnlySpan<byte> data) => this._data = data;
    internal readonly long Position => this._position;
    internal int Read(int count) {
      if ((long)this._position + count > (long)this._data.Length * 8)
        throw new InvalidDataException("Truncated Motion Pixels bitstream.");
      var value = 0;
      for (var i = 0; i < count; ++i) {
        var index = (int)(this._position >> 3);
        var word = index & ~3;
        var source = word <= this._data.Length - 4 ? word + 3 - (index & 3) : index;
        value = (value << 1) | ((this._data[source] >> (7 - (int)(this._position++ & 7))) & 1);
      }
      return value;
    }
  }

  internal static void ReadLengths(ref Reader reader, int[] lengths, ref int index, int depth, int max) {
    while (reader.Read(1) != 0) {
      if (++depth > max)
        throw new InvalidDataException("Motion Pixels Huffman tree exceeds its maximum depth.");
      ReadLengths(ref reader, lengths, ref index, depth, max);
    }
    if (index >= lengths.Length)
      throw new InvalidDataException("Too many Motion Pixels Huffman leaves.");
    lengths[index++] = depth;
  }

  internal static int ReadSymbol(ref Reader reader, int[] symbols, int[] lengths, int[] codes, int max) {
    if (symbols.Length == 1)
      return symbols[0];
    var code = 0;
    for (var depth = 1; depth <= max; ++depth) {
      code = (code << 1) | reader.Read(1);
      for (var i = 0; i < symbols.Length; ++i)
        if (lengths[i] == depth && codes[i] == code)
          return symbols[i];
    }
    throw new InvalidDataException("Invalid Motion Pixels Huffman code.");
  }
}
