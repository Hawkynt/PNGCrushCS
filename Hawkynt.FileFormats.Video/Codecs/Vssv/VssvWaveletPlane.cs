using System;
using System.IO;

namespace FileFormat.Codecs.Vssv;

/// <summary>
/// The 24-bit binary range decoder of a wavelet plane, with models held as pairs of counts
/// (SPEC.md §2.2).
/// </summary>
internal ref struct VssvCountDecoder {

  /// <summary>How far past the end of its section a plane may read before it is called truncated.</summary>
  private const int _OVERRUN_ALLOWANCE = 8;

  private readonly ReadOnlySpan<byte> _data;
  private int _position;
  private uint _low;
  private uint _high;
  private uint _code;

  internal VssvCountDecoder(ReadOnlySpan<byte> data, int position) {
    this._data = data;
    this._position = position;
    this._high = 0x1000000;
    this._code = (uint)(this._Next() << 16 | this._Next() << 8 | this._Next());
  }

  /// <summary>Where the decoder has read up to, which is where the next plane record starts.</summary>
  internal readonly int Position => this._position;

  /// <summary>Decodes one bit with the count pair at <paramref name="model"/> and <paramref name="model"/> + 1.</summary>
  internal int Decode(int[] counts, int model) {
    var zeros = counts[model];
    var ones = counts[model + 1];
    if ((zeros + ones) * 128 + zeros > 0x3FFF) {
      zeros -= zeros >> 1;
      ones -= ones >> 1;
    }

    var total = zeros + ones;
    var probability = (uint)(((total >> 1) + zeros * 256) / total) & 0xFF;
    var split = this._low + (uint)(((ulong)probability * (this._high - this._low)) >> 8);
    int bit;
    if (split <= this._code) {
      bit = 1;
      this._low = split;
      ones += 2;
    } else {
      bit = 0;
      this._high = split;
      zeros += 2;
    }

    counts[model] = zeros;
    counts[model + 1] = ones;
    if (this._high - this._low < 0x100) {
      this._code = (this._code & 0xFFFF) << 8 | (uint)this._Next();
      this._low = (this._low & 0xFFFF) << 8;
      var high = (this._high & 0xFFFF) << 8;
      this._high = this._low < high ? high : 0x1000000;
    }

    return bit;
  }

  private int _Next() {
    var position = this._position++;
    if (position < this._data.Length)
      return this._data[position];
    if (position >= this._data.Length + _OVERRUN_ALLOWANCE)
      throw new InvalidDataException("A VSSV wavelet plane ends before its range-coded coefficients do.");
    return 0;
  }
}

/// <summary>Decodes the wavelet-coded planes of an intra frame (SPEC.md §2).</summary>
internal static class VssvWaveletPlane {

  private const int _HEADER_SIZE = 6;
  private const int _LOWEST_PLANE_VERSION = 19;

  private const byte _FILTER_97_INTEGER = 0x62;     // 'b'
  private const byte _FILTER_53_INTEGER = 0x36;     // '6'
  private const byte _FILTER_53_LIFTING = 0x35;     // '5'
  private const byte _FILTER_97_FLOAT = 0x61;       // 'a'
  private const byte _FILTER_97_ALTERNATE = 0x63;   // 'c'

  private const int _UNIFORM = 0;
  private const int _THIRD = 1;
  private const int _SMOOTH = 2;
  private const int _SHIFT = 3;
  private const int _ADAPTIVE = 4;

  /// <summary>The magnitude ladder never needs more than this; anything longer is damage.</summary>
  private const int _LONGEST_MAGNITUDE = 1 << 16;

  /// <summary>The count models of one plane, reset per plane.</summary>
  private sealed class Models {
    internal readonly int[] Magnitude = _Ones(256);
    internal readonly int[] Sign = _Ones(72);
    internal readonly int[] Block = _Ones(16);
    internal readonly int[] Mantissa = _Ones(2);

