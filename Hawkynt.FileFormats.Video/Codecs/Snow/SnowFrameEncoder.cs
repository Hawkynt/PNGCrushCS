using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Snow;

/// <summary>
/// Writes Snow packets: keyframes and single-reference inter frames with 16x16 blocks, lossless or
/// quantised.
/// </summary>
/// <remarks>
/// The bitstream writing — header, block tree, quantiser and the run/context coefficient coder — is
/// converted from FFmpeg's <c>libavcodec/snowenc.c</c>, copyright (C) 2004 Michael Niedermayer,
/// LGPL-2.1-or-later. The decisions are this encoder's own and simpler than FFmpeg's: a two-stage
/// full-pixel motion search on luma SAD instead of FFmpeg's EPZS and iterative refinement, a flat
/// intra block where that predicts better, one reference picture, no 8x8 split, and a fixed
/// quantiser instead of rate control. Reference pictures are rebuilt with the decoder's own
/// reconstruction, so what this writes decodes to what it predicted from.
/// </remarks>
internal sealed class SnowFrameEncoder {

  private const int _MV_SCALE = 4;
  private const int _SEARCH_RANGE = 8;

  private readonly SnowState _state;
  private readonly SnowEncoderOptions _options;
  private readonly SnowMotion.Scratch _scratch = new();
  private long _frameNumber;

  private int _lastSpatialDecompositionType;
  private int _lastQlog;
  private int _lastQBias;
  private int _lastMvScale;
  private int _lastBlockMaxDepth;
  private int _lastSpatialDecompositionCount;

  internal SnowFrameEncoder(int width, int height, SnowPixelLayout layout, SnowEncoderOptions options) {
    this._options = options;
    var s = this._state = new(width, height);
    (s.ColorspaceType, s.ChromaHShift, s.ChromaVShift, s.PlaneCount) = layout switch {
      SnowPixelLayout.Gray => (1, 0, 0, 1),
      SnowPixelLayout.Yuv444 => (0, 0, 0, 3),
      SnowPixelLayout.Yuv410 => (0, 2, 2, 3),
      _ => (0, 1, 1, 3),
    };
    s.SpatialDecompositionType = options.Lossless || !options.Wavelet97 ? SnowWavelet.Dwt53 : SnowWavelet.Dwt97;
    s.MvScale = _MV_SCALE;
    s.MaxRefFramesInUse = 1;
    s.AlwaysReset = options.AlwaysReset;
    s.SizePlanes();

    var filter = options.MotionFilter ?? [2, -10];
    if (filter.Length > 2)
      throw new ArgumentException("A Snow motion filter has two, four or six taps: give up to two outer coefficients.", nameof(options));

    foreach (var plane in s.Planes) {
      plane.DiagMc = options.DiagonalMotion;
      plane.HTaps = filter.Length * 2 + 2;
      Array.Clear(plane.HCoeff);
      var sum = 0;
      for (var i = filter.Length; i >= 1; --i) {
        var coefficient = filter[filter.Length - i];
        if (Math.Abs(coefficient) > 127 || (coefficient != 0 && Math.Sign(coefficient) != ((i & 1) != 0 ? -1 : 1)))
          throw new ArgumentException("Snow's motion filter taps alternate in sign, negative next to the centre, and stay within 127.", nameof(options));
        plane.HCoeff[i] = coefficient;
        sum += coefficient;
      }

      plane.HCoeff[0] = 32 - sum;
      plane.FastMc = plane.DiagMc && plane.HTaps == 6 && plane.HCoeff[0] == 40 && plane.HCoeff[1] == -10 && plane.HCoeff[2] == 2;
    }
  }

  internal SnowState State => this._state;

