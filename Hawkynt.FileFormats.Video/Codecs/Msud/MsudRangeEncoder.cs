using System.Collections.Generic;

namespace FileFormat.Codecs.Msud;

/// <summary>
/// The encoder matching <see cref="MsudRangeDecoder"/>: a carry-propagating range coder with a
/// 33-bit low and one cached byte, flushed with five byte shifts so the decoder takes exactly the
/// bytes written.
/// </summary>
internal sealed class MsudRangeEncoder {

  private const uint _TOP = 1u << 24;

  private readonly List<byte> _output;
  private ulong _low;
  private uint _range = uint.MaxValue;
  private byte _cache;
  private long _cacheSize = 1;

  internal MsudRangeEncoder(List<byte> output) => this._output = output;

  internal void EncodeBit(byte[] probabilities, int index, bool bit) {
    var probability = probabilities[index];
    var split = (uint)((ulong)probability * this._range >> 8);
    if (bit) {
      this._low += 1;
      this._range = split - 1;
      probabilities[index] = MsudContextModel.Up[probability];
    } else {
      this._low += split + 1;
      this._range -= split + 1;
      probabilities[index] = MsudContextModel.Down[probability];
    }
    this._Normalise();
  }

  internal void EncodeSymbol(MsudSymbolModel model, int symbol) {
    var total = model.Total;
    uint cumulative = 0;
    for (var i = 0; i < symbol; ++i)
      cumulative += model.Counts[i] + 1;

    var below = (uint)((ulong)cumulative * this._range / total);
    var above = (uint)((ulong)(cumulative + model.Counts[symbol] + 1) * this._range / total);
    this._low += 1 + below;
    this._range = above - (below + 1);
    this._Normalise();
    model.Update(symbol);
  }

  internal void Finish() {
    for (var i = 0; i < 5; ++i)
      this._ShiftLow();
  }

  private void _Normalise() {
    while (this._range < _TOP) {
      this._range <<= 8;
      this._ShiftLow();
    }
  }

  private void _ShiftLow() {
    if (this._low < 0xFF000000UL || this._low > uint.MaxValue) {
      var carry = (byte)(this._low >> 32);
      var pending = this._cache;
      do {
        this._output.Add(unchecked((byte)(pending + carry)));
        pending = 0xFF;
      } while (--this._cacheSize != 0);
      this._cache = (byte)(this._low >> 24);
    }
    ++this._cacheSize;
    this._low = (this._low & 0x00FFFFFF) << 8;
  }
}