    private static int[] _Ones(int count) {
      var counts = new int[count];
      counts.AsSpan().Fill(1);
      return counts;
    }
  }

  /// <summary>Decodes one plane record starting at <paramref name="position"/>, returning where the next one starts.</summary>
  internal static int Decode(ReadOnlySpan<byte> section, int position, byte[] samples, int width, int height) {
    if (section.Length - position < _HEADER_SIZE)
      throw new InvalidDataException(
        $"A VSSV wavelet plane record holds {Math.Max(0, section.Length - position)} byte(s), fewer than its six-byte header.");

    var flags = section[position];
    var quality = section[position + 1];
    var filter = section[position + 2];
    var kind = section[position + 3];
    var offset = (short)(section[position + 4] | section[position + 5] << 8);
    if ((flags & 0x1F) < _LOWEST_PLANE_VERSION)
      throw new NotSupportedException($"VSSV wavelet plane version {flags & 0x1F} predates the coding implemented here.");
    _CheckFilter(filter);
    if (kind > _ADAPTIVE)
      throw new InvalidDataException($"VSSV wavelet quantiser kind {kind} is not defined.");

    var plane = new short[width * height];
    var levels = Levels(width, height);
    var decoder = new VssvCountDecoder(section, position + _HEADER_SIZE);
    var models = new Models();
    var expGolomb = (flags >> 5) != 0;
    for (var i = 0; i < levels; ++i) {
      var bandWidth = width >> (levels - i);
      var bandHeight = height >> (levels - i);
      if (i == 0) {
        _RootBand(ref decoder, models, plane, width, 0, 0, bandWidth, bandHeight, 0, expGolomb);
        _RootBand(ref decoder, models, plane, width, bandWidth, 0, bandWidth, bandHeight, 2, expGolomb);
        _RootBand(ref decoder, models, plane, width, 0, bandHeight, bandWidth, bandHeight, 3, expGolomb);
        _RootBand(ref decoder, models, plane, width, bandWidth, bandHeight, bandWidth, bandHeight, 1, expGolomb);
      } else {
        _ChildBand(ref decoder, models, plane, width, bandWidth, 0, bandWidth, bandHeight, 2);
        _ChildBand(ref decoder, models, plane, width, 0, bandHeight, bandWidth, bandHeight, 3);
        _ChildBand(ref decoder, models, plane, width, bandWidth, bandHeight, bandWidth, bandHeight, 1);
      }
    }

    _Dequantise(plane, kind, Step(quality, kind));
    _Inverse(plane, width, height, levels, filter);

    var bias = offset * 4 + 2;
    for (var i = 0; i < plane.Length; ++i)
      samples[i] = (byte)Math.Clamp((plane[i] + bias) >> 2, 0, 255);
    return decoder.Position;
  }

  /// <summary>How often both sides halve while even, at most four times.</summary>
  internal static int Levels(int width, int height) {
    var levels = 0;
    while (levels < 4 && (width & 1) == 0 && (height & 1) == 0) {
      ++levels;
      width >>= 1;
      height >>= 1;
    }
    return levels;
  }

  private static void _CheckFilter(byte filter) {
    switch (filter) {
      case _FILTER_97_INTEGER or _FILTER_53_INTEGER or _FILTER_53_LIFTING:
        return;
      case _FILTER_97_FLOAT:
        throw new NotSupportedException("The VSSV floating-point 9/7 wavelet (filter 'a') is not implemented.");
      case _FILTER_97_ALTERNATE:
        throw new NotSupportedException("The VSSV alternative 9/7 wavelet (filter 'c') is not implemented.");
      default:
        throw new InvalidDataException($"VSSV wavelet filter 0x{filter:X2} is not defined.");
    }
  }

  // ============================================================================================
  // Coefficients (SPEC.md §2.4 to §2.6)
  // ============================================================================================

  private static int _Sign3(int value) => value == 0 ? 0 : value > 0 ? 2 : 1;

  private static int _Group(int group, int left, int above) => (group + (Math.Abs(left + above) < 4 ? 8 : 0)) * 16;

