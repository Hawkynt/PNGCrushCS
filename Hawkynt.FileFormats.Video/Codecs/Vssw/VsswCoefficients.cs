using System;

namespace FileFormat.Codecs.Vssw;

/// <summary>The context sets of one VSSW plane, reset at the start of every plane record.</summary>
internal sealed class VsswContexts {

  internal const int SetCount = 16;

  internal readonly VsswBitContext[] Significance = _Fresh(SetCount * 4);
  internal readonly VsswBitContext[] Magnitude = _Fresh(SetCount * 4);
  internal readonly VsswBitContext[] Sign = _Fresh(36);
  internal readonly VsswBitContext[] Block = _Fresh(8);
  internal readonly VsswBitContext[] Mantissa = _Fresh(1);

  private static VsswBitContext[] _Fresh(int count) {
    var contexts = new VsswBitContext[count];
    contexts.AsSpan().Fill(VsswBitContext.Fresh);
    return contexts;
  }
}

/// <summary>Shared neighbourhood rules of the VSSW coefficient coding (SPEC.md §3.3 and §5).</summary>
internal static class VsswNeighbourhood {

  /// <summary>The magnitude a neighbour contributes to a context: its absolute value cut to eight bits.</summary>
  internal static int Magnitude(int value) => Math.Abs(value) & 0xFF;

  internal static int IsNonZero(int value) => Magnitude(value) != 0 ? 1 : 0;

  internal static int SignClass(int value) => value == 0 ? 0 : value < 0 ? 1 : 2;

  /// <summary>The context set: orientation, a zero parent (block bands only) and a small neighbour sum.</summary>
  internal static int Set(int orientation, bool zeroParent, int left, int up)
    => orientation + (zeroParent ? 4 : 0) + (Math.Abs(left + up) <= 3 ? 8 : 0);

  internal static int FirstContext(int set, int left, int up) => set * 4 + IsNonZero(left) + 2 * IsNonZero(up);

  internal static int MagnitudeContext(int set, int magnitude, int left, int up)
    => set * 4 + (magnitude < Magnitude(left) ? 1 : 0) + (magnitude < Magnitude(up) ? 2 : 0);

  internal static int SignContext(int orientation, int left, int up)
    => 9 * orientation + 3 * SignClass(left) + SignClass(up);
}

/// <summary>Range-decodes the quantised coefficient bands of one VSSW plane into the Mallat layout.</summary>
internal static class VsswCoefficientReader {

  /// <summary>Fills <paramref name="plane"/> (row-major, <paramref name="width"/> wide) with the levels' bands.</summary>
  internal static void Read(ref VsswRangeDecoder decoder, VsswContexts contexts, short[] plane, int width, int height,
    int levels, bool escapeMagnitudes) {
    var zeroRow = new short[width];
    for (var k = 0; k < levels; ++k) {
      var bandWidth = width >> (levels - k);
      var bandHeight = height >> (levels - k);
      if (k == 0)
        _Raster(ref decoder, contexts, plane, width, 0, 0, bandWidth, bandHeight, 0, escapeMagnitudes, zeroRow);

      ReadOnlySpan<(int X, int Y, int Orientation)> details = [(bandWidth, 0, 2), (0, bandHeight, 3), (bandWidth, bandHeight, 1)];
      foreach (var (x, y, orientation) in details)
        if (k == 0)
          _Raster(ref decoder, contexts, plane, width, x, y, bandWidth, bandHeight, orientation, escapeMagnitudes, zeroRow);
        else
          _Blocks(ref decoder, contexts, plane, width, x, y, bandWidth, bandHeight, orientation, zeroRow);
    }
  }

  private static void _Raster(ref VsswRangeDecoder decoder, VsswContexts contexts, short[] plane, int stride,
    int x0, int y0, int bandWidth, int bandHeight, int orientation, bool escapeMagnitudes, short[] zeroRow) {
    for (var y = 0; y < bandHeight; ++y) {
      var row = plane.AsSpan((y0 + y) * stride + x0, bandWidth);
      ReadOnlySpan<short> up = y == 0 ? zeroRow : plane.AsSpan((y0 + y - 1) * stride + x0, bandWidth);
      var left = 0;
      for (var x = 0; x < bandWidth; ++x) {
        var value = _Value(ref decoder, contexts, orientation, false, left, up[x], escapeMagnitudes, false);
        row[x] = (short)value;
        left = (short)value;
      }
    }
  }

