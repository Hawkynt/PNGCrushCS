using System;
using System.IO;

namespace FileFormat.Codecs.RealVideo34;

internal sealed partial class Rv34Decoder {

  // ---------------------------------------------------------------- generation-specific headers

  /// <summary><c>rv30_decode_mb_info</c>.</summary>
  private int _Rv30MbInfo(ref Rv34BitReader reader) {
    ReadOnlySpan<int> pTypes = [MbSkip, MbP16x16, MbP8x8, -1, MbIntra, MbIntra16x16];
    ReadOnlySpan<int> bTypes = [MbSkip, MbBDirect, MbBForward, MbBBackward, MbIntra, MbIntra16x16];
    var code = reader.ReadInterleavedUnsigned();
    if (code < 0 || code > 11)
      return -1;
    if (code > 5)
      code -= 6; // FFmpeg reports "dquant needed" and ignores it.
    return this._pictureType != Rv34PictureType.Bidirectional ? pTypes[code] : bTypes[code];
  }

  /// <summary><c>rv40_decode_mb_info</c>: a skip run, then a type coded relative to the neighbours' types.</summary>
  private int _Rv40MbInfo(ref Rv34BitReader reader) {
    var mbPos = this._MbPosition;
    if (this._mbSkipRun == 0) {
      var run = reader.ReadInterleavedUnsigned();
      if (run < 0 || run + 1 > this._mbWidth * this._mbHeight)
        return -1;
      this._mbSkipRun = run + 1;
    }

    if (--this._mbSkipRun != 0)
      return MbSkip;

    var previousType = 0;
    if (this._availCache[2] != 0) {
      Span<int> blocks = stackalloc int[MbTypes];
      if (this._availCache[5] != 0)
        ++blocks[this._mbType[mbPos - 1]];
      ++blocks[this._mbType[mbPos - this._mbWidth]];
      if (this._availCache[4] != 0)
        ++blocks[this._mbType[mbPos - this._mbWidth + 1]];
      if (this._availCache[1] != 0)
        ++blocks[this._mbType[mbPos - this._mbWidth - 1]];
      var count = 0;
      for (var i = 0; i < MbTypes; ++i)
        if (blocks[i] > count) {
          count = blocks[i];
          previousType = i;
          if (count > 1)
            break;
        }
    } else if (this._availCache[5] != 0)
      previousType = this._mbType[mbPos - 1];

    int q;
    if (this._pictureType == Rv34PictureType.Predicted) {
      var vlc = Rv40Codes.PType[Rv40Tables.BlockNumToPtypeVlcNum[previousType]];
      q = reader.ReadVlc(vlc);
      if (q < Rv40Codes.Escape)
        return q;
      reader.ReadVlc(vlc); // a quantiser change, which FFmpeg reads and ignores
    } else {
      var vlc = Rv40Codes.BType[Rv40Tables.BlockNumToBtypeVlcNum[previousType]];
      q = reader.ReadVlc(vlc);
      if (q < Rv40Codes.Escape)
        return q;
      reader.ReadVlc(vlc);
    }

    return 0;
  }

  /// <summary><c>rv30_decode_intra_types</c>: pairs of types coded relative to the neighbours above and left.</summary>
  private bool _Rv30IntraTypes(ref Rv34BitReader reader, int at) {
    var types = this._intraTypesHistory;
    var stride = this._intraTypesStride;
    for (var i = 0; i < 4; ++i, at += stride - 4)
      for (var j = 0; j < 4; j += 2) {
        var code = reader.ReadInterleavedUnsigned();
        if (code < 0 || code > 80)
          return false;
        code <<= 1;
        for (var k = 0; k < 2; ++k) {
          var a = types[at - stride] + 1;
          var b = types[at - 1] + 1;
          var type = Rv30Tables.ItypeFromContext[a * 90 + b * 9 + Rv30Tables.ItypeCode[code + k]];
          types[at++] = (sbyte)type;
          if (type == 9)
            return false;
        }
      }

    return true;
  }

