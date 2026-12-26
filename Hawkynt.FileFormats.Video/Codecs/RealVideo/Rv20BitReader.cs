using System;
using System.IO;

namespace FileFormat.Codecs.RealVideo;

/// <summary>Reads one RealVideo 2 slice most significant bit first.</summary>
/// <remarks>
/// Past the end of the data it reads zeroes rather than throwing, as FFmpeg's padded reader does: a
/// slice ends where its remaining bits are all zero, and whether the last macroblock overran the slice
/// is decided once that macroblock is complete, against <see cref="Position"/>.
/// </remarks>
internal ref struct Rv20BitReader {

  private readonly ReadOnlySpan<byte> _data;
  private int _position;

  internal Rv20BitReader(ReadOnlySpan<byte> data) {
    this._data = data;
    this._position = 0;
  }

  /// <summary>How many bits have been taken, including any read past the end.</summary>
  internal readonly int Position => this._position;

  /// <summary>How many bits the data holds.</summary>
  internal readonly int Length => this._data.Length << 3;

  /// <summary>Looks at the next <paramref name="count"/> (at most 25) bits without taking them.</summary>
  internal readonly int Peek(int count) {
    var value = 0;
    var position = this._position;
    var limit = this._data.Length << 3;
    for (var i = 0; i < count; ++i, ++position)
      value = (value << 1) | (position < limit ? (this._data[position >> 3] >> (7 - (position & 7))) & 1 : 0);
    return value;
  }

  internal int Read(int count) {
    var value = this.Peek(count);
    this._position += count;
    return value;
  }

  internal int ReadBit() => this.Read(1);

  /// <summary>Reads <paramref name="count"/> bits as a two's complement number.</summary>
  internal int ReadSigned(int count) {
    var value = this.Read(count);
    return (value << (32 - count)) >> (32 - count);
  }

  internal void Skip(int count) => this._position += count;

  /// <summary>Fails once more bits have been taken than the data holds.</summary>
  internal readonly void RequireWithin(int bits, string what) {
    if (this._position > bits)
      throw new InvalidDataException(
        $"The RealVideo 2 slice ended {this._position - bits} bit(s) before the {what} was complete.");
  }
}

/// <summary>A prefix code given as FFmpeg gives its tables: one (code, length) pair per symbol.</summary>
internal sealed class Rv20Vlc {

  private readonly short[] _symbols;
  private readonly byte[] _lengths;
  private readonly int _maxLength;
  private readonly string _name;

  /// <summary>The code and length of every symbol, for writing; a length of zero marks an unused symbol.</summary>
  internal int[] Codes { get; }

  internal byte[] CodeLengths { get; }

  private Rv20Vlc(string name, int[] codes, byte[] lengths) {
    this._name = name;
    this.Codes = codes;
    this.CodeLengths = lengths;
    var max = 0;
    foreach (var length in lengths)
      max = Math.Max(max, length);
    this._maxLength = max;
    this._symbols = new short[1 << max];
    this._lengths = new byte[1 << max];
    for (var symbol = 0; symbol < codes.Length; ++symbol) {
      var length = lengths[symbol];
      if (length == 0)
        continue;
      var first = codes[symbol] << (max - length);
      var count = 1 << (max - length);
      for (var i = first; i < first + count; ++i) {
        if (this._lengths[i] != 0)
          throw new InvalidOperationException($"{name}: symbol {symbol} is not prefix-free.");
        this._lengths[i] = length;
        this._symbols[i] = (short)symbol;
      }
    }
  }

  internal static Rv20Vlc FromCodes(string name, int[] codes, byte[] lengths) => new(name, codes, lengths);

  /// <summary>Reads one symbol; a bit pattern that is no code of this table is refused.</summary>
  internal int Read(ref Rv20BitReader reader) {
    var bits = reader.Peek(this._maxLength);
    var length = this._lengths[bits];
    if (length == 0)
      throw new InvalidDataException(
        $"Bit {reader.Position} of a RealVideo 2 slice does not begin a code of the {this._name} table.");
    reader.Skip(length);
    return this._symbols[bits];
  }
}
