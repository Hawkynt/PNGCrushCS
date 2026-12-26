using System;
using System.IO;
using FileFormat.Codecs.Dv;

namespace FileFormat.Codecs.RealVideo;

/// <summary>The three kinds of picture a RealVideo 2 slice header names.</summary>
internal enum Rv20PictureKind {
  Intra,
  Predicted,
  Bidirectional,
}

/// <summary>
/// Decodes the slices of one RealVideo 2 picture: the H.263 macroblock layer with Annex I advanced
/// intra coding in intra pictures, Annex T modified quantisation everywhere, H.263 B macroblocks with
/// MPEG-4 style direct mode, and the Annex J loop filter.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>ituh263dec.c</c> (<c>ff_h263_decode_mb</c>, <c>h263_decode_block</c>,
/// <c>h263_pred_acdc</c>, <c>set_direct_mv</c>), <c>h263.c</c> (<c>ff_h263_pred_motion</c>,
/// <c>ff_h263_loop_filter</c>), <c>mpegvideo_dec.c</c>/<c>mpegvideo_motion.c</c> (reconstruction and
/// half-sample motion compensation) and <c>mpegvideo_unquantize.c</c>, LGPL-2.1-or-later. The inverse
/// transform is FFmpeg's integer <c>simple_idct</c> (<see cref="DvInverseDct"/>), which is what FFmpeg
/// reconstructs RealVideo 2 with, so pictures agree sample for sample rather than to within the
/// accuracy H.263 allows an inverse transform.
/// <para/>
/// Coefficients live in sixteen-bit blocks exactly as FFmpeg holds them, so a level that overflows
/// them in a damaged stream wraps the same way there and here. Every macroblock of the picture must be
/// decoded; a picture with a hole is refused rather than concealed.
/// </remarks>
internal sealed class Rv20PictureDecoder {

  private const int _UNAVAILABLE = 1024;

  private readonly Rv20Frame _target;
  private readonly Rv20Frame? _forward;
  private readonly Rv20Frame? _backward;
  private readonly Rv20PictureKind _kind;
  private readonly bool _noRounding;
  private readonly bool _longVectors;
  private readonly int _pastToFuture;
  private readonly int _pastToCurrent;
  private readonly int _macroblockWidth;
  private readonly int _macroblockHeight;

  // Annex I prediction state: the reconstructed DC of every block and the first row and column of
  // its quantised coefficients, on grids with a border of "unavailable" round them.
  private readonly short[]? _dcLuma;
  private readonly short[]? _dcCb;
  private readonly short[]? _dcCr;
  private readonly short[]? _acLuma;
  private readonly short[]? _acCb;
  private readonly short[]? _acCr;
  private readonly int _lumaGrid;
  private readonly int _chromaGrid;

  // B-picture vector fields, one per direction, on the same 8x8 grid as a frame's.
  private readonly short[]? _bX0;
  private readonly short[]? _bY0;
  private readonly short[]? _bX1;
  private readonly short[]? _bY1;

  private readonly bool[] _decoded;

  private int _quantiser;
  private int _chromaQuantiser;
  private int _x;
  private int _y;
  private int _resyncX;
  private bool _firstSliceLine;

  // The macroblock being decoded.
  private readonly short[] _blocks = new short[6 * 64];
  private readonly int[] _lastIndex = new int[6];
  private bool _intra;
  private bool _acPrediction;
  private bool _predictFromLeft;
  private bool _forwardUsed;
  private bool _backwardUsed;
  private bool _direct;
  private bool _fourVectors;
  private readonly int[] _vectorX0 = new int[4];
  private readonly int[] _vectorY0 = new int[4];
  private readonly int[] _vectorX1 = new int[4];
  private readonly int[] _vectorY1 = new int[4];

