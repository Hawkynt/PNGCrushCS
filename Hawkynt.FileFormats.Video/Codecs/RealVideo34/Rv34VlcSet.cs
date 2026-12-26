using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>One of the coefficient code sets RealVideo 3 and 4 choose between per macroblock.</summary>
/// <remarks>
/// Built the way FFmpeg's <c>rv34_init_tables</c> builds its <c>RV34VLC</c> sets, from the length tables
/// of <c>rv34vlc.h</c>. Five sets serve intra macroblocks and seven inter ones; which is used follows from
/// the slice's quantiser and its code-set modifier (<see cref="Choose"/>).
/// </remarks>
internal sealed class Rv34VlcSet {

  internal const int IntraSets = 5;
  internal const int InterSets = 7;
  private const int _CBPPAT = 1296;
  private const int _CBP = 16;
  private const int _FIRSTBLK = 864;
  private const int _OTHERBLK = 108;
  private const int _COEFF = 32;

  /// <summary>Codes for the pattern of coded 8x8 blocks, [0] ordinary and [1] for 16x16 intra macroblocks.</summary>
  internal Rv34Vlc[] CbpPattern { get; } = new Rv34Vlc[2];

  /// <summary>Codes for the 4x4 pattern within a coded 8x8 block, by [table][number of other coded 8x8 blocks].</summary>
  internal Rv34Vlc[,] Cbp { get; } = new Rv34Vlc[2, 4];

  internal Rv34Vlc[] FirstPattern { get; } = new Rv34Vlc[4];
  internal Rv34Vlc[] SecondPattern { get; } = new Rv34Vlc[2];
  internal Rv34Vlc[] ThirdPattern { get; } = new Rv34Vlc[2];
  internal Rv34Vlc Coefficient { get; private init; } = null!;

  private static readonly Lazy<Rv34VlcSet[]> _intra = new(_BuildIntra);
  private static readonly Lazy<Rv34VlcSet[]> _inter = new(_BuildInter);

  internal static Rv34VlcSet[] Intra => _intra.Value;
  internal static Rv34VlcSet[] Inter => _inter.Value;

  /// <summary><c>choose_vlc_set</c>: the set a slice's quantiser and modifier select.</summary>
  internal static Rv34VlcSet Choose(int quant, int modifier, bool inter) {
    if (modifier == 2 && quant < 19)
      quant += 10;
    else if (modifier != 0 && quant < 26)
      quant += 5;

    return inter
      ? Inter[Rv34Tables.QuantToVlcSet[32 + quant]]
      : Intra[Rv34Tables.QuantToVlcSet[quant]];
  }

  /// <summary>The symbols of a table whose index packs a base-3 tuple above <paramref name="lowBits"/> plain bits.</summary>
  private static Func<int, int> _ModuloThree(int lowBits) => lowBits switch {
    0 => index => Rv34Tables.ModuloThreeTable[index],
    _ => index => (Rv34Tables.ModuloThreeTable[index >> lowBits] << lowBits) | (index & ((1 << lowBits) - 1)),
  };

  private static int _Identity(int index) => index;

  private static int _CbpCode(int index) => Rv34Tables.CbpCode[index];

  private static Rv34VlcSet[] _BuildIntra() {
    var sets = new Rv34VlcSet[IntraSets];
    for (var i = 0; i < IntraSets; ++i) {
      var set = new Rv34VlcSet { Coefficient = Rv34Vlc.FromLengths(Rv34VlcTables.IntraCoeff.Slice(i * _COEFF, _COEFF), _Identity) };
      for (var j = 0; j < 2; ++j) {
        set.CbpPattern[j] = Rv34Vlc.FromLengths(Rv34VlcTables.IntraCbppat.Slice((i * 2 + j) * _CBPPAT, _CBPPAT), _ModuloThree(4));
        set.SecondPattern[j] = Rv34Vlc.FromLengths(Rv34VlcTables.IntraSecondpat.Slice((i * 2 + j) * _OTHERBLK, _OTHERBLK), _ModuloThree(0));
        set.ThirdPattern[j] = Rv34Vlc.FromLengths(Rv34VlcTables.IntraThirdpat.Slice((i * 2 + j) * _OTHERBLK, _OTHERBLK), _ModuloThree(0));
        for (var k = 0; k < 4; ++k)
          set.Cbp[j, k] = Rv34Vlc.FromLengths(Rv34VlcTables.IntraCbp.Slice((i * 8 + j + k * 2) * _CBP, _CBP), _CbpCode);
      }

      for (var j = 0; j < 4; ++j)
        set.FirstPattern[j] = Rv34Vlc.FromLengths(Rv34VlcTables.IntraFirstpat.Slice((i * 4 + j) * _FIRSTBLK, _FIRSTBLK), _ModuloThree(3));
      sets[i] = set;
    }

    return sets;
  }

  private static Rv34VlcSet[] _BuildInter() {
    var sets = new Rv34VlcSet[InterSets];
    for (var i = 0; i < InterSets; ++i) {
      var set = new Rv34VlcSet { Coefficient = Rv34Vlc.FromLengths(Rv34VlcTables.InterCoeff.Slice(i * _COEFF, _COEFF), _Identity) };
      set.CbpPattern[0] = Rv34Vlc.FromLengths(Rv34VlcTables.InterCbppat.Slice(i * _CBPPAT, _CBPPAT), _ModuloThree(4));
      for (var j = 0; j < 4; ++j)
        set.Cbp[0, j] = Rv34Vlc.FromLengths(Rv34VlcTables.InterCbp.Slice((i * 4 + j) * _CBP, _CBP), _CbpCode);
      for (var j = 0; j < 2; ++j) {
        set.FirstPattern[j] = Rv34Vlc.FromLengths(Rv34VlcTables.InterFirstpat.Slice((i * 2 + j) * _FIRSTBLK, _FIRSTBLK), _ModuloThree(3));
        set.SecondPattern[j] = Rv34Vlc.FromLengths(Rv34VlcTables.InterSecondpat.Slice((i * 2 + j) * _OTHERBLK, _OTHERBLK), _ModuloThree(0));
        set.ThirdPattern[j] = Rv34Vlc.FromLengths(Rv34VlcTables.InterThirdpat.Slice((i * 2 + j) * _OTHERBLK, _OTHERBLK), _ModuloThree(0));
      }

      sets[i] = set;
    }

    return sets;
  }
}
