using System.Collections.Generic;

namespace FileFormat.Ecw;

/// <summary>The arithmetic coder both arithmetic encodings share, the inverse of what <see cref="EcwStreamDecoder"/> reads.</summary>
internal sealed class EcwArithmeticCoder(EcwEncoding encoding) {

  private const int _TOP_SHIFT = 23;
  private const uint _CARRY = 1u << 31;
  private const int _FLUSHED_BYTES = 4;

  private readonly List<byte> _bytes = [(byte)encoding];
  private readonly EcwModel _model = new();

  private uint _low;
  private uint _range = _CARRY;

  // A carry may still raise the byte held back, and turns the bytes of ones behind it into zeros.
  private byte _heldBack;
  private int _onesBehind;

  public void Add(int symbol) {
    while (this._range <= 1u << _TOP_SHIFT) {
      this._ShiftOut();
      this._range <<= 8;
    }

    var step = this._range >> EcwModel.TotalBits;
    var start = step * (uint)this._model.Start(symbol);
    var end = this._model.Start(symbol + 1);
    this._low += start;
    this._range = end < EcwModel.Total ? step * (uint)end - start : this._range - start;
    this._model.Update(symbol);
  }

  public byte[] Finish() {
    this.Add(EcwModel.EndSymbol);
    for (var i = 0; i < _FLUSHED_BYTES; ++i)
      this._ShiftOut();

    this._Release(false);
    return [.. this._bytes];
  }

  private void _ShiftOut() {
    var carry = (this._low & _CARRY) != 0;
    var top = (byte)(this._low >> _TOP_SHIFT);
    if (!carry && top == byte.MaxValue)
      ++this._onesBehind;
    else {
      this._Release(carry);
      this._heldBack = top;
    }

    this._low = (this._low << 8) & (_CARRY - 1);
  }

  private void _Release(bool carry) {
    this._bytes.Add((byte)(this._heldBack + (carry ? 1 : 0)));
    for (; this._onesBehind > 0; --this._onesBehind)
      this._bytes.Add(carry ? (byte)0 : byte.MaxValue);
  }
}
