using System;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.TextMode;

/// <summary>Turns a picture into cells of 8×16 with a character of a font and two colours of 24 bits each.</summary>
/// <remarks>
/// For a character the best two colours are the means of the dots it sets and of those it leaves. The character with the least
/// square error is the one where the squares of the two sums, each divided by its number of dots, are the most together.
/// </remarks>
internal static class TrueColorFitter {

  private const int _CellWidth = 8;
  private const int _CellHeight = 16;
  private const int _Dots = _CellWidth * _CellHeight;
  private const int _Glyphs = 256;
  private const int _Blank = 0x20;

  /// <summary>Bits for the sum of a channel; three of them are added at once.</summary>
  private const int _SumBits = 20;

  /// <summary>Fits a picture of whole cells.</summary>
  /// <param name="image">The picture.</param>
  /// <param name="font">256 glyphs of 16 rows.</param>
  /// <param name="reluctant">Characters to use only for cells they fit exactly.</param>
  public static TrueColorCell[] Fit(RawImage image, byte[] font, ReadOnlySpan<byte> reluctant) {
    var rgb = image.ToRgb24();
    var columns = image.Width / _CellWidth;
    var cells = new TrueColorCell[columns * (image.Height / _CellHeight)];
    var counts = new int[_Glyphs];
    for (var i = 0; i < font.Length; ++i)
      counts[i / _CellHeight] += BitOperations.PopCount(font[i]);

    Span<ulong> dots = stackalloc ulong[_Dots];
    for (var cell = 0; cell < cells.Length; ++cell) {
      var (row, column) = Math.DivRem(cell, columns);
      for (var dot = 0; dot < _Dots; ++dot) {
        var at = ((row * _CellHeight + dot / _CellWidth) * image.Width + column * _CellWidth + dot % _CellWidth) * 3;
        dots[dot] = (ulong)rgb[at] << (2 * _SumBits) | (ulong)rgb[at + 1] << _SumBits | rgb[at + 2];
      }

      cells[cell] = dots.ContainsAnyExcept(dots[0])
        ? _FitCell(dots, font, counts, reluctant)
        : new(_Blank, cell > 0 ? cells[cell - 1].Letter : default, _Mean(dots[0], 1));
    }

    return cells;
  }

  private static TrueColorCell _FitCell(ReadOnlySpan<ulong> dots, byte[] font, int[] counts, ReadOnlySpan<byte> reluctant) {
    // The sums of all choices of four neighbouring dots, so that a glyph needs two additions a row.
    const int choices = 16;
    Span<ulong> sums = stackalloc ulong[_Dots / 4 * choices];
    var all = 0UL;
    for (var group = 0; group < _Dots / 4; ++group) {
      var part = sums.Slice(group * choices, choices);
      part[0] = 0;
      for (var choice = 1; choice < choices; ++choice)
        part[choice] = part[choice & (choice - 1)] + dots[group * 4 + 3 - BitOperations.TrailingZeroCount(choice)];

      all += part[choices - 1];
    }

    var best = _Blank;
    var bestSum = 0UL;
    var most = double.MinValue;
    for (var character = 0; character < _Glyphs; ++character) {
      var glyph = font.AsSpan(character * _CellHeight, _CellHeight);
      var sum = 0UL;
      for (var row = 0; row < _CellHeight; ++row)
        sum += sums[row * 2 * choices + (glyph[row] >> 4)] + sums[(row * 2 + 1) * choices + (glyph[row] & 0x0F)];

      var value = _Square(sum, counts[character]) + _Square(all - sum, _Dots - counts[character]);
      if (value <= most || (reluctant.Contains((byte)character) && !_IsExact(dots, glyph)))
        continue;

      (best, bestSum, most) = (character, sum, value);
    }

    return new((byte)best, _Mean(bestSum, counts[best]), _Mean(all - bestSum, _Dots - counts[best]));
  }

  /// <summary>Whether the dots a glyph sets have one colour and the others too.</summary>
  private static bool _IsExact(ReadOnlySpan<ulong> dots, ReadOnlySpan<byte> glyph) {
    ulong? letter = null, ground = null;
    for (var dot = 0; dot < dots.Length; ++dot) {
      ref var color = ref (glyph[dot / _CellWidth] & (0x80 >> (dot % _CellWidth))) != 0 ? ref letter : ref ground;
      color ??= dots[dot];
      if (color != dots[dot])
        return false;
    }

    return true;
  }

  private static double _Square(ulong sum, int count) {
    if (count == 0)
      return 0;

    var (red, green, blue) = _Split(sum);
    return (double)(red * red + green * green + blue * blue) / count;
  }

  private static CellColor _Mean(ulong sum, int count) {
    if (count == 0)
      return default;

    var (red, green, blue) = _Split(sum);
    byte Mean(long channel) => (byte)((channel + count / 2) / count);
    return new(Mean(red), Mean(green), Mean(blue));
  }

  private static (long Red, long Green, long Blue) _Split(ulong sum) {
    const ulong mask = (1UL << _SumBits) - 1;
    return ((long)(sum >> (2 * _SumBits)), (long)(sum >> _SumBits & mask), (long)(sum & mask));
  }
}
