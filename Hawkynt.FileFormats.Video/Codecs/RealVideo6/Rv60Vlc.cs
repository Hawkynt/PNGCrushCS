using System;
using System.IO;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>One RealVideo 6 variable-length code, built canonically from its table of code lengths.</summary>
/// <remarks>
/// RealVideo 6 transmits no codes, only their lengths: codes are handed out shortest first and, within
/// one length, in symbol order, each length starting where the previous one ended shifted left by one
/// (FFmpeg's <c>gen_vlc</c>). A symbol whose length is zero has no code.
/// </remarks>
internal sealed class Rv60Vlc {

  private const int _MAX_LENGTH = 16;

  private readonly int[] _first = new int[_MAX_LENGTH + 2];
  private readonly int[] _count = new int[_MAX_LENGTH + 2];
  private readonly int[] _start = new int[_MAX_LENGTH + 2];
  private readonly short[] _symbols;
  private readonly int[] _codes;
  private readonly byte[] _lengths;

  internal Rv60Vlc(ReadOnlySpan<byte> lengths) {
    this._lengths = lengths.ToArray();
    this._codes = new int[lengths.Length];

    foreach (var length in lengths)
      if (length > 0)
        ++this._count[length];

    var code = 0;
    var start = 0;
    for (var length = 1; length <= _MAX_LENGTH; ++length) {
      code = (code + this._count[length - 1]) << 1;
      this._first[length] = code;
      this._start[length] = start;
      start += this._count[length];
    }

    this._symbols = new short[start];
    var next = (int[])this._first.Clone();
    var filled = new int[_MAX_LENGTH + 2];
    for (var symbol = 0; symbol < lengths.Length; ++symbol) {
      var length = lengths[symbol];
      if (length == 0)
        continue;

      this._codes[symbol] = next[length]++;
      this._symbols[this._start[length] + filled[length]++] = (short)symbol;
    }
  }

  internal int Read(ref Rv60BitReader reader) {
    var code = 0;
    for (var length = 1; length <= _MAX_LENGTH; ++length) {
      code = (code << 1) | reader.ReadBit();
      var index = code - this._first[length];
      if (index >= 0 && index < this._count[length])
        return this._symbols[this._start[length] + index];
    }

    throw new InvalidDataException("A RealVideo 6 variable-length code matches no symbol of its table.");
  }

  /// <summary>Whether a symbol has a code.</summary>
  internal bool Has(int symbol) => symbol >= 0 && symbol < this._lengths.Length && this._lengths[symbol] != 0;

  /// <summary>How many bits a symbol's code takes.</summary>
  internal int LengthOf(int symbol) => this._lengths[symbol];

  internal void Write(Rv60BitWriter writer, int symbol) {
    if (!this.Has(symbol))
      throw new InvalidOperationException($"RealVideo 6 symbol {symbol} has no code in this table.");

    writer.WriteBits(this._codes[symbol], this._lengths[symbol]);
  }
}

/// <summary>The coefficient codes of one quantiser set: per plane kind, three group codes, and the escape code.</summary>
internal sealed class Rv60CoefficientCodes {

  /// <summary>The first 2x2 group's descriptor with the other groups' flags, for luma [0] and chroma [1].</summary>
  internal required Rv60Vlc[] First { get; init; }

  /// <summary>The descriptor of the upper-right and lower-left groups.</summary>
  internal required Rv60Vlc[] Middle { get; init; }

  /// <summary>The descriptor of the lower-right group.</summary>
  internal required Rv60Vlc[] Last { get; init; }

  /// <summary>The magnitude beyond an escaping level.</summary>
  internal required Rv60Vlc Escape { get; init; }
}

/// <summary>Every code table RealVideo 6 uses, built once.</summary>
internal static class Rv60CodeBooks {

  private const int _SETS_8 = 7;
  private const int _SET_STRIDE = 2192;

  /// <summary>Coded-block-pattern codes, by quantiser set, subset (0 = 8x8 sets, 1-3 = 16x16 sets) and quarter.</summary>
  internal static readonly Rv60Vlc[,,] CodedBlockPattern = _BuildPatterns();

  /// <summary>The intra coefficient codes of the five intra quantiser sets.</summary>
  internal static readonly Rv60CoefficientCodes[] Intra = _BuildCoefficients(Rv60Tables.IntraCoefficientLengths, 5);

  /// <summary>The inter coefficient codes of the seven inter quantiser sets.</summary>
  internal static readonly Rv60CoefficientCodes[] Inter = _BuildCoefficients(Rv60Tables.InterCoefficientLengths, 7);

  private static Rv60Vlc[,,] _BuildPatterns() {
    var result = new Rv60Vlc[_SETS_8, 4, 4];
    var eight = Rv60Tables.Cbp8Lengths;
    var sixteen = Rv60Tables.Cbp16Lengths;
    for (var set = 0; set < _SETS_8; ++set) {
      for (var quarter = 0; quarter < 4; ++quarter)
        result[set, 0, quarter] = new(eight.Slice(((set * 4) + quarter) * 64, 64));

      for (var subset = 0; subset < 3; ++subset)
        for (var quarter = 0; quarter < 4; ++quarter)
          result[set, subset + 1, quarter] = new(sixteen.Slice((((set * 3) + subset) * 4 + quarter) * 64, 64));
    }

    return result;
  }

  private static Rv60CoefficientCodes[] _BuildCoefficients(ReadOnlySpan<byte> lengths, int count) {
    var result = new Rv60CoefficientCodes[count];
    for (var set = 0; set < count; ++set) {
      var at = lengths.Slice(set * _SET_STRIDE, _SET_STRIDE);
      result[set] = new() {
        First = [new(at.Slice(0, 864)), new(at.Slice(864, 864))],
        Middle = [new(at.Slice(1728, 108)), new(at.Slice(1836, 108))],
        Last = [new(at.Slice(1944, 108)), new(at.Slice(2052, 108))],
        Escape = new(at.Slice(2160, 32)),
      };
    }

    return result;
  }
}
