using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Vssv;

/// <summary>
/// An adaptive frequency model of the macroblock range coder: an ordered list of symbols with
/// frequencies, where a symbol that outgrows the one before it moves up one place (SPEC.md §3.1).
/// </summary>
internal sealed class VssvFrequencyModel {

  internal readonly int[] Symbols;
  internal readonly int[] Frequencies;
  internal int Total;
  private readonly int _increment;
  private readonly int _limit;

  internal VssvFrequencyModel(int count, int increment, int limit, int firstFrequency = 1) {
    this.Symbols = new int[count];
    this.Frequencies = new int[count];
    for (var i = 0; i < count; ++i) {
      this.Symbols[i] = i;
      this.Frequencies[i] = 1;
    }
    this.Frequencies[0] = firstFrequency;
    this.Total = count - 1 + firstFrequency;
    this._increment = increment;
    this._limit = limit;
  }

  /// <summary>Takes a symbol out of the alphabet for good, as end-of-block suppression does.</summary>
  internal void Remove(int symbol) {
    var i = Array.IndexOf(this.Symbols, symbol);
    this.Total -= this.Frequencies[i];
    this.Frequencies[i] = 0;
  }

  /// <summary>Counts the entry at list position <paramref name="index"/>.</summary>
  internal void Update(int index) {
    var total = this.Total + this._increment;
    if (total > this._limit) {
      total = this._increment;
      for (var k = 0; k < this.Frequencies.Length; ++k) {
        this.Frequencies[k] -= this.Frequencies[k] >> 1;
        total += this.Frequencies[k];
      }
    }

    this.Total = total;
    var frequency = this.Frequencies[index] + this._increment;
    if (index > 0 && this.Frequencies[index - 1] < frequency) {
      this.Frequencies[index] = this.Frequencies[index - 1];
      this.Frequencies[index - 1] = frequency;
      (this.Symbols[index], this.Symbols[index - 1]) = (this.Symbols[index - 1], this.Symbols[index]);
    } else
      this.Frequencies[index] = frequency;
  }
}

/// <summary>The carry-less 32-bit range decoder of the macroblock layer (SPEC.md §3.1).</summary>
internal ref struct VssvRangeDecoder {

  /// <summary>How far past the end of its section the coder may read before it is called truncated.</summary>
  private const int _OVERRUN_ALLOWANCE = 8;

  private readonly ReadOnlySpan<byte> _data;
  private int _position;
  private uint _code;
  private uint _low;
  private uint _range;

  internal VssvRangeDecoder(ReadOnlySpan<byte> data) {
    this._data = data;
    for (var i = 0; i < 4; ++i)
      this._code = this._code << 8 | (uint)this._Next();
    this._range = uint.MaxValue;
  }

  internal int Decode(VssvFrequencyModel model) {
    var step = this._range / (uint)model.Total;
    var target = (this._code - this._low) / step;
    var frequencies = model.Frequencies;
    var cumulative = 0u;
    var i = 0;
    while (cumulative + (uint)frequencies[i] <= target) {
      cumulative += (uint)frequencies[i];
      if (++i == frequencies.Length)
        throw new InvalidDataException("A VSSV macroblock code points past the end of its model.");
    }

    this._low += cumulative * step;
    this._range = (uint)frequencies[i] * step;
    this._Normalise();
    var symbol = model.Symbols[i];
    model.Update(i);
    return symbol;
  }

  internal int DecodeBits(int count) {
    this._range >>= count;
    var value = (this._code - this._low) / this._range;
    this._low += value * this._range;
    this._Normalise();
    return (int)value;
  }

  private void _Normalise() {
    while (true) {
      if ((this._low ^ (this._low + this._range)) >= 0x1000000) {
        if (this._range > 0xFFFF)
          return;
        this._range = (0u - this._low) & 0xFFFFFF;
      }
      this._code = this._code << 8 | (uint)this._Next();
      this._range <<= 8;
      this._low <<= 8;
    }
  }

  private int _Next() {
    var position = this._position++;
    if (position < this._data.Length)
      return this._data[position];
    if (position >= this._data.Length + _OVERRUN_ALLOWANCE)
      throw new InvalidDataException("A VSSV macroblock section ends before its range-coded data does.");
    return 0;
  }
}

/// <summary>The encoder mirroring <see cref="VssvRangeDecoder"/>.</summary>
internal sealed class VssvRangeEncoder {

  private readonly List<byte> _output = [];
  private uint _low;
  private uint _range = uint.MaxValue;

  internal void Encode(VssvFrequencyModel model, int symbol) {
    var index = Array.IndexOf(model.Symbols, symbol);
    var frequencies = model.Frequencies;
    if (frequencies[index] == 0)
      throw new InvalidOperationException($"Symbol {symbol} has no probability left in its model.");
    var step = this._range / (uint)model.Total;
    var cumulative = 0u;
    for (var k = 0; k < index; ++k)
      cumulative += (uint)frequencies[k];
    this._low += cumulative * step;
    this._range = (uint)frequencies[index] * step;
    this._Normalise();
    model.Update(index);
  }

  internal void EncodeBits(int value, int count) {
    this._range >>= count;
    this._low += (uint)value * this._range;
    this._Normalise();
  }

  internal byte[] Finish() {
    for (var i = 0; i < 4; ++i) {
      this._output.Add((byte)(this._low >> 24));
      this._low <<= 8;
    }
    return [.. this._output];
  }

  private void _Normalise() {
    while (true) {
      if ((this._low ^ (this._low + this._range)) >= 0x1000000) {
        if (this._range > 0xFFFF)
          return;
        this._range = (0u - this._low) & 0xFFFFFF;
      }
      this._output.Add((byte)(this._low >> 24));
      this._range <<= 8;
      this._low <<= 8;
    }
  }
}
