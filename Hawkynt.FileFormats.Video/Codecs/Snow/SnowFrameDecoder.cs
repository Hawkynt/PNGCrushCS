using System;
using System.IO;

namespace FileFormat.Codecs.Snow;

/// <summary>
/// Decodes one Snow packet into a picture, carrying the stream's state from frame to frame.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/snowdec.c</c>, copyright (C) 2004 Michael Niedermayer,
/// LGPL-2.1-or-later, with the shared pieces of <c>snow.c</c>. Where FFmpeg's <c>doc/snow.txt</c>
/// leaves a gap (its FIXMEs) the decoder is what defines the format, and this follows the decoder.
/// <para/>
/// FFmpeg reconstructs a frame in horizontal slices to keep its working set small. This reconstructs
/// each plane whole — every coefficient, then the whole inverse transform, then the whole prediction
/// — which is the order FFmpeg's own encoder uses to build its reference pictures, and gives the same
/// samples.
/// </remarks>
internal sealed class SnowFrameDecoder {

  private readonly SnowState _state;
  private readonly SnowMotion.Scratch _scratch = new();

  internal SnowFrameDecoder(int width, int height) => this._state = new(width, height);

  internal SnowState State => this._state;

  /// <summary>Decodes a packet; throws <see cref="InvalidDataException"/> where FFmpeg returns an error.</summary>
  internal SnowPicture Decode(byte[] packet) {
    var s = this._state;
    var coder = new SnowRangeDecoder(packet);

    var previousLayout = s.Current?.Layout;
    this._DecodeHeader(coder);

    if (previousLayout != null && previousLayout != s.Layout)
      throw new NotSupportedException(
        $"The Snow stream changes its pixel format from {previousLayout} to {s.Layout} part way through, which FFmpeg refuses as well.");

    s.SizePlanes();
    for (var plane = 0; plane < s.PlaneCount; ++plane) {
      var p = s.Planes[plane];
      p.FastMc = p.DiagMc && p.HTaps == 6 && p.HCoeff[0] == 40 && p.HCoeff[1] == -10 && p.HCoeff[2] == 2;
    }

    s.AllocateBlocks();

    if (!s.PrepareFrames())
      throw new InvalidDataException("A Snow inter frame arrived with no reference picture before it; decoding has to start at a keyframe.");

    var picture = _NewPicture(s);
    picture.IsKeyFrame = s.KeyFrame;

    this._DecodeBlocks(coder);

    for (var plane = 0; plane < s.PlaneCount; ++plane)
      this._DecodePlane(coder, plane, picture);

    s.ReleaseOldest();
    s.Current = picture;
    return picture;
  }

  private static SnowPicture _NewPicture(SnowState s) {
    var planes = new byte[s.PlaneCount][];
    var widths = new int[s.PlaneCount];
    var heights = new int[s.PlaneCount];
    for (var plane = 0; plane < s.PlaneCount; ++plane) {
      widths[plane] = s.Planes[plane].Width;
      heights[plane] = s.Planes[plane].Height;
      planes[plane] = new byte[widths[plane] * heights[plane]];
    }

    return new() { Planes = planes, Widths = widths, Heights = heights, Layout = s.Layout };
  }

  // -----------------------------------------------------------------------------------------------
  // Header
  // -----------------------------------------------------------------------------------------------

