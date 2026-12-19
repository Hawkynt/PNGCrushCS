using System.Collections.Generic;
using System.IO;

namespace FileFormat.Fuif.Codec;

/// <summary>The 24-bit binary range decoder of FUIF's MANIAC entropy coder (the one FLIF uses too).</summary>
/// <remarks>Converted from FUIF's maniac/rac.h (Jon Sneyers, Pieter Wuille; MIT).</remarks>
internal sealed class FuifRangeDecoder {

  private const uint _MIN_RANGE = 1u << 16;
  private const uint _BASE_RANGE = 1u << 24;

  private readonly byte[] _data;
  private uint _range = _BASE_RANGE;
  private uint _low;

  public FuifRangeDecoder(byte[] data, int position) {
    this._data = data;
    this.Position = position;
    for (var r = _BASE_RANGE; r > 1; r >>= 8)
      this._low = (this._low << 8) | this._Next();
  }

  /// <summary>The next byte to read; the following channel group starts here once this one is done.</summary>
  public int Position { get; private set; }

  private uint _Next() {
    if (this.Position >= this._data.Length)
      throw new InvalidDataException("FUIF data ends before the picture does.");

    return this._data[this.Position++];
  }

  private void _Input() {
    for (var i = 0; i < 2 && this._range <= _MIN_RANGE; ++i) {
      this._low = (this._low << 8) | this._Next();
      this._range <<= 8;
    }
  }

  private bool _Get(uint chance) {
    if (this._low >= this._range - chance) {
      this._low -= this._range - chance;
      this._range = chance;
      this._Input();
      return true;
    }

    this._range -= chance;
    this._Input();
    return false;
  }

  public bool ReadChance(int chance12) => this._Get((uint)(((ulong)this._range * (uint)chance12 + 0x800) >> 12));

  public bool ReadBit() => this._Get(this._range >> 1);
}

/// <summary>The matching range encoder, with FUIF's carry handling and four-byte flush.</summary>
/// <remarks>Converted from FUIF's maniac/rac_enc.h (Jon Sneyers, Pieter Wuille; MIT).</remarks>
internal sealed class FuifRangeEncoder(List<byte> output) {

  private const uint _MIN_RANGE_BITS = 16;
  private const uint _MIN_RANGE = 1u << 16;
  private const uint _BASE_RANGE = 1u << 24;

  private uint _range = _BASE_RANGE;
  private uint _low;
  private int _delayedByte = -1;
  private int _delayedCount;

  private void _Output() {
    while (this._range <= _MIN_RANGE) {
      var b = (int)(this._low >> (int)_MIN_RANGE_BITS);
      if (this._delayedByte < 0)
        this._delayedByte = b;
      else if (((this._low + this._range) >> 8) < _MIN_RANGE) {
        output.Add((byte)this._delayedByte);
        for (; this._delayedCount > 0; --this._delayedCount)
          output.Add(0xFF);

        this._delayedByte = b;
      } else if ((this._low >> 8) >= _MIN_RANGE) {
        output.Add((byte)(this._delayedByte + 1));
        for (; this._delayedCount > 0; --this._delayedCount)
          output.Add(0);

        this._delayedByte = b & 0xFF;
      } else
        ++this._delayedCount;

      this._low = (this._low & (_MIN_RANGE - 1)) << 8;
      this._range <<= 8;
    }
  }

  private void _Put(uint chance, bool bit) {
    if (bit) {
      this._low += this._range - chance;
      this._range = chance;
    } else
      this._range -= chance;

    this._Output();
  }

  public void WriteChance(int chance12, bool bit) => this._Put((uint)(((ulong)this._range * (uint)chance12 + 0x800) >> 12), bit);

  public void WriteBit(bool bit) => this._Put(this._range >> 1, bit);

  public void Flush() {
    this._low += _MIN_RANGE - 1;
    for (var i = 0; i < 4; ++i) {
      this._range = _MIN_RANGE - 1;
      this._Output();
    }
  }
}
