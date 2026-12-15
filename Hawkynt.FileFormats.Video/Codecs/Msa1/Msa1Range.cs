using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Msa1;

// Probability models adapted from FFmpeg libavcodec/mss3.c, copyright (c) 2012
// Konstantin Shishkov, LGPL-2.1-or-later. See THIRD-PARTY-NOTICE.FFmpeg.txt.
internal sealed class Msa1Model {
  private readonly int[] _weights;
  private readonly int[] _frequencies;
  private int _total;
  private int _interval;
  private int _remaining;

  public Msa1Model(int symbols) {
    this._weights = new int[symbols];
    this._frequencies = new int[symbols];
    Array.Fill(this._weights, 1);
    this._total = symbols;
    this._interval = this._remaining = (symbols + 6) >> 1;
    this._Recalculate();
  }

  public int Count => this._weights.Length;
  public uint Frequency(int symbol) => (uint)this._frequencies[symbol];

  public void Update(int symbol) {
    ++this._weights[symbol];
    if (--this._remaining != 0)
      return;
    this._total += this._interval;
    if (this._total > 32768) {
      this._total = 0;
      for (var i = 0; i < this.Count; ++i)
        this._total += this._weights[i] = (this._weights[i] + 1) >> 1;
    }
    this._Recalculate();
    this._interval = Math.Min(this._interval * 5 >> 2, this.Count * 8 + 48);
    this._remaining = this._interval;
  }

  private void _Recalculate() {
    var scale = 0x80000000u / (uint)this._total;
    uint sum = 0;
    for (var i = 0; i < this.Count; ++i) {
      this._frequencies[i] = (int)(sum * scale >> 16);
      sum += (uint)this._weights[i];
    }
  }
}

internal sealed class Msa1SignModel {
  private uint _zero = 1, _total = 2;
  private int _interval = 4, _remaining = 4;
  public uint Frequency { get; private set; } = 4096;

  public void Update(int sign) {
    if (sign == 0)
      ++this._zero;
    if (--this._remaining != 0)
      return;
    this._total += (uint)this._interval;
    if (this._total > 8192) {
      this._total = (this._total + 1) >> 1;
      this._zero = (this._zero + 1) >> 1;
      if (this._total == this._zero)
        ++this._total;
    }
    this._interval = Math.Min(this._interval * 5 >> 2, 64);
    this.Frequency = this._zero * (0x80000000u / this._total) >> 18;
    this._remaining = this._interval;
  }
}

internal sealed class Msa1RangeReader {
  private readonly byte[] _data;
  private int _position;
  private uint _range = uint.MaxValue;
  private uint _code;
  private int _padding;

  public Msa1RangeReader(ReadOnlySpan<byte> data) {
    if (data.Length < 4)
      throw new InvalidDataException("MSA1 range payload has fewer than four bytes.");
    this._data = data.ToArray();
    for (var i = 0; i < 4; ++i)
      this._code = (this._code << 8) | this._data[this._position++];
  }

  public int Symbol(Msa1Model model) {
    var unit = this._range >> 15;
    var lo = 0;
    var hi = model.Count;
    while (hi - lo > 1) {
      var mid = (lo + hi) / 2;
      if (model.Frequency(mid) * unit <= this._code)
        lo = mid;
      else
        hi = mid;
    }
    var start = model.Frequency(lo) * unit;
    var end = lo + 1 == model.Count ? this._range : model.Frequency(lo + 1) * unit;
    this._Consume(start, end - start);
    model.Update(lo);
    return lo;
  }

  public int Bits(int count) {
    var unit = this._range >> count;
    var value = this._code / unit;
    if (value >= 1u << count)
      throw new InvalidDataException("MSA1 bypass value outside its alphabet.");
    this._Consume(unit * value, unit);
    return (int)value;
  }

  public int Sign(Msa1SignModel model) {
    var split = model.Frequency * (this._range >> 13);
    var sign = this._code >= split ? 1 : 0;
    this._Consume(sign == 0 ? 0 : split, sign == 0 ? split : this._range - split);
    model.Update(sign);
    return sign;
  }

  public int Coefficient(Msa1Model model) {
    var length = this.Symbol(model);
    if (length == 0)
      return 0;
    var sign = this.Bits(1);
    var magnitude = length == 1 ? 1 : (1 << (length - 1)) + this.Bits(length - 1);
    return sign == 0 ? -magnitude : magnitude;
  }

  private void _Consume(uint start, uint size) {
    if (size == 0 || this._code < start || this._code - start >= size)
      throw new InvalidDataException("MSA1 range code outside its interval.");
    this._code -= start;
    this._range = size;
    while (this._range < 0x01000000) {
      this._range <<= 8;
      this._code <<= 8;
      if (this._position < this._data.Length)
        this._code |= this._data[this._position++];
      else if (++this._padding > 3 || this._code == 0)
        throw new InvalidDataException("MSA1 range payload ended prematurely.");
      if (this._code >= this._range)
        throw new InvalidDataException("MSA1 invalid normalized range.");
    }
  }
}

internal sealed class Msa1RangeWriter {
  private readonly List<byte> _bytes = [];
  private uint _range = uint.MaxValue;
  private ulong _low;
  private byte _cache;
  private int _pending = 1;

  public void Symbol(Msa1Model model, int symbol) {
    var unit = this._range >> 15;
    var start = model.Frequency(symbol) * unit;
    var end = symbol + 1 == model.Count ? this._range : model.Frequency(symbol + 1) * unit;
    this._Write(start, end - start);
    model.Update(symbol);
  }

  public void Bits(int value, int count) {
    var unit = this._range >> count;
    this._Write(unit * (uint)value, unit);
  }

  public void Coefficient(Msa1Model model, int value) {
    var magnitude = Math.Abs(value);
    var length = 0;
    for (var remaining = magnitude; remaining != 0; remaining >>= 1)
      ++length;
    this.Symbol(model, length);
    if (length == 0)
      return;
    this.Bits(value > 0 ? 1 : 0, 1);
    if (length > 1)
      this.Bits(magnitude - (1 << (length - 1)), length - 1);
  }

  private void _Write(uint start, uint size) {
    this._low += start;
    this._range = size;
    while (this._range < 0x01000000) {
      this._range <<= 8;
      this._ShiftLow();
    }
  }

  // Delay bytes that might receive a carry from the still-undecided interval.
  private void _ShiftLow() {
    var low = (uint)this._low;
    var carry = (uint)(this._low >> 32);
    if (low < 0xFF000000 || carry != 0) {
      var next = this._cache;
      do {
        this._bytes.Add(unchecked((byte)(next + carry)));
        next = 255;
      } while (--this._pending != 0);
      this._cache = (byte)(low >> 24);
    }
    ++this._pending;
    this._low = unchecked(low << 8);
  }

  public byte[] Finish() {
    // A midpoint avoids ambiguity at a truncated or zero-filled interval boundary.
    this._low += this._range / 2;
    for (var i = 0; i < 5; ++i)
      this._ShiftLow();
    return this._bytes.GetRange(1, this._bytes.Count - 1).ToArray();
  }
}
