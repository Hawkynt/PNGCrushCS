using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FileFormat.Avif.Codec;

/// <summary>Where a block is read from in one plane of a reference picture.</summary>
/// <param name="Samples">The plane.</param>
/// <param name="Stride">Samples from one row to the next.</param>
/// <param name="LastX">Rightmost column that may be read; those behind it repeat it.</param>
/// <param name="LastY">Lowest row that may be read.</param>
internal readonly record struct Av1ReferencePlane(short[] Samples, int Stride, int LastX, int LastY);

/// <summary>The block inter prediction process of AV1 7.11.3.4: two passes of eight tap filters.</summary>
internal sealed class Av1InterPrediction {

  /// <summary>Row stride of every prediction buffer. It leaves room for whole vectors behind a block.</summary>
  public const int Stride = 128 + 16;

  /// <summary>Elements of a prediction buffer.</summary>
  public const int BufferSize = Stride * 128;

  private const int _TAPS = 8;
  private const int _EDGE_STRIDE = 128 + _TAPS + 40;
  private const int _SCALED_ROWS = 2 * 128 + 2 * _TAPS;

  private readonly short[] _edge = new short[_EDGE_STRIDE * (128 + _TAPS + 1)];
  private readonly int[] _intermediate = new int[Stride * _SCALED_ROWS];

  /// <summary>
  /// Predicts a block from a reference of the same size. The position is in sixteenths of a sample;
  /// the results carry the bits the two rounding steps leave.
  /// </summary>
  public void Predict(
    in Av1ReferencePlane reference, int x16, int y16, int width, int height,
    int filterX, int filterY, int round0, int round1, int[] target
  ) {
    var x = (x16 >> 4) - 3;
    var y = (y16 >> 4) - 3;
    var fractionX = x16 & 15;
    var fractionY = y16 & 15;
    ReadOnlySpan<short> source = reference.Samples;
    int stride;
    int start;
    if (x >= 0 && y >= 0 && x + width + _TAPS - 1 <= reference.LastX && y + height + _TAPS - 1 <= reference.LastY) {
      stride = reference.Stride;
      start = y * stride + x;
    } else {
      this._CopyClamped(reference, x, y, width + _TAPS, height + _TAPS);
      source = this._edge;
      stride = _EDGE_STRIDE;
      start = 0;
    }

    if ((fractionX | fractionY) == 0) {
      _Copy(source, start + 3 * stride + 3, stride, width, height, 14 - round0 - round1, target);
      return;
    }

    var horizontal = _GetFilter(filterX, width, fractionX);
    var vertical = _GetFilter(filterY, height, fractionY);
    if (fractionY == 0) {
      // The vertical filter only multiplies by 128 here, so both roundings can follow each other.
      _FilterRows(source, start + 3 * stride, stride, width, height, horizontal, round0, target);
      _Rescale(target, width, height, round1 - 7);
      return;
    }

    var intermediate = this._intermediate;
    if (fractionX == 0)
      _Copy(source, start + 3, stride, width, height + _TAPS - 1, 7 - round0, intermediate);
    else
      _FilterRows(source, start, stride, width, height + _TAPS - 1, horizontal, round0, intermediate);
    _FilterColumns(intermediate, width, height, vertical, round1, target);
  }

  /// <summary>Predicts from a reference of another size; positions and steps have ten fractional bits.</summary>
  public void PredictScaled(
    in Av1ReferencePlane reference, int startX, int startY, int stepX, int stepY, int width, int height,
    int filterX, int filterY, int round0, int round1, int[] target
  ) {
    var rows = (((height - 1) * stepY + (1 << 10) - 1) >> 10) + _TAPS;
    var intermediate = this._intermediate;
    for (var r = 0; r < rows; ++r) {
      var row = Math.Clamp((startY >> 10) + r - 3, 0, reference.LastY) * reference.Stride;
      for (var c = 0; c < width; ++c) {
        var position = startX + stepX * c;
        var filter = _GetFilter(filterX, width, (position >> 6) & 15);
        var sum = 0;
        for (var t = 0; t < _TAPS; ++t)
          sum += filter[t] * reference.Samples[row + Math.Clamp((position >> 10) + t - 3, 0, reference.LastX)];
        intermediate[r * Stride + c] = (sum + (1 << (round0 - 1))) >> round0;
      }
    }

    for (var r = 0; r < height; ++r) {
      var position = (startY & 1023) + stepY * r;
      var filter = _GetFilter(filterY, height, (position >> 6) & 15);
      var row = (position >> 10) * Stride;
      for (var c = 0; c < width; ++c) {
        var sum = 0;
        for (var t = 0; t < _TAPS; ++t)
          sum += filter[t] * intermediate[row + t * Stride + c];
        target[r * Stride + c] = (sum + (1 << (round1 - 1))) >> round1;
      }
    }
  }

