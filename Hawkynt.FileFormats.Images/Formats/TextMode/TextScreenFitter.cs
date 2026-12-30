using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using FileFormat.Core;

namespace FileFormat.TextMode;

/// <summary>Turns a picture into the cells of a text screen, with a font and colours made for it or with given ones.</summary>
/// <remarks>
/// A cell of 8×16 holds two colours, so a cell of the picture becomes the two that fit it best and a pattern of 128 bits.
/// A pattern and its inverse are the same glyph with the colours swapped. Where the picture has at most 16 colours of six bits
/// a channel, two a cell and 256 patterns, nothing is lost.
/// </remarks>
internal static class TextScreenFitter {

  private const int _CellWidth = 8;
  private const int _CellHeight = 16;
  private const int _Dots = _CellWidth * _CellHeight;
  private const int _Glyphs = 256;
  private const int _Blank = 0x20;

  /// <summary>How many different patterns take part in making glyphs; the rest only gets the nearest one.</summary>
  private const int _MaxTraining = 1 << 12;
  private const int _Rounds = 6;

  /// <summary>Cells, the font they use and its 16 colours.</summary>
  /// <param name="Cells">Character and attribute of every cell, row by row.</param>
  /// <param name="Font">256 glyphs of 16 rows.</param>
  /// <param name="Levels">16 colours of six bits a channel; empty where the colours were given.</param>
  public readonly record struct Screen(byte[] Cells, byte[] Font, byte[] Levels);

  /// <summary>Fits a picture with characters of a font and 16 colours that cannot be changed.</summary>
  /// <param name="image">The picture, whole cells of 8×16.</param>
  /// <param name="font">256 glyphs of 16 rows.</param>
  /// <param name="palette">16 colours.</param>
  /// <param name="missing">Characters that cannot be used.</param>
  /// <param name="reluctant">Characters to use only for cells they fit exactly.</param>
  public static byte[] Fit(RawImage image, byte[] font, byte[] palette, ReadOnlySpan<byte> missing = default, ReadOnlySpan<byte> reluctant = default) {
    var glyphs = new Pattern[_Glyphs];
    for (var i = 0; i < _Dots * _Glyphs; ++i)
      if ((font[i / _CellWidth] & (0x80 >> (i % _CellWidth))) != 0)
        glyphs[i / _Dots] = glyphs[i / _Dots].With(i % _Dots);

    // A second blank is never the nearest glyph, the first is asked before it.
    foreach (var character in missing)
      glyphs[character] = glyphs[_Blank];

    var patterns = _Reduce(image, palette, out var attributes);
    return _Assemble(patterns, attributes, glyphs, reluctant);
  }

  /// <summary>Fits a picture with a font and colours made for it.</summary>
  public static Screen Fit(RawImage image) {
    var levels = _ChooseLevels(image);
    var patterns = _Reduce(image, TextScreenPainter.Widen(levels, "VGA"), out var attributes);
    var glyphs = _MakeGlyphs(patterns);
    var font = new byte[_Glyphs * _CellHeight];
    for (var i = 0; i < _Dots * _Glyphs; ++i)
      if (glyphs[i / _Dots][i % _Dots])
        font[i / _CellWidth] |= (byte)(0x80 >> (i % _CellWidth));

    return new(_Assemble(patterns, attributes, glyphs), font, levels);
  }

  /// <summary>Checks a size that has to be whole cells.</summary>
  public static void RequireSize(RawImage image, int minColumns, int maxColumns, int columnStep, string format, int maxCells = TextScreenPainter.MaxCells) {
    var columns = image.Width / _CellWidth;
    if (image.Width % (_CellWidth * columnStep) != 0 || columns < minColumns || columns > maxColumns)
      throw new ArgumentException($"{format} is {(minColumns == maxColumns ? $"{minColumns}" : $"{minColumns} to {maxColumns}")} cells of 8 pixels wide, not {image.Width} pixels.", nameof(image));
    if (image.Height <= 0 || image.Height % _CellHeight != 0 || (long)columns * image.Height / _CellHeight > maxCells)
      throw new ArgumentException($"{format} has rows of 16 pixels and at most {maxCells} cells; {image.Height} pixels do not fit.", nameof(image));
  }

