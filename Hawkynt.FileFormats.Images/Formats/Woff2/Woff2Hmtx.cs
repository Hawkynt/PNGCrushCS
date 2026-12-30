using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Woff2;

/// <summary>The <c>hmtx</c> table without the side bearings that equal the left edges of the outlines.</summary>
/// <remarks>
/// The glyphs come in two runs, first those with an advance of their own and then those that have the last one of them.
/// For each run a flag says that its side bearings are left out.
/// </remarks>
internal static class Woff2Hmtx {

  private const int _FirstRunLeftOut = 1, _SecondRunLeftOut = 2;

  /// <summary>Where <c>hhea</c> has the number of glyphs with an advance of their own.</summary>
  private const int _AdvanceCount = 34;

  public static int Advances(ReadOnlySpan<byte> hhea) {
    var cursor = new Woff2Cursor(hhea);
    cursor.Take(_AdvanceCount);
    return cursor.U16();
  }

  public static byte[] Unpack(ReadOnlySpan<byte> packed, int advances, short[] leftEdges) {
    var source = new Woff2Cursor(packed);
    var flags = source.Byte();
    if (flags is 0 or > (_FirstRunLeftOut | _SecondRunLeftOut))
      throw new InvalidDataException($"The packed hmtx table has flags of {flags}, which the format does not allow.");
    if (advances < 1 || advances > leftEdges.Length)
      throw new InvalidDataException($"A font of {leftEdges.Length} glyphs does not have {advances} advances.");

    var widths = new Woff2Cursor(source.Take((uint)advances * 2));
    var result = new List<byte>((advances + leftEdges.Length) * 2);
    for (var i = 0; i < leftEdges.Length; ++i) {
      if (i < advances)
        result.U16(widths.U16());

      var leftOut = (flags & (i < advances ? _FirstRunLeftOut : _SecondRunLeftOut)) != 0;
      result.U16(leftOut ? leftEdges[i] : source.U16());
    }

    return [.. result];
  }

  /// <summary>Packs the table, or gives null where no run can be left out.</summary>
  public static byte[]? Pack(ReadOnlySpan<byte> hmtx, int advances, short[] leftEdges) {
    if (advances < 1 || advances > leftEdges.Length || hmtx.Length != (advances + leftEdges.Length) * 2)
      return null;

    var source = new Woff2Cursor(hmtx);
    var widths = new List<byte>();
    List<byte>[] runs = [[], []];
    // There may be no second run, and then nothing is left out of it.
    bool[] leftOut = [true, advances < leftEdges.Length];
    for (var i = 0; i < leftEdges.Length; ++i) {
      if (i < advances)
        widths.U16(source.U16());

      var run = i < advances ? 0 : 1;
      var bearing = (short)source.U16();
      runs[run].U16(bearing);
      leftOut[run] &= bearing == leftEdges[i];
    }

    if (!leftOut[0] && !leftOut[1])
      return null;

    return [
      (byte)((leftOut[0] ? _FirstRunLeftOut : 0) | (leftOut[1] ? _SecondRunLeftOut : 0)),
      .. widths,
      .. leftOut[0] ? [] : runs[0],
      .. leftOut[1] ? [] : runs[1],
    ];
  }
}