  private void _DecodeQlogs(SnowRangeDecoder coder) {
    var s = this._state;
    for (var plane = 0; plane < s.PlaneCount; ++plane)
      for (var level = 0; level < s.SpatialDecompositionCount; ++level)
        for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation) {
          int q;
          if (plane == 2)
            q = s.BandQlog[1][level][orientation];
          else if (orientation == 2)
            q = s.BandQlog[plane][level][1];
          else
            q = coder.Symbol(s.HeaderState, 0, true);
          s.BandQlog[plane][level][orientation] = q;
        }
  }

  private void _DecodeHeader(SnowRangeDecoder coder) {
    var s = this._state;
    var keyState = new byte[32];
    Array.Fill(keyState, (byte)SnowState.MidState);

    s.KeyFrame = coder.Bit(keyState, 0) != 0;
    if (s.KeyFrame || s.AlwaysReset) {
      s.ResetContexts();
      s.SpatialDecompositionType = 0;
      s.Qlog = 0;
      s.QBias = 0;
      s.MvScale = 0;
      s.BlockMaxDepth = 0;
    }

    if (s.KeyFrame) {
      var version = coder.Symbol(s.HeaderState, 0, false);
      if (version != 0)
        throw new NotSupportedException($"The Snow keyframe states bitstream version {version}; only version 0 exists.");
      s.Version = version;

      s.AlwaysReset = coder.Bit(s.HeaderState, 0) != 0;
      s.TemporalDecompositionType = coder.Symbol(s.HeaderState, 0, false);
      s.TemporalDecompositionCount = coder.Symbol(s.HeaderState, 0, false);

      var count = coder.Symbol(s.HeaderState, 0, false);
      if (count <= 0 || count > SnowState.MaxDecompositions)
        throw new InvalidDataException($"The Snow keyframe states {count} wavelet decompositions; 1 to {SnowState.MaxDecompositions} are possible.");
      s.SpatialDecompositionCount = count;

      s.ColorspaceType = coder.Symbol(s.HeaderState, 0, false);
      if (s.ColorspaceType == 1) {
        s.PlaneCount = 1;
      } else if (s.ColorspaceType == 0) {
        s.ChromaHShift = coder.Symbol(s.HeaderState, 0, false);
        s.ChromaVShift = coder.Symbol(s.HeaderState, 0, false);
        if ((s.ChromaHShift, s.ChromaVShift) is not ((1, 1) or (0, 0) or (2, 2))) {
          var (h, v) = (s.ChromaHShift, s.ChromaVShift);
          s.ChromaHShift = s.ChromaVShift = 1;
          throw new NotSupportedException(
            $"The Snow keyframe states chroma subsampling shifts {h},{v}; Snow defines only 4:2:0 (1,1), 4:4:4 (0,0) and 4:1:0 (2,2).");
        }
        s.PlaneCount = 3;
      } else {
        var colorspace = s.ColorspaceType;
        s.ChromaHShift = s.ChromaVShift = 1;
        throw new NotSupportedException($"The Snow keyframe states colour space {colorspace}; only 0 (YUV) and 1 (grey) are defined.");
      }

      s.SpatialScalability = coder.Bit(s.HeaderState, 0) != 0;

      var maxRefs = coder.Symbol(s.HeaderState, 0, false);
      if ((uint)maxRefs >= SnowState.MaxRefFrames)
        throw new InvalidDataException($"The Snow keyframe states {maxRefs + 1L} reference pictures; at most {SnowState.MaxRefFrames} are possible.");
      s.MaxRefFramesInUse = maxRefs + 1;

      this._DecodeQlogs(coder);
    }

    if (!s.KeyFrame) {
      if (coder.Bit(s.HeaderState, 0) != 0) {
        for (var plane = 0; plane < Math.Min(s.PlaneCount, 2); ++plane) {
          var p = s.Planes[plane];
          p.DiagMc = coder.Bit(s.HeaderState, 0) != 0;
          var htaps = coder.Symbol(s.HeaderState, 0, false);
          if ((uint)htaps >= SnowState.HTapsMax / 2 - 1)
            throw new InvalidDataException($"The Snow frame states a {htaps * 2L + 2}-tap motion filter; at most {SnowState.HTapsMax} taps are possible.");
          htaps = htaps * 2 + 2;
          p.HTaps = htaps;
          var sum = 0;
          for (var i = htaps / 2; i != 0; --i) {
            var coefficient = (uint)coder.Symbol(s.HeaderState, 0, false);
            if (coefficient > 127)
              throw new InvalidDataException($"The Snow frame states a motion filter coefficient of {coefficient}; at most 127 is possible.");
            p.HCoeff[i] = (sbyte)(coefficient * (1 - 2 * (i & 1)));
            sum += p.HCoeff[i];
          }

          p.HCoeff[0] = (sbyte)(32 - sum);
        }

        s.Planes[2].DiagMc = s.Planes[1].DiagMc;
        s.Planes[2].HTaps = s.Planes[1].HTaps;
        s.Planes[1].HCoeff.CopyTo(s.Planes[2].HCoeff, 0);
      }

      if (coder.Bit(s.HeaderState, 0) != 0) {
        var count = coder.Symbol(s.HeaderState, 0, false);
        if (count <= 0 || count > SnowState.MaxDecompositions)
          throw new InvalidDataException($"The Snow frame states {count} wavelet decompositions; 1 to {SnowState.MaxDecompositions} are possible.");
        s.SpatialDecompositionCount = count;
        this._DecodeQlogs(coder);
      }
    }

    s.SpatialDecompositionType = unchecked(s.SpatialDecompositionType + coder.Symbol(s.HeaderState, 0, true));
    if ((uint)s.SpatialDecompositionType > 1)
      throw new NotSupportedException(
        $"The Snow frame states spatial decomposition type {s.SpatialDecompositionType}; only 0 (9/7 wavelet) and 1 (5/3 wavelet) are defined.");

    if (Math.Min(s.Width >> s.ChromaHShift, s.Height >> s.ChromaVShift) >> (s.SpatialDecompositionCount - 1) <= 1)
      throw new InvalidDataException(
        $"The Snow stream's {s.SpatialDecompositionCount} wavelet decompositions do not fit a {s.Width}x{s.Height} picture.");

    if (s.Width > 65536 - 4)
      throw new NotSupportedException($"A Snow picture {s.Width} samples across is wider than Snow's 65532.");

    s.Qlog = unchecked(s.Qlog + coder.Symbol(s.HeaderState, 0, true));
    s.MvScale = unchecked(s.MvScale + coder.Symbol(s.HeaderState, 0, true));
    s.QBias = unchecked(s.QBias + coder.Symbol(s.HeaderState, 0, true));
    s.BlockMaxDepth = unchecked(s.BlockMaxDepth + coder.Symbol(s.HeaderState, 0, true));
    if (s.BlockMaxDepth > 1 || s.BlockMaxDepth < 0 || (uint)s.MvScale > 256) {
      var (depth, scale) = (s.BlockMaxDepth, s.MvScale);
      s.BlockMaxDepth = 0;
      s.MvScale = 0;
      throw new InvalidDataException($"The Snow frame states block depth {depth} and motion vector scale {scale}; depth 0 or 1 and a scale up to 256 are possible.");
    }

    if (Math.Abs(s.QBias) > 127) {
      var bias = s.QBias;
      s.QBias = 0;
      throw new InvalidDataException($"The Snow frame states a quantiser bias of {bias}; at most 127 either way is possible.");
    }
  }

  // -----------------------------------------------------------------------------------------------
  // Blocks
  // -----------------------------------------------------------------------------------------------

  private void _DecodeBlocks(SnowRangeDecoder coder) {
    var s = this._state;
    for (var y = 0; y < s.BlockHeight; ++y)
      for (var x = 0; x < s.BlockWidth; ++x) {
        if (coder.Exhausted)
          throw new InvalidDataException("The Snow packet ends before its block tree does.");
        this._DecodeBranch(coder, 0, x, y);
      }
  }

  private void _DecodeBranch(SnowRangeDecoder coder, int level, int x, int y) {
    var s = this._state;
    var (left, top, topLeft, topRight) = s.Neighbours(level, x, y);
    var sContext = 2 * left.Level + 2 * top.Level + topLeft.Level + topRight.Level;

    if (s.KeyFrame) {
      var none = SnowBlockNode.Null;
      s.SetBlocks(level, x, y, none.Color0, none.Color1, none.Color2, 0, 0, 0, SnowBlockNode.Intra);
      return;
    }

    if (level == s.BlockMaxDepth || coder.Bit(s.BlockState, 4 + sContext) != 0) {
      int mx, my;
      int l = left.Color0;
      int cb = left.Color1;
      int cr = left.Color2;
      var reference = 0u;
      var refContext = SnowState.Log2(2 * left.Ref) + SnowState.Log2(2 * top.Ref);
      var mxContext = SnowState.Log2(2 * Math.Abs(left.Mx - top.Mx));
      var myContext = SnowState.Log2(2 * Math.Abs(left.My - top.My));

      var type = coder.Bit(s.BlockState, 1 + left.Type + top.Type) != 0 ? SnowBlockNode.Intra : 0;
      if (type != 0) {
        s.PredictMotion(out mx, out my, 0, left, top, topRight);
        var ld = coder.Symbol(s.BlockState, 32, true);
        if (ld is < -255 or > 255)
          throw new InvalidDataException($"A Snow intra block states a luma change of {ld}.");
        l += ld;
        if (s.PlaneCount > 2) {
          var cbd = coder.Symbol(s.BlockState, 64, true);
          var crd = coder.Symbol(s.BlockState, 96, true);
          if (cbd is < -255 or > 255 || crd is < -255 or > 255)
            throw new InvalidDataException($"A Snow intra block states chroma changes of {cbd} and {crd}.");
          cb += cbd;
          cr += crd;
        }
      } else {
        if (s.RefFrames > 1)
          reference = (uint)coder.Symbol(s.BlockState, 128 + 1024 + 32 * refContext, false);
        if (reference >= s.RefFrames)
          throw new InvalidDataException($"A Snow block points at reference {reference}, and the frame has {s.RefFrames}.");

        s.PredictMotion(out mx, out my, (int)reference, left, top, topRight);
        var reused = reference != 0 ? 16 : 0;
        mx = unchecked(mx + coder.Symbol(s.BlockState, 128 + 32 * (mxContext + reused), true));
        my = unchecked(my + coder.Symbol(s.BlockState, 128 + 32 * (myContext + reused), true));
      }

      s.SetBlocks(level, x, y, l, cb, cr, mx, my, (int)reference, type);
    } else {
      this._DecodeBranch(coder, level + 1, 2 * x + 0, 2 * y + 0);
      this._DecodeBranch(coder, level + 1, 2 * x + 1, 2 * y + 0);
      this._DecodeBranch(coder, level + 1, 2 * x + 0, 2 * y + 1);
      this._DecodeBranch(coder, level + 1, 2 * x + 1, 2 * y + 1);
    }
  }

  // -----------------------------------------------------------------------------------------------
  // Coefficients and reconstruction
  // -----------------------------------------------------------------------------------------------

  /// <summary>A band's nonzero coefficients, row by row, as FFmpeg's <c>x_and_coeff</c> list holds them.</summary>
  private sealed class CoefficientList(int capacity) {
    internal readonly short[] X = new short[capacity];
    internal readonly ushort[] Coeff = new ushort[capacity];
  }

  private void _DecodePlane(SnowRangeDecoder coder, int planeIndex, SnowPicture picture) {
    var s = this._state;
    var plane = s.Planes[planeIndex];
    var w = plane.Width;
    var h = plane.Height;
    var bands = s.BandLayout(planeIndex);
    var lists = new CoefficientList[s.SpatialDecompositionCount][];

    for (var level = 0; level < s.SpatialDecompositionCount; ++level) {
      lists[level] = new CoefficientList[4];
      for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation) {
        var band = bands[level][orientation];
        var list = new CoefficientList((band.Width + 1) * band.Height + 1);
        lists[level][orientation] = list;
        var parent = level != 0 ? lists[level - 1][orientation] : null;
        var parentWidth = level != 0 ? bands[level - 1][orientation].Width : 0;
        _UnpackCoefficients(coder, s.BandStates[planeIndex][level][orientation], band, list, parent, parentWidth);
      }
    }

    var buffer = new short[w * h];
    var lossless = s.Qlog == SnowState.LosslessQlog;
    for (var level = 0; level < s.SpatialDecompositionCount; ++level)
      for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation) {
        var band = bands[level][orientation];
        var isLowPass = level == 0 && orientation == 0;
        var (mul, add) = s.Quantiser(s.BandQlog[planeIndex][level][orientation]);
        if (isLowPass || lossless) {
          mul = 1 << SnowState.QExpShift;
          add = 0;
        }

        _Place(buffer, band, lists[level][orientation], mul, add);
        if (!isLowPass)
          continue;

        Correlate(buffer, band);
        if (!lossless) {
          var (lowMul, lowAdd) = s.Quantiser(s.BandQlog[planeIndex][level][orientation]);
          Dequantize(buffer, band, lowMul, lowAdd);
        }
      }

    Reconstruct(s, planeIndex, buffer, picture.Planes[planeIndex], this._scratch);
  }

  /// <summary>
  /// Inverse transform, lossless rescale and prediction: what both ends do to turn a plane's
  /// dequantised coefficients into its pixels.
  /// </summary>
  internal static void Reconstruct(
    SnowState s, int planeIndex, short[] buffer, byte[] output, SnowMotion.Scratch scratch, int[]? prediction = null) {
    var plane = s.Planes[planeIndex];
    var w = plane.Width;
    var h = plane.Height;

    SnowWavelet.Inverse(buffer, w, h, w, s.SpatialDecompositionType, s.SpatialDecompositionCount);

    if (s.Qlog == SnowState.LosslessQlog)
      for (var i = 0; i < buffer.Length; ++i)
        buffer[i] = (short)(buffer[i] << SnowState.FracBits);

    if (s.KeyFrame) {
      for (var i = 0; i < w * h; ++i)
        output[i] = _Clip((buffer[i] + (128 << SnowState.FracBits) + (1 << (SnowState.FracBits - 1))) >> SnowState.FracBits);
      return;
    }

    if (prediction == null) {
      prediction = new int[w * h];
      SnowMotion.PredictPlane(s, planeIndex, prediction, scratch);
    }

    for (var i = 0; i < w * h; ++i)
      output[i] = _Clip((prediction[i] + buffer[i] + (1 << (SnowState.FracBits - 1))) >> SnowState.FracBits);
  }

  private static byte _Clip(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

  /// <summary>Writes a band's coefficients into the plane buffer, dequantising as it goes.</summary>
  private static void _Place(short[] buffer, SnowBandGeometry band, CoefficientList list, int mul, int add) {
    var index = 0;
    for (var y = 0; y < band.Height; ++y) {
      var row = band.Offset + y * band.Stride;
      buffer.AsSpan(row, band.Width).Clear();
      int v = list.Coeff[index];
      int x = list.X[index++];
      while (x < band.Width) {
        var t = (int)((uint)(v >> 1) * (uint)mul + (uint)add) >> SnowState.QExpShift;
        var u = -(v & 1);
        buffer[row + x] = (short)((t ^ u) - u);
        v = list.Coeff[index];
        x = list.X[index++];
      }
    }
  }

  /// <summary>Undoes the low-pass band's spatial prediction in raster order (FFmpeg's <c>correlate</c>).</summary>
  internal static void Correlate(short[] buffer, SnowBandGeometry band) {
    for (var y = 0; y < band.Height; ++y) {
      var line = band.Offset + y * band.Stride;
      var prev = line - band.Stride;
      for (var x = 0; x < band.Width; ++x) {
        int predicted;
        if (x != 0)
          predicted = y != 0
            ? SnowState.Median(buffer[line + x - 1], buffer[prev + x], buffer[line + x - 1] + buffer[prev + x] - buffer[prev + x - 1])
            : buffer[line + x - 1];
        else if (y != 0)
          predicted = buffer[prev + x];
        else
          continue;

        buffer[line + x] = (short)(buffer[line + x] + predicted);
      }
    }
  }

  /// <summary>Scales the low-pass band from quantiser steps to samples (FFmpeg's <c>dequantize</c>).</summary>
  internal static void Dequantize(short[] buffer, SnowBandGeometry band, int mul, int add) {
    for (var y = 0; y < band.Height; ++y) {
      var line = band.Offset + y * band.Stride;
      for (var x = 0; x < band.Width; ++x) {
        int i = buffer[line + x];
        if (i < 0)
          buffer[line + x] = (short)(0u - (((uint)-i * (uint)mul + (uint)add) >> SnowState.QExpShift));
        else if (i > 0)
          buffer[line + x] = (short)(((uint)i * (uint)mul + (uint)add) >> SnowState.QExpShift);
      }
    }
  }

  /// <summary>
  /// Reads one band's coefficients: context-coded where a neighbour or the parent is nonzero, run
  /// coded through the zero regions (FFmpeg's <c>unpack_coeffs</c>).
  /// </summary>
  private static void _UnpackCoefficients(
    SnowRangeDecoder coder, byte[] state, SnowBandGeometry band, CoefficientList list, CoefficientList? parent, int parentWidth) {
    var w = band.Width;
    var h = band.Height;
    var xs = list.X;
    var coeffs = list.Coeff;
    var capacity = xs.Length;
    var xc = 0;
    var prevXc = -1;
    var prev2Xc = 0;
    var parentXc = parent != null ? 0 : -1;
    var prevParentXc = parentXc;

    // Reads past the end of a list land on FFmpeg's zeroed allocation.
    int ParentX(int at) => at < parent!.X.Length ? parent.X[at] : 0;
    int ParentCoeff(int at) => at < parent!.Coeff.Length ? parent.Coeff[at] : 0;

    var runs = coder.Symbol2(state, 30 * 32, 0);
    int run;
    if (runs-- > 0)
      run = coder.Symbol2(state, 1 * 32, 3);
    else
      run = int.MaxValue;

    for (var y = 0; y < h; ++y) {
      var v = 0;
      int lt, t = 0, rt = 0;

      if (y != 0 && xs[prevXc] == 0)
        rt = coeffs[prevXc];

      for (var x = 0; x < w; ++x) {
        var p = 0;
        var l = v;

        lt = t;
        t = rt;

        if (y != 0) {
          if (xs[prevXc] <= x)
            ++prevXc;
          rt = xs[prevXc] == x + 1 ? coeffs[prevXc] : 0;
        }

        if (parentXc >= 0) {
          if (x >> 1 > ParentX(parentXc))
            ++parentXc;
          if (x >> 1 == ParentX(parentXc))
            p = ParentCoeff(parentXc);
        }

        if ((l | lt | t | rt | p) != 0) {
          var context = SnowState.Log2(3 * (l >> 1) + (lt >> 1) + (t & ~1) + (rt >> 1) + (p >> 1));

          v = coder.Bit(state, context);
          if (v != 0) {
            v = 2 * (coder.Symbol2(state, (context + 2) * 32, context - 4) + 1);
            v += coder.Bit(state, 16 + 1 + 3 + SnowTables.Quant3bA[l & 0xFF] + 3 * SnowTables.Quant3bA[t & 0xFF]);
            if ((ushort)v != v)
              v = 1;

            _Require(xc < capacity - 1);
            xs[xc] = (short)x;
            coeffs[xc++] = (ushort)v;
          }
        } else if (run == 0) {
          if (runs-- > 0)
            run = coder.Symbol2(state, 1 * 32, 3);
          else
            run = int.MaxValue;

          v = 2 * (coder.Symbol2(state, 2 * 32, 0 - 4) + 1);
          v += coder.Bit(state, 16 + 1 + 3);
          if ((ushort)v != v)
            v = 1;

          _Require(xc < capacity - 1);
          xs[xc] = (short)x;
          coeffs[xc++] = (ushort)v;
        } else {
          --run;
          v = 0;
          var maxRun = y != 0 ? Math.Min(run, xs[prevXc] - x - 2) : Math.Min(run, w - x - 1);
          if (parentXc >= 0)
            maxRun = Math.Min(maxRun, 2 * ParentX(parentXc) - x - 1);
          _Require(maxRun >= 0);

          x += maxRun;
          run -= maxRun;
        }
      }

      _Require(xc < capacity);
      xs[xc++] = (short)(w + 1);
      prevXc = prev2Xc;
      prev2Xc = xc;

      if (parentXc >= 0) {
        if ((y & 1) != 0) {
          while (ParentX(parentXc) != parentWidth + 1) {
            ++parentXc;
            _Require(parentXc < parent!.X.Length);
          }

          ++parentXc;
          prevParentXc = parentXc;
        } else {
          parentXc = prevParentXc;
        }
      }
    }

    _Require(xc < capacity);
    xs[xc] = (short)(w + 1);
  }

  private static void _Require(bool condition) {
    if (!condition)
      throw new InvalidDataException("A Snow coefficient band's run coding steps outside the band, which no encoder produces.");
  }
}
