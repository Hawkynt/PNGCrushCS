using System;
using System.IO;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>The samples bordering a block about to be predicted, and which of them exist.</summary>
/// <remarks>
/// <see cref="Top"/> and <see cref="Left"/> hold the corner at index 0 and up to twice the block's size
/// after it; a side that does not exist reads as 128, and a missing far half repeats the last sample of
/// the near half (FFmpeg's <c>IntraPredContext</c>).
/// </remarks>
internal sealed class Rv60IntraEdges {

  internal readonly byte[] Top = new byte[129];
  internal readonly byte[] Left = new byte[129];
  internal bool HasTop;
  internal bool HasTopRight;
  internal bool HasLeft;
  internal bool HasLeftDown;

  internal void Reset() {
    this.Top.AsSpan().Fill(0x80);
    this.Left.AsSpan().Fill(0x80);
    this.HasTop = this.HasTopRight = this.HasLeft = this.HasLeftDown = false;
  }
}

/// <summary>
/// RealVideo 6's intra predictors: planar (mode 0), DC (1) and thirty-three angles (2-34), converted
/// from FFmpeg's <c>libavcodec/rv60dec.c</c> (LGPL-2.1-or-later).
/// </summary>
internal static class Rv60IntraPrediction {

  internal static void Predict(Rv60IntraEdges p, byte[] plane, int offset, int stride, int size, int mode, bool filter) {
    if (size < 4 || size > 64 || (size & (size - 1)) != 0)
      throw new InvalidDataException($"A RealVideo 6 intra block of {size} samples cannot be predicted.");

    Span<byte> filtered1 = stackalloc byte[96];
    Span<byte> filtered2 = stackalloc byte[96];

    switch (mode) {
      case 0:
        _Plane(p, plane, offset, stride, size);
        return;

      case 1:
        _Dc(p, plane, offset, stride, size, filter);
        return;

      case >= 2 and <= 9: {
        var weight = Rv60Tables.IntraAngle[10 - mode];
        var addSize = (size * weight + 31) >> 5;
        if (size <= 16) {
          var filteredSize = size + addSize;
          if (filteredSize is < 1 or > 64)
            throw new InvalidDataException("A RealVideo 6 angular prediction reaches past its edge samples.");

          _FilterWeak(filtered1[32..], p.Left.AsSpan(1), filteredSize);
        } else {
          if (addSize is < 0 or > 32)
            throw new InvalidDataException("A RealVideo 6 angular prediction reaches past its edge samples.");

          _FilterBilinear32(filtered1[32..], p.Left[1], p.Left[33], 32);
          _FilterBilinear32(filtered1[64..], p.Left[32], p.Left[64], addSize);
        }

        _HorizontalAngle(plane, offset, stride, size, weight, filtered1);
        return;
      }

      case 10: {
        if (size <= 16)
          _FilterWeak(filtered1[32..], p.Left.AsSpan(1), size);
        else
          _FilterBilinear32(filtered1[32..], p.Left[1], p.Left[33], 32);

        for (var y = 0; y < size; ++y)
          plane.AsSpan(offset + y * stride, size).Fill(filtered1[32 + y]);

        if (filter) {
          int corner = p.Top[0];
          for (var x = 0; x < size; ++x)
            plane[offset + x] = _Clip(plane[offset + x] + ((p.Top[x + 1] - corner) >> 1));
        }

        return;
      }

      case <= 17: {
        var weight = Rv60Tables.IntraAngle[mode - 10];
        var inverse = Rv60Tables.IntraInverseAngle[mode - 10];
        _ProjectNegative(p.Left, p.Top, size, weight, inverse, filtered1, filtered2);
        _HorizontalAngle(plane, offset, stride, size, -weight, filtered1);
        return;
      }

      case <= 25: {
        var weight = Rv60Tables.IntraAngle[26 - mode];
        var inverse = Rv60Tables.IntraInverseAngle[26 - mode];
        _ProjectNegative(p.Top, p.Left, size, weight, inverse, filtered1, filtered2);
        _VerticalAngle(plane, offset, stride, size, -weight, filtered1);
        return;
      }

      case 26: {
        if (size <= 16)
          _FilterWeak(filtered1[32..], p.Top.AsSpan(1), size);
        else
          _FilterBilinear32(filtered1[32..], p.Top[1], p.Top[33], 32);

        for (var y = 0; y < size; ++y)
          filtered1.Slice(32, size).CopyTo(plane.AsSpan(offset + y * stride, size));

        if (filter) {
          int corner = p.Left[0];
          for (var y = 0; y < size; ++y)
            plane[offset + y * stride] = _Clip(plane[offset + y * stride] + ((p.Left[y + 1] - corner) >> 1));
        }

        return;
      }

      case <= 34: {
        var weight = Rv60Tables.IntraAngle[mode - 26];
        var addSize = (size * weight + 31) >> 5;
        if (size <= 16) {
          var filteredSize = size + addSize;
          if (filteredSize is < 1 or > 64)
            throw new InvalidDataException("A RealVideo 6 angular prediction reaches past its edge samples.");

          _FilterWeak(filtered1[32..], p.Top.AsSpan(1), filteredSize);
        } else {
          if (addSize is < 0 or > 32)
            throw new InvalidDataException("A RealVideo 6 angular prediction reaches past its edge samples.");

          _FilterBilinear32(filtered1[32..], p.Top[1], p.Top[33], 32);
          _FilterBilinear32(filtered1[64..], p.Top[32], p.Top[64], addSize);
        }

        _VerticalAngle(plane, offset, stride, size, weight, filtered1);
        return;
      }

      default:
        throw new InvalidDataException($"RealVideo 6 has no intra prediction mode {mode}.");
    }
  }

