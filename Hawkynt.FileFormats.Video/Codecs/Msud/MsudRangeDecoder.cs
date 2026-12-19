using System;
using System.IO;

namespace FileFormat.Codecs.Msud;

/// <summary>
/// The MSU Lossless Video Codec's range decoder: one byte-oriented coder with two front ends, an
/// adaptive binary one for residual planes and a two-model frequency one for block data. See
/// <c>Codecs/Msud.md</c>.
/// </summary>
internal ref struct MsudRangeDecoder {

  private const uint _TOP = 1u << 24;

  private readonly ReadOnlySpan<byte> _data;
  private readonly int _start;
  private int _position;
  private uint _low;
  private uint _range;
  private uint _code;

  /// <param name="data">The whole packet.</param>
  /// <param name="start">Where this run of coded bytes begins.</param>
  /// <param name="skipFirst">True for the frequency coder, whose state starts at the run's second byte.</param>
  internal MsudRangeDecoder(ReadOnlySpan<byte> data, int start, bool skipFirst) {
    if (start < 0 || data.Length - start < 5)
      throw new InvalidDataException("An MSUD packet ends before a coded run's five opening bytes.");

    this._data = data;
    this._start = start;
    this._low = 0;
    this._range = uint.MaxValue;
    this._code = 0;
    for (var i = skipFirst ? 1 : 0; i < 5; ++i)
      this._code = this._code << 8 | data[start + i];
    this._position = start + 5;
  }

  /// <summary>Bytes this run has taken from the packet so far.</summary>
  internal readonly int Consumed => this._position - this._start;

  /// <summary>One bit under the adaptive probability at <paramref name="index"/>, which it updates.</summary>
  internal bool DecodeBit(byte[] probabilities, int index) {
    var probability = probabilities[index];
    var split = (uint)((ulong)probability * this._range >> 8);
    bool bit;
    if (this._code - this._low < split + 1) {
      bit = true;
      this._low += 1;
      this._range = split - 1;
      probabilities[index] = MsudContextModel.Up[probability];
    } else {
      bit = false;
      this._low += split + 1;
      this._range -= split + 1;
      probabilities[index] = MsudContextModel.Down[probability];
    }
    this._Normalise();
    return bit;
  }

  /// <summary>One symbol under the adaptive frequencies in <paramref name="model"/>, which it updates.</summary>
  internal int DecodeSymbol(MsudSymbolModel model) {
    var total = model.Total;
    var target = (ulong)(this._code - this._low) * total / this._range;
    uint cumulative = 0;
    var symbol = 0;
    for (; symbol < MsudSymbolModel.Symbols; ++symbol) {
      var next = cumulative + model.Counts[symbol] + 1;
      if (target < next)
        break;
      cumulative = next;
    }
    if (symbol == MsudSymbolModel.Symbols)
      throw new InvalidDataException("An MSUD block-data symbol falls outside its frequency table.");

    var below = (uint)((ulong)cumulative * this._range / total);
    var above = (uint)((ulong)(cumulative + model.Counts[symbol] + 1) * this._range / total);
    this._low += 1 + below;
    this._range = above - (below + 1);
    this._Normalise();
    model.Update(symbol);
    return symbol;
  }

  private void _Normalise() {
    while (this._range < _TOP) {
      if (this._position >= this._data.Length)
        throw new InvalidDataException("An MSUD packet ends inside a coded run.");
      this._code = this._code << 8 | this._data[this._position++];
      this._low <<= 8;
      this._range <<= 8;
    }
  }
}

/// <summary>
/// The frequency coder's model: 256 counts that start at nought, each symbol's frequency its count
/// plus one, and a total that is halved back down once it passes 65536.
/// </summary>
internal sealed class MsudSymbolModel {

  internal const int Symbols = 256;

  internal readonly uint[] Counts = new uint[Symbols];

  internal uint Total { get; private set; } = Symbols;

  internal void Update(int symbol) {
    this.Counts[symbol] += 32;
    if (this.Total + 32 <= 0x10000) {
      this.Total += 32;
      return;
    }

    uint total = Symbols;
    for (var i = 0; i < Symbols; ++i) {
      this.Counts[i] >>= 1;
      total += this.Counts[i];
    }
    this.Total = total;
  }
}
