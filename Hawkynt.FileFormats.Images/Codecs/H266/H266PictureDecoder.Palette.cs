using System;
using System.IO;
using Ctx = FileFormat.Codecs.H266.H266Contexts;

namespace FileFormat.Codecs.H266;

/// <summary>Palette mode (clauses 7.3.11.6 and 8.4.5.3).</summary>
internal sealed partial class H266PictureDecoder {

  private const int _MAX_PALETTE = 63;

  private readonly int[] _paletteSize = new int[3];
  private readonly ushort[][] _palettePredictor = [new ushort[_MAX_PALETTE], new ushort[_MAX_PALETTE], new ushort[_MAX_PALETTE]];
  private readonly ushort[][] _palette = [new ushort[_MAX_PALETTE], new ushort[_MAX_PALETTE], new ushort[_MAX_PALETTE]];
  private readonly byte[] _paletteIndices = new byte[64 * 64];
  private readonly bool[] _isPaletteCopied = new bool[64 * 64];

  private void _ReadPalette() {
    var cu = this._cu;
    var cabac = this._cabac;
    var isSingle = cu.Tree == H266Tree.Single;
    var isLocal = !isSingle && !this._HasDualTree;
    var first = cu.HasLuma ? 0 : 1;
    var end = cu.Tree == H266Tree.Luma ? 1 : this._chromaCount;
    var limit = isSingle ? 31 : 15;

    var unit = cu.AddUnit(cu.X, cu.Y, cu.Width, cu.Height);
    this._AddBlocks(unit, cu.X, cu.Y, cu.Width, cu.Height, end > 1);
    var size = this._ReadPaletteEntries(first, end, limit, isLocal);
    var hasEscapes = size == 0 || cabac.Bypass() != 0;
    var largest = size - 1 + (hasEscapes ? 1 : 0);
    var isTransposed = largest > 0 && cabac.Flag(Ctx.PaletteTransposeFlag);
    if (cu.HasLuma)
      this._ReadLumaQp(cu.X, cu.Y, hasEscapes && this._pps.HasCuQpDelta && !this._hasQpDelta);

    if (end > 1) {
      this._ReadChromaQpOffset(hasEscapes);
      this._FindChromaQp();
    }

    for (var i = 0; i < unit.BlockCount; ++i) {
      var block = unit.Blocks[i];
      block.Offset = this._coefficientCount;
      this._coefficientCount += block.Width * block.Height;
    }

    this._ReadPaletteSamples(unit, size, largest, hasEscapes, isTransposed);
  }

  private int _ReadPaletteEntries(int first, int end, int limit, bool isLocal) {
    var cabac = this._cabac;
    var predictorSize = this._paletteSize[first];
    Span<bool> isReused = stackalloc bool[_MAX_PALETTE];
    isReused.Clear();
    var (from, to) = isLocal ? (0, this._chromaCount) : (first, end);
    var count = 0;
    for (var i = 0; i < predictorSize && count < limit; ++i) {
      var run = cabac.ExpGolomb(0, predictorSize - i);
      if (run == 1)
        break;

      if (run > 1)
        i += run - 1;

      if (i >= predictorSize)
        throw new InvalidDataException(_BROKEN);

      isReused[i] = true;
      for (var c = from; c < to; ++c)
        this._palette[c][count] = this._palettePredictor[c][i];

      ++count;
    }

    var size = count + (count < limit ? cabac.ExpGolomb(0, limit - count) : 0);
    for (var c = from; c < to; ++c)
      for (var i = count; i < size; ++i)
        this._palette[c][i] = (ushort)(c >= first && c < end ? cabac.Bypass(this._bitDepth) : 1 << (this._bitDepth - 1));

    // The palette, then what it did not use of the old predictor.
    var largest = this._cu.Tree != H266Tree.Single && !isLocal ? _MAX_PALETTE >> 1 : _MAX_PALETTE;
    for (var c = from; c < to; ++c) {
      var entries = this._palette[c];
      var predictor = this._palettePredictor[c];
      var next = size;
      for (var i = 0; i < predictorSize && next < largest; ++i)
        if (!isReused[i])
          entries[next++] = predictor[i];

      entries.AsSpan(0, next).CopyTo(predictor);
      this._paletteSize[c] = next;
    }

    return size;
  }

