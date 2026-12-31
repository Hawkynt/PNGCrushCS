using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace FileFormat.Avif.Codec;

/// <summary>
/// AV1 constrained directional enhancement filter (specification 7.15), ported from libaom's
/// <c>av1_cdef_frame</c> / <c>cdef_filter_fb</c> in <c>av1/common/cdef.c</c> and
/// <c>cdef_find_dir_c</c> / <c>cdef_filter_block_internal</c> in <c>av1/common/cdef_block.c</c>.
/// The specification tests for each tap whether its sample exists. Here the deblocked frame is copied
/// into a buffer with a border of marked samples, and a marked sample is replaced by the one being
/// filtered, which leaves the sum and the extremes as they are.
/// </summary>
internal static class Av1CdefFilter {

  private const int _MiSize = 4;

  /// <summary>Cdef_Uv_Dir[subX][subY][yDir] (AV1 7.15.1), flattened as (subX * 2 + subY) * 8 + yDir.</summary>
  private static readonly byte[] _CdefUvDir = [
    0, 1, 2, 3, 4, 5, 6, 7,
    1, 2, 2, 2, 3, 4, 6, 0,
    7, 0, 2, 4, 5, 6, 6, 6,
    0, 1, 2, 3, 4, 5, 6, 7,
  ];

  /// <summary>Div_Table[9] (AV1 7.15.2), libaom <c>div_table</c>: 840/n so the direction costs stay
  /// comparable without a division.</summary>
  private static readonly int[] _DivTable = [
    0, 840, 420, 280, 210, 168, 140, 120, 105,
  ];

  /// <summary>Marks samples outside the frame; no sample is negative.</summary>
  private const short _Missing = -1;

  /// <summary>The farthest a tap reaches in either direction.</summary>
  private const int _Border = 2;

  /// <summary>AV1 7.15: constrained directional enhancement of the deblocked frame in place.</summary>
  public static void Apply(Av1FrameState state) {
    var fh = state.Header;
    var frame = state.Picture;
    if (!state.Sequence.EnableCdef)
      return;

    // With every strength zero the filter is the identity: constrain() returns 0 for a zero
    // threshold, so sum is 0, the rounded correction is 0 and the clip cannot move the sample.
    var strengthCount = 1 << fh.CdefBits;
    var luma = false;
    var chroma = false;
    for (var i = 0; i < strengthCount; ++i) {
      luma |= fh.CdefYPriStrength[i] != 0 || fh.CdefYSecStrength[i] != 0;
      chroma |= frame.NumPlanes > 1 && (fh.CdefUvPriStrength[i] != 0 || fh.CdefUvSecStrength[i] != 0);
    }

    if (!luma && !chroma)
      return;

    // Filtering in place would let an already filtered 8x8 block feed the taps of its neighbour.
    var sources = new _Plane[frame.NumPlanes];
    for (var plane = 0; plane < sources.Length; ++plane)
      if (plane == 0 || chroma)
        sources[plane] = _Copy(frame, plane);

    // CDEF parameters live per 64x64 luma block, filtering happens per 8x8 block.
    for (var r = 0; r < state.MiRows; r += 2)
      for (var c = 0; c < state.MiCols; c += 2) {
        var idx = state.CdefIndices[(r >> 4) * state.CdefStride + (c >> 4)];
        if (idx < 0
            || (state.BlockAt(r, c).Skip && state.BlockAt(r, c + 1).Skip
              && state.BlockAt(r + 1, c).Skip && state.BlockAt(r + 1, c + 1).Skip))
          continue;

        _CdefBlock(state, sources, r, c, idx);
      }
  }

  /// <summary>The samples of a plane that CDEF may read, with a border of missing ones around them.</summary>
  private readonly record struct _Plane(short[] Samples, int Stride) {
    public int Index(int x, int y) => (y + _Border) * this.Stride + x + _Border;
  }

  private static _Plane _Copy(Av1DecodedFrame frame, int plane) {
    var width = (frame.MiCols * _MiSize) >> frame.SubX[plane];
    var height = (frame.MiRows * _MiSize) >> frame.SubY[plane];
    var result = new _Plane(new short[(width + 2 * _Border) * (height + 2 * _Border)], width + 2 * _Border);
    Array.Fill(result.Samples, _Missing);
    for (var y = 0; y < height; ++y)
      frame.Planes[plane].AsSpan(y * frame.Strides[plane], width).CopyTo(result.Samples.AsSpan(result.Index(0, y)));
    return result;
  }

