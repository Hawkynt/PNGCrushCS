using System;
using System.IO;

namespace FileFormat.Btpc.Codec;

/// <summary>
/// BTPC's static Huffman coder of byte symbols: a transmitted table of code lengths (canonical
/// codes, at most 12 bits) or, where that would cost more, fixed-width literals.
/// </summary>
/// <remarks>Converted from BTPC 5's <c>compactor</c> (compact.cpp, J. A. Robinson, IJG-style licence).</remarks>
internal sealed class BtpcHuffman {

  private const int _TABLE_BITS = 12;

  private readonly long[] _freq = new long[256];
  private readonly long[] _savedFreq = new long[256];
  private readonly int[] _countOfLength = new int[257];
  private readonly byte[] _ordered = new byte[256];
  private readonly ushort[] _encode = new ushort[256];
  private readonly byte[] _encodeLength = new byte[256];
  private readonly byte[] _decode = new byte[1 << _TABLE_BITS];
  private readonly byte[] _decodeLength = new byte[1 << _TABLE_BITS];
  private int _longest;
  private int _literalBits;
  private int _maxSymbol;
  private long _total;
  private bool _usingHuffman;

  public void Reset() => Array.Clear(this._freq);

  public void Increment(int symbol) => ++this._freq[symbol];

  public void Decrement(int symbol) => --this._freq[symbol];

  // ---- Decoding ----

  public void ReadTree(BtpcBitReader input) {
    this._usingHuffman = input.GetBit() != 0;
    if (this._usingHuffman)
      this._longest = input.GetBits(4);

    this._literalBits = input.GetBits(4);
    if (this._literalBits > 8)
      throw new InvalidDataException("BTPC symbols are at most eight bits wide.");

    if (!this._usingHuffman)
      return;

    if (this._longest > _TABLE_BITS)
      throw new InvalidDataException("BTPC Huffman table is malformed.");

    Array.Clear(this._countOfLength);
    if (this._longest == 0)
      this._countOfLength[0] = 1;

    for (var i = 1; i <= this._longest; ++i)
      this._countOfLength[i] = input.GetBits(8);

    var k = 0;
    for (var i = 0; i <= this._longest; ++i)
      for (var j = 0; j < this._countOfLength[i]; ++j) {
        if (k >= 256)
          throw new InvalidDataException("BTPC Huffman table names more than 256 symbols.");

        this._ordered[k++] = (byte)input.GetBits(this._literalBits);
      }

    if (this._longest == 0) {
      Array.Clear(this._decodeLength);
      Array.Fill(this._decode, this._ordered[0]);
      return;
    }

    Array.Clear(this._decode);
    Array.Clear(this._decodeLength);
    var codeword = 0;
    k = 0;
    for (var length = 1; length <= this._longest; ++length) {
      for (var i = 0; i < this._countOfLength[length]; ++i) {
        var span = 1 << (this._longest - length);
        var entry = codeword << (this._longest - length);
        if (entry + span > 1 << this._longest)
          throw new InvalidDataException("BTPC Huffman code lengths oversubscribe the code space.");

        Array.Fill(this._decode, this._ordered[k], entry, span);
        Array.Fill(this._decodeLength, (byte)length, entry, span);
        ++codeword;
        ++k;
      }

      codeword <<= 1;
    }
  }

  public int Get(BtpcBitReader input) {
    if (!this._usingHuffman)
      return input.GetBits(this._literalBits);

    var index = input.Look(this._longest);
    input.Skip(this._decodeLength[index]);
    return this._decode[index];
  }

  // ---- Encoding ----