  /// <summary>
  /// Builds the reference line of a negative angle: the main edge from the corner on, extended
  /// backwards by projecting the other edge through the inverse angle.
  /// </summary>
  private static void _ProjectNegative(
    byte[] main, byte[] side, int size, int weight, int inverse, Span<byte> filtered1, Span<byte> filtered2) {
    var addSize = (size * weight + 31) >> 5;
    if (size <= 16) {
      main.AsSpan(0, size + 1).CopyTo(filtered1[31..]);
      side.AsSpan(0, size + 1).CopyTo(filtered2[31..]);
    } else {
      filtered1[31] = main[0];
      _FilterBilinear32(filtered1[32..], main[0], main[32], 32);
      filtered2[31] = side[0];
      _FilterBilinear32(filtered2[32..], side[0], side[32], 32);
    }

    if (addSize <= 1)
      return;

    var sum = 0x80;
    for (var i = 1; i < addSize; ++i) {
      sum += inverse;
      filtered1[31 - i] = filtered2[31 + (sum >> 8)];
    }
  }

  private static void _Plane(Rv60IntraEdges p, byte[] plane, int offset, int stride, int size) {
    int lastLeft = p.Left[size + 1];
    int lastTop = p.Top[size + 1];
    Span<int> horizontal = stackalloc int[64];
    Span<int> vertical = stackalloc int[64];
    Span<int> topReference = stackalloc int[64];
    Span<int> leftReference = stackalloc int[64];

    for (var i = 0; i < size; ++i) {
      horizontal[i] = lastLeft - p.Top[i + 1];
      vertical[i] = lastTop - p.Left[i + 1];
    }

    var shift = Log2(size) + 1;
    for (var i = 0; i < size; ++i) {
      topReference[i] = p.Top[i + 1] << (shift - 1);
      leftReference[i] = p.Left[i + 1] << (shift - 1);
    }

    for (var y = 0; y < size; ++y) {
      var add = vertical[y];
      var sum = leftReference[y] + size;
      for (var x = 0; x < size; ++x) {
        var v = horizontal[x] + topReference[x];
        sum += add;
        topReference[x] = v;
        plane[offset + y * stride + x] = (byte)((sum + v) >> shift);
      }
    }
  }

  private static void _Dc(Rv60IntraEdges p, byte[] plane, int offset, int stride, int size, bool filter) {
    int dc;
    if (!p.HasTop && !p.HasLeft)
      dc = 0x80;
    else {
      var sum = 0;
      if (p.HasTop)
        for (var x = 0; x < size; ++x)
          sum += p.Top[x + 1];

      if (p.HasLeft)
        for (var y = 0; y < size; ++y)
          sum += p.Left[y + 1];

      dc = p.HasTop && p.HasLeft ? (sum + size) / (size * 2) : (sum + size / 2) / size;
    }

    for (var y = 0; y < size; ++y)
      plane.AsSpan(offset + y * stride, size).Fill((byte)dc);

    if (!filter || !p.HasTop || !p.HasLeft)
      return;

    plane[offset] = (byte)((p.Top[1] + p.Left[1] + 2 * plane[offset] + 2) >> 2);
    for (var x = 1; x < size; ++x)
      plane[offset + x] = (byte)((p.Top[x + 1] + 3 * plane[offset + x] + 2) >> 2);
    for (var y = 1; y < size; ++y)
      plane[offset + y * stride] = (byte)((p.Left[y + 1] + 3 * plane[offset + y * stride] + 2) >> 2);
  }

  private static void _FilterWeak(Span<byte> destination, ReadOnlySpan<byte> source, int size) {
    destination[0] = source[0];
    for (var i = 1; i < size - 1; ++i)
      destination[i] = (byte)((source[i - 1] + 2 * source[i] + source[i + 1] + 2) >> 2);
    destination[size - 1] = source[size - 1];
  }

  private static void _FilterBilinear32(Span<byte> destination, int v0, int v1, int size) {
    var difference = v1 - v0;
    var sum = (v0 << 5) + (1 << 4);
    for (var i = 0; i < size; ++i) {
      destination[i] = (byte)(sum >> 5);
      sum += difference;
    }
  }

  private static void _HorizontalAngle(byte[] plane, int offset, int stride, int size, int weight, ReadOnlySpan<byte> source) {
    var sum = 0;
    for (var x = 0; x < size; ++x) {
      sum += weight;
      var at = (sum >> 5) + 32;
      var fraction = sum & 0x1F;
      if (fraction == 0)
        for (var y = 0; y < size; ++y)
          plane[offset + y * stride + x] = source[at + y];
      else
        for (var y = 0; y < size; ++y)
          plane[offset + y * stride + x] = (byte)(((32 - fraction) * source[at + y] + fraction * source[at + y + 1] + 16) >> 5);
    }
  }

  private static void _VerticalAngle(byte[] plane, int offset, int stride, int size, int weight, ReadOnlySpan<byte> source) {
    var sum = 0;
    for (var y = 0; y < size; ++y) {
      sum += weight;
      var at = (sum >> 5) + 32;
      var fraction = sum & 0x1F;
      if (fraction == 0)
        source.Slice(at, size).CopyTo(plane.AsSpan(offset + y * stride, size));
      else
        for (var x = 0; x < size; ++x)
          plane[offset + y * stride + x] = (byte)(((32 - fraction) * source[at + x] + fraction * source[at + x + 1] + 16) >> 5);
    }
  }

  internal static int Log2(int value) => 31 - int.LeadingZeroCount(value);

  private static byte _Clip(int value) => (byte)Math.Clamp(value, 0, 255);
}
