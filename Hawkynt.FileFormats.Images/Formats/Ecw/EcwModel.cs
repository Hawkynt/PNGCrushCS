using System;

namespace FileFormat.Ecw;

/// <summary>The adaptive frequencies both arithmetic encodings share: 257 symbols, the last of which ends the data.</summary>
internal sealed class EcwModel {

  public const int Total = 1 << TotalBits;
  public const int TotalBits = 12;
  public const int EndSymbol = 256;

  private const int _SYMBOLS = EndSymbol + 1;
  private const int _LONGEST_INTERVAL = 2000;
  private const int _LOOKUP_SHIFT = 4;

  private readonly int[] _cumulated = new int[_SYMBOLS + 1];
  private readonly ushort[] _counts = new ushort[_SYMBOLS];
  private readonly ushort[] _lookup = new ushort[Total >> _LOOKUP_SHIFT];
  private int _interval = 18;
  private int _increment;
  private int _countdown;
  private int _carry;

  public EcwModel() {
    this._counts.AsSpan().Fill(Total / _SYMBOLS);
    this._counts.AsSpan(0, Total % _SYMBOLS).Fill(Total / _SYMBOLS + 1);
    this._Adjust();
  }

  /// <summary>Where the symbol's share of <see cref="Total"/> starts.</summary>
  public int Start(int symbol) => this._cumulated[symbol];

  /// <summary>The symbol whose share holds the value.</summary>
  public int Find(int value) {
    int symbol = this._lookup[value >> _LOOKUP_SHIFT];
    while (this._cumulated[symbol + 1] <= value)
      ++symbol;

    return symbol;
  }

  public void Update(int symbol) {
    if (this._countdown <= 0)
      this._Adjust();

    --this._countdown;
    this._counts[symbol] = (ushort)(this._counts[symbol] + this._increment);
  }

  private void _Adjust() {
    if (this._carry != 0) {
      ++this._increment;
      this._countdown = this._carry;
      this._carry = 0;
      return;
    }

    this._interval = Math.Min(2 * this._interval, _LONGEST_INTERVAL);

    var start = Total;
    this._cumulated[_SYMBOLS] = Total;
    for (var symbol = _SYMBOLS - 1; symbol > 0; --symbol)
      this._cumulated[symbol] = start -= this._counts[symbol];

    for (int slot = 0, symbol = 0; slot < this._lookup.Length; ++slot) {
      while (this._cumulated[symbol + 1] <= slot << _LOOKUP_SHIFT)
        ++symbol;

      this._lookup[slot] = (ushort)symbol;
    }

    var missing = Total;
    foreach (ref var count in this._counts.AsSpan()) {
      count = (ushort)((count >> 1) | 1);
      missing -= count;
    }

    (this._increment, this._carry) = Math.DivRem(missing, this._interval);
    this._countdown = this._interval - this._carry;
  }
}