  private static int _SignModel(int band, int left, int above) => ((band & 3) * 9 + _Sign3(left) * 3 + _Sign3(above)) * 2;

  private static int _Unary(ref VssvCountDecoder decoder, Models models, int group, int band, int left, int above, int start = 0) {
    var leftMagnitude = Math.Abs(left) & 0xFF;
    var aboveMagnitude = Math.Abs(above) & 0xFF;
    var baseModel = _Group(group, left, above);
    var n = start;
    while (true) {
      var context = (n < leftMagnitude ? 1 : 0) + (n < aboveMagnitude ? 2 : 0) + (n == 0 ? 4 : 0);
      if (decoder.Decode(models.Magnitude, baseModel + context * 2) == 0)
        break;
      if (++n > _LONGEST_MAGNITUDE)
        throw new InvalidDataException("A VSSV wavelet coefficient runs past any value a sample can carry.");
    }

    if (n == 0)
      return 0;
    return decoder.Decode(models.Sign, _SignModel(band, left, above)) != 0 ? -n : n;
  }

  private static int _ExpGolomb(ref VssvCountDecoder decoder, Models models, int group, int band, int left, int above) {
    var leftMagnitude = Math.Abs(left) & 0xFF;
    var aboveMagnitude = Math.Abs(above) & 0xFF;
    var baseModel = _Group(group, left, above);
    if (decoder.Decode(models.Magnitude, baseModel + (4 + (leftMagnitude != 0 ? 1 : 0) + (aboveMagnitude != 0 ? 2 : 0)) * 2) == 0)
      return 0;

    var k = 2;
    while (decoder.Decode(models.Magnitude, baseModel + ((k <= leftMagnitude ? 1 : 0) + (k <= aboveMagnitude ? 2 : 0)) * 2) == 0) {
      k *= 2;
      if (k > _LONGEST_MAGNITUDE)
        throw new InvalidDataException("A VSSV wavelet coefficient runs past any value a sample can carry.");
    }

    var value = k >> 1;
    for (var j = k >> 2; j != 0; j >>= 1)
      if (decoder.Decode(models.Mantissa, 0) != 0)
        value += j;
    return decoder.Decode(models.Sign, _SignModel(band, left, above)) != 0 ? -value : value;
  }

  private static void _RootBand(ref VssvCountDecoder decoder, Models models, short[] plane, int stride,
    int x0, int y0, int width, int height, int band, bool expGolomb) {
    for (var y = 0; y < height; ++y) {
      var row = (y0 + y) * stride + x0;
      var left = 0;
      for (var x = 0; x < width; ++x) {
        var above = y == 0 ? 0 : plane[row - stride + x];
        var value = expGolomb
          ? _ExpGolomb(ref decoder, models, band, band, left, above)
          : _Unary(ref decoder, models, band, band, left, above);
        plane[row + x] = unchecked((short)value);
        left = plane[row + x];
      }
    }
  }