  /// <summary>AV1 7.15.1 CDEF block process for one 8x8 luma block.</summary>
  private static void _CdefBlock(Av1FrameState state, _Plane[] sources, int r, int c, int idx) {
    var fh = state.Header;
    var frame = state.Picture;
    var coeffShift = frame.BitDepth - 8;
    var luma = sources[0];
    var yDir = _FindDirection(luma.Samples, luma.Stride, luma.Index(c * _MiSize, r * _MiSize), coeffShift, out var variance);

    var priStr = fh.CdefYPriStrength[idx] << coeffShift;
    var secStr = fh.CdefYSecStrength[idx] << coeffShift;
    var dir = priStr == 0 ? 0 : yDir;

    // libaom adjust_strength(): a strongly directional block tolerates more deringing.
    var varStr = (variance >> 6) != 0 ? Math.Min(BitOperations.Log2((uint)(variance >> 6)), 12) : 0;
    priStr = variance != 0 ? (priStr * (4 + varStr) + 8) >> 4 : 0;

    _FilterPlane(frame, luma, 0, r, c, priStr, secStr, fh.CdefDamping + coeffShift, dir, coeffShift);

    // Chroma reuses the luma direction through a remap and is damped one step less; the variance
    // adjustment above is luma only.
    priStr = fh.CdefUvPriStrength[idx] << coeffShift;
    secStr = fh.CdefUvSecStrength[idx] << coeffShift;
    dir = priStr == 0 ? 0 : _CdefUvDir[(state.Sequence.SubsamplingX * 2 + state.Sequence.SubsamplingY) * 8 + yDir];
    for (var plane = 1; plane < frame.NumPlanes; ++plane)
      _FilterPlane(frame, sources[plane], plane, r, c, priStr, secStr, fh.CdefDamping + coeffShift - 1, dir, coeffShift);
  }

  /// <summary>AV1 7.15.3 CDEF filter process for one plane of an 8x8 luma block.</summary>
  private static void _FilterPlane(
    Av1DecodedFrame frame, _Plane source, int plane, int r, int c,
    int priStr, int secStr, int damping, int dir, int coeffShift) {
    if (priStr == 0 && secStr == 0)
      return;

    var subX = frame.SubX[plane];
    var subY = frame.SubY[plane];
    var x0 = (c * _MiSize) >> subX;
    var y0 = (r * _MiSize) >> subY;
    var w = 8 >> subX;
    var h = 8 >> subY;

    // The tap set alternates with the low bit of the strength so that the total gain stays 12.
    var priTapSet = (priStr >> coeffShift) & 1;
    var pri = new _Tap(priStr, damping);
    var sec = new _Tap(secStr, damping);

    Span<int> offsets = stackalloc int[6];
    var directions = Av1PostFilterTables.CdefDirections;
    for (var k = 0; k < 2; ++k)
      for (var i = 0; i < 3; ++i) {
        var d = ((dir + (i == 0 ? 0 : i == 1 ? -2 : 2)) & 7) * 4 + k * 2;
        offsets[k * 3 + i] = directions[d] * source.Stride + directions[d + 1];
      }

    ref var src = ref source.Samples[source.Index(x0, y0)];
    ref var dst = ref frame.Planes[plane][y0 * frame.Strides[plane] + x0];

    // Every tap lies in the bordered buffer: a block starts inside the frame's 8x8 grid.
    for (var y = 0; y < h; ++y) {
      ref var line = ref Unsafe.Add(ref src, y * source.Stride);
      ref var target = ref Unsafe.Add(ref dst, y * frame.Strides[plane]);
      var x = _Load(ref line, 0, w);
      var sum = Vector128<short>.Zero;
      var min = x;
      var max = x;
      for (var k = 0; k < 2; ++k) {
        var priTap = (short)Av1PostFilterTables.CdefPrimaryTaps[priTapSet * 2 + k];
        var secTap = (short)Av1PostFilterTables.CdefSecondaryTaps[k];
        for (var i = 0; i < 3; ++i) {
          var offset = offsets[k * 3 + i];
          var a = _Load(ref line, offset, w);
          var b = _Load(ref line, -offset, w);
          a = Vector128.ConditionalSelect(Vector128.LessThan(a, Vector128<short>.Zero), x, a);
          b = Vector128.ConditionalSelect(Vector128.LessThan(b, Vector128<short>.Zero), x, b);
          min = Vector128.Min(min, Vector128.Min(a, b));
          max = Vector128.Max(max, Vector128.Max(a, b));
          var tap = i == 0 ? pri : sec;
          sum += (tap.Constrain(a - x) + tap.Constrain(b - x)) * (i == 0 ? priTap : secTap);
        }
      }

      // The -1 for a negative sum rounds towards zero; the clip keeps the result between the samples
      // that produced it, so CDEF can never introduce a new extreme.
      var result = x + ((sum + Vector128.Create((short)8) + (sum >> 15)) >> 4);
      result = Vector128.Min(Vector128.Max(result, min), max);
      if (w == 8)
        result.StoreUnsafe(ref target);
      else
        result.GetLower().StoreUnsafe(ref target);
    }
  }