  internal Rv20PictureDecoder(
    Rv20Frame target, Rv20PictureKind kind, Rv20Frame? forward, Rv20Frame? backward,
    bool noRounding, bool longVectors, int pastToFuture, int pastToCurrent) {
    this._target = target;
    this._kind = kind;
    this._forward = forward;
    this._backward = backward;
    this._noRounding = noRounding;
    this._longVectors = longVectors;
    this._pastToFuture = pastToFuture;
    this._pastToCurrent = pastToCurrent;
    this._macroblockWidth = target.MacroblockWidth;
    this._macroblockHeight = target.MacroblockHeight;
    this._decoded = new bool[this._macroblockWidth * this._macroblockHeight];

    if (kind == Rv20PictureKind.Intra) {
      this._lumaGrid = this._macroblockWidth * 2 + 1;
      this._chromaGrid = this._macroblockWidth + 1;
      var lumaCells = this._lumaGrid * (this._macroblockHeight * 2 + 1);
      var chromaCells = this._chromaGrid * (this._macroblockHeight + 1);
      this._dcLuma = new short[lumaCells];
      this._dcCb = new short[chromaCells];
      this._dcCr = new short[chromaCells];
      this._dcLuma.AsSpan().Fill(_UNAVAILABLE);
      this._dcCb.AsSpan().Fill(_UNAVAILABLE);
      this._dcCr.AsSpan().Fill(_UNAVAILABLE);
      this._acLuma = new short[lumaCells * 16];
      this._acCb = new short[chromaCells * 16];
      this._acCr = new short[chromaCells * 16];
    } else if (kind == Rv20PictureKind.Bidirectional) {
      var cells = target.MotionX.Length;
      this._bX0 = new short[cells];
      this._bY0 = new short[cells];
      this._bX1 = new short[cells];
      this._bY1 = new short[cells];
    }
  }

  /// <summary>Whether every macroblock of the picture has been decoded.</summary>
  internal bool IsComplete => Array.TrueForAll(this._decoded, static d => d);

  /// <summary>
  /// Decodes one slice: from <paramref name="firstMacroblock"/> on until the slice's bits run out, as
  /// FFmpeg's <c>rv10_decode_packet</c> does.
  /// </summary>
  /// <param name="reader">Positioned after the slice header.</param>
  /// <param name="size">The slice's length in bytes.</param>
  /// <param name="extendedSize">How far a slice that overruns its stated length may run on, in bytes.</param>
  /// <param name="firstMacroblock">The address the slice header states.</param>
  /// <param name="quantiser">The quantiser the slice header states.</param>
  /// <returns>How many bits of the slice the macroblocks used up to, which tells the caller whether the next slice was consumed.</returns>
  internal int DecodeSlice(ref Rv20BitReader reader, int size, int extendedSize, int firstMacroblock, int quantiser) {
    var total = this._macroblockWidth * this._macroblockHeight;
    if ((uint)firstMacroblock >= (uint)total)
      throw new InvalidDataException(
        $"A RealVideo 2 slice begins at macroblock {firstMacroblock} of a picture of {total}.");

    this._SetQuantiser(quantiser);
    this._x = firstMacroblock % this._macroblockWidth;
    this._y = firstMacroblock / this._macroblockWidth;
    this._resyncX = this._x;
    this._firstSliceLine = true;

    var active = size * 8;
    var bufferBits = Math.Max(size, extendedSize) * 8;
    for (var left = total - firstMacroblock; left > 0; --left) {
      try {
        this._DecodeMacroblock(ref reader);
      } catch (InvalidDataException failure) {
        throw new InvalidDataException($"Macroblock ({this._x}, {this._y}): {failure.Message}", failure);
      }

      if (reader.Position > bufferBits)
        throw new InvalidDataException("A RealVideo 2 macroblock runs past the end of its slice.");

      var end = false;
      if (active >= reader.Position) {
        var lookahead = reader.Peek(16);
        if (reader.Position + 16 > active)
          lookahead >>= reader.Position + 16 - active;
        end = lookahead == 0;
      }

      if (active < reader.Position && extendedSize * 8 >= reader.Position) {
        active = extendedSize * 8;
        end = false;
      }

      if (active < reader.Position)
        throw new InvalidDataException(
          $"Macroblock ({this._x}, {this._y}) of a RealVideo 2 slice runs {reader.Position - active} bit(s) past the slice.");

      if (this._kind != Rv20PictureKind.Bidirectional)
        this._RecordMotion();
      this._Reconstruct();
      this._decoded[this._y * this._macroblockWidth + this._x] = true;

      if (++this._x == this._macroblockWidth) {
        this._x = 0;
        ++this._y;
      }

      if (this._x == this._resyncX)
        this._firstSliceLine = false;
      if (end)
        break;
    }

    return active;
  }

