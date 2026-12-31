using System.IO;
using System.Numerics;

namespace FileFormat.Codecs.H266;

/// <summary>Reads the fixed and variable length codes of an unescaped H.266 payload (clause 9.2).</summary>
internal sealed class H266BitReader(byte[] data) {

  private int _position;

  /// <summary>The bit the next read takes.</summary>
  internal int Position => this._position;

  /// <summary>Whether a syntax element is left before the stop bit (<c>more_rbsp_data()</c>).</summary>
  internal bool HasMoreData {
    get {
      for (var i = data.Length - 1; i >= 0; --i)
        if (data[i] != 0)
          return this._position < i * 8 + 7 - BitOperations.TrailingZeroCount(data[i]);

      return false;
    }
  }

  internal bool Flag() => this.Bits(1) != 0;

  /// <summary>An unsigned number of up to 32 bits, <c>u(n)</c>.</summary>
  internal uint Bits(int count) {
    if (this._position + count > data.Length * 8L)
      throw new InvalidDataException("An H.266 parameter set or header ended in the middle of a syntax element.");

    uint value = 0;
    for (var i = 0; i < count; ++i, ++this._position)
      value = (value << 1) | (uint)(data[this._position >> 3] >> (7 - (this._position & 7)) & 1);

    return value;
  }

  internal int Int(int count) => (int)this.Bits(count);

  internal void Skip(int count) {
    if (this._position + count > data.Length * 8L)
      throw new InvalidDataException("An H.266 parameter set or header ended in the middle of a syntax element.");

    this._position += count;
  }

  internal void Align() => this._position = (this._position + 7) & ~7;

  /// <summary>An unsigned Exp-Golomb code within the limits its semantics state, <c>ue(v)</c>.</summary>
  internal int Ue(long maximum, string name) {
    var value = this.Ue();
    if (value > maximum)
      throw new InvalidDataException($"The H.266 syntax element {name} is {value}; at most {maximum} is allowed here.");

    return (int)value;
  }

  /// <summary>A signed Exp-Golomb code within the limits its semantics state, <c>se(v)</c>.</summary>
  internal int Se(int minimum, int maximum, string name) {
    var code = this.Ue();
    var value = (code & 1) != 0 ? (code + 1) >> 1 : -(code >> 1);
    if (value < minimum || value > maximum)
      throw new InvalidDataException($"The H.266 syntax element {name} is {value}; it has to lie between {minimum} and {maximum}.");

    return (int)value;
  }

  internal long Ue() {
    var zeros = 0;
    while (!this.Flag())
      if (++zeros > 32)
        throw new InvalidDataException("An H.266 Exp-Golomb code begins with more than 32 zero bits.");

    return (1L << zeros) - 1 + this.Bits(zeros);
  }
}
