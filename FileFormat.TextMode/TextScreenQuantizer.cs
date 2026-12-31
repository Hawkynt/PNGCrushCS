using System;
using System.Collections.Generic;

namespace FileFormat.TextMode;

/// <summary>
/// Quantizes an RGB24 pixel grid into a <see cref="TextScreen"/> by picking the best CP437 glyph
/// + 16-colour fg/bg pair per font cell. Operates on a raw byte buffer to stay decoupled from
/// FileFormat.Core — the format wrappers (NFO/ANSI/XBIN) convert their RawImage input first.
/// </summary>
public static class TextScreenQuantizer {

  private const int _Colors = TextPalette.ColorCount;
  private const byte _Blank = 0x20;

  /// <summary>Fits a picture with the glyphs of a font and 16 colours.</summary>
  /// <param name="rgb">The picture, three bytes a pixel.</param>
  /// <param name="width">Its width, whole cells.</param>
  /// <param name="height">Its height, whole cells.</param>
  /// <param name="columns">Cells in a row.</param>
  /// <param name="rows">Rows of cells.</param>
  /// <param name="font">The font, or null for the default one.</param>
  /// <param name="palette">16 colours, or null for those of the EGA.</param>
  /// <param name="groundColors">How many colours, from the first, a ground can have: 16, 8 where the format has no bright grounds.</param>
  /// <param name="missing">Characters that cannot be used.</param>
  /// <param name="reluctant">Characters to use only for cells they fit exactly.</param>
  public static TextScreen FromRgb24(byte[] rgb, int width, int height, int columns, int rows, BitmapFont? font = null, byte[]? palette = null, int groundColors = _Colors, ReadOnlySpan<byte> missing = default, ReadOnlySpan<byte> reluctant = default) {
    if (rgb is null) throw new ArgumentNullException(nameof(rgb));
    font ??= BitmapFont.DefaultVga8x16;
    palette ??= TextPalette.DefaultEga;
    if (palette.Length < 48) throw new ArgumentException("Palette must be ≥ 48 bytes (16 RGB triples).", nameof(palette));
    if (groundColors is < 1 or > _Colors) throw new ArgumentOutOfRangeException(nameof(groundColors));

    var cellW = font.CellWidth;
    var cellH = font.CellHeight;
    if (cellH > 16) throw new ArgumentException($"Quantizer cache assumes cell height ≤ 16 (got {cellH}).", nameof(font));
    if (columns * cellW != width || rows * cellH != height)
      throw new ArgumentException($"Image dimensions {width}×{height} don't match {columns}×{rows} cells of {cellW}×{cellH}.", nameof(rgb));
    if (rgb.Length < width * height * 3)
      throw new ArgumentException($"RGB buffer too small ({rgb.Length} bytes) for {width}×{height}.", nameof(rgb));

    var fitter = new Fitter(font, palette, groundColors, missing, reluctant);
    var cells = new TextCell[columns * rows];
    for (var row = 0; row < rows; ++row)
      for (var col = 0; col < columns; ++col)
        cells[row * columns + col] = fitter.Fit(rgb, width, (row * cellH * width + col * cellW) * 3);

    return new TextScreen {
      ColumnCount = columns,
      RowCount = rows,
      Cells = cells,
      Palette = palette,
      Font = font,
    };
  }

  /// <summary>What stays the same from cell to cell of one picture.</summary>
  private sealed class Fitter {

    private readonly int _cellWidth;
    private readonly int _cellHeight;
    private readonly int _groundColors;
    private readonly byte[] _reluctant;
    private readonly byte[] _palette;
    private readonly byte[] _snapped;
    private readonly (ulong Upper, ulong Lower)[] _glyphs = new (ulong, ulong)[256];

    /// <summary>How far apart two colours of the palette are.</summary>
    private readonly int[] _distances = new int[_Colors * _Colors];

    /// <summary>
    /// The glyph for every pattern seen, with and without the choice to swap the colours. Real NFO/ANSI art repeats the
    /// same cells massively (spaces, full blocks, half blocks, runs of one box character), so most cells are found here.
    /// </summary>
    private readonly Dictionary<(ulong, ulong, bool), (byte Glyph, bool Inverted)> _known = new();

    public Fitter(BitmapFont font, byte[] palette, int groundColors, ReadOnlySpan<byte> missing, ReadOnlySpan<byte> reluctant) {
      this._cellWidth = font.CellWidth;
      this._cellHeight = font.CellHeight;
      this._groundColors = groundColors;
      this._reluctant = reluctant.ToArray();
      this._palette = palette;
      this._snapped = new byte[font.CellWidth * font.CellHeight];

      var visible = (byte)(0xFF << (8 - font.CellWidth));
      for (var i = 0; i < 256 * font.CellHeight; ++i)
        _Put(ref this._glyphs[i / font.CellHeight], i % font.CellHeight, (byte)(font.GlyphData[i] & visible));

      // A second blank is never the nearest glyph, the first is asked before it.
      foreach (var character in missing)
        this._glyphs[character] = this._glyphs[_Blank];

      for (var i = 0; i < this._distances.Length; ++i)
        this._distances[i] = this._Distance(i / _Colors, palette[i % _Colors * 3], palette[i % _Colors * 3 + 1], palette[i % _Colors * 3 + 2]);
    }

