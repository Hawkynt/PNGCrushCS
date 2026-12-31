using System;
using System.Threading.Tasks;

namespace FileFormat.Codecs.H266;

/// <summary>The in-loop filters over a whole picture (clause 8.8).</summary>
internal sealed partial class H266PictureDecoder {

  private readonly ushort[][] _unfiltered = [[], [], []];

  /// <summary>Runs the filters once every slice is decoded; coding tree blocks that never came stay as they are.</summary>
  internal void Finish() {
    var rows = this._pps.HeightInCtbs;
    var columns = this._pps.WidthInCtbs;
    if (this._lumaMapping != null)
      Parallel.For(0, rows, this._UnmapLuma);

    Parallel.For(0, rows, row => this._Deblock(0, row));
    Parallel.For(0, columns, column => this._Deblock(1, column));
    if (this._sps.HasSao && this._Remember(this._IsOffset))
      Parallel.For(0, rows, this._OffsetRow);

    if (!this._sps.HasAlf || !this._Remember(this._IsAdaptivelyFiltered))
      return;

    Parallel.For(
      0, rows, () => new AlfScratch(),
      (row, _, scratch) => {
        for (var column = 0; column < columns; ++column)
          this._FilterAdaptively(column, row, scratch);

        return scratch;
      },
      static _ => { });
  }

  /// <summary>Copies the components a filter changes, which reads the samples from before it.</summary>
  private bool _Remember(Func<int, int, bool> isNeeded) {
    var result = false;
    for (var component = 0; component < this._chromaCount; ++component) {
      var isChanged = false;
      for (var ctb = 0; ctb < this._sliceOf.Length && !isChanged; ++ctb)
        isChanged = isNeeded(ctb, component);

      if (!isChanged)
        continue;

      result = true;
      var plane = this._picture.Planes[component];
      if (this._unfiltered[component].Length != plane.Length)
        this._unfiltered[component] = new ushort[plane.Length];

      plane.CopyTo(this._unfiltered[component], 0);
    }

    return result;
  }

  private void _UnmapLuma(int row) {
    var stride = this._picture.Widths[0];
    var top = row << this._ctbLog2;
    var height = Math.Min(this._sps.CtbSize, this._pps.Height - top);
    var table = this._lumaMapping!.Inverse;
    for (var column = 0; column < this._pps.WidthInCtbs; ++column) {
      if (this._sliceOf[row * this._pps.WidthInCtbs + column] is not { Header.HasLumaMapping: true })
        continue;

      var left = column << this._ctbLog2;
      var width = Math.Min(this._sps.CtbSize, this._pps.Width - left);
      for (var y = 0; y < height; ++y)
        foreach (ref var sample in this._picture.Planes[0].AsSpan((top + y) * stride + left, width))
          sample = table[sample];
    }
  }

  /// <summary>Whether a filter may read from a neighbouring coding tree block.</summary>
  private bool _CanReach(int column, int row, int columnStep, int rowStep) {
    var pps = this._pps;
    var otherColumn = column + columnStep;
    var otherRow = row + rowStep;
    if (otherColumn < 0 || otherRow < 0 || otherColumn >= pps.WidthInCtbs || otherRow >= pps.HeightInCtbs)
      return false;

    var slice = this._sliceOf[row * pps.WidthInCtbs + column]!;
    var other = this._sliceOf[otherRow * pps.WidthInCtbs + otherColumn];
    if (other == null)
      return false;

    if (other != slice) {
      if (!pps.IsFilteredAcrossSlices)
        return false;

      var subpicture = slice.Header.Subpicture;
      if (subpicture != other.Header.Subpicture && !this._sps.IsSubpictureFilteredAcross[subpicture])
        return false;
    }

    return pps.IsFilteredAcrossTiles
      || (pps.ColumnOf[column] == pps.ColumnOf[otherColumn] && pps.RowOf[row] == pps.RowOf[otherRow]);
  }

  // ---- Sample adaptive offset (clause 8.8.4) ----

  private bool _IsOffset(int ctb, int component) => this._sliceOf[ctb] != null && this._sao[ctb].Type[component] != 0;