  /// <summary>Encodes one picture, given as one array per plane at the plane's own size.</summary>
  internal byte[] Encode(byte[][] planes) {
    var s = this._state;
    var options = this._options;
    var coder = new SnowRangeEncoder();

    var interval = Math.Max(1, options.KeyFrameInterval);
    s.KeyFrame = this._frameNumber % interval == 0;
    ++this._frameNumber;

    s.Qlog = options.Lossless ? SnowState.LosslessQlog : _QualityToQlog(options.Quality);
    s.PrepareFrames();
    var current = new SnowPicture {
      Planes = new byte[s.PlaneCount][],
      Widths = new int[s.PlaneCount],
      Heights = new int[s.PlaneCount],
      Layout = s.Layout,
      IsKeyFrame = s.KeyFrame,
    };

    var count = Math.Min(Math.Clamp(options.MaxDecompositions, 1, SnowState.MaxDecompositions), 5);
    while (count > 0 && ((s.Width >> (s.ChromaHShift + count)) == 0 || (s.Height >> (s.ChromaVShift + count)) == 0))
      --count;
    if (count <= 0)
      throw new NotSupportedException($"A {s.Width}x{s.Height} picture is too small for even one Snow wavelet decomposition.");
    s.SpatialDecompositionCount = count;
    s.QBias = s.KeyFrame ? 0 : 2;
    s.BlockMaxDepth = 0;

    if (this._lastSpatialDecompositionCount != count)
      for (var plane = 0; plane < s.PlaneCount; ++plane)
        this._CalculateVisualWeight(plane);

    this._EncodeHeader(coder);

    s.AllocateBlocks();
    if (!s.KeyFrame)
      this._ChooseBlocks(planes);
    this._EncodeBlocks(coder);
    var minimumLength = coder.DecoderPosition + 1;

    for (var plane = 0; plane < s.PlaneCount; ++plane) {
      var p = s.Planes[plane];
      current.Widths[plane] = p.Width;
      current.Heights[plane] = p.Height;
      current.Planes[plane] = new byte[p.Width * p.Height];
      this._EncodePlane(coder, plane, planes[plane], current.Planes[plane]);
    }

    this._UpdateLastHeaderValues();
    s.ReleaseOldest();
    s.Current = current;

    var packet = coder.Terminate();

    // FFmpeg's decoder refuses a frame whose bytes run out before its block tree starts; a nearly
    // empty frame is padded with the noughts a decoder reads past the end anyway.
    if (packet.Length < minimumLength)
      Array.Resize(ref packet, minimumLength);

    return packet;
  }

  /// <summary>FFmpeg's <c>qscale2qlog</c> for a quantiser scale given as <c>-qscale</c>.</summary>
  private static int _QualityToQlog(int quality) {
    quality = Math.Clamp(quality, 1, 31);
    return (int)Math.Round(SnowState.QRoot * Math.Log2(quality), MidpointRounding.ToEven) + 61 * SnowState.QRoot / 8;
  }

  // -----------------------------------------------------------------------------------------------
  // Header
  // -----------------------------------------------------------------------------------------------

