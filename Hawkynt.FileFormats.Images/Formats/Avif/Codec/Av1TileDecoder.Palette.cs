using System;
using System.Numerics;

namespace FileFormat.Avif.Codec;

/// <summary>Palette mode: AV1 5.11.46 to 5.11.50 and the prediction of 7.11.4.</summary>
internal sealed partial class Av1TileDecoder {

  private const int _PALETTE_MAX_SIZE = 8;
  private const int _COLOR_MAP_STRIDE = 64;

  /// <summary>Palette_Color_Context, by the hash of the neighbours' scores; -1 cannot occur.</summary>
  private static readonly sbyte[] _PALETTE_COLOR_CONTEXT = [-1, -1, 0, -1, -1, 4, 3, 2, 1];

  private readonly ushort[][] _palette = [
    new ushort[_PALETTE_MAX_SIZE], new ushort[_PALETTE_MAX_SIZE], new ushort[_PALETTE_MAX_SIZE],
  ];
  private readonly byte[] _colorMapY = new byte[_COLOR_MAP_STRIDE * 64];
  private readonly byte[] _colorMapUv = new byte[_COLOR_MAP_STRIDE * 64];

  private void _ReadPaletteModeInfo() {
    var sizeContext = Av1StructureTables.MiSizeWideLog2[(int)this._miSize]
      + Av1StructureTables.MiSizeHighLog2[(int)this._miSize] - 2;

    if (this._yMode == Av1PredictionMode.DcPred) {
      var context = (this._above.PaletteSizeY > 0 ? 1 : 0) + (this._left.PaletteSizeY > 0 ? 1 : 0);
      if (this._reader.ReadFlag(this._cdf.PaletteYMode, (sizeContext * 3 + context) * 3)) {
        var size = 2 + this._reader.ReadSymbol(this._cdf.PaletteYSize, sizeContext * 8, _PALETTE_MAX_SIZE - 1);
        this._ReadPaletteColors(this._palette[0].AsSpan(0, size), 0);
        this._block.PaletteSizeY = (byte)size;
        this._block.PaletteColorsY = this._palette[0].AsSpan(0, size).ToArray();
      }
    }

    if (!this._hasChroma || this._uvMode != Av1PredictionMode.DcPred
        || !this._reader.ReadFlag(this._cdf.PaletteUvMode, this._block.PaletteSizeY > 0 ? 3 : 0))
      return;

    var chromaSize = 2 + this._reader.ReadSymbol(this._cdf.PaletteUvSize, sizeContext * 8, _PALETTE_MAX_SIZE - 1);
    this._ReadPaletteColors(this._palette[1].AsSpan(0, chromaSize), 1);
    this._block.PaletteSizeUv = (byte)chromaSize;
    this._block.PaletteColorsU = this._palette[1].AsSpan(0, chromaSize).ToArray();
    this._ReadPaletteColorsV(this._palette[2].AsSpan(0, chromaSize));
  }

  /// <summary>Reads the luma or U colours: some from the cache, the others by rising differences.</summary>
  private void _ReadPaletteColors(Span<ushort> colors, int plane) {
    Span<ushort> cache = stackalloc ushort[2 * _PALETTE_MAX_SIZE];
    var cacheSize = this._GetPaletteCache(plane, cache);
    var index = 0;
    for (var i = 0; i < cacheSize && index < colors.Length; ++i)
      if (this._reader.ReadLiteralBit() != 0)
        colors[index++] = cache[i];

    if (index < colors.Length)
      colors[index++] = (ushort)this._reader.ReadLiteral(this._bitDepth);

    if (index < colors.Length) {
      // Luma colours differ by one at least, so one less is coded.
      var least = plane == 0 ? 1 : 0;
      var bits = this._bitDepth - 3 + (int)this._reader.ReadLiteral(2);
      var maximum = (1 << this._bitDepth) - 1;
      for (; index < colors.Length; ++index) {
        var delta = (int)this._reader.ReadLiteral(bits) + least;
        colors[index] = (ushort)Math.Min(colors[index - 1] + delta, maximum);
        bits = Math.Min(bits, _CeilLog2(maximum + 1 - colors[index] - least));
      }
    }

    colors.Sort();
  }

  private void _ReadPaletteColorsV(Span<ushort> colors) {
    if (this._reader.ReadLiteralBit() == 0) {
      foreach (ref var color in colors)
        color = (ushort)this._reader.ReadLiteral(this._bitDepth);
      return;
    }

    var bits = this._bitDepth - 4 + (int)this._reader.ReadLiteral(2);
    var mask = (1 << this._bitDepth) - 1;
    colors[0] = (ushort)this._reader.ReadLiteral(this._bitDepth);
    for (var i = 1; i < colors.Length; ++i) {
      var delta = (int)this._reader.ReadLiteral(bits);
      if (delta != 0 && this._reader.ReadLiteralBit() != 0)
        delta = -delta;
      colors[i] = (ushort)((colors[i - 1] + delta) & mask);
    }
  }

