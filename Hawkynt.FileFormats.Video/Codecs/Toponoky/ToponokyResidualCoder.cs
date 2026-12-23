using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Codecs;

/// <summary>
/// The residual coder every Toponoky path shares: a plane's residuals in five blocks, each a 10-bit
/// largest magnitude, the magnitudes through a three-level histogram split, then the signs.
/// </summary>
/// <remarks>
/// Written from <c>toponoky-format.md</c>. The run-length code tables are the ones the vendor builds at
/// start-up, copied as constants; the mixed-radix packing table is computed with the vendor's
/// double-precision formula and pinned against the specification's listing by the tests.
/// </remarks>
internal static class ToponokyResidualCoder {

  /// <summary>The largest magnitude a block may carry: the vendor's histogram has 512 bins.</summary>
  internal const int MAX_MAGNITUDE = 511;

  private const int _HISTOGRAM_BINS = MAX_MAGNITUDE + 1;
  private const int _MAGNITUDE_FIELD_BITS = 10;
  private const int _LAST_LEVEL = 2;
  private const double _SPLIT_RATIO = 3.0;
  private const double _LN2 = 0.6931471805599453;
  private const int _RAW_FLAG_LIMIT = 6;
  private const int _RAW_CLASS = 7;
  private const double _RUN_CLASS_LIMIT = 0.5 - 0.06;
  private const double _RUN_CLASS_STEP = _RUN_CLASS_LIMIT / 7.0;

  /// <summary>
  /// The seven run-length Huffman codes: code bits of symbol <c>j</c> = 0..m, where symbol <c>j &lt; m</c>
  /// is <c>j</c> majority flags and one minority flag, and symbol <c>m</c> is <c>m</c> majority flags.
  /// </summary>
  private static readonly string[] _RUN_CODES = [
    "10000 10001 10010 10011 10100 10101 10110 10111 11000 11001 11010 11011 11100 11101 11110 11111 0",
    "011 0000 0001 0010 0011 0100 0101 1",
    "001 010 011 0000 0001 1",
    "01 000 001 1",
    "01 000 001 1",
    "00 01 1",
    "1 01 00",
  ];

  private const int _LONGEST_RUN_CODE = 5;

  private static readonly (int Length, uint Code)[][] _runEncode = new (int, uint)[_RUN_CODES.Length][];
  private static readonly int[][] _runDecode = new int[_RUN_CODES.Length][];
  private static readonly double[] _log2 = new double[_HISTOGRAM_BINS + 1];
  private static readonly int[] _groupSymbols = new int[_HISTOGRAM_BINS + 1];
  private static readonly int[] _groupBits = new int[_HISTOGRAM_BINS + 1];

  static ToponokyResidualCoder() {
    for (var table = 0; table < _RUN_CODES.Length; ++table) {
      var words = _RUN_CODES[table].Split(' ');
      var encode = new (int, uint)[words.Length];
      var decode = new int[2 << _LONGEST_RUN_CODE];
      decode.AsSpan().Fill(-1);
      for (var symbol = 0; symbol < words.Length; ++symbol) {
        var code = Convert.ToUInt32(words[symbol], 2);
        encode[symbol] = (words[symbol].Length, code);
        decode[(1 << words[symbol].Length) | (int)code] = symbol;
      }

      _runEncode[table] = encode;
      _runDecode[table] = decode;
    }

    // k symbols of an alphabet of M share one group of b bits, k chosen for the least waste per
    // group (strictly less, so the smallest such k wins); every M of 2..512 is pinned by the tests.
    for (var alphabet = 2; alphabet <= _HISTOGRAM_BINS; ++alphabet) {
      var log2 = Math.Log(alphabet) / _LN2;
      var best = Bits(alphabet) - log2;
      var symbols = 1;
      var most = (int)Math.Floor(32.0 / log2);
      for (var k = 2; k <= most; ++k) {
        var waste = Math.Ceiling(log2 * k) - log2 * k;
        if (waste < best) {
          best = waste;
          symbols = k;
        }
      }

      _log2[alphabet] = log2;
      _groupSymbols[alphabet] = symbols;
      _groupBits[alphabet] = (int)Math.Ceiling(log2 * symbols);
    }
  }

