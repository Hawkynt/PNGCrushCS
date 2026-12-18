using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>One adaptive frequency table of the SCLS coder: <c>n</c> counts, their total and the step a coded symbol adds.</summary>
internal sealed class SclsModel {

  private readonly uint[] _frequencies;

  public SclsModel(int symbols) {
    this._frequencies = new uint[symbols];
    this.Reset();
  }

  public uint Total { get; private set; }

  public int Symbols => this._frequencies.Length;

  public uint this[int symbol] => this._frequencies[symbol];

  /// <summary>Every count back to one.</summary>
  public void Reset() {
    Array.Fill(this._frequencies, 1u);
    this.Total = (uint)this._frequencies.Length;
  }

  /// <summary>The counts below <paramref name="symbol"/>.</summary>
  public uint CumulativeBelow(int symbol) {
    uint sum = 0;
    for (var i = 0; i < symbol; ++i)
      sum += this._frequencies[i];
    return sum;
  }

  /// <summary>Adds the step to a coded symbol, halving every count once the total would pass 65536.</summary>
  public void Update(int symbol, uint increment) {
    this._frequencies[symbol] += increment;
    if (this.Total + increment <= 0x10000) {
      this.Total += increment;
      return;
    }

    uint total = 0;
    for (var i = 0; i < this._frequencies.Length; ++i) {
      var halved = (this._frequencies[i] >> 1) + 1;
      this._frequencies[i] = halved;
      total += halved;
    }

    this.Total = total;
  }
}

/// <summary>The SCLS range decoder (see <c>SPEC.md</c>, "Range decoder").</summary>
internal ref struct SclsRangeDecoder {

  private readonly ReadOnlySpan<byte> _data;
  private int _position;
  private uint _low;
  private uint _range;
  private uint _code;

  /// <summary>Starts at <paramref name="start"/>: the byte there is discarded, the next four are the code.</summary>
  public SclsRangeDecoder(ReadOnlySpan<byte> data, int start) {
    this._data = data;
    this._position = start;
    this._low = 0;
    this._range = 0xFFFFFFFF;
    this._code = 0;
    for (var i = 0; i < 5; ++i)
      this._code = this._code << 8 | this._Next();
  }

  private uint _Next() {
    // The coder looks four bytes ahead of what it has used, so it reads up to four bytes past
    // the end of a well-formed packet; those read as zero. Anything further is a damaged packet.
    var at = this._position++;
    if (at < this._data.Length)
      return this._data[at];
    if (at < this._data.Length + 8)
      return 0;

    throw new InvalidDataException("An SCLS packet ends in the middle of its range-coded data.");
  }

  public int Decode(SclsModel model, uint increment) {
    var total = model.Total;
    var value = (uint)((ulong)(this._code - this._low) * total / this._range);
    var symbols = model.Symbols;
    uint cumulative = 0;
    var symbol = 0;
    for (; symbol < symbols; ++symbol) {
      var next = cumulative + model[symbol];
      if (next > value)
        break;
      cumulative = next;
    }

    if (symbol == symbols)
      throw new InvalidDataException("An SCLS packet codes a value no symbol of its model stands for.");

    var below = (uint)((ulong)cumulative * this._range / total);
    var above = (uint)((ulong)(cumulative + model[symbol]) * this._range / total);
    this._low += below + 1;
    this._range = above - (below + 1);
    while (this._range < 0x1000000) {
      this._code = this._code << 8 | this._Next();
      this._low <<= 8;
      this._range <<= 8;
    }

    model.Update(symbol, increment);
    return symbol;
  }
}

/// <summary>The matching range encoder: a carry-propagating coder over the same intervals.</summary>
internal sealed class SclsRangeEncoder {

  private readonly List<byte> _output;
  private ulong _low;
  private uint _range = 0xFFFFFFFF;
  private byte _cache;
  private long _pending = 1;

  public SclsRangeEncoder(List<byte> output) => this._output = output;

  public void Encode(SclsModel model, int symbol, uint increment) {
    var total = model.Total;
    var cumulative = model.CumulativeBelow(symbol);
    var below = (uint)((ulong)cumulative * this._range / total);
    var above = (uint)((ulong)(cumulative + model[symbol]) * this._range / total);
    this._low += below + 1u;
    this._range = above - (below + 1);
    while (this._range < 0x1000000) {
      this._range <<= 8;
      this._ShiftLow();
    }

    model.Update(symbol, increment);
  }

  public void Finish() {
    for (var i = 0; i < 5; ++i)
      this._ShiftLow();
  }

  private void _ShiftLow() {
    if (this._low < 0xFF000000UL || this._low > 0xFFFFFFFFUL) {
      var carry = (byte)(this._low >> 32);
      var cache = this._cache;
      do {
        this._output.Add((byte)(cache + carry));
        cache = 0xFF;
      } while (--this._pending != 0);

      this._cache = (byte)(this._low >> 24);
    }

    ++this._pending;
    this._low = (this._low & 0x00FFFFFFUL) << 8;
  }
}
