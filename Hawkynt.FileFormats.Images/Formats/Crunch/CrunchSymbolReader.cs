using System;
using System.IO;

namespace FileFormat.Crunch;

/// <summary>A canonical Huffman code as crunch transmits it: one code length per symbol, at most 16 bits.</summary>
internal sealed class CrunchHuffmanModel {

  internal const int MaxCodeLength = 16;

  private readonly int[] _firstCode = new int[MaxCodeLength + 1];
  private readonly int[] _count = new int[MaxCodeLength + 1];
  private readonly int[] _firstIndex = new int[MaxCodeLength + 1];
  private readonly ushort[] _sorted;
  private readonly int _minLength;
  private readonly int _maxLength;

  /// <summary>Number of symbol slots, used or not.</summary>
  public int SymbolCount { get; }

  /// <summary>An empty model, sent as a zero symbol count; decoding from it is an error.</summary>
  public static readonly CrunchHuffmanModel Empty = new([]);

  public CrunchHuffmanModel(ReadOnlySpan<byte> codeLengths) {
    this.SymbolCount = codeLengths.Length;
    var used = 0;
    foreach (var length in codeLengths) {
      if (length > MaxCodeLength)
        throw new InvalidDataException($"Crunch Huffman code length {length} exceeds {MaxCodeLength}.");
      if (length == 0)
        continue;
      ++this._count[length];
      ++used;
    }

    this._sorted = new ushort[used];
    this._minLength = int.MaxValue;
    var code = 0;
    var index = 0;
    for (var length = 1; length <= MaxCodeLength; ++length) {
      this._firstCode[length] = code;
      this._firstIndex[length] = index;
      if (this._count[length] != 0) {
        this._minLength = Math.Min(this._minLength, length);
        this._maxLength = length;
      }

      code = (code + this._count[length]) << 1;
      index += this._count[length];
    }

    // Symbols of the same length are ordered by symbol value: the canonical assignment.
    var next = (int[])this._firstIndex.Clone();
    for (var symbol = 0; symbol < codeLengths.Length; ++symbol)
      if (codeLengths[symbol] != 0)
        this._sorted[next[codeLengths[symbol]]++] = (ushort)symbol;
  }

  /// <summary>Decodes one symbol from the next 16 bits of the stream; returns the symbol and its code length.</summary>
  public (int Symbol, int Length) Decode(int next16) {
    for (var length = this._minLength; length <= this._maxLength; ++length) {
      var offset = (next16 >> (MaxCodeLength - length)) - this._firstCode[length];
      if (offset >= 0 && offset < this._count[length])
        return (this._sorted[this._firstIndex[length] + offset], length);
    }

    throw new InvalidDataException("Crunch stream holds a Huffman code that is not in its table.");
  }
}

/// <summary>Reads crunch's MSB-first bit stream: plain bit fields, Huffman symbols and transmitted Huffman tables.</summary>
/// <remarks>
/// Reading past the end yields zero bits, as crunch's own decoder does; <see cref="OverrunBits"/>
/// says how far, so a caller can tell a stream that ran out from one that ended cleanly.
/// </remarks>
internal sealed class CrunchSymbolReader {

  /// <summary>Code-length codes 17 to 20: runs of zeros and repeats of the previous length.</summary>
  private const int _SMALL_ZERO_RUN = 17;
  private const int _LARGE_ZERO_RUN = 18;
  private const int _SMALL_REPEAT = 19;
  private const int _LARGE_REPEAT = 20;
  private const int _CODE_LENGTH_CODES = 21;

  /// <summary>The order in which the code lengths of the code-length code are sent (<c>g_most_probable_codelength_codes</c>).</summary>
  private static readonly byte[] _CodeLengthOrder = [17, 18, 19, 20, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15, 16];

  /// <summary>Symbol counts are sent in 14 bits, enough for crunch's limit of 8192 symbols.</summary>
  private const int _SYMBOL_COUNT_BITS = 14;

  private readonly byte[] _data;
  private readonly int _start;
  private readonly int _end;
  private long _bit;

  public CrunchSymbolReader(byte[] data, int offset, int length) {
    if (offset < 0 || length <= 0 || offset > data.Length - length)
      throw new InvalidDataException("Crunch stream section lies outside the file.");
    this._data = data;
    this._start = offset;
    this._end = offset + length;
  }

  /// <summary>Bits consumed beyond the end of the section; zero for a well-formed stream.</summary>
  public long OverrunBits => Math.Max(0, this._bit - (long)(this._end - this._start) * 8);

  /// <summary>Whole bytes of the section left unread.</summary>
  public long UnreadBytes => Math.Max(0, (this._end - this._start) - (this._bit + 7) / 8);

  private int _Peek16() {
    var value = 0;
    var position = this._start + (this._bit >> 3);
    for (var i = 0; i < 3; ++i, ++position)
      value = value << 8 | (position < this._end ? this._data[position] : 0);
    return (value >> (8 - (int)(this._bit & 7))) & 0xFFFF;
  }

  /// <summary>Reads up to 16 bits, most significant first.</summary>
  private int _Read(int count) {
    if (count == 0)
      return 0;
    var value = this._Peek16() >> (16 - count);
    this._bit += count;
    return value;
  }

  public uint ReadBits(int count) => count > 16
    ? (uint)this._Read(count - 16) << 16 | (uint)this._Read(16)
    : (uint)this._Read(count);

  public int Decode(CrunchHuffmanModel model) {
    var (symbol, length) = model.Decode(this._Peek16());
    this._bit += length;
    return symbol;
  }

  /// <summary>Reads a Huffman table: a symbol count, a small code for the code lengths, then the code lengths run-length coded.</summary>
  public CrunchHuffmanModel ReadModel() {
    var total = (int)this.ReadBits(_SYMBOL_COUNT_BITS);
    if (total == 0)
      return CrunchHuffmanModel.Empty;

    var sent = (int)this.ReadBits(5);
    if (sent is < 1 or > _CODE_LENGTH_CODES)
      throw new InvalidDataException($"Crunch Huffman table sends {sent} code-length codes.");

    Span<byte> lengthsOfLengths = stackalloc byte[_CODE_LENGTH_CODES];
    for (var i = 0; i < sent; ++i)
      lengthsOfLengths[_CodeLengthOrder[i]] = (byte)this.ReadBits(3);
    var lengthModel = new CrunchHuffmanModel(lengthsOfLengths);

    var lengths = new byte[total];
    var at = 0;
    while (at < total) {
      var remaining = total - at;
      var code = this.Decode(lengthModel);
      switch (code) {
        case <= 16:
          lengths[at++] = (byte)code;
          break;
        case _SMALL_ZERO_RUN or _LARGE_ZERO_RUN: {
          var run = code == _SMALL_ZERO_RUN ? (int)this.ReadBits(3) + 3 : (int)this.ReadBits(7) + 11;
          if (run > remaining)
            throw new InvalidDataException("Crunch Huffman table zero run overshoots the symbol count.");
          at += run;
          break;
        }
        default: {
          var run = code == _SMALL_REPEAT ? (int)this.ReadBits(2) + 3 : (int)this.ReadBits(6) + 7;
          if (at == 0 || run > remaining || lengths[at - 1] == 0)
            throw new InvalidDataException("Crunch Huffman table repeats a length it does not have.");
          lengths.AsSpan(at, run).Fill(lengths[at - 1]);
          at += run;
          break;
        }
      }
    }

    return new CrunchHuffmanModel(lengths);
  }
}