  private static void _ChildBand(ref VssvCountDecoder decoder, Models models, short[] plane, int stride,
    int x0, int y0, int width, int height, int band) {
    var parentX = x0 >> 1;
    var parentY = y0 >> 1;
    var flags = new int[(width >> 1) + 2];
    for (var y = 0; y < height; y += 2) {
      var row0 = (y0 + y) * stride + x0;
      var row1 = row0 + stride;
      var parentRow = (parentY + (y >> 1)) * stride + parentX;
      int left0 = 0, left1 = 0;
      for (var x = 0; x < width; x += 2) {
        var j = (x >> 1) + 1;
        var parentZero = plane[parentRow + (x >> 1)] == 0;
        if (parentZero) {
          var flag = decoder.Decode(models.Block, (flags[j - 1] + 2 * flags[j] + 4 * flags[j + 1]) * 2);
          flags[j] = flag;
          if (flag == 0) {
            plane[row0 + x] = plane[row0 + x + 1] = plane[row1 + x] = plane[row1 + x + 1] = 0;
            left0 = left1 = 0;
            continue;
          }
        }

        var group = band + (parentZero ? 4 : 0);
        var above0 = y == 0 ? 0 : plane[row0 - stride + x];
        var above1 = y == 0 ? 0 : plane[row0 - stride + x + 1];
        var c00 = (short)_Unary(ref decoder, models, group, band, left0, above0);
        var c01 = (short)_Unary(ref decoder, models, group, band, c00, above1);
        var c10 = (short)_Unary(ref decoder, models, group, band, left1, c00);
        var forced = parentZero && c00 == 0 && c01 == 0 && c10 == 0 ? 1 : 0;
        var c11 = (short)_Unary(ref decoder, models, group, band, c10, c01, forced);
        plane[row0 + x] = c00;
        plane[row0 + x + 1] = c01;
        plane[row1 + x] = c10;
        plane[row1 + x + 1] = c11;
        left0 = c01;
        left1 = c11;
        flags[j] = c00 != 0 || c01 != 0 || c10 != 0 || c11 != 0 ? 1 : 0;
      }
    }
  }

  // ============================================================================================
  // Dequantisation (SPEC.md §2.7)
  // ============================================================================================

  /// <summary>The reconstruction step of a plane quality and quantiser kind.</summary>
  internal static int Step(int quality, int kind) {
    var f = Math.Clamp((double)quality, 1.0, 100.0);
    var t = f >= 50.0 ? (100.0 - f) * 2.0 : (double)(float)(5000.0 / f);
    var factor = kind == _THIRD ? (double)(float)Math.Sqrt(2.0) : 1.0;
    return (int)((t / 10.0 + 2.0) * factor * 4.0 + 0.5);
  }

  private static void _Dequantise(short[] plane, int kind, int step) {
    switch (kind) {
      case _UNIFORM: {
        var half = step >> 1;
        for (var i = 0; i < plane.Length; ++i) {
          int v = plane[i];
          if (v != 0)
            plane[i] = unchecked((short)((v - (v < 0 ? 1 : 0)) * step + half));
        }
        break;
      }
      case _THIRD or _SMOOTH:
        for (var i = 0; i < plane.Length; ++i)
          if (plane[i] != 0)
            plane[i] = unchecked((short)(plane[i] * step));
        break;
      case _SHIFT: {
        var shift = 1;
        for (var s = step >> 1; s != 0; s >>= 1)
          ++shift;
        for (var i = 0; i < plane.Length; ++i)
          if (plane[i] != 0)
            plane[i] = unchecked((short)(plane[i] << shift));
        break;
      }
    }
  }

  // ============================================================================================
  // Inverse transform (SPEC.md §2.8)
  // ============================================================================================

  private static void _Inverse(short[] plane, int width, int height, int levels, byte filter) {
    var (bottomRight, topLeft) = filter switch {
      _FILTER_53_INTEGER => (0x200, 0x800),
      _FILTER_53_LIFTING => (0x800, 0x200),
      _ => (0x400, 0x400),
    };

    var line = new int[Math.Max(width, height)];
    var output = new int[line.Length];
    for (var level = levels - 1; level >= 0; --level) {
      var w = width >> level;
      var h = height >> level;
      var halfWidth = w >> 1;
      var halfHeight = h >> 1;
      if (topLeft != 0x400)
        _Scale(plane, width, 0, 0, halfWidth, halfHeight, topLeft);
      if (bottomRight != 0x400)
        _Scale(plane, width, halfWidth, halfHeight, halfWidth, halfHeight, bottomRight);

      for (var x = 0; x < w; ++x) {
        for (var y = 0; y < h; ++y)
          line[y] = plane[y * width + x];
        _Inverse1D(filter, line, output, h);
        for (var y = 0; y < h; ++y)
          plane[y * width + x] = (short)output[y];
      }

      for (var y = 0; y < h; ++y) {
        for (var x = 0; x < w; ++x)
          line[x] = plane[y * width + x];
        _Inverse1D(filter, line, output, w);
        for (var x = 0; x < w; ++x)
          plane[y * width + x] = (short)output[x];
      }
    }
  }

