using System;

namespace FileFormat.Brunsli;

/// <summary>One slot of a two-level prefix-code lookup table.</summary>
internal struct BrunsliPrefixEntry {

  /// <summary>Code length, or root bits plus the width of the second-level table it points to.</summary>
  public byte Bits;

  /// <summary>The symbol, or the offset of the second-level table from this slot.</summary>
  public ushort Value;

  public BrunsliPrefixEntry(int bits, int value) {
    this.Bits = (byte)bits;
    this.Value = (ushort)value;
  }
}

/// <summary>
/// The Brotli-style canonical prefix code that carries the context map (google/brunsli
/// <c>huffman_decode.cc</c> and <c>huffman_table.cc</c>).
/// </summary>
internal sealed class BrunsliPrefixCode {
  private const int _ROOT_BITS = 8;
  private const int _MAX_LENGTH = 15;
  private const int _CODE_LENGTH_CODES = 18;
  private const int _DEFAULT_CODE_LENGTH = 8;
  private const int _REPEAT_PREVIOUS_CODE = 16;

  private static readonly byte[] _CodeLengthOrder = [1, 2, 3, 4, 0, 5, 17, 6, 16, 7, 8, 9, 10, 11, 12, 13, 14, 15];

  // Static code for the code-length code lengths, indexed by the next four bits.
  private static readonly BrunsliPrefixEntry[] _CodeLengthCodeLengths = [
    new(2, 0), new(2, 4), new(2, 3), new(3, 2), new(2, 0), new(2, 4), new(2, 3), new(4, 1),
    new(2, 0), new(2, 4), new(2, 3), new(3, 2), new(2, 0), new(2, 4), new(2, 3), new(4, 5),
  ];

  private BrunsliPrefixEntry[] _table = [];

  public int ReadSymbol(BrunsliBitReader reader) {
    var at = (int)reader.Peek(_ROOT_BITS);
    int bits = this._table[at].Bits;
    if (bits > _ROOT_BITS) {
      reader.Skip(_ROOT_BITS);
      bits -= _ROOT_BITS;
      at += this._table[at].Value;
      at += (int)reader.Peek(bits);
    }

    reader.Skip(this._table[at].Bits);
    return this._table[at].Value;
  }

  /// <summary>Reads a code over <paramref name="alphabetSize"/> symbols; null when the description is invalid.</summary>
  public static BrunsliPrefixCode? Read(int alphabetSize, BrunsliBitReader reader) {
    if (alphabetSize > 1 << _MAX_LENGTH)
      return null;

    // 1 announces a simple code; 0, 2 or 3 is how many code-length code lengths are skipped.
    var simpleOrSkip = (int)reader.Read(2);
    if (simpleOrSkip == 1)
      return _ReadSimple(alphabetSize, reader);

    var codeLengthCodeLengths = new byte[_CODE_LENGTH_CODES];
    var space = 32;
    var codes = 0;
    for (var i = simpleOrSkip; i < _CODE_LENGTH_CODES && space > 0; ++i) {
      var entry = _CodeLengthCodeLengths[reader.Peek(4)];
      reader.Skip(entry.Bits);
      var length = (byte)entry.Value;
      codeLengthCodeLengths[_CodeLengthOrder[i]] = length;
      if (length == 0)
        continue;

      space -= 32 >> length;
      ++codes;
    }

    if (codes != 1 && space != 0)
      return null;

    var codeLengths = new byte[alphabetSize];
    if (!_ReadCodeLengths(codeLengthCodeLengths, codeLengths, reader) || !reader.IsHealthy)
      return null;

    var counts = new ushort[16];
    foreach (var length in codeLengths)
      ++counts[length];

    var table = new BrunsliPrefixEntry[alphabetSize + 376];
    var size = Build(table, _ROOT_BITS, codeLengths, counts);
    return size == 0 ? null : new() { _table = table[..size] };
  }