  /// <summary><c>rv40_decode_intra_types</c>.</summary>
  private bool _Rv40IntraTypes(ref Rv34BitReader reader, int at) {
    var types = this._intraTypesHistory;
    var stride = this._intraTypesStride;
    for (var i = 0; i < 4; ++i, at += stride) {
      if (i == 0 && this._firstSliceLine) {
        var pattern = reader.ReadVlc(Rv40Codes.AicTop);
        if (pattern < 0)
          return false;
        types[at + 0] = (sbyte)((pattern >> 2) & 2);
        types[at + 1] = (sbyte)((pattern >> 1) & 2);
        types[at + 2] = (sbyte)(pattern & 2);
        types[at + 3] = (sbyte)((pattern << 1) & 2);
        continue;
      }

      var ptr = at;
      for (var j = 0; j < 4; ++j) {
        int a = types[ptr - stride + 1];
        int b = types[ptr - stride];
        int c = types[ptr - 1];
        var pattern = a + b * (1 << 4) + c * (1 << 8);
        int k;
        for (k = 0; k < Rv40Codes.Mode2Patterns; ++k)
          if (pattern == Rv40Tables.AicTableIndex[k])
            break;

        if (j < 3 && k < Rv40Codes.Mode2Patterns) {
          var pair = reader.ReadVlc(Rv40Codes.AicMode2[k]);
          if (pair < 0)
            return false;
          types[ptr] = (sbyte)(pair >> 4);
          types[ptr + 1] = (sbyte)(pair & 0xF);
          ptr += 2;
          ++j;
        } else {
          int v;
          if (b != -1 && c != -1) {
            v = reader.ReadVlc(Rv40Codes.AicMode1[b + c * 10]!);
            if (v < 0)
              return false;
          } else {
            v = 0;
            switch (c) {
              case -1:
                if (b < 2)
                  v = reader.ReadBit() ^ 1;
                break;
              case 0:
              case 2:
                v = (reader.ReadBit() ^ 1) << 1;
                break;
            }
          }

          types[ptr++] = (sbyte)v;
        }
      }
    }

    return true;
  }

  private bool _DecodeIntraTypes(ref Rv34BitReader reader, int at)
    => this._rv30 ? this._Rv30IntraTypes(ref reader, at) : this._Rv40IntraTypes(ref reader, at);

  // ---------------------------------------------------------------- motion vectors