    /// <summary>Fits the cell whose first byte is at a place of the picture.</summary>
    public TextCell Fit(byte[] rgb, int width, int corner) {
      Span<int> counts = stackalloc int[_Colors];
      counts.Clear();
      for (var i = 0; i < this._snapped.Length; ++i) {
        var at = corner + (i / this._cellWidth * width + i % this._cellWidth) * 3;
        ++counts[this._snapped[i] = this._Closest(rgb[at], rgb[at + 1], rgb[at + 2])];
      }

      var (ground, letter) = this._ChoosePair(counts);
      (ulong Upper, ulong Lower) pattern = default;
      for (var y = 0; y < this._cellHeight; ++y) {
        byte bits = 0;
        for (var x = 0; x < this._cellWidth; ++x) {
          var color = this._snapped[y * this._cellWidth + x] * _Colors;
          if (this._distances[color + letter] < this._distances[color + ground])
            bits |= (byte)(0x80 >> x);
        }

        _Put(ref pattern, y, bits);
      }

      // A cell of one colour has a letter nobody sees, in light grey or black.
      if (pattern == default)
        letter = ground == 0 ? 7 : 0;

      var canSwap = letter < this._groundColors;
      var key = (pattern.Upper, pattern.Lower, canSwap);
      if (!this._known.TryGetValue(key, out var match))
        this._known[key] = match = this._Nearest(pattern, canSwap);

      return match.Inverted ? new(match.Glyph, (byte)ground, (byte)letter) : new(match.Glyph, (byte)letter, (byte)ground);
    }

    private byte _Closest(byte r, byte g, byte b) {
      var best = 0;
      var least = int.MaxValue;
      for (var i = 0; i < _Colors && least > 0; ++i) {
        var distance = this._Distance(i, r, g, b);
        if (distance < least)
          (least, best) = (distance, i);
      }

      return (byte)best;
    }

    private int _Distance(int color, byte r, byte g, byte b) {
      var dr = this._palette[color * 3] - r;
      var dg = this._palette[color * 3 + 1] - g;
      var db = this._palette[color * 3 + 2] - b;
      return dr * dr + dg * dg + db * db;
    }

    /// <summary>The ground and letter colour that leave the least error, of equal pairs the one with the most frequent ground.</summary>
    private (int Ground, int Letter) _ChoosePair(ReadOnlySpan<int> counts) {
      var best = (Ground: 0, Letter: 0);
      var least = long.MaxValue;
      for (var ground = 0; ground < this._groundColors; ++ground)
        for (var letter = 0; letter < _Colors; ++letter) {
          if (counts[letter] == 0)
            continue;

          var error = 0L;
          for (var color = 0; color < _Colors && error <= least; ++color)
            if (counts[color] > 0)
              error += (long)counts[color] * Math.Min(this._distances[color * _Colors + ground], this._distances[color * _Colors + letter]);
          if (error > least || error == least && counts[ground] <= counts[best.Ground])
            continue;

          least = error;
          best = (ground, letter);
        }

      return best;
    }

    /// <summary>The nearest glyph, inverted where that is nearer; of equal ones the blank, then one that needs no swap.</summary>
    private (byte Glyph, bool Inverted) _Nearest((ulong Upper, ulong Lower) pattern, bool canSwap) {
      // Twice the distance, so that a swap costs a little.
      var best = (Glyph: _Blank, Inverted: false);
      var least = _DistanceBetween(pattern, this._glyphs[_Blank]) * 2;
      for (var i = 0; i < this._glyphs.Length && least > 0; ++i) {
        var distance = _DistanceBetween(pattern, this._glyphs[i]);
        var inverted = canSwap && distance > this._snapped.Length / 2;
        var cost = inverted ? (this._snapped.Length - distance) * 2 + 1 : distance * 2;
        if (cost < least && (cost <= 1 || Array.IndexOf(this._reluctant, (byte)i) < 0))
          (least, best) = (cost, ((byte)i, inverted));
      }

      return best;
    }

    private static void _Put(ref (ulong Upper, ulong Lower) pattern, int row, byte bits) {
      if (row < 8)
        pattern.Upper |= (ulong)bits << (row * 8);
      else
        pattern.Lower |= (ulong)bits << ((row - 8) * 8);
    }

    private static int _DistanceBetween((ulong Upper, ulong Lower) a, (ulong Upper, ulong Lower) b)
      => _PopCount(a.Upper ^ b.Upper) + _PopCount(a.Lower ^ b.Lower);

    /// <summary>Counts the bits set, by sums of ever wider fields; netstandard2.0 has no function for it.</summary>
    private static int _PopCount(ulong value) {
      value -= value >> 1 & 0x5555555555555555;
      value = (value & 0x3333333333333333) + (value >> 2 & 0x3333333333333333);
      value = value + (value >> 4) & 0x0F0F0F0F0F0F0F0F;
      return (int)(value * 0x0101010101010101 >> 56);
    }
  }
}
