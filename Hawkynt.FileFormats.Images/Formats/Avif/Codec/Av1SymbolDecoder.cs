using System;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FileFormat.Avif.Codec;

/// <summary>
/// AV1 multi-symbol arithmetic decoder (specification section 8.2). A CDF is an array of cumulative
/// probabilities scaled to 32768 with the terminating 32768 included; the entry one past the last
/// symbol is the saturating adaptation counter the update process in 8.2.6 keeps.
/// </summary>
/// <remarks>
/// The specification shifts single bits into a 15-bit value. Here the value sits in the top 16 bits of
/// a 64-bit window whose lower bits already hold the following stream bits, inverted as 8.2.6 wants
/// them, so that data is fetched once in several symbols and by the byte. Past the end of the data
/// the stream reads as zeroes, which is normative: the last symbols of a tile may lie there.
/// </remarks>
internal sealed class Av1SymbolDecoder {

  private const int _CDF_PROB_TOP = 1 << 15;
  private const int _EC_PROB_SHIFT = 6;
  private const uint _EC_MIN_PROB = 4;
  private const int _VALUE_SHIFT = 48;

  private readonly byte[] _data;
  private readonly int _end;
  private readonly bool _disableCdfUpdate;
  private int _position;

  private ulong _window;
  private uint _range = _CDF_PROB_TOP;

  /// <summary>How many stream bits the window holds below the 16 bits of the current value.</summary>
  private int _bitsAhead = -15;

  public Av1SymbolDecoder(byte[] data, int offset, int length, bool disableCdfUpdate) {
    ArgumentNullException.ThrowIfNull(data);
    if (offset < 0 || length < 0 || offset > data.Length - length)
      throw new ArgumentOutOfRangeException(nameof(offset));

    this._data = data;
    this._position = offset;
    this._end = offset + length;
    this._disableCdfUpdate = disableCdfUpdate;
    this._Refill();
  }

  /// <summary>AV1 8.2.6 read_symbol() over a CDF slice, with the adaptive update applied.</summary>
  public int ReadSymbol(ushort[] cdf, int offset, int symbolCount) {
    var row = cdf.AsSpan(offset, symbolCount + 1);
    var symbol = this._Decode(row, symbolCount);
    if (!this._disableCdfUpdate)
      _UpdateCdf(row, symbolCount, symbol);
    return symbol;
  }

  /// <summary>AV1 8.2.6 read_symbol() for a CDF of two symbols.</summary>
  public bool ReadFlag(ushort[] cdf, int offset) {
    var row = cdf.AsSpan(offset, 3);
    int probability = row[0];
    var symbol = this._DecodeFlag((uint)(_CDF_PROB_TOP - probability));
    if (this._disableCdfUpdate)
      return symbol;

    int count = row[2];
    var rate = 4 + (count >> 4);
    row[0] = (ushort)(symbol ? probability - (probability >> rate) : probability + ((_CDF_PROB_TOP - probability) >> rate));
    if (count < 32)
      row[2] = (ushort)(count + 1);
    return symbol;
  }

  /// <summary>
  /// AV1 8.2.6 read_symbol() over a CDF the caller synthesised for this one read. The partition
  /// edge cases build such a CDF by folding several symbols together, and folded CDFs are never
  /// adapted because there is nothing persistent to adapt.
  /// </summary>
  public int ReadSymbolNoUpdate(ReadOnlySpan<ushort> cdf, int symbolCount) => this._Decode(cdf, symbolCount);

  /// <summary>AV1 8.2.3 read_bool(): one equiprobable arithmetic-coded bit.</summary>
  public int ReadLiteralBit() => this._DecodeFlag(1u << 14) ? 1 : 0;

  /// <summary>AV1 8.2.5 read_literal(n), most significant bit first.</summary>
  public uint ReadLiteral(int n) {
    var result = 0u;
    for (var i = 0; i < n; ++i)
      result = (result << 1) | (uint)this.ReadLiteralBit();
    return result;
  }

  /// <summary>AV1 4.10.10 NS(n): a value in [0, n) coded with as few bits as possible.</summary>
  public uint ReadNs(uint n) {
    if (n <= 1)
      return 0;

    var w = 32 - BitOperations.LeadingZeroCount(n);
    var m = (1u << w) - n;
    var v = this.ReadLiteral(w - 1);
    return v < m ? v : (v << 1) - m + this.ReadLiteral(1);
  }

  /// <summary>AV1 5.11.58 decode_signed_subexp_with_ref_bool(), used by the loop-restoration parameters.</summary>
  public int ReadSignedSubexpWithRef(int low, int high, int k, int reference) =>
    this._ReadUnsignedSubexpWithRef(high - low, k, reference - low) + low;