  /// <summary>Runs the loop filter over the finished picture, in the order FFmpeg runs it per macroblock.</summary>
  internal void Finish() => Rv20LoopFilter.Apply(this._target);

  // ============================================================================================
  // Macroblock layer
  // ============================================================================================

  private void _SetQuantiser(int quantiser) {
    this._quantiser = Math.Clamp(quantiser, 1, 31);
    this._chromaQuantiser = Rv20Tables.ChromaQuantiser[this._quantiser];
  }

  private void _DecodeDquant(ref Rv20BitReader reader) {
    int quantiser;
    if (reader.ReadBit() != 0)
      quantiser = Rv20Tables.ModifiedQuantiser[reader.ReadBit()][this._quantiser];
    else
      quantiser = reader.Read(5);
    this._SetQuantiser(quantiser);
  }

  private void _DecodeMacroblock(ref Rv20BitReader reader) {
    var address = this._y * this._macroblockWidth + this._x;
    this._blocks.AsSpan().Clear();
    this._intra = false;
    this._acPrediction = false;
    this._forwardUsed = false;
    this._backwardUsed = false;
    this._direct = false;
    this._fourVectors = false;
    this._target.Skipped[address] = false;
    this._target.FourVectors[address] = false;

    int chromaPattern, luminancePattern;
    var dquant = false;

    switch (this._kind) {
      case Rv20PictureKind.Predicted: {
        int mcbpc;
        do {
          if (reader.ReadBit() != 0) {
            this._target.Skipped[address] = true;
            this._forwardUsed = true;
            Array.Clear(this._vectorX0);
            Array.Clear(this._vectorY0);
            Array.Fill(this._lastIndex, -1);
            return;
          }

          mcbpc = Rv20Tables.InterMcbpc.Read(ref reader);
        } while (mcbpc == 20);

        dquant = (mcbpc & 8) != 0;
        chromaPattern = mcbpc & 3;
        if ((mcbpc & 4) != 0) {
          this._intra = true;
          break;
        }

        luminancePattern = Rv20Tables.Cbpy.Read(ref reader) ^ 0xF;
        if (dquant)
          this._DecodeDquant(ref reader);

        this._forwardUsed = true;
        if ((mcbpc & 16) == 0) {
          var (px, py) = this._Predict(this._target.MotionX, this._target.MotionY, 0);
          var mx = this._DecodeMotion(ref reader, px);
          var my = this._DecodeMotion(ref reader, py);
          Array.Fill(this._vectorX0, mx);
          Array.Fill(this._vectorY0, my);
        } else {
          this._fourVectors = true;
          this._target.FourVectors[address] = true;
          for (var block = 0; block < 4; ++block) {
            var (px, py) = this._Predict(this._target.MotionX, this._target.MotionY, block);
            this._vectorX0[block] = this._DecodeMotion(ref reader, px);
            this._vectorY0[block] = this._DecodeMotion(ref reader, py);
            var at = this._target.MotionIndex(this._x, this._y, block);
            this._target.MotionX[at] = (short)this._vectorX0[block];
            this._target.MotionY[at] = (short)this._vectorY0[block];
          }
        }

        this._ReadBlocks(ref reader, chromaPattern | (luminancePattern << 2));
        return;
      }

      case Rv20PictureKind.Bidirectional: {
        for (var block = 0; block < 4; ++block) {
          var at = this._target.MotionIndex(this._x, this._y, block);
          this._bX0![at] = this._bY0![at] = this._bX1![at] = this._bY1![at] = 0;
        }

        int type;
        do
          type = Rv20Tables.BidirectionalType.Read(ref reader);
        while (type == 12);

        var hasPattern = type is not (0 or 3 or 6 or 9);
        var hasQuantiser = type is 2 or 5 or 8 or 11 or 14;
        if (type >= 13) {
          chromaPattern = Rv20Tables.BidirectionalCbpc.Read(ref reader);
          dquant = hasQuantiser;
          this._intra = true;
          break;
        }

        var pattern = 0;
        if (hasPattern) {
          chromaPattern = Rv20Tables.BidirectionalCbpc.Read(ref reader);
          luminancePattern = Rv20Tables.Cbpy.Read(ref reader) ^ 0xF;
          pattern = chromaPattern | (luminancePattern << 2);
        }

        if (hasQuantiser)
          this._DecodeDquant(ref reader);

        if (type <= 2) {
          this._direct = true;
          this._forwardUsed = this._backwardUsed = true;
          this._SetDirectVectors();
        } else {
          if (type is >= 3 and <= 5 or >= 9) {
            this._forwardUsed = true;
            var (px, py) = this._Predict(this._bX0!, this._bY0!, 0);
            var mx = this._DecodeMotion(ref reader, px);
            var my = this._DecodeMotion(ref reader, py);
            Array.Fill(this._vectorX0, mx);
            Array.Fill(this._vectorY0, my);
            this._FillMacroblock(this._bX0!, this._bY0!, mx, my);
          }

          if (type >= 6) {
            this._backwardUsed = true;
            var (px, py) = this._Predict(this._bX1!, this._bY1!, 0);
            var mx = this._DecodeMotion(ref reader, px);
            var my = this._DecodeMotion(ref reader, py);
            Array.Fill(this._vectorX1, mx);
            Array.Fill(this._vectorY1, my);
            this._FillMacroblock(this._bX1!, this._bY1!, mx, my);
          }
        }

        this._ReadBlocks(ref reader, pattern);
        return;
      }

      default: {
        int mcbpc;
        do
          mcbpc = Rv20Tables.IntraMcbpc.Read(ref reader);
        while (mcbpc == 8);

        dquant = (mcbpc & 4) != 0;
        chromaPattern = mcbpc & 3;
        this._intra = true;
        break;
      }
    }

    // Intra macroblock, in any kind of picture.
    if (this._kind == Rv20PictureKind.Intra) {
      this._acPrediction = reader.ReadBit() != 0;
      if (this._acPrediction)
        this._predictFromLeft = reader.ReadBit() != 0;
    }

    luminancePattern = Rv20Tables.Cbpy.Read(ref reader);
    if (dquant)
      this._DecodeDquant(ref reader);

    this._ReadBlocks(ref reader, chromaPattern | (luminancePattern << 2));
  }