  private static bool _ReadCodeLengths(byte[] codeLengthCodeLengths, byte[] codeLengths, BrunsliBitReader reader) {
    const int fullSpace = 1 << 15;
    var symbol = 0;
    var previousLength = (byte)_DEFAULT_CODE_LENGTH;
    var repeat = 0;
    byte repeatLength = 0;
    var space = fullSpace;

    var counts = new ushort[16];
    foreach (var length in codeLengthCodeLengths)
      ++counts[length];

    var table = new BrunsliPrefixEntry[32];
    if (Build(table, 5, codeLengthCodeLengths, counts) == 0)
      return false;

    while (symbol < codeLengths.Length && space > 0) {
      var entry = table[reader.Peek(5)];
      reader.Skip(entry.Bits);
      var codeLength = (byte)entry.Value;
      if (codeLength < _REPEAT_PREVIOUS_CODE) {
        repeat = 0;
        codeLengths[symbol++] = codeLength;
        if (codeLength == 0)
          continue;

        previousLength = codeLength;
        space -= fullSpace >> codeLength;
        continue;
      }

      // 16 repeats the previous non-zero length, 17 repeats zero; consecutive repeats compound.
      var extraBits = codeLength - 14;
      var newLength = codeLength == _REPEAT_PREVIOUS_CODE ? previousLength : (byte)0;
      if (repeatLength != newLength) {
        repeat = 0;
        repeatLength = newLength;
      }

      var oldRepeat = repeat;
      if (repeat > 0)
        repeat = (repeat - 2) << extraBits;

      repeat += (int)reader.Read(extraBits) + 3;
      var delta = repeat - oldRepeat;
      if (symbol + delta > codeLengths.Length)
        return false;

      codeLengths.AsSpan(symbol, delta).Fill(repeatLength);
      symbol += delta;
      if (repeatLength != 0)
        space -= (delta * fullSpace) >> repeatLength;
    }

    return space == 0 && reader.IsHealthy;
  }

  private static BrunsliPrefixCode? _ReadSimple(int alphabetSize, BrunsliBitReader reader) {
    var maxBits = alphabetSize > 1 ? BrunsliContext.Log2Floor((uint)alphabetSize - 1) + 1 : 0;
    var count = (int)reader.Read(2) + 1;
    Span<int> symbols = stackalloc int[4];
    for (var i = 0; i < count; ++i) {
      symbols[i] = (int)reader.Read(maxBits);
      if (symbols[i] >= alphabetSize)
        return null;
    }

    for (var i = 0; i < count - 1; ++i)
    for (var j = i + 1; j < count; ++j)
      if (symbols[i] == symbols[j])
        return null;

    // Four symbols come in two shapes; a further bit picks 1-2-3-3 over 2-2-2-2.
    if (count == 4)
      count += (int)reader.Read(1);

    var table = new BrunsliPrefixEntry[1 << _ROOT_BITS];
    int size;
    switch (count) {
      case 1:
        table[0] = new(0, symbols[0]);
        size = 1;
        break;
      case 2:
        _SortRange(symbols, 0, 2);
        table[0] = new(1, symbols[0]);
        table[1] = new(1, symbols[1]);
        size = 2;
        break;
      case 3:
        _SortRange(symbols, 1, 3);
        table[0] = new(1, symbols[0]);
        table[2] = new(1, symbols[0]);
        table[1] = new(2, symbols[1]);
        table[3] = new(2, symbols[2]);
        size = 4;
        break;
      case 4:
        _SortRange(symbols, 0, 4);
        table[0] = new(2, symbols[0]);
        table[2] = new(2, symbols[1]);
        table[1] = new(2, symbols[2]);
        table[3] = new(2, symbols[3]);
        size = 4;
        break;
      default:
        _SortRange(symbols, 2, 4);
        table[0] = new(1, symbols[0]);
        table[1] = new(2, symbols[1]);
        table[2] = new(1, symbols[0]);
        table[3] = new(3, symbols[2]);
        table[4] = new(1, symbols[0]);
        table[5] = new(2, symbols[1]);
        table[6] = new(1, symbols[0]);
        table[7] = new(3, symbols[3]);
        size = 8;
        break;
    }

    for (; size < table.Length; size <<= 1)
      table.AsSpan(0, size).CopyTo(table.AsSpan(size));

    return reader.IsHealthy ? new() { _table = table } : null;
  }