  private void _OffsetRow(int row) {
    for (var column = 0; column < this._pps.WidthInCtbs; ++column)
    for (var component = 0; component < this._chromaCount; ++component) {
      var ctb = row * this._pps.WidthInCtbs + column;
      if (!this._IsOffset(ctb, component))
        continue;

      var shiftX = this._ShiftX(component);
      var shiftY = this._ShiftY(component);
      var x = column << this._ctbLog2 >> shiftX;
      var y = row << this._ctbLog2 >> shiftY;
      var width = Math.Min(this._sps.CtbSize >> shiftX, this._picture.Widths[component] - x);
      var height = Math.Min(this._sps.CtbSize >> shiftY, this._picture.Heights[component] - y);
      ref readonly var sao = ref this._sao[ctb];
      if (sao.Type[component] == H266SaoBlock.Band)
        this._OffsetBands(sao, component, x, y, width, height);
      else
        this._OffsetEdges(sao, component, column, row, x, y, width, height);
    }
  }

  private void _OffsetBands(in H266SaoBlock sao, int component, int x, int y, int width, int height) {
    Span<int> offsets = stackalloc int[32];
    offsets.Clear();
    for (var i = 0; i < 4; ++i)
      offsets[(sao.Class[component] + i) & 31] = sao.Offsets[4 * component + i];

    var shift = this._bitDepth - 5;
    var stride = this._picture.Widths[component];
    for (var row = 0; row < height; ++row)
      foreach (ref var sample in this._picture.Planes[component].AsSpan((y + row) * stride + x, width))
        sample = (ushort)H266Math.ClipSample(sample + offsets[sample >> shift], this._sampleMaximum);
  }

  private void _OffsetEdges(in H266SaoBlock sao, int component, int column, int row, int x, int y, int width, int height) {
    var (stepX, stepY) = sao.Class[component] switch {
      0 => (-1, 0),
      1 => (0, -1),
      2 => (-1, -1),
      _ => (1, -1),
    };
    Span<bool> canReach = stackalloc bool[9];
    for (var i = 0; i < 9; ++i)
      canReach[i] = i == 4 || this._CanReach(column, row, i % 3 - 1, i / 3 - 1);

    // The coded offsets are for valleys, half valleys, half peaks and peaks.
    Span<int> offsets = [
      sao.Offsets[4 * component], sao.Offsets[4 * component + 1], 0, sao.Offsets[4 * component + 2], sao.Offsets[4 * component + 3],
    ];
    var stride = this._picture.Widths[component];
    var source = this._unfiltered[component];
    var target = this._picture.Planes[component];
    var distance = stepY * stride + stepX;
    var shiftX = this._ShiftX(component);
    var shiftY = this._ShiftY(component);
    for (var j = 0; j < height; ++j) {
      if (stepY != 0 && _IsNearBoundary(this._header.HorizontalBoundaries, y + j, shiftY))
        continue;

      for (var part = 0; part < 3; ++part) {
        var (from, to) = part switch { 0 => (0, 1), 1 => (1, width - 1), _ => (width - 1, width) };
        if (!canReach[_Place(from + stepX, j + stepY)] || !canReach[_Place(from - stepX, j - stepY)])
          continue;

        var at = (y + j) * stride + x;
        for (var i = from; i < to; ++i) {
          int sample = source[at + i];
          var kind = 2 + H266Math.Sign(sample - source[at + i + distance]) + H266Math.Sign(sample - source[at + i - distance]);
          target[at + i] = (ushort)H266Math.ClipSample(sample + offsets[kind], this._sampleMaximum);
        }
      }

      if (stepX == 0)
        continue;

      foreach (var boundary in this._header.VerticalBoundaries)
        for (var i = (boundary >> shiftX) - 1; i <= boundary >> shiftX; ++i)
          if (i >= x && i < x + width)
            target[(y + j) * stride + i] = source[(y + j) * stride + i];
    }

    return;

    int _Place(int i, int j) => (j < 0 ? 0 : j >= height ? 6 : 3) + (i < 0 ? 0 : i >= width ? 2 : 1);

    static bool _IsNearBoundary(int[] boundaries, int position, int shift) {
      foreach (var boundary in boundaries)
        if (position == boundary >> shift || position + 1 == boundary >> shift)
          return true;

      return false;
    }
  }
}