  /// <summary>Chooses each band's quantiser offset from its energy (FFmpeg's <c>calculate_visual_weight</c>).</summary>
  private void _CalculateVisualWeight(int planeIndex) {
    var s = this._state;
    var plane = s.Planes[planeIndex];
    var width = plane.Width;
    var height = plane.Height;
    var bands = s.BandLayout(planeIndex);
    var buffer = new short[width * height];
    var qlogs = s.BandQlog[planeIndex];

    for (var level = 0; level < s.SpatialDecompositionCount; ++level) {
      long error = 0;
      for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation) {
        var band = bands[level][orientation];
        Array.Clear(buffer);
        buffer[band.Offset + band.Width / 2 + band.Height / 2 * band.Stride] = 256 * 16;
        SnowWavelet.Inverse(buffer, width, height, width, s.SpatialDecompositionType, s.SpatialDecompositionCount);
        foreach (var sample in buffer) {
          long d = sample * 16;
          error += d * d;
        }

        if (orientation == 2)
          error /= 2;
        qlogs[level][orientation] = (int)(SnowState.QRoot * Math.Log2(352256.0 / Math.Sqrt(error)) + 0.5);
        if (orientation != 1)
          error = 0;
      }

      qlogs[level][1] = qlogs[level][2];
    }
  }

  private void _EncodeQlogs(SnowRangeEncoder coder) {
    var s = this._state;
    for (var plane = 0; plane < Math.Min(s.PlaneCount, 2); ++plane)
      for (var level = 0; level < s.SpatialDecompositionCount; ++level)
        for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation)
          if (orientation != 2)
            coder.Symbol(s.HeaderState, 0, s.BandQlog[plane][level][orientation], true);

    // What the decoder derives instead of reading: the second chroma plane follows the first, and
    // each level's vertical band follows its horizontal one.
    for (var plane = 0; plane < s.PlaneCount; ++plane)
      for (var level = 0; level < s.SpatialDecompositionCount; ++level) {
        if (plane == 2)
          s.BandQlog[1][level].CopyTo(s.BandQlog[2][level], 0);
        s.BandQlog[plane][level][2] = s.BandQlog[plane][level][1];
      }
  }

  private void _EncodeHeader(SnowRangeEncoder coder) {
    var s = this._state;
    var keyState = new byte[32];
    Array.Fill(keyState, (byte)SnowState.MidState);

    coder.Bit(keyState, 0, s.KeyFrame ? 1 : 0);
    if (s.KeyFrame || s.AlwaysReset) {
      s.ResetContexts();
      this._lastSpatialDecompositionType = 0;
      this._lastQlog = 0;
      this._lastQBias = 0;
      this._lastMvScale = 0;
      this._lastBlockMaxDepth = 0;
      for (var plane = 0; plane < 2; ++plane) {
        var p = s.Planes[plane];
        p.LastHTaps = 0;
        p.LastDiagMc = false;
        Array.Clear(p.LastHCoeff);
      }
    }

    if (s.KeyFrame) {
      coder.Symbol(s.HeaderState, 0, s.Version, false);
      coder.Bit(s.HeaderState, 0, s.AlwaysReset ? 1 : 0);
      coder.Symbol(s.HeaderState, 0, s.TemporalDecompositionType, false);
      coder.Symbol(s.HeaderState, 0, s.TemporalDecompositionCount, false);
      coder.Symbol(s.HeaderState, 0, s.SpatialDecompositionCount, false);
      coder.Symbol(s.HeaderState, 0, s.ColorspaceType, false);
      if (s.PlaneCount > 2) {
        coder.Symbol(s.HeaderState, 0, s.ChromaHShift, false);
        coder.Symbol(s.HeaderState, 0, s.ChromaVShift, false);
      }

      coder.Bit(s.HeaderState, 0, s.SpatialScalability ? 1 : 0);
      coder.Symbol(s.HeaderState, 0, s.MaxRefFramesInUse - 1, false);
      this._EncodeQlogs(coder);
    } else {
      var updateMc = false;
      for (var plane = 0; plane < Math.Min(s.PlaneCount, 2); ++plane) {
        var p = s.Planes[plane];
        updateMc |= p.LastHTaps != p.HTaps || p.LastDiagMc != p.DiagMc || !p.LastHCoeff.AsSpan().SequenceEqual(p.HCoeff);
      }

      coder.Bit(s.HeaderState, 0, updateMc ? 1 : 0);
      if (updateMc)
        for (var plane = 0; plane < Math.Min(s.PlaneCount, 2); ++plane) {
          var p = s.Planes[plane];
          coder.Bit(s.HeaderState, 0, p.DiagMc ? 1 : 0);
          coder.Symbol(s.HeaderState, 0, p.HTaps / 2 - 1, false);
          for (var i = p.HTaps / 2; i != 0; --i)
            coder.Symbol(s.HeaderState, 0, Math.Abs(p.HCoeff[i]), false);
        }

      if (this._lastSpatialDecompositionCount != s.SpatialDecompositionCount) {
        coder.Bit(s.HeaderState, 0, 1);
        coder.Symbol(s.HeaderState, 0, s.SpatialDecompositionCount, false);
        this._EncodeQlogs(coder);
      } else
        coder.Bit(s.HeaderState, 0, 0);
    }

    coder.Symbol(s.HeaderState, 0, s.SpatialDecompositionType - this._lastSpatialDecompositionType, true);
    coder.Symbol(s.HeaderState, 0, s.Qlog - this._lastQlog, true);
    coder.Symbol(s.HeaderState, 0, s.MvScale - this._lastMvScale, true);
    coder.Symbol(s.HeaderState, 0, s.QBias - this._lastQBias, true);
    coder.Symbol(s.HeaderState, 0, s.BlockMaxDepth - this._lastBlockMaxDepth, true);
  }

  private void _UpdateLastHeaderValues() {
    var s = this._state;
    if (!s.KeyFrame)
      for (var plane = 0; plane < 2; ++plane) {
        var p = s.Planes[plane];
        p.LastDiagMc = p.DiagMc;
        p.LastHTaps = p.HTaps;
        p.HCoeff.CopyTo(p.LastHCoeff, 0);
      }

    this._lastSpatialDecompositionType = s.SpatialDecompositionType;
    this._lastQlog = s.Qlog;
    this._lastQBias = s.QBias;
    this._lastMvScale = s.MvScale;
    this._lastBlockMaxDepth = s.BlockMaxDepth;
    this._lastSpatialDecompositionCount = s.SpatialDecompositionCount;
  }

  // -----------------------------------------------------------------------------------------------
  // Blocks
  // -----------------------------------------------------------------------------------------------

  /// <summary>Picks a motion vector or an intra colour for every 16x16 block of an inter frame.</summary>
  private void _ChooseBlocks(byte[][] planes) {
    var s = this._state;
    var reference = s.References[0]!;
    var luma = planes[0];
    var lumaRef = reference.Planes[0];
    var w = s.Planes[0].Width;
    var h = s.Planes[0].Height;

    for (var by = 0; by < s.BlockHeight; ++by)
      for (var bx = 0; bx < s.BlockWidth; ++bx) {
        var x0 = bx * SnowState.MbSize;
        var y0 = by * SnowState.MbSize;
        var bw = Math.Min(SnowState.MbSize, w - x0);
        var bh = Math.Min(SnowState.MbSize, h - y0);

        var (bestX, bestY) = (0, 0);
        var best = _Sad(luma, lumaRef, w, h, x0, y0, bw, bh, 0, 0);
        if (this._options.MotionSearch) {
          var (centreX, centreY) = (0, 0);
          foreach (var step in (ReadOnlySpan<int>)[4, 1])
            for (var dy = -2; dy <= 2; ++dy)
              for (var dx = -2; dx <= 2; ++dx) {
                var mx = centreX + dx * step;
                var my = centreY + dy * step;
                if (Math.Abs(mx) > _SEARCH_RANGE || Math.Abs(my) > _SEARCH_RANGE || (mx == bestX && my == bestY))
                  continue;
                var sad = _Sad(luma, lumaRef, w, h, x0, y0, bw, bh, mx, my);
                if (sad < best) {
                  best = sad;
                  (bestX, bestY) = (mx, my);
                }
              }
        }

        var node = new SnowBlockNode {
          Mx = (short)(bestX * 16 / (2 * _MV_SCALE)),
          My = (short)(bestY * 16 / (2 * _MV_SCALE)),
        };

        if (this._options.IntraBlocks) {
          var colors = new int[3];
          var intraCost = 0;
          for (var plane = 0; plane < s.PlaneCount; ++plane) {
            var pw = s.Planes[plane].Width;
            var hs = plane != 0 ? s.ChromaHShift : 0;
            var vs = plane != 0 ? s.ChromaVShift : 0;
            var px0 = x0 >> hs;
            var py0 = y0 >> vs;
            var pbw = Math.Max(1, Math.Min(SnowState.MbSize >> hs, pw - px0));
            var pbh = Math.Max(1, Math.Min(SnowState.MbSize >> vs, s.Planes[plane].Height - py0));
            long sum = 0;
            for (var y = 0; y < pbh; ++y)
              for (var x = 0; x < pbw; ++x)
                sum += planes[plane][(py0 + y) * pw + px0 + x];
            colors[plane] = (int)((sum + pbw * pbh / 2) / (pbw * pbh));
            if (plane == 0)
              for (var y = 0; y < bh; ++y)
                for (var x = 0; x < bw; ++x)
                  intraCost += Math.Abs(luma[(y0 + y) * w + x0 + x] - colors[0]);
          }

          if (intraCost + 4 * bw * bh < best)
            node = new() {
              Type = SnowBlockNode.Intra,
              Color0 = (byte)colors[0],
              Color1 = (byte)colors[1],
              Color2 = (byte)colors[2],
            };
        }

        s.Blocks[bx + by * s.BlockWidth] = node;
      }
  }

  private static int _Sad(byte[] current, byte[] reference, int w, int h, int x0, int y0, int bw, int bh, int mx, int my) {
    var sad = 0;
    for (var y = 0; y < bh; ++y) {
      var ry = Math.Clamp(y0 + y + my, 0, h - 1) * w;
      var cy = (y0 + y) * w;
      for (var x = 0; x < bw; ++x)
        sad += Math.Abs(current[cy + x0 + x] - reference[ry + Math.Clamp(x0 + x + mx, 0, w - 1)]);
    }

    return sad;
  }

  /// <summary>Writes the block tree, one 16x16 leaf per block (FFmpeg's <c>encode_q_branch2</c> at depth 0).</summary>
  private void _EncodeBlocks(SnowRangeEncoder coder) {
    var s = this._state;
    for (var y = 0; y < s.BlockHeight; ++y)
      for (var x = 0; x < s.BlockWidth; ++x) {
        var (left, top, _, topRight) = s.Neighbours(0, x, y);
        int pl = left.Color0, pcb = left.Color1, pcr = left.Color2;

        if (s.KeyFrame) {
          s.SetBlocks(0, x, y, pl, pcb, pcr, 0, 0, 0, SnowBlockNode.Intra);
          continue;
        }

        var block = s.Blocks[x + y * s.BlockWidth];
        var typeContext = 1 + (left.Type & SnowBlockNode.Intra) + (top.Type & SnowBlockNode.Intra);
        if ((block.Type & SnowBlockNode.Intra) != 0) {
          s.PredictMotion(out var pmx, out var pmy, 0, left, top, topRight);
          coder.Bit(s.BlockState, typeContext, 1);
          coder.Symbol(s.BlockState, 32, block.Color0 - pl, true);
          if (s.PlaneCount > 2) {
            coder.Symbol(s.BlockState, 64, block.Color1 - pcb, true);
            coder.Symbol(s.BlockState, 96, block.Color2 - pcr, true);
          }

          s.SetBlocks(0, x, y, block.Color0, block.Color1, block.Color2, pmx, pmy, 0, SnowBlockNode.Intra);
        } else {
          s.PredictMotion(out var pmx, out var pmy, block.Ref, left, top, topRight);
          var reused = block.Ref != 0 ? 16 : 0;
          var mxContext = SnowState.Log2(2 * Math.Abs(left.Mx - top.Mx)) + reused;
          var myContext = SnowState.Log2(2 * Math.Abs(left.My - top.My)) + reused;
          coder.Bit(s.BlockState, typeContext, 0);
          if (s.RefFrames > 1)
            coder.Symbol(s.BlockState, 128 + 1024 + 32 * (SnowState.Log2(2 * left.Ref) + SnowState.Log2(2 * top.Ref)), block.Ref, false);
          coder.Symbol(s.BlockState, 128 + 32 * mxContext, block.Mx - pmx, true);
          coder.Symbol(s.BlockState, 128 + 32 * myContext, block.My - pmy, true);
          s.SetBlocks(0, x, y, pl, pcb, pcr, block.Mx, block.My, block.Ref, 0);
        }
      }
  }

  // -----------------------------------------------------------------------------------------------
  // Coefficients
  // -----------------------------------------------------------------------------------------------

  private void _EncodePlane(SnowRangeEncoder coder, int planeIndex, byte[] source, byte[] reconstruction) {
    var s = this._state;
    var plane = s.Planes[planeIndex];
    var w = plane.Width;
    var h = plane.Height;
    var residual = new short[w * h];
    int[]? prediction = null;

    if (s.KeyFrame)
      for (var i = 0; i < w * h; ++i)
        residual[i] = (short)((source[i] << SnowState.FracBits) - (128 << SnowState.FracBits));
    else {
      prediction = new int[w * h];
      SnowMotion.PredictPlane(s, planeIndex, prediction, this._scratch);
      for (var i = 0; i < w * h; ++i)
        residual[i] = (short)((source[i] << SnowState.FracBits) - prediction[i]);
    }

    var lossless = s.Qlog == SnowState.LosslessQlog;
    var coefficients = new int[w * h];
    for (var i = 0; i < w * h; ++i)
      coefficients[i] = lossless
        ? (residual[i] + (1 << (SnowState.FracBits - 1)) - 1) >> SnowState.FracBits
        : residual[i] * (1 << _ENCODER_EXTRA_BITS);

    SnowWavelet.Forward(coefficients, w, h, w, s.SpatialDecompositionType, s.SpatialDecompositionCount);

    var bands = s.BandLayout(planeIndex);
    var states = s.BandStates[planeIndex];
    var quantised = residual;
    for (var level = 0; level < s.SpatialDecompositionCount; ++level)
      for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation) {
        var band = bands[level][orientation];
        this._Quantize(band, s.BandQlog[planeIndex][level][orientation], coefficients, quantised);
        if (orientation == 0)
          _Decorrelate(quantised, band);

        var parent = level != 0 ? bands[level - 1][orientation] : (SnowBandGeometry?)null;
        _EncodeSubband(coder, states[level][orientation], band, quantised, parent);

        if (orientation == 0)
          SnowFrameDecoder.Correlate(quantised, band);
      }

    if (!lossless)
      for (var level = 0; level < s.SpatialDecompositionCount; ++level)
        for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation) {
          var (mul, add) = s.Quantiser(s.BandQlog[planeIndex][level][orientation]);
          SnowFrameDecoder.Dequantize(quantised, bands[level][orientation], mul, add);
        }

    SnowFrameDecoder.Reconstruct(s, planeIndex, quantised, reconstruction, this._scratch, prediction);
  }

  private const int _ENCODER_EXTRA_BITS = 4;

  /// <summary>Quantises a band's coefficients into the 16-bit buffer (FFmpeg's <c>quantize</c>).</summary>
  private void _Quantize(SnowBandGeometry band, int bandQlog, int[] source, short[] destination) {
    var s = this._state;
    if (s.Qlog == SnowState.LosslessQlog) {
      for (var y = 0; y < band.Height; ++y) {
        var row = band.Offset + y * band.Stride;
        for (var x = 0; x < band.Width; ++x)
          destination[row + x] = (short)source[row + x];
      }

      return;
    }

    var qlog = (int)Math.Clamp(s.Qlog + (long)bandQlog, 0, SnowState.QRoot * 16);
    var qmul = SnowTables.QExp[qlog & (SnowState.QRoot - 1)] << ((qlog >> SnowState.QShift) + _ENCODER_EXTRA_BITS);
    var bias = s.QBias != 0 ? 0 : (3 * qmul) >> 3;
    var threshold1 = ((qmul - bias) >> SnowState.QExpShift) - 1;
    var threshold2 = 2 * threshold1;

    for (var y = 0; y < band.Height; ++y) {
      var row = band.Offset + y * band.Stride;
      for (var x = 0; x < band.Width; ++x) {
        var i = source[row + x];
        if ((uint)(i + threshold1) > (uint)threshold2) {
          if (i >= 0)
            destination[row + x] = (short)(unchecked((i << SnowState.QExpShift) + bias) / qmul);
          else
            destination[row + x] = (short)-(unchecked((-i << SnowState.QExpShift) + bias) / qmul);
        } else
          destination[row + x] = 0;
      }
    }
  }

  /// <summary>Replaces the low-pass band by its spatial prediction residual (FFmpeg's <c>decorrelate</c>).</summary>
  private static void _Decorrelate(short[] buffer, SnowBandGeometry band) {
    var stride = band.Stride;
    for (var y = band.Height - 1; y >= 0; --y)
      for (var x = band.Width - 1; x >= 0; --x) {
        var i = band.Offset + x + y * stride;
        if (x != 0) {
          if (y != 0)
            buffer[i] = (short)(buffer[i] - SnowState.Median(buffer[i - 1], buffer[i - stride], buffer[i - 1] + buffer[i - stride] - buffer[i - 1 - stride]));
          else
            buffer[i] = (short)(buffer[i] - buffer[i - 1]);
        } else if (y != 0)
          buffer[i] = (short)(buffer[i] - buffer[i - stride]);
      }
  }

  /// <summary>Codes one band's quantised coefficients (FFmpeg's <c>encode_subband_c0run</c>).</summary>
  private static void _EncodeSubband(SnowRangeEncoder coder, byte[] state, SnowBandGeometry band, short[] buffer, SnowBandGeometry? parent) {
    var w = band.Width;
    var h = band.Height;
    var stride = band.Stride;

    int Value(int x, int y) => buffer[band.Offset + x + y * stride];

    (int L, int Lt, int T, int Rt, int P) Neighbourhood(int x, int y) {
      int l = 0, lt = 0, t = 0, rt = 0, p = 0;
      if (y != 0) {
        t = Value(x, y - 1);
        if (x != 0)
          lt = Value(x - 1, y - 1);
        if (x + 1 < w)
          rt = Value(x + 1, y - 1);
      }

      if (x != 0)
        l = Value(x - 1, y);

      if (parent is { } up) {
        var px = x >> 1;
        var py = y >> 1;
        if (px < up.Width && py < up.Height)
          p = buffer[up.Offset + px + py * up.Stride];
      }

      return (l, lt, t, rt, p);
    }

    var runs = new List<int>();
    var run = 0;
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var (l, lt, t, rt, p) = Neighbourhood(x, y);
        if ((l | lt | t | rt | p) != 0)
          continue;
        if (Value(x, y) != 0) {
          runs.Add(run);
          run = 0;
        } else
          ++run;
      }

    var maxIndex = runs.Count;
    runs.Add(run);
    var runIndex = 0;
    run = runs[runIndex++];

    coder.Symbol2(state, 30 * 32, maxIndex, 0);
    if (runIndex <= maxIndex)
      coder.Symbol2(state, 1 * 32, run, 3);

    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var v = Value(x, y);
        var (l, lt, t, rt, p) = Neighbourhood(x, y);
        if ((l | lt | t | rt | p) != 0) {
          var context = SnowState.Log2(3 * Math.Abs(l) + Math.Abs(lt) + 2 * Math.Abs(t) + Math.Abs(rt) + Math.Abs(p));
          coder.Bit(state, context, v != 0 ? 1 : 0);
        } else if (run == 0) {
          run = runs[runIndex++];
          if (runIndex <= maxIndex)
            coder.Symbol2(state, 1 * 32, run, 3);
        } else
          --run;

        if (v == 0)
          continue;

        var valueContext = SnowState.Log2(3 * Math.Abs(l) + Math.Abs(lt) + 2 * Math.Abs(t) + Math.Abs(rt) + Math.Abs(p));
        var l2 = 2 * Math.Abs(l) + (l < 0 ? 1 : 0);
        var t2 = 2 * Math.Abs(t) + (t < 0 ? 1 : 0);
        coder.Symbol2(state, (valueContext + 2) * 32, Math.Abs(v) - 1, valueContext - 4);
        coder.Bit(state, 16 + 1 + 3 + SnowTables.Quant3bA[l2 & 0xFF] + 3 * SnowTables.Quant3bA[t2 & 0xFF], v < 0 ? 1 : 0);
      }
  }
}