  private void _FillMacroblock(short[] fieldX, short[] fieldY, int x, int y) {
    for (var block = 0; block < 4; ++block) {
      var at = this._target.MotionIndex(this._x, this._y, block);
      fieldX[at] = (short)x;
      fieldY[at] = (short)y;
    }
  }

  /// <summary><c>set_direct_mv</c>: scales the co-located vectors of the future reference.</summary>
  private void _SetDirectVectors() {
    var future = this._backward!;
    var address = this._y * this._macroblockWidth + this._x;
    var perBlock = future.FourVectors[address];
    var pp = this._pastToFuture;
    var pb = this._pastToCurrent;
    for (var block = 0; block < 4; ++block) {
      var source = future.MotionIndex(this._x, this._y, perBlock ? block : 0);
      int px = future.MotionX[source];
      int py = future.MotionY[source];
      this._vectorX0[block] = px * pb / pp;
      this._vectorY0[block] = py * pb / pp;
      this._vectorX1[block] = px * (pb - pp) / pp;
      this._vectorY1[block] = py * (pb - pp) / pp;
    }
  }

  /// <summary><c>ff_h263_update_motion_val</c> for a single-vector macroblock.</summary>
  private void _RecordMotion() {
    var address = this._y * this._macroblockWidth + this._x;
    this._target.Quantiser[address] = (byte)this._quantiser;
    if (this._fourVectors)
      return;

    var x = this._intra ? 0 : this._vectorX0[0];
    var y = this._intra ? 0 : this._vectorY0[0];
    this._FillMacroblock(this._target.MotionX, this._target.MotionY, x, y);
  }