  private static void _Blocks(ref VsswRangeDecoder decoder, VsswContexts contexts, short[] plane, int stride,
    int x0, int y0, int bandWidth, int bandHeight, int orientation, short[] zeroRow) {
    var parentX = x0 / 2;
    var parentY = y0 / 2;
    var flags = new byte[bandWidth / 2 + 2];
    for (var by = 0; by < bandHeight / 2; ++by) {
      var top = plane.AsSpan((y0 + 2 * by) * stride + x0, bandWidth);
      var bottom = plane.AsSpan((y0 + 2 * by + 1) * stride + x0, bandWidth);
      ReadOnlySpan<short> up = by == 0 ? zeroRow : plane.AsSpan((y0 + 2 * by - 1) * stride + x0, bandWidth);
      var leftTop = 0;
      var leftBottom = 0;
      for (var j = 0; j < bandWidth / 2; ++j) {
        var zeroParent = plane[(parentY + by) * stride + parentX + j] == 0;
        if (zeroParent) {
          var any = decoder.Decode(ref contexts.Block[flags[j] + 2 * flags[j + 1] + 4 * flags[j + 2]]);
          flags[j + 1] = (byte)any;
          if (any == 0) {
            top[2 * j] = top[2 * j + 1] = bottom[2 * j] = bottom[2 * j + 1] = 0;
            leftTop = leftBottom = 0;
            continue;
          }
        }

        var a = (short)_Value(ref decoder, contexts, orientation, zeroParent, leftTop, up[2 * j], false, false);
        var b = (short)_Value(ref decoder, contexts, orientation, zeroParent, a, up[2 * j + 1], false, false);
        var c = (short)_Value(ref decoder, contexts, orientation, zeroParent, leftBottom, a, false, false);
        var forced = zeroParent && a == 0 && b == 0 && c == 0;
        var d = (short)_Value(ref decoder, contexts, orientation, zeroParent, c, b, false, forced);
        top[2 * j] = a;
        top[2 * j + 1] = b;
        bottom[2 * j] = c;
        bottom[2 * j + 1] = d;
        flags[j + 1] = (byte)(a != 0 || b != 0 || c != 0 || d != 0 ? 1 : 0);
        leftTop = b;
        leftBottom = d;
      }
    }
  }

  /// <summary>One coefficient: significance, magnitude (unary or escape) and sign.</summary>
  private static int _Value(ref VsswRangeDecoder decoder, VsswContexts contexts, int orientation, bool zeroParent,
    int left, int up, bool escapeMagnitude, bool knownNonZero) {
    var set = VsswNeighbourhood.Set(orientation, zeroParent, left, up);
    if (!knownNonZero && decoder.Decode(ref contexts.Significance[VsswNeighbourhood.FirstContext(set, left, up)]) == 0)
      return 0;

    int magnitude;
    if (escapeMagnitude) {
      var threshold = 2;
      while (decoder.Decode(ref contexts.Magnitude[set * 4 + (threshold <= VsswNeighbourhood.Magnitude(left) ? 1 : 0)
        + (threshold <= VsswNeighbourhood.Magnitude(up) ? 2 : 0)]) == 0) {
        if (threshold >= 1 << 16)
          throw new System.IO.InvalidDataException("A VSSW escape magnitude exceeds sixteen bits.");
        threshold *= 2;
      }

      magnitude = threshold / 2;
      for (var bit = threshold / 4; bit != 0; bit /= 2)
        if (decoder.Decode(ref contexts.Mantissa[0]) != 0)
          magnitude += bit;
    } else {
      magnitude = 0;
      do {
        ++magnitude;
        if (magnitude > 1 << 16)
          throw new System.IO.InvalidDataException("A VSSW coefficient magnitude exceeds sixteen bits.");
      } while (decoder.Decode(ref contexts.Magnitude[VsswNeighbourhood.MagnitudeContext(set, magnitude, left, up)]) != 0);
    }

    var negative = decoder.Decode(ref contexts.Sign[VsswNeighbourhood.SignContext(orientation, left, up)]) != 0;
    return negative ? -magnitude : magnitude;
  }
}

/// <summary>Range-codes quantised coefficient bands in exactly the order and contexts the reader expects.</summary>
internal static class VsswCoefficientWriter {

  internal static void Write(VsswRangeEncoder encoder, VsswContexts contexts, short[] plane, int width, int height,
    int levels, bool escapeMagnitudes) {
    var zeroRow = new short[width];
    for (var k = 0; k < levels; ++k) {
      var bandWidth = width >> (levels - k);
      var bandHeight = height >> (levels - k);
      if (k == 0)
        _Raster(encoder, contexts, plane, width, 0, 0, bandWidth, bandHeight, 0, escapeMagnitudes, zeroRow);

      ReadOnlySpan<(int X, int Y, int Orientation)> details = [(bandWidth, 0, 2), (0, bandHeight, 3), (bandWidth, bandHeight, 1)];
      foreach (var (x, y, orientation) in details)
        if (k == 0)
          _Raster(encoder, contexts, plane, width, x, y, bandWidth, bandHeight, orientation, escapeMagnitudes, zeroRow);
        else
          _Blocks(encoder, contexts, plane, width, x, y, bandWidth, bandHeight, orientation, zeroRow);
    }
  }