  private static int _Median(int a, int b, int c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

  private int _MvPosition => this._current!.MotionOrigin + this._mbX * 2 + this._mbY * 2 * this._current.B8Stride;

  private void _Zero8x2(Rv34Picture picture, int dir, int at) {
    var stride = picture.B8Stride;
    picture.MotionX[dir][at] = picture.MotionX[dir][at + 1] = 0;
    picture.MotionY[dir][at] = picture.MotionY[dir][at + 1] = 0;
    picture.MotionX[dir][at + stride] = picture.MotionX[dir][at + stride + 1] = 0;
    picture.MotionY[dir][at + stride] = picture.MotionY[dir][at + stride + 1] = 0;
  }

  /// <summary><c>rv34_pred_mv</c>: median prediction for P macroblocks.</summary>
  private void _PredictMotion(int blockType, int subblock, int dmvIndex) {
    var cur = this._current!;
    var stride = cur.B8Stride;
    var mvPos = this._MvPosition + (subblock & 1) + (subblock >> 1) * stride;
    var avail = _AvailIndexes[subblock];
    var cOffset = subblock == 3 ? -1 : _PartWidth[blockType];
    var mx = cur.MotionX[0];
    var my = cur.MotionY[0];

    int ax = 0, ay = 0, bx, by, cx, cy;
    if (this._availCache[avail - 1] != 0) {
      ax = mx[mvPos - 1];
      ay = my[mvPos - 1];
    }

    if (this._availCache[avail - 4] != 0) {
      bx = mx[mvPos - stride];
      by = my[mvPos - stride];
    } else {
      bx = ax;
      by = ay;
    }

    if (this._availCache[avail + cOffset - 4] == 0) {
      if (this._availCache[avail - 4] != 0 && (this._availCache[avail - 1] != 0 || this._rv30)) {
        cx = mx[mvPos - stride - 1];
        cy = my[mvPos - stride - 1];
      } else {
        cx = ax;
        cy = ay;
      }
    } else {
      cx = mx[mvPos - stride + cOffset];
      cy = my[mvPos - stride + cOffset];
    }

    var vx = (short)(_Median(ax, bx, cx) + this._dmv[dmvIndex, 0]);
    var vy = (short)(_Median(ay, by, cy) + this._dmv[dmvIndex, 1]);
    for (var j = 0; j < _PartHeight[blockType]; ++j)
      for (var i = 0; i < _PartWidth[blockType]; ++i) {
        mx[mvPos + i + j * stride] = vx;
        my[mvPos + i + j * stride] = vy;
      }
  }

  /// <summary><c>calc_add_mv</c>: scales a co-located vector by the B picture's temporal position.</summary>
  private int _ScaleDirect(int dir, int value) {
    var multiplier = dir != 0 ? -this._mvWeight2 : this._mvWeight1;
    return (int)((uint)value * (uint)multiplier + 0x2000) >> 14;
  }

  /// <summary><c>rv34_pred_mv_b</c>: vector prediction for B macroblocks.</summary>
  private void _PredictMotionB(int blockType, int dir) {
    var cur = this._current!;
    var stride = cur.B8Stride;
    var mvPos = this._MvPosition;
    var type = cur.MbType[this._MbPosition];
    var mask = dir != 0 ? Rv34MbFlags.BackwardMv : Rv34MbFlags.ForwardMv;
    var mx = cur.MotionX[dir];
    var my = cur.MotionY[dir];

    int ax = 0, ay = 0, bx = 0, by = 0, cx = 0, cy = 0;
    var available = 0;
    if ((this._availCache[5] & type & mask) != 0) {
      ax = mx[mvPos - 1];
      ay = my[mvPos - 1];
      ++available;
    }

    if ((this._availCache[2] & type & mask) != 0) {
      bx = mx[mvPos - stride];
      by = my[mvPos - stride];
      ++available;
    }

    if (this._availCache[2] != 0 && (this._availCache[4] & type & mask) != 0) {
      cx = mx[mvPos - stride + 2];
      cy = my[mvPos - stride + 2];
      ++available;
    } else if (this._mbX + 1 == this._mbWidth && (this._availCache[1] & type & mask) != 0) {
      cx = mx[mvPos - stride - 1];
      cy = my[mvPos - stride - 1];
      ++available;
    }

    int px, py;
    if (available != 3) {
      px = ax + bx + cx;
      py = ay + by + cy;
      if (available == 2) {
        px /= 2;
        py /= 2;
      }
    } else {
      px = _Median(ax, bx, cx);
      py = _Median(ay, by, cy);
    }

    var vx = (short)(px + this._dmv[dir, 0]);
    var vy = (short)(py + this._dmv[dir, 1]);
    for (var j = 0; j < 2; ++j)
      for (var i = 0; i < 2; ++i) {
        mx[mvPos + i + j * stride] = vx;
        my[mvPos + i + j * stride] = vy;
      }

    if (blockType is MbBBackward or MbBForward)
      this._Zero8x2(cur, dir ^ 1, mvPos);
  }

  /// <summary><c>rv34_pred_mv_rv3</c>: RealVideo 3's B-macroblock prediction, which predicts from forward vectors.</summary>
  private void _PredictMotionRv3(int dir) {
    _ = dir;
    var cur = this._current!;
    var stride = cur.B8Stride;
    var mvPos = this._MvPosition;
    var mx = cur.MotionX[0];
    var my = cur.MotionY[0];

    int ax = 0, ay = 0, bx, by, cx, cy;
    if (this._availCache[5] != 0) {
      ax = mx[mvPos - 1];
      ay = my[mvPos - 1];
    }

    if (this._availCache[2] != 0) {
      bx = mx[mvPos - stride];
      by = my[mvPos - stride];
    } else {
      bx = ax;
      by = ay;
    }

    if (this._availCache[4] == 0) {
      if (this._availCache[2] != 0 && this._availCache[5] != 0) {
        cx = mx[mvPos - stride - 1];
        cy = my[mvPos - stride - 1];
      } else {
        cx = ax;
        cy = ay;
      }
    } else {
      cx = mx[mvPos - stride + 2];
      cy = my[mvPos - stride + 2];
    }

    var vx = (short)(_Median(ax, bx, cx) + this._dmv[0, 0]);
    var vy = (short)(_Median(ay, by, cy) + this._dmv[0, 1]);
    for (var j = 0; j < 2; ++j)
      for (var i = 0; i < 2; ++i)
        for (var k = 0; k < 2; ++k) {
          cur.MotionX[k][mvPos + i + j * stride] = vx;
          cur.MotionY[k][mvPos + i + j * stride] = vy;
        }
  }

  /// <summary><c>rv34_decode_mv</c>: reads vector differences, predicts the vectors and compensates.</summary>
  private bool _DecodeMotion(ref Rv34BitReader reader, int blockType) {
    var cur = this._current!;
    var stride = cur.B8Stride;
    var mvPos = this._MvPosition;

    Array.Clear(this._dmv);
    for (var i = 0; i < _NumMvs[blockType]; ++i) {
      var x = reader.ReadInterleavedSigned();
      var y = reader.ReadInterleavedSigned();
      if (x == int.MinValue || y == int.MinValue)
        return false;
      this._dmv[i, 0] = x;
      this._dmv[i, 1] = y;
    }

    switch (blockType) {
      case MbIntra:
      case MbIntra16x16:
        this._Zero8x2(cur, 0, mvPos);
        return true;
      case MbSkip when this._pictureType == Rv34PictureType.Predicted:
        this._Zero8x2(cur, 0, mvPos);
        this._MotionCompensate(blockType, 0, 0, 0, 2, 2, 0, false, false);
        break;
      case MbSkip:
      case MbBDirect: {
        var next = this._next!;
        var nextType = next.MbType[this._MbPosition];
        if (Rv34MbFlags.IsIntra(nextType) || (nextType & Rv34MbFlags.Skip) != 0) {
          this._Zero8x2(cur, 0, mvPos);
          this._Zero8x2(cur, 1, mvPos);
        } else {
          for (var j = 0; j < 2; ++j)
            for (var i = 0; i < 2; ++i) {
              var at = mvPos + i + j * stride;
              for (var l = 0; l < 2; ++l) {
                cur.MotionX[l][at] = (short)this._ScaleDirect(l, next.MotionX[0][at]);
                cur.MotionY[l][at] = (short)this._ScaleDirect(l, next.MotionY[0][at]);
              }
            }
        }

        if ((nextType & (Rv34MbFlags.Size16x8 | Rv34MbFlags.Size8x16 | Rv34MbFlags.Size8x8)) == 0)
          this._MotionCompensateBoth(blockType);
        else
          this._MotionCompensateBothPerBlock();
        this._Zero8x2(cur, 0, mvPos);
        break;
      }
      case MbP16x16:
      case MbPMix16x16:
        this._PredictMotion(blockType, 0, 0);
        this._MotionCompensate(blockType, 0, 0, 0, 2, 2, 0, false, false);
        break;
      case MbBForward:
      case MbBBackward: {
        this._dmv[1, 0] = this._dmv[0, 0];
        this._dmv[1, 1] = this._dmv[0, 1];
        var dir = blockType == MbBBackward ? 1 : 0;
        if (this._rv30)
          this._PredictMotionRv3(dir);
        else
          this._PredictMotionB(blockType, dir);
        this._MotionCompensate(blockType, 0, 0, 0, 2, 2, dir, false, false);
        break;
      }
      case MbP16x8:
      case MbP8x16:
        this._PredictMotion(blockType, 0, 0);
        this._PredictMotion(blockType, 1 + (blockType == MbP16x8 ? 1 : 0), 1);
        if (blockType == MbP16x8) {
          this._MotionCompensate(blockType, 0, 0, 0, 2, 1, 0, false, false);
          this._MotionCompensate(blockType, 0, 8, stride, 2, 1, 0, false, false);
        } else {
          this._MotionCompensate(blockType, 0, 0, 0, 1, 2, 0, false, false);
          this._MotionCompensate(blockType, 8, 0, 1, 1, 2, 0, false, false);
        }
        break;
      case MbBBidir:
        this._PredictMotionB(blockType, 0);
        this._PredictMotionB(blockType, 1);
        this._MotionCompensateBoth(blockType);
        break;
      case MbP8x8:
        for (var i = 0; i < 4; ++i) {
          this._PredictMotion(blockType, i, i);
          this._MotionCompensate(blockType, (i & 1) << 3, (i & 2) << 2, (i & 1) + (i >> 1) * stride, 1, 1, 0, false, false);
        }
        break;
    }

    return true;
  }

  // ---------------------------------------------------------------- motion compensation

  private readonly byte[][] _weightLuma = [new byte[256], new byte[256]];
  private readonly byte[][] _weightChroma = [new byte[64], new byte[64], new byte[64], new byte[64]];
  private readonly byte[] _window = new byte[24 * 24];
  private readonly byte[] _prediction = new byte[256];

  /// <summary><c>rv34_mc</c> for one partition and one direction.</summary>
  /// <remarks>
  /// The partition size is in 8x8 blocks. Weighted prediction goes into the weighting buffers rather than
  /// the picture; averaging (the second of two directions) blends into the picture rather than replacing.
  /// </remarks>
  private void _MotionCompensate(
    int blockType, int xOffset, int yOffset, int mvOffset, int width, int height, int dir, bool weighted, bool average) {
    _ = blockType;
    var cur = this._current!;
    var reference = (dir != 0 ? this._next : this._last)!;
    var at = this._MvPosition + mvOffset;
    int vx = cur.MotionX[dir][at], vy = cur.MotionY[dir][at];

    int mx, my, lx, ly, umx, umy, uvmx, uvmy;
    if (this._rv30) {
      mx = (vx + (3 << 24)) / 3 - (1 << 24);
      my = (vy + (3 << 24)) / 3 - (1 << 24);
      lx = (vx + (3 << 24)) % 3;
      ly = (vy + (3 << 24)) % 3;
      var chromaX = vx / 2;
      var chromaY = vy / 2;
      umx = (chromaX + (3 << 24)) / 3 - (1 << 24);
      umy = (chromaY + (3 << 24)) / 3 - (1 << 24);
      uvmx = _ChromaCoeffs[(chromaX + (3 << 24)) % 3];
      uvmy = _ChromaCoeffs[(chromaY + (3 << 24)) % 3];
    } else {
      mx = vx >> 2;
      my = vy >> 2;
      lx = vx & 3;
      ly = vy & 3;
      var cx = vx / 2;
      var cy = vy / 2;
      umx = cx >> 2;
      umy = cy >> 2;
      uvmx = (cx & 3) << 1;
      uvmy = (cy & 3) << 1;
      if (uvmx == 6 && uvmy == 6)
        uvmx = uvmy = 4;
    }

    var lumaWidth = width << 3;
    var lumaHeight = height << 3;
    var srcX = this._mbX * 16 + xOffset + mx;
    var srcY = this._mbY * 16 + yOffset + my;
    var uvSrcX = this._mbX * 8 + (xOffset >> 1) + umx;
    var uvSrcY = this._mbY * 8 + (yOffset >> 1) + umy;

    // Every read goes through a window clamped to the macroblock-aligned picture, which is what FFmpeg's
    // edge emulation produces when a vector reaches outside and what a direct read produces inside.
    var windowStride = lumaWidth + 6;
    _Fetch(reference.Luma, reference.LumaOrigin, reference.LumaStride, this._mbWidth * 16, this._mbHeight * 16,
      srcX - 2, srcY - 2, windowStride, lumaHeight + 6, this._window);
    var prediction = this._prediction.AsSpan(0, lumaWidth * lumaHeight);
    Rv34Dsp.PredictLuma(this._rv30, ly * 4 + lx, this._window, 2 * windowStride + 2, windowStride, prediction, lumaWidth, lumaHeight);
    if (weighted)
      _Store(prediction, this._weightLuma[dir], yOffset * 16 + xOffset, 16, lumaWidth, lumaHeight);
    else
      this._Combine(prediction, cur.Luma, cur.LumaOrigin + (this._mbY * 16 + yOffset) * cur.LumaStride + this._mbX * 16 + xOffset,
        cur.LumaStride, lumaWidth, lumaHeight, average);

    var chromaWidth = width << 2;
    var chromaHeight = height << 2;
    var chromaStride = chromaWidth + 1;
    var chromaPrediction = this._prediction.AsSpan(0, chromaWidth * chromaHeight);
    for (var plane = 0; plane < 2; ++plane) {
      var source = plane == 0 ? reference.Cb : reference.Cr;
      _Fetch(source, reference.ChromaOrigin, reference.ChromaStride, this._mbWidth * 8, this._mbHeight * 8,
        uvSrcX, uvSrcY, chromaStride, chromaHeight + 1, this._window);
      Rv34Dsp.PredictChroma(!this._rv30, this._window, 0, chromaStride, chromaPrediction, chromaWidth, chromaHeight, uvmx, uvmy);
      if (weighted)
        _Store(chromaPrediction, this._weightChroma[dir * 2 + plane], (yOffset >> 1) * 8 + (xOffset >> 1), 8, chromaWidth, chromaHeight);
      else {
        var target = plane == 0 ? cur.Cb : cur.Cr;
        this._Combine(chromaPrediction, target,
          cur.ChromaOrigin + (this._mbY * 8 + (yOffset >> 1)) * cur.ChromaStride + this._mbX * 8 + (xOffset >> 1),
          cur.ChromaStride, chromaWidth, chromaHeight, average);
      }
    }
  }

  private static void _Fetch(
    byte[] plane, int origin, int stride, int width, int height, int x0, int y0, int windowWidth, int windowHeight, byte[] window) {
    for (var y = 0; y < windowHeight; ++y) {
      var sy = Math.Clamp(y0 + y, 0, height - 1);
      var row = origin + sy * stride;
      var target = y * windowWidth;
      if (x0 >= 0 && x0 + windowWidth <= width) {
        Array.Copy(plane, row + x0, window, target, windowWidth);
        continue;
      }

      for (var x = 0; x < windowWidth; ++x)
        window[target + x] = plane[row + Math.Clamp(x0 + x, 0, width - 1)];
    }
  }

  private static void _Store(ReadOnlySpan<byte> prediction, byte[] target, int at, int stride, int width, int height) {
    for (var y = 0; y < height; ++y)
      prediction.Slice(y * width, width).CopyTo(target.AsSpan(at + y * stride, width));
  }

  private void _Combine(ReadOnlySpan<byte> prediction, byte[] target, int at, int stride, int width, int height, bool average) {
    if (average)
      Rv34Dsp.Average(prediction, target, at, stride, width, height);
    else
      Rv34Dsp.Put(prediction, target, at, stride, width, height);
  }

  /// <summary><c>rv4_weight</c>: blends the two predictions by the B picture's temporal position.</summary>
  private void _Weight() {
    var cur = this._current!;
    Rv34Dsp.Weight(this._scaledWeight, this._weightLuma[0], this._weightLuma[1], this._weight1, this._weight2,
      cur.Luma, cur.LumaOrigin + this._mbY * 16 * cur.LumaStride + this._mbX * 16, cur.LumaStride, 16);
    var chroma = cur.ChromaOrigin + this._mbY * 8 * cur.ChromaStride + this._mbX * 8;
    Rv34Dsp.Weight(this._scaledWeight, this._weightChroma[0], this._weightChroma[2], this._weight1, this._weight2,
      cur.Cb, chroma, cur.ChromaStride, 8);
    Rv34Dsp.Weight(this._scaledWeight, this._weightChroma[1], this._weightChroma[3], this._weight1, this._weight2,
      cur.Cr, chroma, cur.ChromaStride, 8);
  }

  /// <summary><c>rv34_mc_2mv</c>.</summary>
  private void _MotionCompensateBoth(int blockType) {
    var weighted = !this._rv30 && blockType != MbBBidir && this._weight1 != 8192;
    this._MotionCompensate(blockType, 0, 0, 0, 2, 2, 0, weighted, false);
    if (!weighted)
      this._MotionCompensate(blockType, 0, 0, 0, 2, 2, 1, false, true);
    else {
      this._MotionCompensate(blockType, 0, 0, 0, 2, 2, 1, true, false);
      this._Weight();
    }
  }

  /// <summary><c>rv34_mc_2mv_skip</c>: direct prediction 8x8 block by 8x8 block.</summary>
  private void _MotionCompensateBothPerBlock() {
    var weighted = !this._rv30 && this._weight1 != 8192;
    var stride = this._current!.B8Stride;
    for (var j = 0; j < 2; ++j)
      for (var i = 0; i < 2; ++i) {
        this._MotionCompensate(MbP8x8, i * 8, j * 8, i + j * stride, 1, 1, 0, weighted, false);
        this._MotionCompensate(MbP8x8, i * 8, j * 8, i + j * stride, 1, 1, 1, weighted, !weighted);
      }

    if (weighted)
      this._Weight();
  }
}
