using System;
using System.Buffers.Binary;

namespace FileFormat.Core.BlockDecoders;

/// <summary>Decodes PVRTC (PowerVR Texture Compression version 1) 2bpp and 4bpp textures to RGBA32 pixels.</summary>
/// <remarks>
/// Converted from Imagination Technologies' reference decompressor (<c>PVRTDecompress.cpp</c> in the
/// PowerVR Native SDK, MIT licence). Each 64-bit word holds two low-resolution colours and a
/// modulation value per texel. A texel is decoded from the four words around it: their colours are
/// upscaled bilinearly and blended by the texel's modulation. The words are stored in Morton order
/// over the power-of-two word grid, which wraps at its edges. Textures smaller than 8x8 (16x8 at
/// 2bpp) and sides that are not powers of two are decoded on the enclosing power-of-two rectangle,
/// which is what the stored data covers.
/// </remarks>
public static class PvrtcDecoder {

  private const int _BYTES_PER_PIXEL = 4;
  private const int _WORD_HEIGHT = 4;

  /// <summary>Decodes a PVRTC 4bpp texture (4x4 texels a word) to RGBA32 pixel data.</summary>
  /// <remarks>When <paramref name="data"/> is shorter than <see cref="CompressedSize"/> the output is cleared.</remarks>
  public static void Decode4Bpp(ReadOnlySpan<byte> data, int width, int height, Span<byte> output) =>
    _Decode(data, width, height, output, false);

  /// <summary>Decodes a PVRTC 2bpp texture (8x4 texels a word) to RGBA32 pixel data.</summary>
  /// <remarks>When <paramref name="data"/> is shorter than <see cref="CompressedSize"/> the output is cleared.</remarks>
  public static void Decode2Bpp(ReadOnlySpan<byte> data, int width, int height, Span<byte> output) =>
    _Decode(data, width, height, output, true);

  /// <summary>The bytes a PVRTC level of the given size occupies: its power-of-two rectangle, at least 8x8 (16x8 at 2bpp), at 4 or 2 bits a texel.</summary>
  public static long CompressedSize(int width, int height, bool twoBitsPerPixel) {
    var (paddedWidth, paddedHeight) = _PaddedSize(width, height, twoBitsPerPixel);
    return (long)paddedWidth * paddedHeight * (twoBitsPerPixel ? 2 : 4) / 8;
  }

  private static (int Width, int Height) _PaddedSize(int width, int height, bool twoBitsPerPixel)
    => (Math.Max(_NextPowerOfTwo(width), twoBitsPerPixel ? 16 : 8), Math.Max(_NextPowerOfTwo(height), 8));

  private static int _NextPowerOfTwo(int value) {
    var result = 1;
    while (result < value)
      result <<= 1;

    return result;
  }

  private static void _Decode(ReadOnlySpan<byte> data, int width, int height, Span<byte> output, bool twoBpp) {
    if (width <= 0 || height <= 0)
      return;

    var target = output[..(width * height * _BYTES_PER_PIXEL)];
    if (width > 1 << 15 || height > 1 << 15 || data.Length < CompressedSize(width, height, twoBpp)) {
      target.Clear();
      return;
    }

    var (paddedWidth, paddedHeight) = _PaddedSize(width, height, twoBpp);
    var wordWidth = twoBpp ? 8 : 4;
    var wordsX = paddedWidth / wordWidth;
    var wordsY = paddedHeight / _WORD_HEIGHT;

    Span<int> modulation = stackalloc int[16 * 8];
    Span<int> modes = stackalloc int[16 * 8];
    Span<int> colorA = stackalloc int[32 * 4];
    Span<int> colorB = stackalloc int[32 * 4];

    // Each step decodes the word-sized area between the centres of four neighbouring words: P at
    // the top left, Q to its right, R below it and S diagonally.
    for (var wordY = -1; wordY < wordsY - 1; ++wordY)
      for (var wordX = -1; wordX < wordsX - 1; ++wordX) {
        var px = _Wrap(wordX, wordsX);
        var py = _Wrap(wordY, wordsY);
        var qx = _Wrap(wordX + 1, wordsX);
        var ry = _Wrap(wordY + 1, wordsY);
        var p = _ReadWord(data, _Twiddle(wordsX, wordsY, px, py));
        var q = _ReadWord(data, _Twiddle(wordsX, wordsY, qx, py));
        var r = _ReadWord(data, _Twiddle(wordsX, wordsY, px, ry));
        var s = _ReadWord(data, _Twiddle(wordsX, wordsY, qx, ry));

        _UnpackModulation(p, 0, 0, modulation, modes, twoBpp);
        _UnpackModulation(q, wordWidth, 0, modulation, modes, twoBpp);
        _UnpackModulation(r, 0, _WORD_HEIGHT, modulation, modes, twoBpp);
        _UnpackModulation(s, wordWidth, _WORD_HEIGHT, modulation, modes, twoBpp);

        _Upscale(_ColorA(p.Color), _ColorA(q.Color), _ColorA(r.Color), _ColorA(s.Color), colorA, twoBpp);
        _Upscale(_ColorB(p.Color), _ColorB(q.Color), _ColorB(r.Color), _ColorB(s.Color), colorB, twoBpp);

        var originX = px * wordWidth + wordWidth / 2;
        var originY = py * _WORD_HEIGHT + _WORD_HEIGHT / 2;
        for (var y = 0; y < _WORD_HEIGHT; ++y) {
          var outY = (originY + y) % paddedHeight;
          if (outY >= height)
            continue;

          for (var x = 0; x < wordWidth; ++x) {
            var outX = (originX + x) % paddedWidth;
            if (outX >= width)
              continue;

            var weight = _Modulation(modulation, modes, x + wordWidth / 2, y + _WORD_HEIGHT / 2, twoBpp);
            var punchThrough = weight > 10;
            if (punchThrough)
              weight -= 10;

            var at = (y * wordWidth + x) * 4;
            var pixel = target.Slice((outY * width + outX) * _BYTES_PER_PIXEL, _BYTES_PER_PIXEL);
            pixel[0] = (byte)((colorA[at] * (8 - weight) + colorB[at] * weight) / 8);
            pixel[1] = (byte)((colorA[at + 1] * (8 - weight) + colorB[at + 1] * weight) / 8);
            pixel[2] = (byte)((colorA[at + 2] * (8 - weight) + colorB[at + 2] * weight) / 8);
            pixel[3] = punchThrough ? (byte)0 : (byte)((colorA[at + 3] * (8 - weight) + colorB[at + 3] * weight) / 8);
          }
        }
      }
  }

