using System;

namespace FileFormat.Codecs.Msud;

/// <summary>
/// One adaptive context model of the MSU Lossless Video Codec's residual coder: the quantisers that
/// turn neighbouring residuals into context numbers, and the six probability tables those numbers
/// index. See <c>Codecs/Msud.md</c>, "Binary context coder".
/// </summary>
internal sealed class MsudContextModel {

  /// <summary>Quantisers in one set; sets are 4096 entries apart, as the vendor lays them out.</summary>
  private const int _QUANTISERS = 16;
  private const int _SET_STRIDE = 0x1000;
  private const int _TABLE_STRIDE = 0x100;
  private const int _VALUE_BIAS = 0x80;

  internal const int ZeroContexts = 0x1000;
  internal const int SignContexts = 0x20000;
  internal const int AboveOneContexts = 0x2000;
  internal const int AboveTwoContexts = 0x1000;
  internal const int ExponentContexts = 0x600;
  internal const int MantissaContexts = 0x3000;

  /// <summary>Probability after a 1 bit, indexed by the probability before it.</summary>
  internal static readonly byte[] Up = _BuildUp();

  /// <summary>Probability after a 0 bit, indexed by the probability before it.</summary>
  internal static readonly byte[] Down = _BuildDown();

  /// <summary>The luma quantisers (the vendor's "G" table): centre, then ascending thresholds.</summary>
  private static readonly (int Centre, byte[] Thresholds)[] _luma = [
    (0, [1, 3]), (0, [1, 3]), (0, []), (0, [1, 2, 3, 5, 17]), (0, [1, 2, 3, 6]), (0, [2]),
    (2, [1, 2]), (0, [2, 4]), (0, [3]), (2, [1, 2, 5]), (0, [3, 5]), (0, [3]),
    (3, [1, 4, 9]), (3, [1, 4, 9]), (5, [1, 2, 8]), (5, [1, 3, 7, 11, 52]),
  ];

  /// <summary>The chroma quantisers of the 4:2:0 modes (the vendor's "U" table).</summary>
  private static readonly (int Centre, byte[] Thresholds)[] _chroma = [
    (0, [1, 2]), (0, [1, 2, 3]), (0, []), (0, [1, 2]), (0, [1, 2, 10, 20, 32]), (0, [1]),
    (0, [1, 2, 3]), (0, [1, 2, 3]), (0, [2]), (3, [1]), (2, [1, 2, 4, 6, 70]), (0, [3]),
    (0, [4]), (0, [1, 4, 6, 10]), (5, [1]), (0, [1, 5, 8, 12]),
  ];

  private static readonly byte[] _lumaMap = _BuildMap(_luma);
  private static readonly byte[] _chromaMap = _BuildMap(_chroma);

  private readonly byte[] _map;

  internal readonly byte[] Zero = new byte[ZeroContexts];
  internal readonly byte[] Sign = new byte[SignContexts];
  internal readonly byte[] AboveOne = new byte[AboveOneContexts];
  internal readonly byte[] AboveTwo = new byte[AboveTwoContexts];
  internal readonly byte[] Exponent = new byte[ExponentContexts];
  internal readonly byte[] Mantissa = new byte[MantissaContexts];

  private MsudContextModel(byte[] map) {
    this._map = map;
    this.Reset();
  }

  internal static MsudContextModel ForLuma() => new(_lumaMap);

  internal static MsudContextModel ForChroma() => new(_chromaMap);

  /// <summary>Every probability back to its starting value, as at a key frame.</summary>
  internal void Reset() {
    this.Zero.AsSpan().Fill(0x80);
    this.Sign.AsSpan().Fill(0x80);
    this.AboveOne.AsSpan().Fill(0x80);
    this.AboveTwo.AsSpan().Fill(0x80);
    this.Exponent.AsSpan().Fill(0xB4);
    this.Mantissa.AsSpan().Fill(0xAA);
  }

  /// <summary>
  /// Quantiser <paramref name="table"/> of <paramref name="set"/> at <paramref name="value"/>. A value
  /// just outside -128..127 reads the next table's first entry or the one before's last, as the
  /// vendor's layout has it; the one index outside every table is refused.
  /// </summary>
  internal int Quantise(int set, int table, int value) {
    var index = set * _SET_STRIDE + table * _TABLE_STRIDE + value + _VALUE_BIAS;
    if ((uint)index >= (uint)this._map.Length)
      throw new System.IO.InvalidDataException(
        "An MSUD residual of -129 reaches outside the vendor's quantiser tables; no vendor stream codes one.");
    return this._map[index];
  }

  private static byte[] _BuildMap((int Centre, byte[] Thresholds)[] tables) {
    var map = new byte[2 * _SET_STRIDE];
    for (var set = 0; set < 2; ++set)
    for (var table = 0; table < _QUANTISERS; ++table) {
      var (centre, thresholds) = tables[table];
      if (set == 1 && table >= 6)
        centre = -centre;
      for (var value = -128; value < 128; ++value)
        map[set * _SET_STRIDE + table * _TABLE_STRIDE + value + _VALUE_BIAS] = (byte)_Quantise(value - centre, thresholds);
    }
    return map;
  }

  private static int _Quantise(int difference, byte[] thresholds) {
    var count = thresholds.Length;
    if (count == 0)
      return difference == 0 ? 0 : 1;

    var offset = 0;
    if (difference <= -thresholds[0]) {
      difference = -difference;
      offset = count;
    }
    for (var i = 0; i < count; ++i)
      if (difference < thresholds[i])
        return offset + i;
    return offset + count;
  }

  private static byte[] _BuildUp() {
    var table = new byte[256];
    for (var i = 0; i < 256; ++i)
      table[i] = unchecked((byte)(i + 1 + (255 - i) / 21));
    table[255] = 255;
    return table;
  }

  private static byte[] _BuildDown() {
    var table = new byte[256];
    for (var i = 0; i < 256; ++i)
      table[i] = unchecked((byte)(i - i / 21 - 1));
    table[0] = 1;
    table[1] = 1;
    return table;
  }
}