  private static void _Raster(VsswRangeEncoder encoder, VsswContexts contexts, short[] plane, int stride,
    int x0, int y0, int bandWidth, int bandHeight, int orientation, bool escapeMagnitudes, short[] zeroRow) {
    for (var y = 0; y < bandHeight; ++y) {
      var row = plane.AsSpan((y0 + y) * stride + x0, bandWidth);
      ReadOnlySpan<short> up = y == 0 ? zeroRow : plane.AsSpan((y0 + y - 1) * stride + x0, bandWidth);
      var left = 0;
      for (var x = 0; x < bandWidth; ++x) {
        _Value(encoder, contexts, row[x], orientation, false, left, up[x], escapeMagnitudes, false);
        left = row[x];
      }
    }
  }

  private static void _Blocks(VsswRangeEncoder encoder, VsswContexts contexts, short[] plane, int stride,
    int x0, int y0, int bandWidth, int bandHeight, int orientation, short[] zeroRow) {
    var parentX = x0 / 2;
    var parentY = y0 / 2;
    var flags = new byte[bandWidth / 2 + 2];
    for (var by = 0; by < bandHeight / 2; ++by) {
      var top = plane.AsSpan((y0 + 2 * by) * stride + x0, bandWidth);
      var bottom = plane.AsSpan((y0 + 2 * by + 1) * stride + x0, bandWidth);
      ReadOnlySpan<short> up = by == 0 ? zeroRow : plane.AsSpan((y0 + 2 * by - 1) * stride + x0, bandWidth);
      var leftTop = 0;
      var leftBottom = 0;
      for (var j = 0; j < bandWidth / 2; ++j) {
        int a = top[2 * j], b = top[2 * j + 1], c = bottom[2 * j], d = bottom[2 * j + 1];
        var any = a != 0 || b != 0 || c != 0 || d != 0 ? 1 : 0;
        var zeroParent = plane[(parentY + by) * stride + parentX + j] == 0;
        if (zeroParent) {
          encoder.Encode(ref contexts.Block[flags[j] + 2 * flags[j + 1] + 4 * flags[j + 2]], any);
          flags[j + 1] = (byte)any;
          if (any == 0) {
            leftTop = leftBottom = 0;
            continue;
          }
        }

        _Value(encoder, contexts, a, orientation, zeroParent, leftTop, up[2 * j], false, false);
        _Value(encoder, contexts, b, orientation, zeroParent, a, up[2 * j + 1], false, false);
        _Value(encoder, contexts, c, orientation, zeroParent, leftBottom, a, false, false);
        _Value(encoder, contexts, d, orientation, zeroParent, c, b, false, zeroParent && a == 0 && b == 0 && c == 0);
        flags[j + 1] = (byte)any;
        leftTop = b;
        leftBottom = d;
      }
    }
  }

  private static void _Value(VsswRangeEncoder encoder, VsswContexts contexts, int value, int orientation, bool zeroParent,
    int left, int up, bool escapeMagnitude, bool knownNonZero) {
    var set = VsswNeighbourhood.Set(orientation, zeroParent, left, up);
    var magnitude = Math.Abs(value);
    if (!knownNonZero) {
      encoder.Encode(ref contexts.Significance[VsswNeighbourhood.FirstContext(set, left, up)], magnitude != 0 ? 1 : 0);
      if (magnitude == 0)
        return;
    }

    if (escapeMagnitude && !knownNonZero) {
      var exponent = 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)magnitude);
      var threshold = 2;
      for (var i = 0; i <= exponent; ++i, threshold *= 2)
        encoder.Encode(ref contexts.Magnitude[set * 4 + (threshold <= VsswNeighbourhood.Magnitude(left) ? 1 : 0)
          + (threshold <= VsswNeighbourhood.Magnitude(up) ? 2 : 0)], i == exponent ? 1 : 0);
      for (var bit = exponent - 1; bit >= 0; --bit)
        encoder.Encode(ref contexts.Mantissa[0], (magnitude >> bit) & 1);
    } else
      for (var i = 1; i <= magnitude; ++i)
        encoder.Encode(ref contexts.Magnitude[VsswNeighbourhood.MagnitudeContext(set, i, left, up)], i < magnitude ? 1 : 0);

    encoder.Encode(ref contexts.Sign[VsswNeighbourhood.SignContext(orientation, left, up)], value < 0 ? 1 : 0);
  }
}