  /// <summary>The colours of the picture in six bits a channel, or 16 that come near them.</summary>
  private static byte[] _ChooseLevels(RawImage image) {
    var bgra = image.ToBgra32();
    var found = ColorQuantizer.Quantize(bgra, image.Width * image.Height, TextScreenPainter.Colors).Palette;
    List<(byte, byte, byte)> colors = [];
    for (var i = 0; i + 2 < found.Length; i += 3) {
      var color = (_Level(found[i]), _Level(found[i + 1]), _Level(found[i + 2]));
      if (!colors.Contains(color))
        colors.Add(color);
    }

    // The darkest first: colour 0 is what a screen shows around the picture.
    var levels = new byte[TextScreenPainter.Colors * 3];
    var at = 0;
    foreach (var (r, g, b) in colors.OrderBy(static c => c.Item1 * 3 + c.Item2 * 6 + c.Item3))
      (levels[at++], levels[at++], levels[at++]) = (r, g, b);

    return levels;
  }

  private static byte _Level(byte value) => (byte)((value * 63 + 127) / 255);

  /// <summary>The pattern of every cell, and its attribute: ground in the high bits, letter in the low ones.</summary>
  private static Pattern[] _Reduce(RawImage image, byte[] palette, out byte[] attributes) {
    var bgra = image.ToBgra32();
    var indices = ColorQuantizer.MapToPalette(bgra, image.Width * image.Height, palette).Indices;
    var columns = image.Width / _CellWidth;
    var patterns = new Pattern[columns * (image.Height / _CellHeight)];
    attributes = new byte[patterns.Length];

    var distances = new int[TextScreenPainter.Colors * TextScreenPainter.Colors];
    for (var i = 0; i < distances.Length; ++i) {
      var (a, b) = Math.DivRem(i, TextScreenPainter.Colors);
      for (var channel = 0; channel < 3; ++channel) {
        var difference = palette[a * 3 + channel] - palette[b * 3 + channel];
        distances[i] += difference * difference;
      }
    }

    Span<int> counts = stackalloc int[TextScreenPainter.Colors];
    for (var cell = 0; cell < patterns.Length; ++cell) {
      var (row, column) = Math.DivRem(cell, columns);
      var corner = row * _CellHeight * image.Width + column * _CellWidth;
      counts.Clear();
      for (var dot = 0; dot < _Dots; ++dot)
        ++counts[indices[corner + dot / _CellWidth * image.Width + dot % _CellWidth]];

      var (ground, letter) = _ChoosePair(counts, distances);
      Pattern pattern = default;
      for (var dot = 0; dot < _Dots; ++dot) {
        var color = indices[corner + dot / _CellWidth * image.Width + dot % _CellWidth] * TextScreenPainter.Colors;
        if (distances[color + letter] < distances[color + ground])
          pattern = pattern.With(dot);
      }

      patterns[cell] = pattern;
      attributes[cell] = (byte)(ground << 4 | letter);
    }

    return patterns;
  }

  /// <summary>The two colours that leave the least error, the more frequent one as the ground.</summary>
  private static (int Ground, int Letter) _ChoosePair(ReadOnlySpan<int> counts, int[] distances) {
    Span<int> present = stackalloc int[TextScreenPainter.Colors];
    var found = 0;
    for (var color = 0; color < counts.Length; ++color)
      if (counts[color] > 0)
        present[found++] = color;

    // A cell of one colour: a letter nobody sees, in light grey or black.
    if (found == 1)
      return (present[0], present[0] == 0 ? 7 : 0);

    var best = (Ground: present[0], Letter: present[1]);
    var least = long.MaxValue;
    for (var i = 0; i < found; ++i)
      for (var k = i + 1; k < found; ++k) {
        var error = 0L;
        foreach (var color in present[..found])
          error += (long)counts[color] * Math.Min(distances[color * TextScreenPainter.Colors + present[i]], distances[color * TextScreenPainter.Colors + present[k]]);
        if (error >= least)
          continue;

        least = error;
        best = (present[i], present[k]);
      }

    return counts[best.Ground] >= counts[best.Letter] ? best : (best.Letter, best.Ground);
  }

  /// <summary>Gives every cell the glyph nearest to its pattern, inverted with swapped colours where that is nearer.</summary>
  private static byte[] _Assemble(Pattern[] patterns, byte[] attributes, Pattern[] glyphs, ReadOnlySpan<byte> reluctant = default) {
    Dictionary<Pattern, (byte Character, bool Inverted)> known = [];
    var cells = new byte[patterns.Length * 2];
    for (var i = 0; i < patterns.Length; ++i) {
      if (!known.TryGetValue(patterns[i], out var match))
        known[patterns[i]] = match = _Nearest(patterns[i], glyphs, reluctant);

      cells[i * 2] = match.Character;
      cells[i * 2 + 1] = patterns[i] == default && glyphs[match.Character] != default
        ? (byte)((attributes[i] >> 4) * 0x11) // no glyph is blank, so the letter takes the colour of the ground
        : match.Inverted ? (byte)(attributes[i] << 4 | attributes[i] >> 4) : attributes[i];
    }

    return cells;
  }