  private static void _Scale(short[] plane, int stride, int x0, int y0, int width, int height, int scale) {
    for (var y = y0; y < y0 + height; ++y)
      for (var x = x0; x < x0 + width; ++x)
        plane[y * stride + x] = unchecked((short)((plane[y * stride + x] * scale + 0x200) >> 10));
  }

  /// <summary>One inverse 1-D step: <paramref name="input"/> holds the low band then the high band; results are 16-bit.</summary>
  private static void _Inverse1D(byte filter, int[] input, int[] output, int n) {
    switch (filter) {
      case _FILTER_97_INTEGER:
        _Inverse97(input, output, n);
        break;
      case _FILTER_53_INTEGER:
        _Inverse53(input, output, n);
        break;
      default:
        _Inverse53Lifting(input, output, n);
        break;
    }
  }

  private static void _Inverse97(int[] input, int[] output, int n) {
    var half = n >> 1;
    // Low and high bands extended by two entries on either side, index k stored at k + 2.
    Span<int> low = stackalloc int[half + 4];
    Span<int> high = stackalloc int[half + 4];
    for (var k = 0; k < half; ++k) {
      low[k + 2] = input[k];
      high[k + 2] = input[half + k];
    }

    // The extension is built in this order; an entry written earlier is what a later rule reads
    // when the band is too short to hold the position it names.
    low[1] = half > 1 ? low[3] : 0;
    low[half + 2] = low[half + 1];
    low[0] = half >= 2 ? low[4] : 0;
    low[half + 3] = half >= 2 ? low[half] : low[1];
    high[1] = high[2];
    high[half + 2] = half >= 2 ? high[half] : high[1];
    high[0] = high[3];
    high[half + 3] = half >= 3 ? high[half - 1] : high[0];

    for (var k = 0; k < half; ++k) {
      var i = k + 2;
      var even = (101 * low[i] - 5 * (low[i - 1] + low[i + 1]) + 48 * (high[i - 1] + high[i]) - 3 * (high[i - 2] + high[i + 1]) + 64) >> 7;
      var odd = (107 * (low[i] + low[i + 1]) - 16 * (low[i - 1] + low[i + 2]) - 220 * high[i] + 30 * (high[i - 1] + high[i + 1])
        - 10 * (high[i - 2] + high[i + 2]) + 128) >> 8;
      output[2 * k] = unchecked((short)even);
      output[2 * k + 1] = unchecked((short)odd);
    }
  }

  private static void _Inverse53(int[] input, int[] output, int n) {
    var half = n >> 1;
    for (var k = 0; k < half; ++k) {
      var low = input[k];
      var lowNext = k + 1 < half ? input[k + 1] : input[half - 1];
      var high = input[half + k];
      var highPrevious = k > 0 ? input[half + k - 1] : input[half];
      var highNext = k + 1 < half ? input[half + k + 1] : half >= 2 ? input[n - 2] : input[half];
      output[2 * k] = unchecked((short)((low + highPrevious + high) >> 1));
      output[2 * k + 1] = unchecked((short)(((low + lowNext + highPrevious + highNext - 2 * high) >> 2) - high));
    }
  }

  private static void _Inverse53Lifting(int[] input, int[] output, int n) {
    var half = n >> 1;
    for (var k = 0; k < half; ++k) {
      output[2 * k] = input[k];
      output[2 * k + 1] = input[half + k];
    }
    for (var i = 2; i < n - 1; i += 2)
      output[i] = unchecked((short)(output[i] - ((output[i - 1] + output[i + 1]) >> 2)));
    for (var i = 1; i < n - 2; i += 2)
      output[i] = unchecked((short)(output[i] + ((output[i - 1] + output[i + 1]) >> 1)));
    output[n - 1] = unchecked((short)(output[n - 1] + output[n - 2]));
  }
}
