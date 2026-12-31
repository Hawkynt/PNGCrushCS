using System;
using System.Collections.Generic;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.Mdec;

/// <summary>The fixed tables of the PlayStation's motion decoder and of the bitstreams made for it.</summary>
internal static class MdecTables {

  /// <summary>The kinds of codeword a table entry names, in its bits 24 and 25; none where no codeword starts so.</summary>
  internal const int Coefficient = 1 << 24, Escape = 2 << 24, EndOfBlock = 3 << 24, KindMask = 3 << 24;

  /// <summary>
  /// Lain's coefficients, as (codeword length, first codeword, run and level of it and of those that
  /// follow it in counting order); a sign bit comes behind each codeword.
  /// </summary>
  private static readonly (int Length, int First, (int Run, int Level)[] Entries)[] _Lain = [
    (2, 0b11, [(0, 1)]),
    (3, 0b011, [(0, 2)]),
    (4, 0b0100, [(1, 1), (0, 3)]),
    (5, 0b00101, [(0, 4), (2, 1), (0, 5)]),
    (6, 0b000100, [(0, 6), (3, 1), (1, 2), (0, 7)]),
    (7, 0b0000100, [(0, 8), (4, 1), (0, 9), (5, 1)]),
    (8, 0b00100000, [(0, 10), (0, 11), (1, 3), (6, 1), (0, 12), (0, 13), (7, 1), (0, 14)]),
    (10, 0b0000001000, [(0, 15), (2, 2), (8, 1), (1, 4), (0, 16), (0, 17), (9, 1), (0, 18)]),
    (12, 0b000000010000, [
      (0, 19), (1, 5), (0, 20), (10, 1), (0, 21), (3, 2), (12, 1), (0, 23),
      (0, 22), (11, 1), (0, 24), (0, 28), (0, 25), (1, 6), (2, 3), (0, 27),
    ]),
    (13, 0b0000000010000, [
      (0, 26), (13, 1), (0, 29), (1, 7), (4, 2), (0, 31), (0, 30), (14, 1),
      (0, 32), (0, 33), (1, 8), (0, 35), (0, 34), (5, 2), (0, 36), (0, 37),
    ]),
    (14, 0b00000000010000, [
      (2, 4), (1, 9), (1, 24), (0, 38), (15, 1), (0, 39), (3, 3), (7, 3),
      (0, 40), (0, 41), (0, 42), (0, 43), (1, 10), (0, 44), (6, 2), (0, 45),
    ]),
    (15, 0b000000000010000, [
      (0, 47), (0, 46), (16, 1), (2, 5), (0, 48), (1, 11), (0, 49), (0, 51),
      (0, 50), (7, 2), (0, 52), (4, 3), (0, 53), (17, 1), (1, 12), (0, 55),
    ]),
    (16, 0b0000000000010000, [
      (0, 54), (0, 56), (0, 57), (21, 1), (0, 58), (3, 4), (1, 13), (23, 1),
      (8, 2), (0, 59), (2, 6), (19, 1), (0, 60), (9, 2), (24, 1), (18, 1),
    ]),
  ];

  /// <summary>The codewords of versions 1 to 3 and of IKI: Table B.14 of ISO/IEC 11172-2.</summary>
  internal static readonly int[] Codes = _Build(_Mpeg1Codes());

  /// <summary>The codewords of <i>Serial Experiments Lain</i>: the same bits, other runs and levels.</summary>
  internal static readonly int[] LainCodes = _Build(_LainCodes());

  /// <summary>How many bits a luma DC difference of version 3 has: Table B.12 of ISO/IEC 11172-2.</summary>
  internal static readonly int[] LumaSizes = _Build(_Sizes(MpegVlcTables.Mpeg1LuminanceDcSize));

  /// <summary>How many bits a chroma DC difference of version 3 has: Table B.13 of ISO/IEC 11172-2.</summary>
  internal static readonly int[] ChromaSizes = _Build(_Sizes(MpegVlcTables.Mpeg1ChrominanceDcSize));

  private static IEnumerable<(int Length, int Code, int Entry)> _Mpeg1Codes() {
    foreach (var (code, value) in MpegVlcTables.Coefficient.Entries) {
      var bits = code.Replace(" ", "");
      yield return (bits.Length, Convert.ToInt32(bits, 2), value switch {
        MpegVlcTables.EndOfBlock => EndOfBlock,
        MpegVlcTables.CoefficientEscape => Escape,
        _ => Coefficient | (MpegVlcTables.RunOf(value) << 8) | MpegVlcTables.LevelOf(value),
      });
    }
  }

  private static IEnumerable<(int Length, int Code, int Entry)> _Sizes(MpegVlcTable table) {
    foreach (var (code, size) in table.Entries) {
      var bits = code.Replace(" ", "");
      yield return (bits.Length, Convert.ToInt32(bits, 2), Coefficient | size);
    }
  }

  private static IEnumerable<(int Length, int Code, int Entry)> _LainCodes() {
    yield return (2, 0b10, EndOfBlock);
    yield return (6, 0b000001, Escape);
    foreach (var (length, first, entries) in _Lain)
      for (var i = 0; i < entries.Length; ++i)
        yield return (length, first + i, Coefficient | (entries[i].Run << 8) | entries[i].Level);
  }

  /// <summary>Spreads codewords over every sixteen bits that start with them; the length goes to bits 16 to 20.</summary>
  private static int[] _Build(IEnumerable<(int Length, int Code, int Entry)> codes) {
    var table = new int[1 << 16];
    foreach (var (length, code, entry) in codes)
      table.AsSpan(code << (16 - length), 1 << (16 - length)).Fill(entry | (length << 16));
    return table;
  }
}
