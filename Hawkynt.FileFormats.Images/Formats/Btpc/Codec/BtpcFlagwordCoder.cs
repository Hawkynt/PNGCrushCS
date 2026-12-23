using System.Collections.Generic;

namespace FileFormat.Btpc.Codec;

/// <summary>
/// BTPC's "flagword" coder: when one symbol makes up at least half of a band, each run of four
/// symbols is first described by a 4-bit word of which positions hold that symbol (16 standing for
/// two all-frequent words in a row), and only the other symbols are Huffman coded.
/// </summary>
/// <remarks>Converted from BTPC 5's <c>rlcomp</c> (compact.cpp, J. A. Robinson, IJG-style licence).</remarks>
internal sealed class BtpcFlagwordCoder {

  private const int _WORD_LENGTH = 4;
  private const int _ALL_FREQUENT = (1 << _WORD_LENGTH) - 1;

  private readonly BtpcHuffman _symbols = new();
  private readonly BtpcHuffman _flagwords = new();
  private readonly long[] _freq = new long[256];
  private readonly List<byte> _input = [];
  private readonly List<byte> _words = [];
  private bool _usingFlagwords;
  private int _symbolCount;
  private int _doubleCode;
  private int _frequentSymbol;
  private int _decodeWord;
  private int _wordReplay;

  // ---- Decoding ----

  public void ReadTree(BtpcBitReader input) {
    if (input.GetBit() != 0) {
      this._usingFlagwords = true;
      this._frequentSymbol = input.GetBits(8);
      this._symbolCount = 0;
      this._doubleCode = 0;
    } else
      this._usingFlagwords = false;

    this._symbols.ReadTree(input);
    if (this._usingFlagwords)
      this._flagwords.ReadTree(input);
  }

  public int Get(BtpcBitReader input) {
    if (!this._usingFlagwords)
      return this._symbols.Get(input);

    if (this._symbolCount == 0) {
      if (this._doubleCode != 0) {
        --this._doubleCode;
        this._decodeWord = _ALL_FREQUENT;
      } else {
        this._decodeWord = this._flagwords.Get(input);
        if (this._decodeWord == 1 << _WORD_LENGTH) {
          this._decodeWord = _ALL_FREQUENT;
          this._doubleCode = 1;
        }
      }
    } else
      this._decodeWord = (this._decodeWord << 1) & 0xFF;

    if (++this._symbolCount == _WORD_LENGTH)
      this._symbolCount = 0;

    return (this._decodeWord & (1 << (_WORD_LENGTH - 1))) != 0 ? this._frequentSymbol : this._symbols.Get(input);
  }

  // ---- Encoding ----

  public void Reset() {
    System.Array.Clear(this._freq);
    this._input.Clear();
    this._words.Clear();
    this._symbolCount = 0;
    this._doubleCode = 0;
    this._wordReplay = 0;
    this._usingFlagwords = false;
    this._symbols.Reset();
    this._flagwords.Reset();
  }

  /// <summary>Counts a symbol on the first pass; the second pass must <see cref="Put"/> the same symbols in order.</summary>
  public void Increment(int symbol) {
    ++this._freq[symbol];
    this._input.Add((byte)symbol);
  }

  public void BuildTree() {
    long maxFreq = -1;
    for (var i = 0; i < 256; ++i)
      if (this._freq[i] > maxFreq) {
        maxFreq = this._freq[i];
        this._frequentSymbol = i;
      }

    var count = this._input.Count;
    if (maxFreq < 16 || maxFreq * 2 < count || maxFreq == count) {
      this._usingFlagwords = false;
      foreach (var symbol in this._input)
        this._symbols.Increment(symbol);

      this._symbols.BuildTree();
      return;
    }

    this._usingFlagwords = true;
    var words = (count + _WORD_LENGTH - 1) / _WORD_LENGTH;
    while (this._input.Count < words * _WORD_LENGTH)
      this._input.Add((byte)this._frequentSymbol);

    var read = 0;
    for (var i = 0; i < words; ++i) {
      var word = 0;
      for (var j = 0; j < _WORD_LENGTH; ++j) {
        word <<= 1;
        var symbol = this._input[read++];
        if (symbol == this._frequentSymbol)
          word |= 1;
        else
          this._symbols.Increment(symbol);
      }

      if (word == _ALL_FREQUENT && this._words.Count > 0 && this._words[^1] == _ALL_FREQUENT) {
        this._words[^1] = (byte)(word + 1);
        this._flagwords.Decrement(word);
        this._flagwords.Increment(word + 1);
      } else {
        this._words.Add((byte)word);
        this._flagwords.Increment(word);
      }
    }

    this._symbols.BuildTree();
    this._flagwords.BuildTree();
  }

  public void WriteTree(BtpcBitWriter output) {
    if (this._usingFlagwords) {
      output.PutBit(1);
      output.PutBits(this._frequentSymbol, 8);
    } else
      output.PutBit(0);

    this._symbols.WriteTree(output);
    if (this._usingFlagwords)
      this._flagwords.WriteTree(output);
  }

  public void Put(BtpcBitWriter output, int symbol) {
    if (!this._usingFlagwords) {
      this._symbols.Put(output, symbol);
      return;
    }

    if (this._symbolCount % _WORD_LENGTH == 0) {
      if (this._doubleCode != 0)
        --this._doubleCode;
      else {
        var word = this._words[this._wordReplay++];
        if (word == 1 << _WORD_LENGTH)
          this._doubleCode = 1;

        this._flagwords.Put(output, word);
      }
    }

    if (symbol != this._frequentSymbol)
      this._symbols.Put(output, symbol);

    ++this._symbolCount;
  }
}
