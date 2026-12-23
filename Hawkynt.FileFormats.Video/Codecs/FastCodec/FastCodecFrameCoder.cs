using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// The picture side of FastCodec 1.0: fixed blocks, per block and channel a Huffman-coded minimum and
/// range predicted from the previous block, then the sample offsets packed as one base-(range+1)
/// number.
/// </summary>
/// <remarks>
/// Written from <c>fastcodec-codec-spec.md</c>. Mode 0 codes 4x4 blocks of three channels from a
/// reversible RGB transform; mode 1 codes 8x4 blocks of two luma halves and both chroma channels of
/// YUV 4:2:2. Codec rows run from the bottom of the picture upward, in both modes.
/// </remarks>
internal sealed class FastCodecFrameCoder {

  /// <summary>The most pixels one frame may have; the decode buffers at this size stay far from the allocation limit.</summary>
  internal const long MAX_PIXELS = 1L << 26;

  private const int _BLOCK_SAMPLES = 16;
  private const int _BLOCK_HEIGHT = 4;
  private const int _SHORT_DIGITS = 16;
  private const int _LONG_DIGITS = 14;
  private const int _LONG_RANGE = 16;
  private const int _PAIR_BITS = 8;

  /// <summary>Bits per digit for the radices coded with a fixed width (zero for the others).</summary>
  private static readonly int[] _FixedBits = _BuildFixedBits();

  /// <summary>The bit count and the exclusive limit of an enumeratively packed number, by radix.</summary>
  private static readonly (int Bits, UInt128 Limit)[] _Enumerative = _BuildEnumerative();

  private readonly int _width;
  private readonly int _height;
  private readonly int _mode;
  private readonly bool _rgbOutput;
  private readonly FastCodecHuffman _lumaMinimum;
  private readonly FastCodecHuffman _lumaRange;
  private readonly FastCodecHuffman _chromaMinimum;
  private readonly FastCodecHuffman _chromaRange;

  private FastCodecFrameCoder(int width, int height, int mode, bool rgbOutput, ushort[][] tables) {
    this._width = width;
    this._height = height;
    this._mode = mode;
    this._rgbOutput = rgbOutput;
    this._lumaMinimum = FastCodecHuffman.Build(tables[0], 256);
    this._lumaRange = FastCodecHuffman.Build(tables[1], 256);
    this._chromaMinimum = FastCodecHuffman.Build(tables[2], 512);
    this._chromaRange = FastCodecHuffman.Build(tables[3], 512);
  }