  private void _ReadPaletteSamples(H266TransformUnit unit, int size, int largest, bool hasEscapes, bool isTransposed) {
    var cabac = this._cabac;
    var width = unit.Blocks[0].Width;
    var height = unit.Blocks[0].Height;
    var isCopied = this._isPaletteCopied;
    var indices = this._paletteIndices;
    var (lineSize, step, lineStep) = isTransposed ? (height, width, 1) : (width, 1, width);
    var previous = 0;
    var isAdjusted = false;
    Span<bool> isRunning = stackalloc bool[16];
    for (var from = 0; from < width * height; from += 16) {
      var to = Math.Min(from + 16, width * height);
      isRunning.Clear();
      for (var i = from; i < to; ++i) {
        isCopied[i] = false;
        if (i > 0 && largest > 0) {
          var distance = Math.Min(i - previous - 1, 4);
          ReadOnlySpan<byte> contexts = [0, 1, 2, 3, 4, 5, 6, 6, 7, 7];
          isRunning[i - from] = cabac.Flag(Ctx.RunCopyFlag + contexts[isCopied[i - 1] ? 5 + distance : distance]);
        }

        if (largest > 0 && !isRunning[i - from]) {
          if (i >= lineSize && !isCopied[i - 1])
            isCopied[i] = cabac.Flag(Ctx.CopyAbovePaletteIndicesFlag);

          previous = i;
        } else if (i > 0)
          isCopied[i] = isCopied[i - 1];
      }

      for (var i = from; i < to; ++i) {
        var at = _PlaceOf(i);
        if (isCopied[i]) {
          indices[at] = indices[at - lineStep];
          continue;
        }

        if (largest <= 0 || isRunning[i - from]) {
          indices[at] = i > 0 ? indices[_PlaceOf(i - 1)] : (byte)0;
          continue;
        }

        var limit = largest - (isAdjusted ? 1 : 0);
        var index = limit > 0 ? cabac.TruncatedBinary(limit) : 0;
        if (i > 0 && index >= (isCopied[i - 1] ? indices[at - lineStep] : indices[_PlaceOf(i - 1)]))
          ++index;

        isAdjusted = true;
        indices[at] = (byte)index;
      }

      for (var c = 0; c < unit.BlockCount; ++c) {
        var block = unit.Blocks[c];
        var component = block.Component;
        var shiftX = this._ShiftX(component) - this._ShiftX(unit.Blocks[0].Component);
        var shiftY = this._ShiftY(component) - this._ShiftY(unit.Blocks[0].Component);
        var qp = Math.Max(this._sps.MinQpPrimeTs, component == 0 ? this._cu.Qp[0] + this._sps.QpBdOffset : this._cu.Qp[component]);
        var scale = (long)_LEVEL_SCALES[qp % 6] << (qp / 6);
        for (var i = from; i < to; ++i) {
          var at = _PlaceOf(i);
          var x = at % width;
          var y = at / width;
          if ((x & shiftX) != 0 || (y & shiftY) != 0)
            continue;

          var index = indices[at];
          this._coefficients[block.Offset + (y >> shiftY) * block.Width + (x >> shiftX)] = hasEscapes && index == size
            ? (int)Math.Clamp((cabac.ExpGolomb(5, this._sampleMaximum) * scale + 32) >> 6, 0, this._sampleMaximum)
            : this._palette[component][index];
        }
      }
    }

    return;

    // The traverse scan runs back and forth (clause 6.5.3).
    int _PlaceOf(int position) {
      var line = position / lineSize;
      var inside = position % lineSize;
      return line * lineStep + ((line & 1) != 0 ? lineSize - 1 - inside : inside) * step;
    }
  }
}