  /// <summary>
  /// <c>ceil(log2(x))</c>, zero for <c>x &lt;= 1</c>. The vendor computes it as
  /// <c>ceil(log(x) / 0.6931471805599453)</c> in doubles, which gives the same value for every
  /// <c>x</c> below 2^22, more than any field this implementation reads or writes.
  /// </summary>
  internal static int Bits(int x) => x <= 1 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)(x - 1));

  /// <summary>The block length for a plane of <paramref name="samples"/>: <c>trunc(N * 0.2 + 0.5)</c>.</summary>
  internal static int BlockLength(int samples) => (int)(samples * 0.2 + 0.5);

  /// <summary>How an alphabet of <paramref name="alphabet"/> symbols (2 to 512) is packed.</summary>
  internal static (int Symbols, int Bits) RadixGroup(int alphabet) => (_groupSymbols[alphabet], _groupBits[alphabet]);

  // ============================================================================================
  // Encoding
  // ============================================================================================

  /// <summary>Codes one plane's residuals; every magnitude must be at most <see cref="MAX_MAGNITUDE"/>.</summary>
  public static void Encode(ToponokyBitWriter writer, ReadOnlySpan<int> residuals) {
    var length = BlockLength(residuals.Length);
    for (var position = 0; position < residuals.Length; position += length) {
      var block = residuals.Slice(position, Math.Min(length, residuals.Length - position));
      var magnitudes = new int[block.Length];
      var histogram = new int[_HISTOGRAM_BINS];
      var largest = 0;
      for (var i = 0; i < block.Length; ++i) {
        var magnitude = Math.Abs(block[i]);
        magnitudes[i] = magnitude;
        ++histogram[magnitude];
        largest = Math.Max(largest, magnitude);
      }

      writer.Put(_MAGNITUDE_FIELD_BITS, (uint)largest);
      _PutMagnitudes(writer, magnitudes, histogram, largest, 0);
      foreach (var value in block)
        if (value != 0)
          writer.Put(1, value < 0 ? 1u : 0u);
    }
  }

  private static void _PutMagnitudes(ToponokyBitWriter writer, int[] values, int[] histogram, int largest, int level) {
    if (largest == 0)
      return;
    if (largest == 1) {
      _PutFlags(writer, values, _Count(values, 1));
      return;
    }

    var lowest = Array.FindIndex(histogram, count => count != 0);
    var split = _Split(histogram, lowest, largest);
    writer.Put(Bits(largest + 1), (uint)(split - 1));
    if (split == largest + 1) {
      _PutAlphabet(writer, values, largest + 1);
      return;
    }

    var flags = new int[values.Length];
    var highCount = 0;
    for (var i = 0; i < values.Length; ++i)
      if (values[i] >= split) {
        flags[i] = 1;
        ++highCount;
      }

    var low = new int[values.Length - highCount];
    var high = new int[highCount];
    for (int i = 0, l = 0, h = 0; i < values.Length; ++i)
      if (flags[i] != 0)
        high[h++] = values[i] - split;
      else
        low[l++] = values[i];

    _PutFlags(writer, flags, highCount);
    _PutAlphabet(writer, low, split);

    var shifted = new int[_HISTOGRAM_BINS];
    Array.Copy(histogram, split, shifted, 0, _HISTOGRAM_BINS - split);
    if (level < _LAST_LEVEL)
      _PutMagnitudes(writer, high, shifted, largest - split, level + 1);
    else if (largest != split)
      _PutRadix(writer, high, largest - split + 1);
  }

  /// <summary>
  /// Where the histogram of the values <paramref name="lowest"/>..<paramref name="highest"/> is cut:
  /// after the run of occupied bins whose counts stay within a factor of three of each other.
  /// </summary>
  private static int _Split(int[] histogram, int lowest, int highest) {
    if (lowest == highest)
      return highest + 1;

    double smallest = histogram[lowest];
    var largest = smallest;
    var i = lowest + 1;
    for (; i <= highest; ++i) {
      if (histogram[i] == 0)
        continue;

      largest = Math.Max(largest, histogram[i]);
      smallest = Math.Min(smallest, histogram[i]);
      if (largest / smallest > _SPLIT_RATIO)
        break;
    }

    while (histogram[i - 1] == 0)
      --i;

    return i;
  }

  private static void _PutAlphabet(ToponokyBitWriter writer, int[] values, int alphabet) {
    switch (alphabet) {
      case 1:
        return;
      case 2:
        _PutFlags(writer, values, _Count(values, 1));
        return;
      default:
        _PutRadix(writer, values, alphabet);
        return;
    }
  }

  private static void _PutFlags(ToponokyBitWriter writer, int[] flags, int ones) {
    var count = flags.Length;
    if (count == 0)
      return;
    if (count < _RAW_FLAG_LIMIT) {
      foreach (var flag in flags)
        writer.Put(1, (uint)flag);
      return;
    }

    var majority = ones > count >> 1 ? 1 : 0;
    var minority = majority == 1 ? count - ones : ones;
    writer.Put(1, (uint)majority);
    if (minority == 0) {
      writer.Put(3, 0);
      writer.Put(Bits(count + 1), 0);
      return;
    }

    var fraction = (double)minority / count;
    if (fraction >= _RUN_CLASS_LIMIT) {
      writer.Put(3, _RAW_CLASS);
      foreach (var flag in flags)
        writer.Put(1, (uint)flag);
      return;
    }

    var table = (int)Math.Floor(fraction / _RUN_CLASS_STEP);
    writer.Put(3, (uint)table);
    var end = count;
    while (flags[end - 1] == majority)
      --end;

    writer.Put(Bits(count + 1), (uint)end);
    var codes = _runEncode[table];
    var longest = codes.Length - 1;
    for (var i = 0; i < end;) {
      var run = 0;
      while (run < longest) {
        var flag = flags[i++];
        if (flag != majority)
          break;

        ++run;
      }

      writer.Put(codes[run].Length, codes[run].Code);
    }
  }

  private static void _PutRadix(ToponokyBitWriter writer, int[] values, int alphabet) {
    var (symbols, bits) = RadixGroup(alphabet);
    if (symbols == 1) {
      foreach (var value in values)
        writer.Put(bits, (uint)value);
      return;
    }

    // Groups are taken from the end of the list; within a group the earliest value is the least
    // significant digit.
    var p = values.Length - 1;
    for (var group = values.Length / symbols; group > 0; --group)
      writer.Put(bits, _Pack(values, ref p, symbols, alphabet));

    var rest = values.Length % symbols;
    if (rest != 0)
      writer.Put(_RemainderBits(alphabet, rest), _Pack(values, ref p, rest, alphabet));
  }

  private static uint _Pack(int[] values, ref int p, int digits, int alphabet) {
    var group = 0ul;
    for (var i = 0; i < digits; ++i)
      group = (ulong)values[p--] + (ulong)alphabet * group;

    return (uint)group;
  }

  private static int _RemainderBits(int alphabet, int digits) => (int)Math.Ceiling(_log2[alphabet] * digits);

  private static int _Count(int[] values, int value) {
    var count = 0;
    foreach (var v in values)
      if (v == value)
        ++count;

    return count;
  }

  // ============================================================================================
  // Decoding
  // ============================================================================================

  /// <summary>Reads one plane's residuals into <paramref name="residuals"/>.</summary>
  public static void Decode(ref ToponokyBitReader reader, Span<int> residuals) {
    var length = BlockLength(residuals.Length);
    if (length == 0)
      throw new InvalidDataException($"A Toponoky plane of {residuals.Length} sample(s) has no block length.");

    for (var position = 0; position < residuals.Length; position += length) {
      var block = residuals.Slice(position, Math.Min(length, residuals.Length - position));
      var largest = (int)reader.Get(_MAGNITUDE_FIELD_BITS);
      if (largest > MAX_MAGNITUDE)
        throw new InvalidDataException($"A Toponoky residual block states a largest magnitude of {largest}; at most {MAX_MAGNITUDE} is possible.");

      _GetMagnitudes(ref reader, block, largest, 0);
      for (var i = 0; i < block.Length; ++i)
        if (block[i] != 0 && reader.Get(1) != 0)
          block[i] = -block[i];
    }
  }

  private static void _GetMagnitudes(ref ToponokyBitReader reader, Span<int> output, int largest, int level) {
    if (largest == 0) {
      output.Clear();
      return;
    }
    if (largest == 1) {
      _GetFlags(ref reader, output);
      return;
    }

    var split = (int)reader.Get(Bits(largest + 1)) + 1;
    if (split > largest + 1)
      throw new InvalidDataException($"A Toponoky magnitude split at {split} lies above the block's largest magnitude {largest}.");
    if (split == largest + 1) {
      _GetAlphabet(ref reader, output, largest + 1);
      return;
    }

    var flags = new int[output.Length];
    _GetFlags(ref reader, flags);
    var highCount = 0;
    foreach (var flag in flags)
      highCount += flag;

    var low = new int[output.Length - highCount];
    _GetAlphabet(ref reader, low, split);
    var high = new int[highCount];
    if (level < _LAST_LEVEL)
      _GetMagnitudes(ref reader, high, largest - split, level + 1);
    else if (largest != split)
      _GetRadix(ref reader, high, largest - split + 1);

    for (int i = 0, l = 0, h = 0; i < output.Length; ++i)
      output[i] = flags[i] != 0 ? high[h++] + split : low[l++];
  }

  private static void _GetAlphabet(ref ToponokyBitReader reader, Span<int> output, int alphabet) {
    switch (alphabet) {
      case 1:
        output.Clear();
        return;
      case 2:
        _GetFlags(ref reader, output);
        return;
      default:
        _GetRadix(ref reader, output, alphabet);
        return;
    }
  }

  private static void _GetFlags(ref ToponokyBitReader reader, Span<int> output) {
    var count = output.Length;
    if (count == 0)
      return;
    if (count < _RAW_FLAG_LIMIT) {
      for (var i = 0; i < count; ++i)
        output[i] = (int)reader.Get(1);
      return;
    }

    var majority = (int)reader.Get(1);
    var table = (int)reader.Get(3);
    if (table == _RAW_CLASS) {
      for (var i = 0; i < count; ++i)
        output[i] = (int)reader.Get(1);
      return;
    }

    var end = (int)reader.Get(Bits(count + 1));
    if (end > count)
      throw new InvalidDataException($"A Toponoky flag run ends at {end}, past its {count} flags.");

    output.Fill(majority);
    var decode = _runDecode[table];
    var longest = _runEncode[table].Length - 1;
    for (var i = 0; i < end;) {
      var run = _ReadRunSymbol(ref reader, decode);
      i += run;
      if (run == longest)
        continue;
      if (i >= count)
        throw new InvalidDataException($"A Toponoky flag run reaches position {i}, past its {count} flags.");

      output[i++] = 1 - majority;
    }
  }

  private static int _ReadRunSymbol(ref ToponokyBitReader reader, int[] decode) {
    // The codes are complete prefix codes, so one of the first five bits always ends a symbol.
    var code = 1;
    for (var length = 1; length <= _LONGEST_RUN_CODE; ++length) {
      code = (code << 1) | (int)reader.Get(1);
      if (decode[code] >= 0)
        return decode[code];
    }

    throw new InvalidDataException("A Toponoky run-length code is longer than any in its table.");
  }

  private static void _GetRadix(ref ToponokyBitReader reader, Span<int> output, int alphabet) {
    var (symbols, bits) = RadixGroup(alphabet);
    if (symbols == 1) {
      for (var i = 0; i < output.Length; ++i) {
        var value = reader.Get(bits);
        if (value >= alphabet)
          throw new InvalidDataException($"A Toponoky value of {value} lies outside its alphabet of {alphabet}.");

        output[i] = (int)value;
      }

      return;
    }

    var end = output.Length;
    for (var group = output.Length / symbols; group > 0; --group) {
      end -= symbols;
      _Unpack(reader.Get(bits), output.Slice(end, symbols), alphabet);
    }

    var rest = output.Length % symbols;
    if (rest != 0)
      _Unpack(reader.Get(_RemainderBits(alphabet, rest)), output[..rest], alphabet);
  }

  private static void _Unpack(uint group, Span<int> digits, int alphabet) {
    var a = (uint)alphabet;
    for (var i = 0; i < digits.Length; ++i) {
      digits[i] = (int)(group % a);
      group /= a;
    }

    if (group != 0)
      throw new InvalidDataException($"A Toponoky packed group holds more than {digits.Length} digit(s) of base {alphabet}.");
  }
}