  /// <summary>The taps for a fraction. Blocks of up to four samples use the two four tap filters.</summary>
  private static ReadOnlySpan<short> _GetFilter(int filter, int length, int fraction) {
    if (length <= 4)
      filter = filter switch { 0 or 2 => 4, 1 => 5, _ => filter };
    return Av1InterTables.SubpelFilters.AsSpan((filter * 16 + fraction) * _TAPS, _TAPS);
  }

  private void _CopyClamped(in Av1ReferencePlane reference, int x, int y, int width, int height) {
    var left = Math.Clamp(-x, 0, width);
    var right = Math.Clamp(reference.LastX + 1 - x, left, width);
    for (var r = 0; r < height; ++r) {
      var row = reference.Samples.AsSpan(Math.Clamp(y + r, 0, reference.LastY) * reference.Stride, reference.LastX + 1);
      var target = this._edge.AsSpan(r * _EDGE_STRIDE, width);
      target[..left].Fill(row[0]);
      if (right > left)
        row.Slice(x + left, right - left).CopyTo(target[left..]);
      target[right..].Fill(row[^1]);
    }
  }

  private static void _Copy(
    ReadOnlySpan<short> source, int start, int stride, int width, int height, int shift, int[] target
  ) {
    for (var r = 0; r < height; ++r) {
      ref var from = ref MemoryMarshal.GetReference(source.Slice(start + r * stride, width + Vector<short>.Count));
      ref var to = ref MemoryMarshal.GetReference(target.AsSpan(r * Stride, Stride));
      for (nuint c = 0; c < (nuint)width; c += (nuint)Vector<short>.Count) {
        Vector.Widen(Vector.LoadUnsafe(ref from, c), out var low, out var high);
        (low << shift).StoreUnsafe(ref to, c);
        (high << shift).StoreUnsafe(ref to, c + (nuint)Vector<int>.Count);
      }
    }
  }

  private static void _Rescale(int[] target, int width, int height, int shift) {
    if (shift == 0)
      return;

    var rounding = new Vector<int>(1 << (shift - 1));
    for (var r = 0; r < height; ++r) {
      ref var row = ref MemoryMarshal.GetReference(target.AsSpan(r * Stride, Stride));
      for (nuint c = 0; c < (nuint)width; c += (nuint)Vector<int>.Count)
        ((Vector.LoadUnsafe(ref row, c) + rounding) >> shift).StoreUnsafe(ref row, c);
    }
  }

  private static void _FilterRows(
    ReadOnlySpan<short> source, int start, int stride, int width, int height,
    ReadOnlySpan<short> filter, int shift, int[] target
  ) {
    var rounding = new Vector<int>(1 << (shift - 1));
    for (var r = 0; r < height; ++r) {
      ref var from = ref MemoryMarshal.GetReference(source.Slice(start + r * stride, width + _TAPS + Vector<short>.Count));
      ref var to = ref MemoryMarshal.GetReference(target.AsSpan(r * Stride, Stride));
      for (nuint c = 0; c < (nuint)width; c += (nuint)Vector<short>.Count) {
        var lowSum = rounding;
        var highSum = rounding;
        for (var t = 0; t < filter.Length; ++t) {
          if (filter[t] == 0)
            continue;

          Vector.Widen(Vector.LoadUnsafe(ref from, c + (nuint)t), out var low, out var high);
          lowSum += low * filter[t];
          highSum += high * filter[t];
        }

        (lowSum >> shift).StoreUnsafe(ref to, c);
        (highSum >> shift).StoreUnsafe(ref to, c + (nuint)Vector<int>.Count);
      }
    }
  }

  private static void _FilterColumns(
    int[] source, int width, int height, ReadOnlySpan<short> filter, int shift, int[] target
  ) {
    var rounding = new Vector<int>(1 << (shift - 1));
    for (var r = 0; r < height; ++r) {
      ref var from = ref MemoryMarshal.GetReference(source.AsSpan(r * Stride, _TAPS * Stride));
      ref var to = ref MemoryMarshal.GetReference(target.AsSpan(r * Stride, Stride));
      for (nuint c = 0; c < (nuint)width; c += (nuint)Vector<int>.Count) {
        var sum = rounding;
        for (var t = 0; t < filter.Length; ++t)
          if (filter[t] != 0)
            sum += Vector.LoadUnsafe(ref from, c + (nuint)(t * Stride)) * filter[t];
        (sum >> shift).StoreUnsafe(ref to, c);
      }
    }
  }
}