  private static void _SortRange(Span<int> values, int start, int end) => values[start..end].Sort();

  /// <summary>Builds a lookup table for codes in symbol order; returns its size, or 0 for an invalid code.</summary>
  /// <param name="table">Receives the root table and its second-level tables.</param>
  /// <param name="rootBits">Index width of the root table.</param>
  /// <param name="codeLengths">Length of each symbol's code, 0 for absent symbols.</param>
  /// <param name="count">Number of codes of each length; consumed.</param>
  internal static int Build(BrunsliPrefixEntry[] table, int rootBits, byte[] codeLengths, ushort[] count) {
    if (codeLengths.Length > 1 << _MAX_LENGTH)
      return 0;

    var offset = new ushort[_MAX_LENGTH + 1];
    var maxLength = 1;
    ushort sum = 0;
    for (var length = 1; length <= _MAX_LENGTH; ++length) {
      offset[length] = sum;
      if (count[length] == 0)
        continue;

      sum = (ushort)(sum + count[length]);
      maxLength = length;
    }

    // Symbols sorted by code length, then by value.
    var sorted = new ushort[codeLengths.Length];
    for (var symbol = 0; symbol < codeLengths.Length; ++symbol)
      if (codeLengths[symbol] != 0)
        sorted[offset[codeLengths[symbol]]++] = (ushort)symbol;

    var tableBits = rootBits;
    var tableSize = 1 << tableBits;
    var totalSize = tableSize;

    // A code with a single symbol reads no bits.
    if (offset[_MAX_LENGTH] == 1) {
      table.AsSpan(0, totalSize).Fill(new(0, sorted[0]));
      return totalSize;
    }

    // Fill a root table only as wide as the longest code needs, then replicate it.
    if (tableBits > maxLength) {
      tableBits = maxLength;
      tableSize = 1 << tableBits;
    }

    var key = 0;
    var next = 0;
    var step = 2;
    for (var bits = 1; bits <= tableBits; ++bits, step <<= 1)
      for (; count[bits] != 0; --count[bits]) {
        _Replicate(table, key, step, tableSize, new(bits, sorted[next++]));
        key = _NextKey(key, bits);
      }

    for (; totalSize != tableSize; tableSize <<= 1)
      table.AsSpan(0, tableSize).CopyTo(table.AsSpan(tableSize));

    // Second-level tables for the longer codes, each pointed to from its root slot.
    var mask = totalSize - 1;
    var low = -1;
    var current = 0;
    step = 2;
    for (var length = rootBits + 1; length <= maxLength; ++length, step <<= 1)
      for (; count[length] != 0; --count[length]) {
        if ((key & mask) != low) {
          current += tableSize;
          tableBits = _NextTableBits(count, length, rootBits);
          tableSize = 1 << tableBits;
          totalSize += tableSize;
          low = key & mask;
          table[low] = new(tableBits + rootBits, current - low);
        }

        _Replicate(table, current + (key >> rootBits), step, tableSize, new(length - rootBits, sorted[next++]));
        key = _NextKey(key, length);
      }

    return totalSize;
  }

  // reverse(reverse(key, length) + 1, length): the next code of this length, bit-reversed.
  private static int _NextKey(int key, int length) {
    var step = 1 << (length - 1);
    while ((key & step) != 0)
      step >>= 1;

    return (key & (step - 1)) + step;
  }

  private static void _Replicate(BrunsliPrefixEntry[] table, int at, int step, int end, BrunsliPrefixEntry entry) {
    do {
      end -= step;
      table[at + end] = entry;
    } while (end > 0);
  }

  private static int _NextTableBits(ushort[] count, int length, int rootBits) {
    var left = 1 << (length - rootBits);
    for (; length < _MAX_LENGTH; ++length) {
      if (left <= count[length])
        break;

      left -= count[length];
      left <<= 1;
    }

    return length - rootBits;
  }
}