  private static int _CeilLog2(int value) => value < 2 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)(value - 1));

  /// <summary>AV1 5.11.46 get_palette_cache(): the neighbours' colours in rising order, each once.</summary>
  private int _GetPaletteCache(int plane, Span<ushort> cache) {
    ReadOnlySpan<ushort> above = (this._miRow & 15) == 0 || !this._availU ? default
      : plane == 0 ? this._above.PaletteColorsY : this._above.PaletteColorsU;
    ReadOnlySpan<ushort> left = !this._availL ? default
      : plane == 0 ? this._left.PaletteColorsY : this._left.PaletteColorsU;

    var count = 0;
    while (above.Length > 0 || left.Length > 0) {
      ushort color;
      if (left.Length == 0 || (above.Length > 0 && above[0] <= left[0])) {
        color = above[0];
        above = above[1..];
      } else {
        color = left[0];
        left = left[1..];
      }

      if (count == 0 || cache[count - 1] != color)
        cache[count++] = color;
    }

    return count;
  }

  /// <summary>AV1 5.11.49 palette_tokens().</summary>
  private void _ReadPaletteTokens() {
    if (this._block.PaletteSizeY == 0 && this._block.PaletteSizeUv == 0)
      return;

    var width = this._bw4 * _MI_SIZE;
    var height = this._bh4 * _MI_SIZE;
    var visibleWidth = Math.Min(width, (this._miCols - this._miCol) * _MI_SIZE);
    var visibleHeight = Math.Min(height, (this._miRows - this._miRow) * _MI_SIZE);
    if (this._block.PaletteSizeY > 0)
      this._ReadColorMap(this._colorMapY, this._block.PaletteSizeY, this._cdf.PaletteYColor, width, height, visibleWidth, visibleHeight);
    if (this._block.PaletteSizeUv == 0)
      return;

    width >>= this._subX;
    height >>= this._subY;
    visibleWidth >>= this._subX;
    visibleHeight >>= this._subY;
    if (width < 4) {
      width += 2;
      visibleWidth += 2;
    }

    if (height < 4) {
      height += 2;
      visibleHeight += 2;
    }

    this._ReadColorMap(this._colorMapUv, this._block.PaletteSizeUv, this._cdf.PaletteUvColor, width, height, visibleWidth, visibleHeight);
  }

  /// <summary>Reads the visible indices along the diagonals and repeats the last ones outside the frame.</summary>
  private void _ReadColorMap(
    byte[] map, int size, ushort[][] cdfs, int width, int height, int visibleWidth, int visibleHeight
  ) {
    var cdf = cdfs[size - 2];
    Span<byte> order = stackalloc byte[_PALETTE_MAX_SIZE];
    map[0] = (byte)this._reader.ReadNs((uint)size);
    for (var i = 1; i < visibleHeight + visibleWidth - 1; ++i)
      for (var j = Math.Min(i, visibleWidth - 1); j >= Math.Max(0, i - visibleHeight + 1); --j) {
        var context = _GetColorContext(map, i - j, j, size, order);
        map[(i - j) * _COLOR_MAP_STRIDE + j] = order[this._reader.ReadSymbol(cdf, context * (size + 1), size)];
      }

    for (var row = 0; row < visibleHeight; ++row)
      map.AsSpan(row * _COLOR_MAP_STRIDE + visibleWidth, width - visibleWidth)
        .Fill(map[row * _COLOR_MAP_STRIDE + visibleWidth - 1]);
    for (var row = visibleHeight; row < height; ++row)
      map.AsSpan((visibleHeight - 1) * _COLOR_MAP_STRIDE, width).CopyTo(map.AsSpan(row * _COLOR_MAP_STRIDE));
  }

  /// <summary>AV1 5.11.50 get_palette_color_context(): orders the colours by how much the three
  /// neighbours use them.</summary>
  private static int _GetColorContext(byte[] map, int row, int col, int size, Span<byte> order) {
    Span<int> scores = stackalloc int[_PALETTE_MAX_SIZE];
    scores.Clear();
    for (var i = 0; i < order.Length; ++i)
      order[i] = (byte)i;

    var position = row * _COLOR_MAP_STRIDE + col;
    if (col > 0)
      scores[map[position - 1]] += 2;
    if (row > 0 && col > 0)
      ++scores[map[position - _COLOR_MAP_STRIDE - 1]];
    if (row > 0)
      scores[map[position - _COLOR_MAP_STRIDE]] += 2;

    for (var i = 0; i < 3; ++i) {
      var best = i;
      for (var j = i + 1; j < size; ++j)
        if (scores[j] > scores[best])
          best = j;

      var score = scores[best];
      var color = order[best];
      for (var k = best; k > i; --k) {
        scores[k] = scores[k - 1];
        order[k] = order[k - 1];
      }

      scores[i] = score;
      order[i] = color;
    }

    return _PALETTE_COLOR_CONTEXT[scores[0] + scores[1] * 2 + scores[2] * 2];
  }

  /// <summary>AV1 7.11.4: replaces indices by colours; <paramref name="x"/> and <paramref name="y"/>
  /// place the transform block in its block, in 4x4 units.</summary>
  private void _PredictPalette(int plane, int startX, int startY, int x, int y, int width, int height) {
    var palette = this._palette[plane];
    var map = plane == 0 ? this._colorMapY : this._colorMapUv;
    var samples = this._frame.Planes[plane];
    var stride = this._frame.Strides[plane];
    for (var i = 0; i < height; ++i) {
      var source = map.AsSpan((y * 4 + i) * _COLOR_MAP_STRIDE + x * 4, width);
      var target = samples.AsSpan((startY + i) * stride + startX, width);
      for (var j = 0; j < target.Length; ++j)
        target[j] = (short)palette[source[j]];
    }
  }
}