  private static Vector128<short> _Load(ref short origin, int offset, int width) {
    ref var at = ref Unsafe.Add(ref origin, offset);
    return width == 8 ? Vector128.LoadUnsafe(ref at) : Vector64.LoadUnsafe(ref at).ToVector128();
  }

  /// <summary>AV1 7.15.3 constrain: a soft threshold that falls back to zero for large differences.</summary>
  private readonly struct _Tap(int strength, int damping) {
    private readonly Vector128<short> _strength = Vector128.Create((short)strength);
    private readonly int _shift = strength == 0 ? 0 : Math.Max(0, damping - BitOperations.Log2((uint)strength));

    public Vector128<short> Constrain(Vector128<short> difference) {
      var magnitude = Vector128.Abs(difference);
      var value = Vector128.Min(magnitude, Vector128.Max(Vector128<short>.Zero, this._strength - (magnitude >> this._shift)));
      var sign = difference >> 15;
      return (value ^ sign) - sign;
    }
  }

  /// <summary>
  /// AV1 7.15.2 CDEF direction process (libaom <c>cdef_find_dir_c</c>): accumulates the eight
  /// directional partial sums of the 8x8 luma block and picks the direction with the highest
  /// normalised energy. <paramref name="variance"/> receives the margin over the orthogonal
  /// direction, which drives the strength adjustment.
  /// </summary>
  private static int _FindDirection(short[] plane, int stride, int origin, int coeffShift, out int variance) {
    Span<int> cost = stackalloc int[8];
    Span<int> partial = stackalloc int[8 * 15];
    cost.Clear();
    partial.Clear();

    for (var i = 0; i < 8; ++i)
      for (var j = 0; j < 8; ++j) {
        // Centring on 0 keeps the squared partial sums in range.
        var v = (plane[origin + i * stride + j] >> coeffShift) - 128;
        partial[i + j] += v;
        partial[15 + i + j / 2] += v;
        partial[30 + i] += v;
        partial[45 + 3 + i - j / 2] += v;
        partial[60 + 7 + i - j] += v;
        partial[75 + 3 - i / 2 + j] += v;
        partial[90 + j] += v;
        partial[105 + i / 2 + j] += v;
      }

    for (var i = 0; i < 8; ++i) {
      cost[2] += partial[30 + i] * partial[30 + i];
      cost[6] += partial[90 + i] * partial[90 + i];
    }

    cost[2] *= _DivTable[8];
    cost[6] *= _DivTable[8];

    for (var i = 0; i < 7; ++i) {
      cost[0] += (partial[i] * partial[i] + partial[14 - i] * partial[14 - i]) * _DivTable[i + 1];
      cost[4] += (partial[60 + i] * partial[60 + i] + partial[60 + 14 - i] * partial[60 + 14 - i]) * _DivTable[i + 1];
    }

    cost[0] += partial[7] * partial[7] * _DivTable[8];
    cost[4] += partial[60 + 7] * partial[60 + 7] * _DivTable[8];

    for (var i = 1; i < 8; i += 2) {
      var b = i * 15;
      for (var j = 0; j < 5; ++j)
        cost[i] += partial[b + 3 + j] * partial[b + 3 + j];

      cost[i] *= _DivTable[8];
      for (var j = 0; j < 3; ++j)
        cost[i] += (partial[b + j] * partial[b + j] + partial[b + 10 - j] * partial[b + 10 - j]) * _DivTable[2 * j + 2];
    }

    var bestCost = 0;
    var yDir = 0;
    for (var i = 0; i < 8; ++i)
      if (cost[i] > bestCost) {
        bestCost = cost[i];
        yDir = i;
      }

    // Dividing by 1024 instead of the 840 the table introduced is close enough for the strength
    // adjustment this feeds.
    variance = (bestCost - cost[(yDir + 4) & 7]) >> 10;
    return yDir;
  }
}