  /// <summary>
  /// Checks a geometry against the mode's block size and builds the coder. <paramref name="rgbOutput"/>
  /// asks mode 1 to convert to RGB (a stream coded from RGB) instead of handing back its samples.
  /// </summary>
  public static FastCodecFrameCoder For(int width, int height, int mode, bool rgbOutput, ushort[][] tables, string codecName) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"{codecName} cannot code a {width}x{height} picture.");

    var blockWidth = mode == FastCodecStreamHeader.MODE_LOSSLESS_RGB ? 4 : 8;
    if (width % blockWidth != 0 || height % _BLOCK_HEIGHT != 0)
      throw new NotSupportedException(
        $"{codecName} {(blockWidth == 4 ? "lossless RGB" : "YUV 4:2:2")} codes whole {blockWidth}x{_BLOCK_HEIGHT} blocks and has "
        + $"no padding, so the width must be a multiple of {blockWidth} and the height of {_BLOCK_HEIGHT}; {width}x{height} was given.");
    if ((long)width * height > MAX_PIXELS)
      throw new NotSupportedException(
        $"A {width}x{height} {codecName} frame has {(long)width * height} pixels, more than the {MAX_PIXELS} this implementation allows.");

    return new(width, height, mode, mode == FastCodecStreamHeader.MODE_LOSSLESS_RGB || rgbOutput, tables);
  }

  // ============================================================================================
  // Decoding
  // ============================================================================================

  /// <summary>
  /// Decodes one packet to <see cref="PixelFormat.Rgb24"/> (top row first) or, for a mode 1 stream
  /// coded from YUV, to its <see cref="PixelFormat.Yuv422P8"/> samples.
  /// </summary>
  public RawImage Decode(ReadOnlySpan<byte> packet) {
    var reader = new FastCodecBitReader(packet);
    RawImage frame;
    if (this._mode == FastCodecStreamHeader.MODE_LOSSLESS_RGB)
      frame = this._DecodeRgb(ref reader);
    else
      frame = this._DecodeYuv(ref reader);

    // A complete packet holds every bit it codes; reading past its end means it was cut short.
    if (reader.Position > packet.Length * 8L)
      throw new InvalidDataException($"The FastCodec packet ends after {packet.Length} bytes, before its last block.");

    return frame;
  }

  private RawImage _DecodeRgb(ref FastCodecBitReader reader) {
    var output = new byte[this._width * this._height * 3];
    Span<int> luma = stackalloc int[_BLOCK_SAMPLES];
    Span<int> red = stackalloc int[_BLOCK_SAMPLES];
    Span<int> blue = stackalloc int[_BLOCK_SAMPLES];
    var state = new (int Minimum, int Range)[3];
    for (var by = 0; by < this._height / _BLOCK_HEIGHT; ++by)
      for (var bx = 0; bx < this._width / 4; ++bx) {
        _DecodeBlock(ref reader, ref state[0], this._lumaMinimum, this._lumaRange, 0, luma);
        _DecodeBlock(ref reader, ref state[1], this._chromaMinimum, this._chromaRange, -255, red);
        _DecodeBlock(ref reader, ref state[2], this._chromaMinimum, this._chromaRange, -255, blue);
        for (var r = 0; r < 4; ++r) {
          var target = ((this._height - 1 - (4 * by + r)) * this._width + 4 * bx) * 3;
          for (var c = 0; c < 4; ++c, target += 3) {
            var i = 4 * r + c;
            var green = luma[i] - _Quarter(red[i] + blue[i]);
            output[target] = (byte)(red[i] + green);
            output[target + 1] = (byte)green;
            output[target + 2] = (byte)(blue[i] + green);
          }
        }
      }

    return new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = output };
  }

  private RawImage _DecodeYuv(ref FastCodecBitReader reader) {
    var width = this._width;
    var height = this._height;
    var chromaWidth = width / 2;
    var output = this._rgbOutput ? new byte[width * height * 3] : new byte[width * height * 2];
    var uPlane = width * height;
    var vPlane = uPlane + chromaWidth * height;
    Span<int> left = stackalloc int[_BLOCK_SAMPLES];
    Span<int> right = stackalloc int[_BLOCK_SAMPLES];
    Span<int> u = stackalloc int[_BLOCK_SAMPLES];
    Span<int> v = stackalloc int[_BLOCK_SAMPLES];
    var state = new (int Minimum, int Range)[4];
    for (var by = 0; by < height / _BLOCK_HEIGHT; ++by)
      for (var bx = 0; bx < width / 8; ++bx) {
        _DecodeBlock(ref reader, ref state[0], this._lumaMinimum, this._lumaRange, 0, left);
        _DecodeBlock(ref reader, ref state[1], this._lumaMinimum, this._lumaRange, 0, right);
        _DecodeBlock(ref reader, ref state[2], this._chromaMinimum, this._chromaRange, 0, u);
        _DecodeBlock(ref reader, ref state[3], this._chromaMinimum, this._chromaRange, 0, v);
        for (var r = 0; r < 4; ++r) {
          var row = height - 1 - (4 * by + r);
          if (!this._rgbOutput) {
            for (var c = 0; c < 4; ++c) {
              output[row * width + 8 * bx + c] = (byte)left[4 * r + c];
              output[row * width + 8 * bx + 4 + c] = (byte)right[4 * r + c];
              output[uPlane + row * chromaWidth + 4 * bx + c] = (byte)u[4 * r + c];
              output[vPlane + row * chromaWidth + 4 * bx + c] = (byte)v[4 * r + c];
            }

            continue;
          }

          var target = (row * width + 8 * bx) * 3;
          for (var x = 0; x < 8; ++x, target += 3) {
            var luma = x < 4 ? left[4 * r + x] : right[4 * r + x - 4];
            _ToRgb(luma, u[4 * r + x / 2], v[4 * r + x / 2], output.AsSpan(target, 3));
          }
        }
      }

    return this._rgbOutput
      ? new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = output }
      : new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = output };
  }

  /// <summary>
  /// Decodes one channel of one block into <paramref name="samples"/>, refusing values a valid stream
  /// cannot hold: every sample of the channel within <paramref name="lowest"/>..255.
  /// </summary>
  private static void _DecodeBlock(
    ref FastCodecBitReader reader,
    ref (int Minimum, int Range) state,
    FastCodecHuffman minimumCode,
    FastCodecHuffman rangeCode,
    int lowest,
    scoped Span<int> samples) {
    var minimum = state.Minimum + minimumCode.Read(ref reader);
    var range = state.Range + rangeCode.Read(ref reader);
    if (minimum < lowest || range < 0 || minimum + range > 255)
      throw new InvalidDataException(
        $"A FastCodec block decodes to minimum {minimum} and range {range}, outside the channel's {lowest}..255.");

    if (range == 0)
      samples.Clear();
    else if (range < _LONG_RANGE)
      _ReadDigits(ref reader, samples, range + 1);
    else {
      var pair = (int)reader.Read(_PAIR_BITS);
      var low = pair >> 4;
      var high = pair & 15;
      if (low == high)
        throw new InvalidDataException("A FastCodec block places its minimum and maximum at the same position.");

      _ReadDigits(ref reader, samples[.._LONG_DIGITS], range + 1);

      // The two offsets sent in the minimum's and maximum's slots belong at positions 14 and 15; the
      // swap order keeps either slot from being overwritten before it is read.
      var (first, second) = _Pair(low, high);
      samples[first] = samples[low];
      samples[second] = samples[high];
      samples[low] = 0;
      samples[high] = range;
    }

    for (var i = 0; i < _BLOCK_SAMPLES; ++i)
      samples[i] += minimum;

    state = (minimum, range);
  }

  private static void _ReadDigits(ref FastCodecBitReader reader, scoped Span<int> digits, int radix) {
    var fixedBits = _FixedBits[radix];
    if (fixedBits != 0) {
      for (var i = 0; i < digits.Length; ++i) {
        var digit = (int)reader.Read(fixedBits);
        if (digit >= radix)
          throw new InvalidDataException($"A FastCodec block holds the offset {digit}, outside its range {radix - 1}.");

        digits[i] = digit;
      }

      return;
    }

    var (bits, limit) = _Enumerative[digits.Length == _SHORT_DIGITS ? radix : 512 + radix];
    UInt128 value = 0;
    var shift = 0;
    for (; bits >= 32; bits -= 32, shift += 32)
      value |= (UInt128)reader.Read(32) << shift;
    value |= (UInt128)reader.Read(bits) << shift;
    if (value >= limit)
      throw new InvalidDataException($"A FastCodec block's packed offsets exceed what {digits.Length} base-{radix} digits can hold.");

    if (value <= ulong.MaxValue) {
      var small = (ulong)value;
      for (var i = 0; i < digits.Length; ++i) {
        digits[i] = (int)(small % (ulong)radix);
        small /= (ulong)radix;
      }

      return;
    }

    for (var i = 0; i < digits.Length; ++i) {
      digits[i] = (int)(value % (UInt128)radix);
      value /= (UInt128)radix;
    }
  }

  private static void _ToRgb(int y, int u, int v, Span<byte> rgb) {
    var luma = (y - 16) * 298;
    rgb[0] = _Clip((luma + 409 * (v - 128) + 128) >> 8);
    rgb[1] = _Clip((luma - 100 * (u - 128) - 208 * (v - 128) + 128) >> 8);
    rgb[2] = _Clip((luma + 516 * (u - 128) + 128) >> 8);
  }

  private static byte _Clip(int value) => (byte)Math.Clamp(value, 0, 255);

  // ============================================================================================
  // Encoding
  // ============================================================================================

  /// <summary>Codes a <see cref="PixelFormat.Rgb24"/> picture in mode 0.</summary>
  public byte[] EncodeRgb(RawImage picture) {
    var pixels = picture.PixelData;
    var writer = new FastCodecBitWriter(this._width * this._height * 3 / 2);
    Span<int> luma = stackalloc int[_BLOCK_SAMPLES];
    Span<int> red = stackalloc int[_BLOCK_SAMPLES];
    Span<int> blue = stackalloc int[_BLOCK_SAMPLES];
    var state = new (int Minimum, int Range)[3];
    for (var by = 0; by < this._height / _BLOCK_HEIGHT; ++by)
      for (var bx = 0; bx < this._width / 4; ++bx) {
        for (var r = 0; r < 4; ++r) {
          var source = ((this._height - 1 - (4 * by + r)) * this._width + 4 * bx) * 3;
          for (var c = 0; c < 4; ++c, source += 3) {
            var i = 4 * r + c;
            int g = pixels[source + 1];
            red[i] = pixels[source] - g;
            blue[i] = pixels[source + 2] - g;
            luma[i] = g + _Quarter(red[i] + blue[i]);
          }
        }

        _EncodeBlock(ref writer, ref state[0], this._lumaMinimum, this._lumaRange, luma);
        _EncodeBlock(ref writer, ref state[1], this._chromaMinimum, this._chromaRange, red);
        _EncodeBlock(ref writer, ref state[2], this._chromaMinimum, this._chromaRange, blue);
      }

    return writer.Finish();
  }

  /// <summary>Codes a <see cref="PixelFormat.Yuv422P8"/> picture in mode 1.</summary>
  public byte[] EncodeYuv(RawImage picture) {
    var width = this._width;
    var height = this._height;
    var chromaWidth = width / 2;
    var lumaPlane = picture.GetPlaneData(0);
    var uPlane = picture.GetPlaneData(1);
    var vPlane = picture.GetPlaneData(2);
    var writer = new FastCodecBitWriter(width * height);
    Span<int> left = stackalloc int[_BLOCK_SAMPLES];
    Span<int> right = stackalloc int[_BLOCK_SAMPLES];
    Span<int> u = stackalloc int[_BLOCK_SAMPLES];
    Span<int> v = stackalloc int[_BLOCK_SAMPLES];
    var state = new (int Minimum, int Range)[4];
    for (var by = 0; by < height / _BLOCK_HEIGHT; ++by)
      for (var bx = 0; bx < width / 8; ++bx) {
        for (var r = 0; r < 4; ++r) {
          var row = height - 1 - (4 * by + r);
          for (var c = 0; c < 4; ++c) {
            left[4 * r + c] = lumaPlane[row * width + 8 * bx + c];
            right[4 * r + c] = lumaPlane[row * width + 8 * bx + 4 + c];
            u[4 * r + c] = uPlane[row * chromaWidth + 4 * bx + c];
            v[4 * r + c] = vPlane[row * chromaWidth + 4 * bx + c];
          }
        }

        _EncodeBlock(ref writer, ref state[0], this._lumaMinimum, this._lumaRange, left);
        _EncodeBlock(ref writer, ref state[1], this._lumaMinimum, this._lumaRange, right);
        _EncodeBlock(ref writer, ref state[2], this._chromaMinimum, this._chromaRange, u);
        _EncodeBlock(ref writer, ref state[3], this._chromaMinimum, this._chromaRange, v);
      }

    return writer.Finish();
  }

  private static void _EncodeBlock(
    ref FastCodecBitWriter writer,
    ref (int Minimum, int Range) state,
    FastCodecHuffman minimumCode,
    FastCodecHuffman rangeCode,
    scoped Span<int> samples) {
    // The first occurrence of the extremes wins, and a sample can only be a new minimum when it is
    // not a new maximum: the order the vendor scans in, which decides the positions sent.
    int minimum = samples[0], maximum = samples[0], low = 0, high = 0;
    for (var i = 1; i < _BLOCK_SAMPLES; ++i)
      if (samples[i] > maximum) {
        maximum = samples[i];
        high = i;
      } else if (samples[i] < minimum) {
        minimum = samples[i];
        low = i;
      }

    var range = maximum - minimum;
    for (var i = 0; i < _BLOCK_SAMPLES; ++i)
      samples[i] -= minimum;

    minimumCode.Write(ref writer, minimum - state.Minimum);
    rangeCode.Write(ref writer, range - state.Range);
    state = (minimum, range);
    if (range == 0)
      return;

    if (range < _LONG_RANGE) {
      _WriteDigits(ref writer, samples, range + 1);
      return;
    }

    var (first, second) = _Pair(low, high);
    samples[low] = samples[first];
    samples[high] = samples[second];
    writer.Write((uint)((low << 4) | high), _PAIR_BITS);
    _WriteDigits(ref writer, samples[.._LONG_DIGITS], range + 1);
  }

  private static void _WriteDigits(ref FastCodecBitWriter writer, ReadOnlySpan<int> digits, int radix) {
    var fixedBits = _FixedBits[radix];
    if (fixedBits != 0) {
      foreach (var digit in digits)
        writer.Write((uint)digit, fixedBits);

      return;
    }

    UInt128 value = 0;
    for (var i = digits.Length - 1; i >= 0; --i)
      value = value * (uint)radix + (uint)digits[i];

    var bits = _Enumerative[digits.Length == _SHORT_DIGITS ? radix : 512 + radix].Bits;
    for (; bits >= 32; bits -= 32, value >>= 32)
      writer.Write((uint)(value & uint.MaxValue), 32);
    writer.Write((uint)value, bits);
  }

  // ============================================================================================
  // Shared
  // ============================================================================================

  /// <summary>Division by four rounding toward zero, as C divides.</summary>
  private static int _Quarter(int value) => value / 4;

  /// <summary>
  /// Where the offsets sent in the minimum's and maximum's slots really belong: positions 14 and 15,
  /// or 15 and 14 when the maximum sits at 14 or the minimum at 15. This is the vendor's 256-byte
  /// pair table, whose entries are 0xEF and 0xFE.
  /// </summary>
  private static (int First, int Second) _Pair(int low, int high) => low == 15 || high == 14 ? (15, 14) : (14, 15);

  private static int[] _BuildFixedBits() {
    var bits = new int[512];
    bits[2] = 1;
    bits[4] = 2;
    bits[8] = 3;
    bits[16] = 4;
    bits[31] = bits[32] = 5;
    for (var r = 62; r <= 64; ++r)
      bits[r] = 6;
    for (var r = 123; r <= 128; ++r)
      bits[r] = 7;
    for (var r = 246; r <= 256; ++r)
      bits[r] = 8;
    for (var r = 491; r <= 511; ++r)
      bits[r] = 9;

    return bits;
  }

  /// <summary>Indexed by radix for sixteen digits and by 512 + radix for fourteen.</summary>
  private static (int, UInt128)[] _BuildEnumerative() {
    var table = new (int, UInt128)[1024];
    for (var radix = 2; radix <= _LONG_RANGE; ++radix)
      table[radix] = _Count(radix, _SHORT_DIGITS);
    for (var radix = _LONG_RANGE + 1; radix <= 511; ++radix)
      table[512 + radix] = _Count(radix, _LONG_DIGITS);

    return table;

    static (int, UInt128) _Count(int radix, int digits) {
      UInt128 limit = 1;
      for (var i = 0; i < digits; ++i)
        limit *= (uint)radix;

      return (128 - (int)UInt128.LeadingZeroCount(limit - 1), limit);
    }
  }
}