  /// <summary>AV1 5.11.39 read_golomb(): the exp-Golomb suffix on large coefficient levels.</summary>
  public int ReadGolomb() {
    var length = 0;
    var bit = 0;
    while (bit == 0) {
      bit = this.ReadLiteralBit();
      ++length;

      // A run this long cannot belong to a valid coefficient, whose level has at most 20 bits.
      if (length > 20)
        throw new InvalidDataException("AV1: coefficient Golomb prefix exceeds 20 bits.");
    }

    var x = 1;
    for (var i = 0; i < length - 1; ++i)
      x = (x << 1) + this.ReadLiteralBit();
    return x - 1;
  }

  /// <summary>AV1 5.9.29 inverse_recenter().</summary>
  internal static int InverseRecenter(int r, int v) {
    if (v > 2 * r)
      return v;
    return (v & 1) != 0 ? r - ((v + 1) >> 1) : r + (v >> 1);
  }

  private int _ReadUnsignedSubexpWithRef(int mx, int k, int r) {
    var v = this._ReadSubexp(mx, k);
    return r << 1 <= mx ? InverseRecenter(r, v) : mx - 1 - InverseRecenter(mx - 1 - r, v);
  }

  private int _ReadSubexp(int numSyms, int k) {
    var i = 0;
    var mk = 0;
    while (true) {
      var b2 = i != 0 ? k + i - 1 : k;
      var a = 1 << b2;
      if (numSyms <= mk + 3 * a)
        return (int)this.ReadNs((uint)(numSyms - mk)) + mk;

      if (this.ReadLiteralBit() == 0)
        return (int)this.ReadLiteral(b2) + mk;

      ++i;
      mk += a;
    }
  }

  private int _Decode(ReadOnlySpan<ushort> cdf, int symbolCount) {
    // AV1 8.2.6: walk the CDF until the arithmetic value falls inside an interval.
    var value = (uint)(this._window >> _VALUE_SHIFT);
    var scale = this._range >> 8;
    var minimum = _EC_MIN_PROB * (uint)(symbolCount - 1);
    var current = this._range;
    uint previous;
    var symbol = -1;
    do {
      if (++symbol >= symbolCount)
        throw new InvalidDataException("AV1: arithmetic decoder left the supplied CDF.");

      previous = current;
      current = ((scale * ((uint)(_CDF_PROB_TOP - cdf[symbol]) >> _EC_PROB_SHIFT)) >> (7 - _EC_PROB_SHIFT)) + minimum;
      minimum -= _EC_MIN_PROB;
    } while (value < current);

    this._window -= (ulong)current << _VALUE_SHIFT;
    this._Renormalize(previous - current);
    return symbol;
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private bool _DecodeFlag(uint inverseProbability) {
    var split = (((this._range >> 8) * (inverseProbability >> _EC_PROB_SHIFT)) >> (7 - _EC_PROB_SHIFT)) + _EC_MIN_PROB;
    if ((uint)(this._window >> _VALUE_SHIFT) < split) {
      this._Renormalize(split);
      return true;
    }

    this._window -= (ulong)split << _VALUE_SHIFT;
    this._Renormalize(this._range - split);
    return false;
  }

  /// <summary>AV1 8.2.6 adaptive update: probabilities move towards the decoded symbol, faster while
  /// the counter behind the last probability is still low.</summary>
  private static void _UpdateCdf(Span<ushort> cdf, int symbolCount, int symbol) {
    int count = cdf[symbolCount];
    var rate = 3 + (count > 15 ? 1 : 0) + (count > 31 ? 1 : 0) + (symbolCount > 3 ? 2 : 1);

    var probabilities = cdf[..(symbolCount - 1)];
    for (var i = 0; i < probabilities.Length; ++i) {
      int value = probabilities[i];
      probabilities[i] = (ushort)(i < symbol ? value - (value >> rate) : value + ((_CDF_PROB_TOP - value) >> rate));
    }

    if (count < 32)
      cdf[symbolCount] = (ushort)(count + 1);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private void _Renormalize(uint range) {
    var bits = BitOperations.LeadingZeroCount(range) - 16;
    this._range = range << bits;
    this._window <<= bits;
    this._bitsAhead -= bits;
    if (this._bitsAhead < 0)
      this._Refill();
  }

  private void _Refill() {
    while (this._bitsAhead <= _VALUE_SHIFT - 8) {
      var next = this._position < this._end ? this._data[this._position++] ^ 0xFF : 0xFF;
      this._window |= (ulong)(uint)next << (_VALUE_SHIFT - 8 - this._bitsAhead);
      this._bitsAhead += 8;
    }
  }
}