  /// <summary>The nearest glyph; of equal ones the blank, then one that needs no swap, then the first.</summary>
  private static (byte Character, bool Inverted) _Nearest(Pattern pattern, Pattern[] glyphs, ReadOnlySpan<byte> reluctant = default) {
    // Twice the distance, so that a swap costs a little.
    var best = (Character: (byte)_Blank, Inverted: false);
    var least = pattern.DistanceTo(glyphs[_Blank]) * 2;
    for (var i = 0; i < glyphs.Length && least > 0; ++i) {
      var distance = pattern.DistanceTo(glyphs[i]);
      var inverted = distance > _Dots / 2;
      var cost = inverted ? (_Dots - distance) * 2 + 1 : distance * 2;
      if (cost >= least || (cost > 1 && reluctant.Contains((byte)i)))
        continue;

      least = cost;
      best = ((byte)i, inverted);
    }

    return best;
  }

  /// <summary>The different patterns as glyphs, or 256 that come near them.</summary>
  private static Pattern[] _MakeGlyphs(Pattern[] patterns) {
    Dictionary<Pattern, int> counts = [];
    foreach (var pattern in patterns)
      ++CollectionsMarshal.GetValueRefOrAddDefault(counts, pattern.Canonical, out _);

    // A cell of one colour can do without a blank: where that is the one glyph too many, no pattern has to give way.
    if (counts.Count == _Glyphs + 1)
      counts.Remove(default);

    var training = counts.OrderByDescending(static p => p.Value).ThenBy(static p => p.Key).Take(_MaxTraining).ToArray();
    var chosen = training.Take(_Glyphs).Select(static p => p.Key).ToArray();
    if (counts.Count > _Glyphs)
      for (var round = 0; round < _Rounds; ++round)
        _Refine(chosen, training);

    // The blank stays where a blank belongs, and character 1, which costs a run in iCE Draw, is used late.
    var glyphs = new Pattern[_Glyphs];
    Queue<int> free = new([.. Enumerable.Range(0, _Glyphs).Where(static c => c is not (1 or _Blank)), 1]);
    if (!chosen.Contains(default))
      free.Enqueue(_Blank);

    foreach (var glyph in chosen)
      if (glyph != default)
        glyphs[free.Dequeue()] = glyph;

    return glyphs;
  }

  /// <summary>Moves every glyph to the middle of the patterns that are nearest to it.</summary>
  private static void _Refine(Pattern[] glyphs, KeyValuePair<Pattern, int>[] training) {
    var votes = new long[glyphs.Length * _Dots];
    foreach (var (pattern, count) in training) {
      var (character, inverted) = _Nearest(pattern, glyphs);
      var turned = inverted ? pattern.Inverse : pattern;
      for (var dot = 0; dot < _Dots; ++dot)
        votes[character * _Dots + dot] += turned[dot] ? count : -count;
    }

    for (var i = 0; i < glyphs.Length; ++i) {
      Pattern middle = default;
      for (var dot = 0; dot < _Dots; ++dot)
        if (votes[i * _Dots + dot] > 0)
          middle = middle.With(dot);

      glyphs[i] = middle.Canonical;
    }
  }

  /// <summary>The 128 dots of a cell, row by row.</summary>
  private readonly record struct Pattern(ulong Upper, ulong Lower) : IComparable<Pattern> {

    public bool this[int dot] => ((dot < 64 ? this.Upper : this.Lower) >> dot & 1) != 0;

    public Pattern Inverse => new(~this.Upper, ~this.Lower);

    /// <summary>This or its inverse, whichever has the first dot unset.</summary>
    public Pattern Canonical => this[0] ? this.Inverse : this;

    public Pattern With(int dot) => dot < 64 ? this with { Upper = this.Upper | 1UL << dot } : this with { Lower = this.Lower | 1UL << dot };

    public int DistanceTo(Pattern other) => BitOperations.PopCount(this.Upper ^ other.Upper) + BitOperations.PopCount(this.Lower ^ other.Lower);

    public int CompareTo(Pattern other) => (this.Upper, this.Lower).CompareTo((other.Upper, other.Lower));
  }
}