  /// <summary>Builds code lengths from the counted frequencies, JPEG style, limited to 12 bits.</summary>
  public void BuildTree() {
    this._total = 0;
    this._maxSymbol = 0;
    for (var i = 0; i < 256; ++i) {
      this._savedFreq[i] = this._freq[i];
      this._total += this._freq[i];
      if (this._freq[i] > 0)
        this._maxSymbol = i;
    }

    if (this._total < 1)
      this._total = 1;

    var length = new int[256];
    var next = new int[256];
    Array.Fill(next, -1);
    int h1, h2;
    while (true) {
      h1 = -1;
      h2 = -1;
      for (var i = 0; i < 256; ++i) {
        if (this._freq[i] == 0)
          continue;

        if (h1 == -1 || this._freq[i] < this._freq[h1]) {
          if (h2 == -1 || this._freq[h1] < this._freq[h2])
            h2 = h1;

          h1 = i;
        } else if (h2 == -1 || this._freq[i] < this._freq[h2])
          h2 = i;
      }

      if (h2 == -1)
        break;

      this._freq[h1] += this._freq[h2];
      this._freq[h2] = 0;
      ++length[h1];
      while (next[h1] >= 0) {
        h1 = next[h1];
        ++length[h1];
      }

      next[h1] = h2;
      while (next[h1] >= 0) {
        h1 = next[h1];
        ++length[h1];
      }
    }

    Array.Clear(this._countOfLength);
    if (h1 == -1 || length[h1] == 0) {
      this._longest = 0;
      this._countOfLength[0] = 1;
      this._ordered[0] = (byte)Math.Max(h1, 0);
      return;
    }

    for (var i = 0; i < 256; ++i)
      if (length[i] != 0)
        ++this._countOfLength[length[i]];

    var top = 256;
    for (var i = top; i > _TABLE_BITS; --i)
      while (this._countOfLength[i] != 0) {
        var j = i - 2;
        while (this._countOfLength[j] == 0)
          --j;

        this._countOfLength[i] -= 2;
        ++this._countOfLength[i - 1];
        this._countOfLength[j + 1] += 2;
        --this._countOfLength[j];
      }

    var longest = _TABLE_BITS;
    while (this._countOfLength[longest] == 0)
      --longest;

    this._longest = longest;
    var k = 0;
    for (var i = 1; i <= 256; ++i)
      for (var j = 0; j < 256; ++j)
        if (length[j] == i)
          this._ordered[k++] = (byte)j;
  }

  private int _LiteralBitsFor(int max) => max switch {
    > 127 => 8,
    > 63 => 7,
    > 31 => 6,
    > 15 => 5,
    > 7 => 4,
    > 3 => 3,
    > 1 => 2,
    > 0 => 1,
    _ => 0,
  };

  /// <summary>Chooses Huffman or literals by cost, writes the table and prepares the codes.</summary>
  public void WriteTree(BtpcBitWriter output) {
    var literalBits = this._LiteralBitsFor(this._maxSymbol);
    long codeLength = 0;
    long tableLength = 4 + 8L * this._longest;
    var k = 0;
    for (var i = 0; i <= this._longest; ++i)
      for (var j = 0; j < this._countOfLength[i]; ++j) {
        codeLength += i * this._savedFreq[this._ordered[k]];
        if (literalBits != 0) {
          ++k;
          tableLength += literalBits;
        }
      }

    this._usingHuffman = literalBits * this._total >= codeLength + tableLength;
    this._literalBits = literalBits;
    output.PutBit(this._usingHuffman ? 1 : 0);
    if (this._usingHuffman)
      output.PutBits(this._longest, 4);

    output.PutBits(literalBits, 4);
    if (!this._usingHuffman)
      return;

    for (var i = 1; i <= this._longest; ++i)
      output.PutBits(this._countOfLength[i], 8);

    k = 0;
    for (var i = 0; i <= this._longest; ++i)
      for (var j = 0; j < this._countOfLength[i]; ++j)
        if (literalBits != 0)
          output.PutBits(this._ordered[k++], literalBits);

    Array.Clear(this._encodeLength);
    var codeword = 0;
    k = 0;
    for (var length = 1; length <= this._longest; ++length) {
      for (var i = 0; i < this._countOfLength[length]; ++i) {
        this._encode[this._ordered[k]] = (ushort)codeword++;
        this._encodeLength[this._ordered[k]] = (byte)length;
        ++k;
      }

      codeword <<= 1;
    }
  }

  public void Put(BtpcBitWriter output, int symbol) {
    if (!this._usingHuffman) {
      output.PutBits(symbol, this._literalBits);
      return;
    }

    if (this._encodeLength[symbol] != 0)
      output.PutBits(this._encode[symbol], this._encodeLength[symbol]);
  }
}