  private (int X, int Y) _Predict(short[] fieldX, short[] fieldY, int block)
    => PredictVector(fieldX, fieldY, this._target.MotionStride, this._target.MotionIndex(this._x, this._y, block),
      block, this._firstSliceLine, this._x == this._resyncX);

  /// <summary><c>ff_h263_pred_motion</c> without the MPEG-4 only branches.</summary>
  /// <param name="fieldX">Horizontal vectors on the 8x8 grid.</param>
  /// <param name="fieldY">Vertical vectors on the 8x8 grid.</param>
  /// <param name="stride">Width of the grid, one wider than the picture's blocks.</param>
  /// <param name="at">Where the block sits on the grid.</param>
  /// <param name="block">Which of the macroblock's four blocks is predicted.</param>
  /// <param name="firstSliceLine">Whether the macroblock is on the first row of its slice.</param>
  /// <param name="atResync">Whether the macroblock is in the slice's first column.</param>
  internal static (int X, int Y) PredictVector(
    short[] fieldX, short[] fieldY, int stride, int at, int block, bool firstSliceLine, bool atResync) {
    static int Get(short[] field, int index) => (uint)index < (uint)field.Length ? field[index] : 0;

    var leftX = Get(fieldX, at - 1);
    var leftY = Get(fieldY, at - 1);
    var offset = block switch { 0 => 2, 1 or 2 => 1, _ => -1 };

    if (firstSliceLine && block < 3) {
      switch (block) {
        case 0:
          return atResync ? (0, 0) : (leftX, leftY);
        case 1:
          return (leftX, leftY);
        default: {
          if (atResync)
            leftX = leftY = 0;
          var aboveX = Get(fieldX, at - stride);
          var aboveY = Get(fieldY, at - stride);
          var cornerX = Get(fieldX, at + offset - stride);
          var cornerY = Get(fieldY, at + offset - stride);
          return (_Median(leftX, aboveX, cornerX), _Median(leftY, aboveY, cornerY));
        }
      }
    }

    return (
      _Median(leftX, Get(fieldX, at - stride), Get(fieldX, at + offset - stride)),
      _Median(leftY, Get(fieldY, at - stride), Get(fieldY, at + offset - stride)));
  }

  private static int _Median(int a, int b, int c) {
    if (a > b)
      (a, b) = (b, a);
    if (b > c)
      b = c;
    return a > b ? a : b;
  }

  /// <summary><c>ff_h263_decode_motion</c> with an f_code of one.</summary>
  private int _DecodeMotion(ref Rv20BitReader reader, int predictor) {
    var code = Rv20Tables.MotionVector.Read(ref reader);
    if (code == 0)
      return predictor;

    var value = reader.ReadBit() != 0 ? -code : code;
    value += predictor;
    if (!this._longVectors)
      return (value << 26) >> 26;

    if (predictor < -31 && value < -63)
      value += 64;
    if (predictor > 32 && value > 63)
      value -= 64;
    return value;
  }

  // ============================================================================================
  // Block layer
  // ============================================================================================

  private void _ReadBlocks(ref Rv20BitReader reader, int pattern) {
    for (var block = 0; block < 6; ++block)
      this._ReadBlock(ref reader, block, (pattern & (32 >> block)) != 0);
  }