  private readonly record struct Word(uint Modulation, uint Color);

  private static Word _ReadWord(ReadOnlySpan<byte> data, int index)
    => new(BinaryPrimitives.ReadUInt32LittleEndian(data[(index * 8)..]), BinaryPrimitives.ReadUInt32LittleEndian(data[(index * 8 + 4)..]));

  private static int _Wrap(int index, int count) => (index + count) % count;

  /// <summary>The Morton index of a word: the bits of the shorter side interleaved with y lowest, the rest of the longer side's coordinate above them.</summary>
  private static int _Twiddle(int sizeX, int sizeY, int x, int y) {
    var minimum = sizeX;
    var rest = y;
    if (sizeY < sizeX) {
      minimum = sizeY;
      rest = x;
    }

    var result = 0;
    var shift = 0;
    for (var bit = 1; bit < minimum; bit <<= 1, ++shift) {
      if ((y & bit) != 0)
        result |= 1 << (2 * shift);

      if ((x & bit) != 0)
        result |= 2 << (2 * shift);
    }

    return result | (rest >> shift) << (2 * shift);
  }

  /// <summary>Colour A as five-bit red, green and blue and four-bit alpha: RGB554 when opaque, ARGB3443 otherwise.</summary>
  private static (int R, int G, int B, int A) _ColorA(uint color)
    => (color & 0x8000) != 0
      ? ((int)(color & 0x7C00) >> 10, (int)(color & 0x3E0) >> 5, (int)(color & 0x1E) | (int)(color & 0x1E) >> 4, 0xF)
      : ((int)(color & 0xF00) >> 7 | (int)(color & 0xF00) >> 11, (int)(color & 0xF0) >> 3 | (int)(color & 0xF0) >> 7,
        (int)(color & 0xE) << 1 | (int)(color & 0xE) >> 2, (int)(color & 0x7000) >> 11);

  /// <summary>Colour B as five-bit red, green and blue and four-bit alpha: RGB555 when opaque, ARGB3444 otherwise.</summary>
  private static (int R, int G, int B, int A) _ColorB(uint color)
    => (color & 0x80000000) != 0
      ? ((int)((color & 0x7C000000) >> 26), (int)((color & 0x3E00000) >> 21), (int)((color & 0x1F0000) >> 16), 0xF)
      : ((int)((color & 0xF000000) >> 23 | (color & 0xF000000) >> 27), (int)((color & 0xF00000) >> 19 | (color & 0xF00000) >> 23),
        (int)((color & 0xF0000) >> 15 | (color & 0xF0000) >> 19), (int)((color & 0x70000000) >> 27));

