using System;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>
/// The RealVideo 6 edge filters, converted from FFmpeg's <c>filter_luma_edge</c> and
/// <c>filter_chroma_edge</c> (<c>libavcodec/rv60dec.c</c>, LGPL-2.1-or-later).
/// </summary>
/// <remarks>
/// The step crosses the edge and the stride runs along it; a luma edge is
/// four samples long, a chroma edge two.
/// </remarks>
internal static class Rv60Deblocking {

  private static int _Strength(int value, int limit) => Math.Abs(value) < limit ? 3 : 1;

  private static int _ClipSymmetric(int value, int bound) => Math.Clamp(value, -bound, bound);

  private static byte _Clip(int value) => (byte)Math.Clamp(value, 0, 255);

  internal static void FilterLuma(byte[] plane, int offset, int step, int stride, int mode1, int mode2, int limit1, int limit2) {
    Span<int> q1q0 = stackalloc int[4];
    Span<int> p1p0 = stackalloc int[4];
    for (var i = 0; i < 4; ++i) {
      q1q0[i] = plane[offset + i * stride - 2 * step] - plane[offset + i * stride - step];
      p1p0[i] = plane[offset + i * stride + step] - plane[offset + i * stride];
    }

    var strengthP = _Strength(q1q0[0] + q1q0[1] + q1q0[2] + q1q0[3], limit2);
    var strengthQ = _Strength(p1p0[0] + p1p0[1] + p1p0[2] + p1p0[3], limit2);
    if (strengthP + strengthQ <= 2)
      return;

    var sum = (mode1 + mode2 + strengthQ + strengthP) >> 1;
    var weak = strengthQ == 1 || strengthP == 1;
    var maximum = weak ? 384 : 256;

    for (var y = 0; y < 4; ++y, offset += stride) {
      var p0q0 = plane[offset] - plane[offset - step];
      var result = (limit1 * Math.Abs(p0q0)) & -128;
      if (p0q0 == 0 || result > maximum)
        continue;

      var q1q2 = plane[offset - 2 * step] - plane[offset - 3 * step];
      var p1p2 = plane[offset + step] - plane[offset + 2 * step];
      var delta = weak
        ? _ClipSymmetric((p0q0 + 1) >> 1, sum >> 1)
        : _ClipSymmetric((plane[offset - 2 * step] - plane[offset + step] + 4 * p0q0 + 4) >> 3, sum);

      plane[offset - step] = _Clip(plane[offset - step] + delta);
      plane[offset] = _Clip(plane[offset] - delta);

      if (strengthP != 1 && Math.Abs(q1q2) <= (limit2 >> 2)) {
        var difference = (q1q0[y] + q1q2 - delta) >> 1;
        var deltaQ1 = weak ? _ClipSymmetric(difference, mode1 >> 1) : _ClipSymmetric(difference, mode1);
        plane[offset - 2 * step] = _Clip(plane[offset - 2 * step] - deltaQ1);
      }

      if (strengthQ != 1 && Math.Abs(p1p2) <= (limit2 >> 2)) {
        var difference = (p1p0[y] + p1p2 + delta) >> 1;
        var deltaP1 = weak ? _ClipSymmetric(difference, mode2 >> 1) : _ClipSymmetric(difference, mode2);
        plane[offset + step] = _Clip(plane[offset + step] - deltaP1);
      }
    }
  }

  internal static void FilterChroma(byte[] plane, int offset, int step, int stride, int mode1, int mode2, int limit1, int limit2) {
    var differenceQ = 4 * Math.Abs(plane[offset - 2 * step] - plane[offset - step]);
    var differenceP = 4 * Math.Abs(plane[offset + step] - plane[offset]);
    var strengthQ = _Strength(differenceQ, limit2);
    var strengthP = _Strength(differenceP, limit2);
    if (strengthP + strengthQ <= 2)
      return;

    var sum = (mode1 + mode2 + strengthQ + strengthP) >> 1;
    var weak = strengthQ == 1 || strengthP == 1;
    var maximum = weak ? 384 : 256;

    for (var y = 0; y < 2; ++y, offset += stride) {
      var pq = plane[offset] - plane[offset - step];
      var result = (limit1 * Math.Abs(pq)) & -128;
      if (pq == 0 || result > maximum)
        continue;

      var delta = weak
        ? _ClipSymmetric((pq + 1) >> 1, sum >> 1)
        : _ClipSymmetric((plane[offset - 2 * step] - plane[offset + step] + 4 * pq + 4) >> 3, sum);

      plane[offset - step] = _Clip(plane[offset - step] + delta);
      plane[offset] = _Clip(plane[offset] - delta);
    }
  }
}