  private void _ReadBlock(ref Rv20BitReader reader, int n, bool coded) {
    var block = this._blocks.AsSpan(n * 64, 64);
    var advanced = this._intra && this._kind == Rv20PictureKind.Intra;
    var scan = Rv20Tables.ZigZag;
    var table = Rv20Tables.InterCoefficient;
    var runs = Rv20Tables.InterRun;
    var levels = Rv20Tables.InterLevel;
    int i;

    if (advanced) {
      i = 0;
      if (!coded) {
        this._PredictIntraCoefficients(block, n);
        this._lastIndex[n] = 0;
        return;
      }

      table = Rv20Tables.IntraCoefficient;
      runs = Rv20Tables.IntraRun;
      levels = Rv20Tables.IntraLevel;
      if (this._acPrediction)
        scan = this._predictFromLeft ? Rv20Tables.VerticalScan : Rv20Tables.HorizontalScan;
    } else if (this._intra) {
      var dc = reader.Read(8);
      if (dc == 255)
        dc = 128;
      block[0] = (short)dc;
      i = 1;
    } else {
      i = 0;
    }

    if (!coded) {
      this._lastIndex[n] = i - 1;
      return;
    }

    --i;
    for (; ; ) {
      var symbol = table.Read(ref reader);
      int run, level;
      if (symbol == Rv20Tables.CoefficientEscape) {
        run = reader.Read(7) + 1;
        level = (sbyte)reader.Read(8);
        if (level == -128) {
          var low = reader.Read(5);
          level = low | (reader.ReadSigned(6) * 32);
        }
      } else {
        run = runs[symbol] + 1 + (symbol >= Rv20Tables.CoefficientFirstLast ? 192 : 0);
        level = levels[symbol];
        if (reader.ReadBit() != 0)
          level = -level;
      }

      i += run;
      if (i >= 64) {
        i = i - run + ((run - 1) & 63) + 1;
        if (i < 64) {
          block[scan[i]] = (short)level;
          break;
        }

        throw new InvalidDataException(
          $"A run in block {n} of macroblock ({this._x}, {this._y}) reaches past the sixty-four coefficients of a block.");
      }

      block[scan[i]] = (short)level;
    }

    if (advanced)
      this._PredictIntraCoefficients(block, n);
    this._lastIndex[n] = i;
  }

  /// <summary><c>h263_pred_acdc</c>: Annex I's DC and optional first-row or first-column prediction.</summary>
  private void _PredictIntraCoefficients(Span<short> block, int n) {
    short[] dc, ac;
    int at, wrap, scale;
    if (n < 4) {
      wrap = this._lumaGrid;
      at = (this._y * 2 + (n >> 1) + 1) * wrap + this._x * 2 + (n & 1) + 1;
      dc = this._dcLuma!;
      ac = this._acLuma!;
      scale = Rv20Tables.AdvancedIntraDcScale[this._quantiser];
    } else {
      wrap = this._chromaGrid;
      at = (this._y + 1) * wrap + this._x + 1;
      dc = n == 4 ? this._dcCb! : this._dcCr!;
      ac = n == 4 ? this._acCb! : this._acCr!;
      scale = Rv20Tables.AdvancedIntraDcScale[this._chromaQuantiser];
    }

    int left = dc[at - 1];
    int above = dc[at - wrap];
    if (this._firstSliceLine && n != 3) {
      if (n != 2)
        above = _UNAVAILABLE;
      if (n != 1 && this._x == this._resyncX)
        left = _UNAVAILABLE;
    }

    int prediction;
    if (this._acPrediction) {
      prediction = _UNAVAILABLE;
      if (this._predictFromLeft) {
        if (left != _UNAVAILABLE) {
          var source = (at - 1) * 16;
          for (var i = 1; i < 8; ++i)
            block[i << 3] = unchecked((short)(block[i << 3] + ac[source + i]));
          prediction = left;
        }
      } else if (above != _UNAVAILABLE) {
        var source = (at - wrap) * 16;
        for (var i = 1; i < 8; ++i)
          block[i] = unchecked((short)(block[i] + ac[source + 8 + i]));
        prediction = above;
      }
    } else if (left != _UNAVAILABLE && above != _UNAVAILABLE) {
      prediction = (left + above) >> 1;
    } else {
      prediction = left != _UNAVAILABLE ? left : above;
    }

    var value = unchecked((short)(block[0] * scale + prediction));
    block[0] = value < 0 ? (short)0 : (short)(value | 1);
    dc[at] = block[0];

    var own = at * 16;
    for (var i = 1; i < 8; ++i) {
      ac[own + i] = block[i << 3];
      ac[own + 8 + i] = block[i];
    }
  }