  /// <summary>Bilinearly upscales the four words' colours over the area between their centres and widens them to eight bits.</summary>
  private static void _Upscale((int R, int G, int B, int A) p, (int R, int G, int B, int A) q, (int R, int G, int B, int A) r,
    (int R, int G, int B, int A) s, Span<int> result, bool twoBpp) {
    var wordWidth = twoBpp ? 8 : 4;
    for (var y = 0; y < _WORD_HEIGHT; ++y)
      for (var x = 0; x < wordWidth; ++x) {
        var at = (y * wordWidth + x) * 4;
        result[at] = _Widen(_Bilinear(p.R, q.R, r.R, s.R, x, y, wordWidth), twoBpp, false);
        result[at + 1] = _Widen(_Bilinear(p.G, q.G, r.G, s.G, x, y, wordWidth), twoBpp, false);
        result[at + 2] = _Widen(_Bilinear(p.B, q.B, r.B, s.B, x, y, wordWidth), twoBpp, false);
        result[at + 3] = _Widen(_Bilinear(p.A, q.A, r.A, s.A, x, y, wordWidth), twoBpp, true);
      }
  }

  private static int _Bilinear(int p, int q, int r, int s, int x, int y, int wordWidth) {
    var top = p * (wordWidth - x) + q * x;
    var bottom = r * (wordWidth - x) + s * x;
    return top * (_WORD_HEIGHT - y) + bottom * y;
  }

  /// <summary>Turns a weighted sum (16 or 32 times a five-bit colour or four-bit alpha) into eight bits by bit replication.</summary>
  private static int _Widen(int sum, bool twoBpp, bool alpha)
    => (twoBpp, alpha) switch {
      (true, false) => (sum >> 7) + (sum >> 2),
      (true, true) => (sum >> 5) + (sum >> 1),
      (false, false) => (sum >> 6) + (sum >> 1),
      _ => (sum >> 4) + sum,
    };

  /// <summary>Spreads one word's modulation over its place in the 16x8 grid of the four words, stored as [x, y].</summary>
  /// <remarks>At 4bpp the value is the blend weight in eighths, plus ten where the texel is punched through; at 2bpp it is a two-bit code read by <see cref="_Modulation"/>.</remarks>
  private static void _UnpackModulation(Word word, int offsetX, int offsetY, Span<int> modulation, Span<int> modes, bool twoBpp) {
    var mode = (int)(word.Color & 1);
    var bits = word.Modulation;

    if (!twoBpp) {
      for (var y = 0; y < 4; ++y)
        for (var x = 0; x < 4; ++x) {
          var code = (int)(bits & 3);
          bits >>= 2;
          modulation[_Cell(x + offsetX, y + offsetY)] = mode != 0
            ? code switch { 1 => 4, 2 => 14, 3 => 8, _ => 0 }
            : code * 3 > 3 ? code * 3 - 1 : code * 3;
        }

      return;
    }

    if (mode == 0) {
      // One bit a texel, 0 or full.
      for (var y = 0; y < 4; ++y)
        for (var x = 0; x < 8; ++x) {
          modes[_Cell(x + offsetX, y + offsetY)] = 0;
          modulation[_Cell(x + offsetX, y + offsetY)] = (bits & 1) != 0 ? 3 : 0;
          bits >>= 1;
        }

      return;
    }

    // Two bits for every other texel in a checkerboard; the others are interpolated from their
    // neighbours horizontally and vertically, horizontally only, or vertically only.
    if ((bits & 1) != 0) {
      // The centre texel's low bit selects horizontal-only (0) or vertical-only (1); its high bit
      // alone then gives the stored value.
      mode = (bits & (1u << 20)) != 0 ? 3 : 2;
      bits = (bits & (1u << 21)) != 0 ? bits | 1u << 20 : bits & ~(1u << 20);
    }

    bits = (bits & 2) != 0 ? bits | 1 : bits & ~1u;
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 8; ++x) {
        modes[_Cell(x + offsetX, y + offsetY)] = mode;
        if (((x ^ y) & 1) != 0)
          continue;

        modulation[_Cell(x + offsetX, y + offsetY)] = (int)(bits & 3);
        bits >>= 2;
      }
  }

  private static int _Cell(int x, int y) => x * 8 + y;

  private static readonly int[] _TwoBppWeights = [0, 3, 5, 8];

  /// <summary>The blend weight, in eighths, of the texel at (x, y) of the 16x8 grid.</summary>
  private static int _Modulation(ReadOnlySpan<int> modulation, ReadOnlySpan<int> modes, int x, int y, bool twoBpp) {
    if (!twoBpp)
      return modulation[_Cell(x, y)];

    var mode = modes[_Cell(x, y)];
    if (mode == 0 || ((x ^ y) & 1) == 0)
      return _TwoBppWeights[modulation[_Cell(x, y)]];

    var left = _TwoBppWeights[modulation[_Cell(x - 1, y)]];
    var right = _TwoBppWeights[modulation[_Cell(x + 1, y)]];
    var up = _TwoBppWeights[modulation[_Cell(x, y - 1)]];
    var down = _TwoBppWeights[modulation[_Cell(x, y + 1)]];
    return mode switch {
      1 => (up + down + left + right + 2) / 4,
      2 => (left + right + 1) / 2,
      _ => (up + down + 1) / 2,
    };
  }
}
