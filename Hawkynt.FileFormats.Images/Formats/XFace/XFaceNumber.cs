using System;

namespace FileFormat.XFace;

/// <summary>The large whole number a face is packed into, lowest byte first.</summary>
internal sealed class XFaceNumber {

  // 94 to the power of 666 takes 546 bytes. A face needs less, as no pixel costs more than two bits.
  private readonly byte[] _bytes = new byte[XFaceFile.Side * XFaceFile.Side * 2 / 8];
  private int _length;

  internal bool IsZero => this._length == 0;

  /// <summary>Multiplies by up to 256 and adds up to 255.</summary>
  internal void MultiplyAdd(int factor, int addend) {
    var carry = addend;
    for (var i = 0; i < this._length; ++i) {
      carry += this._bytes[i] * factor;
      this._bytes[i] = (byte)carry;
      carry >>= 8;
    }

    if (carry != 0)
      this._bytes[this._length++] = (byte)carry;

    this._Trim();
  }

  /// <summary>Divides by up to 256 and returns the remainder.</summary>
  internal int Divide(int divisor) {
    var remainder = 0;
    for (var i = this._length - 1; i >= 0; --i) {
      remainder = remainder << 8 | this._bytes[i];
      this._bytes[i] = (byte)(remainder / divisor);
      remainder %= divisor;
    }

    this._Trim();
    return remainder;
  }

  private void _Trim() {
    while (this._length > 0 && this._bytes[this._length - 1] == 0)
      --this._length;
  }
}