  // ============================================================================================
  // Reconstruction
  // ============================================================================================

  private void _Reconstruct() {
    var target = this._target;
    var lumaOrigin = this._y * 16 * target.LumaStride + this._x * 16;
    var chromaOrigin = this._y * 8 * target.ChromaStride + this._x * 8;
    target.Quantiser[this._y * this._macroblockWidth + this._x] = (byte)this._quantiser;
    Span<int> samples = stackalloc int[64];

    if (this._intra) {
      for (var n = 0; n < 6; ++n) {
        var block = this._blocks.AsSpan(n * 64, 64);
        this._DequantiseIntra(block, n < 4 ? this._quantiser : this._chromaQuantiser);
        for (var i = 0; i < 64; ++i)
          samples[i] = block[i];
        DvInverseDct.Transform(samples);
        var (plane, stride, origin) = this._Place(n, lumaOrigin, chromaOrigin);
        for (var y = 0; y < 8; ++y)
          for (var x = 0; x < 8; ++x)
            plane[origin + y * stride + x] = (byte)Math.Clamp(samples[y * 8 + x], 0, 255);
      }

      return;
    }

    var bidirectional = this._kind == Rv20PictureKind.Bidirectional;
    var rounding = bidirectional || !this._noRounding;
    if (this._forwardUsed) {
      this._MotionCompensate(this._forward!, this._vectorX0, this._vectorY0, rounding, average: false);
    }

    if (this._backwardUsed)
      this._MotionCompensate(this._backward!, this._vectorX1, this._vectorY1, rounding, average: this._forwardUsed);

    for (var n = 0; n < 6; ++n) {
      if (this._lastIndex[n] < 0)
        continue;
      var block = this._blocks.AsSpan(n * 64, 64);
      _DequantiseInter(block, n < 4 ? this._quantiser : this._chromaQuantiser);
      for (var i = 0; i < 64; ++i)
        samples[i] = block[i];
      DvInverseDct.Transform(samples);
      var (plane, stride, origin) = this._Place(n, lumaOrigin, chromaOrigin);
      for (var y = 0; y < 8; ++y)
        for (var x = 0; x < 8; ++x) {
          var at = origin + y * stride + x;
          plane[at] = (byte)Math.Clamp(plane[at] + samples[y * 8 + x], 0, 255);
        }
    }
  }

  private (byte[] Plane, int Stride, int Origin) _Place(int n, int lumaOrigin, int chromaOrigin) {
    var target = this._target;
    return n switch {
      < 4 => (target.Luma, target.LumaStride, lumaOrigin + (n >> 1) * 8 * target.LumaStride + (n & 1) * 8),
      4 => (target.Cb, target.ChromaStride, chromaOrigin),
      _ => (target.Cr, target.ChromaStride, chromaOrigin),
    };
  }

  /// <summary><c>dct_unquantize_h263_intra_c</c>.</summary>
  private void _DequantiseIntra(Span<short> block, int quantiser) {
    var advanced = this._kind == Rv20PictureKind.Intra;
    var multiplier = quantiser << 1;
    int addend;
    if (!advanced) {
      block[0] = unchecked((short)(block[0] * 8));
      addend = (quantiser - 1) | 1;
    } else {
      addend = 0;
    }

    for (var i = 1; i < 64; ++i) {
      int level = block[i];
      if (level != 0)
        block[i] = unchecked((short)(level < 0 ? level * multiplier - addend : level * multiplier + addend));
    }
  }

