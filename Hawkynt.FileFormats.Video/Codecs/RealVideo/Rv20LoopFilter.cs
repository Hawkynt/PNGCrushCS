namespace FileFormat.Codecs.RealVideo;

/// <summary>The H.263 Annex J deblocking filter RealVideo 2 runs over every picture.</summary>
/// <remarks>
/// Converted from FFmpeg's <c>ff_h263_loop_filter</c> (<c>libavcodec/h263.c</c>) and
/// <c>h263_h_loop_filter_c</c>/<c>h263_v_loop_filter_c</c> (<c>h263dsp.c</c>), LGPL-2.1-or-later.
/// FFmpeg filters each macroblock as soon as it is reconstructed and only touches samples of it and
/// of the macroblocks above and to the left; nothing a later macroblock is reconstructed from lies in
/// the picture being built, so the same calls in the same raster order once the picture is whole give
/// the same samples. Chroma edges use Annex T's chroma quantiser, and a skipped macroblock counts as a
/// quantiser of nought, which turns the edges between two skipped ones off.
/// </remarks>
internal static class Rv20LoopFilter {

  internal static void Apply(Rv20Frame frame) {
    var mbWidth = frame.MacroblockWidth;
    var mbHeight = frame.MacroblockHeight;
    var ls = frame.LumaStride;
    var cs = frame.ChromaStride;
    var luma = frame.Luma;
    var cbPlane = frame.Cb;
    var crPlane = frame.Cr;

    int Qp(int address) => frame.Skipped[address] ? 0 : frame.Quantiser[address];
    static int Chroma(int qp) => Rv20Tables.ChromaQuantiser[qp];

    for (var row = 0; row < mbHeight; ++row)
      for (var column = 0; column < mbWidth; ++column) {
        var address = row * mbWidth + column;
        var y = row * 16 * ls + column * 16;
        var c = row * 8 * cs + column * 8;

        var qpC = Qp(address);
        if (qpC != 0) {
          _Vertical(luma, y + 8 * ls, ls, qpC);
          _Vertical(luma, y + 8 * ls + 8, ls, qpC);
        }

        if (row > 0) {
          var qpTt = Qp(address - mbWidth);
          var qpTc = qpC != 0 ? qpC : qpTt;
          if (qpTc != 0) {
            _Vertical(luma, y, ls, qpTc);
            _Vertical(luma, y + 8, ls, qpTc);
            _Vertical(cbPlane, c, cs, Chroma(qpTc));
            _Vertical(crPlane, c, cs, Chroma(qpTc));
          }

          if (qpTt != 0)
            _Horizontal(luma, y - 8 * ls + 8, ls, qpTt);

          if (column > 0) {
            var qpDt = qpTt != 0 || frame.Skipped[address - 1 - mbWidth] ? qpTt : frame.Quantiser[address - 1 - mbWidth];
            if (qpDt != 0) {
              _Horizontal(luma, y - 8 * ls, ls, qpDt);
              _Horizontal(cbPlane, c - 8 * cs, cs, Chroma(qpDt));
              _Horizontal(crPlane, c - 8 * cs, cs, Chroma(qpDt));
            }
          }
        }

        if (qpC != 0) {
          _Horizontal(luma, y + 8, ls, qpC);
          if (row + 1 == mbHeight)
            _Horizontal(luma, y + 8 * ls + 8, ls, qpC);
        }

        if (column > 0) {
          var qpLc = qpC != 0 || frame.Skipped[address - 1] ? qpC : frame.Quantiser[address - 1];
          if (qpLc != 0) {
            _Horizontal(luma, y, ls, qpLc);
            if (row + 1 == mbHeight) {
              _Horizontal(luma, y + 8 * ls, ls, qpLc);
              _Horizontal(cbPlane, c, cs, Chroma(qpLc));
              _Horizontal(crPlane, c, cs, Chroma(qpLc));
            }
          }
        }
      }
  }

  /// <summary><c>h263_h_loop_filter_c</c>: eight rows across the vertical edge just left of <paramref name="origin"/>.</summary>
  private static void _Horizontal(byte[] plane, int origin, int stride, int quantiser) {
    for (var i = 0; i < 8; ++i)
      _Filter(plane, origin + i * stride, 1, quantiser);
  }

  /// <summary><c>h263_v_loop_filter_c</c>: eight columns across the horizontal edge just above <paramref name="origin"/>.</summary>
  private static void _Vertical(byte[] plane, int origin, int stride, int quantiser) {
    for (var i = 0; i < 8; ++i)
      _Filter(plane, origin + i, stride, quantiser);
  }

  private static void _Filter(byte[] plane, int at, int step, int quantiser) {
    var strength = Rv20Tables.LoopFilterStrength[quantiser];
    int p0 = plane[at - 2 * step];
    int p1 = plane[at - step];
    int p2 = plane[at];
    int p3 = plane[at + step];
    var d = (p0 - p3 + 4 * (p2 - p1)) / 8;

    int d1;
    if (d < -2 * strength)
      d1 = 0;
    else if (d < -strength)
      d1 = -2 * strength - d;
    else if (d < strength)
      d1 = d;
    else if (d < 2 * strength)
      d1 = 2 * strength - d;
    else
      d1 = 0;

    p1 += d1;
    p2 -= d1;
    if ((p1 & 256) != 0)
      p1 = ~(p1 >> 31);
    if ((p2 & 256) != 0)
      p2 = ~(p2 >> 31);

    plane[at - step] = unchecked((byte)p1);
    plane[at] = unchecked((byte)p2);

    var ad1 = System.Math.Abs(d1) >> 1;
    var d2 = System.Math.Clamp((p0 - p3) / 4, -ad1, ad1);

    plane[at - 2 * step] = unchecked((byte)(p0 - d2));
    plane[at + step] = unchecked((byte)(p3 + d2));
  }
}