  /// <summary><c>dct_unquantize_h263_inter_c</c>.</summary>
  private static void _DequantiseInter(Span<short> block, int quantiser) {
    var multiplier = quantiser << 1;
    var addend = (quantiser - 1) | 1;
    for (var i = 0; i < 64; ++i) {
      int level = block[i];
      if (level != 0)
        block[i] = unchecked((short)(level < 0 ? level * multiplier - addend : level * multiplier + addend));
    }
  }

  /// <summary>Forms the macroblock's prediction from one reference, or averages it into the one already formed.</summary>
  private void _MotionCompensate(Rv20Frame reference, int[] vectorX, int[] vectorY, bool rounding, bool average) {
    var target = this._target;
    var baseX = this._x * 16;
    var baseY = this._y * 16;
    var lumaHeight = this._macroblockHeight * 16;
    var chromaHeight = this._macroblockHeight * 8;

    if (!this._fourVectors && !this._direct) {
      int mx = vectorX[0], my = vectorY[0];
      Rv20MotionCompensation.Predict(
        target.Luma, target.LumaStride, baseX, baseY, reference.Luma, target.LumaStride, lumaHeight,
        baseX + (mx >> 1), baseY + (my >> 1), mx & 1, my & 1, 16, rounding, average);

      var halfX = (mx & 3) != 0 ? 1 : 0;
      var halfY = (my & 3) != 0 ? 1 : 0;
      var sourceX = (baseX + (mx >> 1)) >> 1;
      var sourceY = (baseY + (my >> 1)) >> 1;
      Rv20MotionCompensation.Predict(
        target.Cb, target.ChromaStride, baseX >> 1, baseY >> 1, reference.Cb, target.ChromaStride, chromaHeight,
        sourceX, sourceY, halfX, halfY, 8, rounding, average);
      Rv20MotionCompensation.Predict(
        target.Cr, target.ChromaStride, baseX >> 1, baseY >> 1, reference.Cr, target.ChromaStride, chromaHeight,
        sourceX, sourceY, halfX, halfY, 8, rounding, average);
      return;
    }

    int sumX = 0, sumY = 0;
    for (var block = 0; block < 4; ++block) {
      int mx = vectorX[block], my = vectorY[block];
      var x = baseX + (block & 1) * 8;
      var y = baseY + (block >> 1) * 8;
      Rv20MotionCompensation.Predict(
        target.Luma, target.LumaStride, x, y, reference.Luma, target.LumaStride, lumaHeight,
        x + (mx >> 1), y + (my >> 1), mx & 1, my & 1, 8, rounding, average);
      sumX += mx;
      sumY += my;
    }

    var cx = _RoundChroma(sumX);
    var cy = _RoundChroma(sumY);
    var chromaX = (baseX >> 1) + (cx >> 1);
    var chromaY = (baseY >> 1) + (cy >> 1);
    Rv20MotionCompensation.Predict(
      target.Cb, target.ChromaStride, baseX >> 1, baseY >> 1, reference.Cb, target.ChromaStride, chromaHeight,
      chromaX, chromaY, cx & 1, cy & 1, 8, rounding, average);
    Rv20MotionCompensation.Predict(
      target.Cr, target.ChromaStride, baseX >> 1, baseY >> 1, reference.Cr, target.ChromaStride, chromaHeight,
      chromaX, chromaY, cx & 1, cy & 1, 8, rounding, average);
  }

  /// <summary><c>ff_h263_round_chroma</c>.</summary>
  private static int _RoundChroma(int sum) {
    ReadOnlySpan<byte> round = [0, 0, 0, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 1, 1];
    return round[sum & 0xF] + (sum >> 3);
  }
}
