using System;
using System.IO;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// Dirac core-syntax motion: the picture prediction parameters, the arithmetic-coded block motion
/// data, and overlapped block motion compensation from up to two references at up to eighth-pel.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/diracdec.c</c> (<c>dirac_unpack_prediction_parameters</c>,
/// <c>dirac_unpack_block_motion_data</c>, the block predictors, <c>global_mv</c>, the OBMC weight
/// set-up, <c>mc_subpel</c>, <c>block_mc</c>, <c>mc_row</c>) and <c>libavcodec/diracdsp.c</c> (half-pel
/// filter, bilinear, weighting, OBMC accumulation), Marco Gerards, David Conrad, Jordi Ortiz,
/// LGPL-2.1-or-later; see THIRD-PARTY-NOTICE.FFmpeg-Dirac.txt.
/// <para/>
/// Where FFmpeg departs from the Dirac Specification 2.2.3 the departure is kept, because FFmpeg is the
/// decoder every Dirac file in circulation has been checked against: global motion vectors are
/// evaluated once per block at the block's index rather than per pixel at its position (15.8.8), a
/// reference is extended past its edge by repeating the edge sample of each half-pel plane rather than
/// of the up-converted picture, and the single-reference weighting step of
/// <c>weight_dirac_pixels</c> scales every sample of a block row but the first twice. SPEC.md lists
/// these. Motion compensation is eight-bit only, as in FFmpeg.
/// </remarks>
internal sealed class DiracMotion {

  internal const int MaximumBlockSize = 32;
  private const int _REF1 = 1;
  private const int _REF2 = 2;
  private const int _GLOBAL = 4;
  private static readonly byte[] _AverageSplit = [0, 0, 1, 1, 1, 2, 2];

  // Luma block parameters (Dirac Specification 11.2.2).
  internal int XBlockLength;
  internal int YBlockLength;
  internal int XBlockSeparation;
  internal int YBlockSeparation;
  internal int MvPrecision;
  internal bool UsingGlobal;
  internal int WeightLog2Denominator = 1;
  internal readonly int[] Weights = [1, 1];

  private readonly int[,] _panTilt = new int[2, 2];
  private readonly int[,,] _zoomRotateShear = new int[2, 2, 2];
  private readonly int[,] _perspective = new int[2, 2];
  private readonly int[] _zrsExponent = new int[2];
  private readonly int[] _perspectiveExponent = new int[2];

  internal int SuperblockWidth;
  internal int SuperblockHeight;
  internal int BlockWidth;
  internal int BlockHeight;
  private byte[] _split = [];
  private short[] _vectors = []; // four per block: mv[0][0], mv[0][1], mv[1][0], mv[1][1]; DC shares the first three
  private byte[] _refs = [];

  /// <summary>Dirac Specification 11.2: <c>picture_prediction()</c> up to the block data.</summary>
  internal void ReadPredictionParameters(DiracBitReader bits, int numRefs, int chromaShiftX, int chromaShiftY) {
    bits.ByteAlign();
    var index = bits.ReadUIntAsInt();
    if (index > 4)
      throw new InvalidDataException($"A Dirac picture names block parameter preset {index}; Table 11.1 defines 1 to 4.");

    if (index == 0) {
      this.XBlockLength = bits.ReadUIntAsInt();
      this.YBlockLength = bits.ReadUIntAsInt();
      this.XBlockSeparation = bits.ReadUIntAsInt();
      this.YBlockSeparation = bits.ReadUIntAsInt();
    } else {
      this.XBlockLength = this.YBlockLength = DiracTables.PresetBlockLength[index - 1];
      this.XBlockSeparation = this.YBlockSeparation = 4 * index;
    }

    if (this.XBlockLength == 0 || this.YBlockLength == 0
        || this.XBlockLength % (1 << chromaShiftX) != 0 || this.YBlockLength % (1 << chromaShiftY) != 0)
      throw new InvalidDataException(
        $"A Dirac picture states {this.XBlockLength}x{this.YBlockLength} blocks, which do not divide into whole colour difference samples.");
    if (this.XBlockSeparation == 0 || this.YBlockSeparation == 0
        || this.XBlockSeparation < this.XBlockLength / 2 || this.YBlockSeparation < this.YBlockLength / 2)
      throw new InvalidDataException("A Dirac picture states a block separation smaller than half its block length.");
    if (this.XBlockSeparation > this.XBlockLength || this.YBlockSeparation > this.YBlockLength)
      throw new InvalidDataException("A Dirac picture states a block separation greater than its block length.");
    if (Math.Max(this.XBlockLength, this.YBlockLength) > MaximumBlockSize)
      throw new NotSupportedException(
        $"A Dirac picture uses {this.XBlockLength}x{this.YBlockLength} prediction blocks; blocks longer than {MaximumBlockSize} samples are not decoded here (nor by FFmpeg).");

    this.MvPrecision = bits.ReadUIntAsInt();
    if (this.MvPrecision > 3)
      throw new InvalidDataException($"A Dirac picture states motion vector precision {this.MvPrecision}; eighth-pel (3) is the finest.");

    this.UsingGlobal = bits.ReadBool();
    if (this.UsingGlobal) {
      Array.Clear(this._panTilt);
      Array.Clear(this._zoomRotateShear);
      Array.Clear(this._perspective);
      Array.Clear(this._zrsExponent);
      Array.Clear(this._perspectiveExponent);
      for (var reference = 0; reference < numRefs; ++reference) {
        if (bits.ReadBool()) {
          this._panTilt[reference, 0] = bits.ReadSInt();
          this._panTilt[reference, 1] = bits.ReadSInt();
        }

        if (bits.ReadBool()) {
          this._zrsExponent[reference] = bits.ReadUIntAsInt();
          this._zoomRotateShear[reference, 0, 0] = bits.ReadSInt();
          this._zoomRotateShear[reference, 0, 1] = bits.ReadSInt();
          this._zoomRotateShear[reference, 1, 0] = bits.ReadSInt();
          this._zoomRotateShear[reference, 1, 1] = bits.ReadSInt();
        } else {
          this._zoomRotateShear[reference, 0, 0] = 1;
          this._zoomRotateShear[reference, 1, 1] = 1;
        }

        if (bits.ReadBool()) {
          this._perspectiveExponent[reference] = bits.ReadUIntAsInt();
          this._perspective[reference, 0] = bits.ReadSInt();
          this._perspective[reference, 1] = bits.ReadSInt();
        }

        if ((long)this._perspectiveExponent[reference] + this._zrsExponent[reference] > 30)
          throw new InvalidDataException("A Dirac picture states global motion exponents whose sum exceeds 30.");
      }
    }

    if (bits.ReadUInt() != 0)
      throw new InvalidDataException("A Dirac picture states a picture prediction mode other than 0, the only one defined.");

    this.WeightLog2Denominator = 1;
    this.Weights[0] = 1;
    this.Weights[1] = 1;
    if (bits.ReadBool()) {
      this.WeightLog2Denominator = bits.ReadUIntAsInt();
      if (this.WeightLog2Denominator is < 1 or > 8)
        throw new InvalidDataException($"A Dirac picture states a reference weight precision of {this.WeightLog2Denominator}; 1 to 8 are decoded.");
      this.Weights[0] = bits.ReadSInt();
      if (numRefs == 2)
        this.Weights[1] = bits.ReadSInt();
    }
  }

  /// <summary>Dirac Specification 12: the superblock split modes and every block's prediction.</summary>
  internal void ReadBlockMotionData(byte[] data, DiracBitReader bits, int numRefs, int lumaWidth, int lumaHeight) {
    bits.ByteAlign();
    this.SuperblockWidth = (lumaWidth + 4 * this.XBlockSeparation - 1) / (4 * this.XBlockSeparation);
    this.SuperblockHeight = (lumaHeight + 4 * this.YBlockSeparation - 1) / (4 * this.YBlockSeparation);
    this.BlockWidth = 4 * this.SuperblockWidth;
    this.BlockHeight = 4 * this.SuperblockHeight;
    var superblocks = this.SuperblockWidth * this.SuperblockHeight;
    var blocks = this.BlockWidth * this.BlockHeight;
    if (this._split.Length < superblocks)
      this._split = new byte[superblocks];
    if (this._refs.Length < blocks) {
      this._refs = new byte[blocks];
      this._vectors = new short[blocks * 4];
    }

    var split = _OpenArithmetic(data, bits);
    for (var y = 0; y < this.SuperblockHeight; ++y)
      for (var x = 0; x < this.SuperblockWidth; ++x) {
        var mode = split.ReadUInt(DiracArithmeticDecoder.ContextSuperblockFollow, DiracArithmeticDecoder.ContextSuperblockData);
        if (mode > 2)
          throw new InvalidDataException($"A Dirac superblock states split mode residue {mode}; only 0 to 2 exist.");
        var at = y * this.SuperblockWidth + x;
        this._split[at] = (byte)((mode + _PredictSplit(at, x, y)) % 3);
      }

    var arith = new DiracArithmeticDecoder?[8];
    arith[0] = _OpenArithmetic(data, bits);
    for (var i = 0; i < numRefs; ++i) {
      arith[4 + 2 * i] = _OpenArithmetic(data, bits);
      arith[5 + 2 * i] = _OpenArithmetic(data, bits);
    }
    for (var i = 0; i < 3; ++i)
      arith[1 + i] = _OpenArithmetic(data, bits);

    for (var y = 0; y < this.SuperblockHeight; ++y)
      for (var x = 0; x < this.SuperblockWidth; ++x) {
        var mode = this._split[y * this.SuperblockWidth + x];
        var count = 1 << mode;
        var step = 4 >> mode;
        for (var q = 0; q < count; ++q)
          for (var p = 0; p < count; ++p) {
            var bx = 4 * x + p * step;
            var by = 4 * y + q * step;
            this._DecodeBlock(arith, numRefs, bx, by);
            this._Propagate(by * this.BlockWidth + bx, step);
          }
      }

    for (var i = 0; i < 4 + 2 * numRefs; ++i)
      if (arith[i] is { IsDamaged: true })
        throw new InvalidDataException("A Dirac picture's block motion data runs far past its stated length.");
  }

  private static DiracArithmeticDecoder _OpenArithmetic(byte[] data, DiracBitReader bits) {
    var length = bits.ReadUInt();
    bits.ByteAlign();
    var offset = (int)(bits.Position >> 3);
    var available = Math.Max(0, bits.BitsLeft >> 3);
    var used = Math.Min(length, available);
    var decoder = new DiracArithmeticDecoder(data, offset, used);
    bits.Seek(bits.Position + used * 8);
    return decoder;
  }

  private int _PredictSplit(int at, int x, int y) {
    if ((x | y) == 0)
      return 0;
    if (y == 0)
      return this._split[at - 1];
    if (x == 0)
      return this._split[at - this.SuperblockWidth];
    return _AverageSplit[this._split[at - 1] + this._split[at - this.SuperblockWidth] + this._split[at - this.SuperblockWidth - 1]];
  }

  private int _PredictMode(int at, int x, int y, int mask) {
    var stride = this.BlockWidth;
    if ((x | y) == 0)
      return 0;
    if (y == 0)
      return this._refs[at - 1] & mask;
    if (x == 0)
      return this._refs[at - stride] & mask;
    var votes = (this._refs[at - 1] & mask) + (this._refs[at - stride] & mask) + (this._refs[at - stride - 1] & mask);
    return (votes >> 1) & mask;
  }

  private void _DecodeBlock(DiracArithmeticDecoder?[] arith, int numRefs, int x, int y) {
    var at = y * this.BlockWidth + x;
    var reference = this._PredictMode(at, x, y, _REF1) ^ arith[0]!.ReadBit(DiracArithmeticDecoder.ContextPredictionModeRef1);
    if (numRefs == 2) {
      reference |= this._PredictMode(at, x, y, _REF2);
      reference ^= arith[0]!.ReadBit(DiracArithmeticDecoder.ContextPredictionModeRef2) << 1;
    }

    if (reference == 0) {
      this._refs[at] = 0;
      this._PredictDc(at, x, y);
      for (var i = 0; i < 3; ++i)
        this._vectors[at * 4 + i] = unchecked((short)(this._vectors[at * 4 + i]
          + arith[1 + i]!.ReadSInt(DiracArithmeticDecoder.ContextDcFollow, DiracArithmeticDecoder.ContextDcData)));
      return;
    }

    if (this.UsingGlobal) {
      reference |= this._PredictMode(at, x, y, _GLOBAL);
      reference ^= arith[0]!.ReadBit(DiracArithmeticDecoder.ContextGlobalBlock) << 2;
    }

    this._refs[at] = (byte)reference;
    for (var i = 0; i < numRefs; ++i) {
      if ((reference & (i + 1)) == 0)
        continue;

      if ((reference & _GLOBAL) != 0)
        this._GlobalVector(at, x, y, i);
      else {
        this._PredictVector(at, x, y, i);
        this._vectors[at * 4 + 2 * i] = unchecked((short)(this._vectors[at * 4 + 2 * i]
          + arith[4 + 2 * i]!.ReadSInt(DiracArithmeticDecoder.ContextVectorFollow, DiracArithmeticDecoder.ContextVectorData)));
        this._vectors[at * 4 + 2 * i + 1] = unchecked((short)(this._vectors[at * 4 + 2 * i + 1]
          + arith[5 + 2 * i]!.ReadSInt(DiracArithmeticDecoder.ContextVectorFollow, DiracArithmeticDecoder.ContextVectorData)));
      }
    }
  }

  private void _PredictDc(int at, int x, int y) {
    var stride = this.BlockWidth;
    Span<int> sum = stackalloc int[3];
    var n = 0;
    if (x != 0 && (this._refs[at - 1] & 3) == 0) {
      for (var i = 0; i < 3; ++i)
        sum[i] += this._vectors[(at - 1) * 4 + i];
      ++n;
    }

    if (y != 0 && (this._refs[at - stride] & 3) == 0) {
      for (var i = 0; i < 3; ++i)
        sum[i] += this._vectors[(at - stride) * 4 + i];
      ++n;
    }

    if (x != 0 && y != 0 && (this._refs[at - 1 - stride] & 3) == 0) {
      for (var i = 0; i < 3; ++i)
        sum[i] += this._vectors[(at - 1 - stride) * 4 + i];
      ++n;
    }

    for (var i = 0; i < 3; ++i) {
      // The sum is held in the block's sixteen-bit DC field before it is averaged, as FFmpeg holds it.
      int value = unchecked((short)sum[i]);
      if (n == 2)
        value = (value + 1) >> 1;
      else if (n == 3)
        value = _DivideByThree(value);
      this._vectors[at * 4 + i] = unchecked((short)value);
    }
  }

  /// <summary>FFmpeg's <c>divide3</c>, Schrödinger's multiply-and-shift approximation of <c>(x + 1) // 3</c>.</summary>
  private static int _DivideByThree(int x) => unchecked((int)(((uint)x + 1u) * 21845u + 10922u)) >> 16;

  private void _PredictVector(int at, int x, int y, int reference) {
    var stride = this.BlockWidth;
    var refMask = reference + 1;
    var mask = refMask | _GLOBAL;
    Span<int> candidates = stackalloc int[3];
    var n = 0;
    if (x != 0 && (this._refs[at - 1] & mask) == refMask)
      candidates[n++] = at - 1;
    if (y != 0 && (this._refs[at - stride] & mask) == refMask)
      candidates[n++] = at - stride;
    if (x != 0 && y != 0 && (this._refs[at - stride - 1] & mask) == refMask)
      candidates[n++] = at - stride - 1;

    for (var component = 0; component < 2; ++component) {
      var slot = 2 * reference + component;
      int value;
      switch (n) {
        case 0:
          value = 0;
          break;
        case 1:
          value = this._vectors[candidates[0] * 4 + slot];
          break;
        case 2:
          value = (this._vectors[candidates[0] * 4 + slot] + this._vectors[candidates[1] * 4 + slot] + 1) >> 1;
          break;
        default: {
          int a = this._vectors[candidates[0] * 4 + slot], b = this._vectors[candidates[1] * 4 + slot], c = this._vectors[candidates[2] * 4 + slot];
          value = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
          break;
        }
      }

      this._vectors[at * 4 + slot] = unchecked((short)value);
    }
  }

  private void _GlobalVector(int at, int x, int y, int reference) {
    var ez = this._zrsExponent[reference];
    var ep = this._perspectiveExponent[reference];
    long m = (1L << ep) - ((long)this._perspective[reference, 0] * x + (long)this._perspective[reference, 1] * y);
    var mx = unchecked(m * (long)(ulong)((this._zoomRotateShear[reference, 0, 0] * (long)x + this._zoomRotateShear[reference, 0, 1] * (long)y)
                                          + (1L << ez) * this._panTilt[reference, 0]));
    var my = unchecked(m * (long)(ulong)((this._zoomRotateShear[reference, 1, 0] * (long)x + this._zoomRotateShear[reference, 1, 1] * (long)y)
                                          + (1L << ez) * this._panTilt[reference, 1]));
    var round = 1 << (ez + ep);
    this._vectors[at * 4 + 2 * reference] = unchecked((short)((mx + round) >> (ez + ep)));
    this._vectors[at * 4 + 2 * reference + 1] = unchecked((short)((my + round) >> (ez + ep)));
  }

  private void _Propagate(int at, int size) {
    var stride = this.BlockWidth;
    for (var y = 0; y < size; ++y)
      for (var x = 0; x < size; ++x) {
        if (x == 0 && y == 0)
          continue;
        var to = at + y * stride + x;
        this._refs[to] = this._refs[at];
        for (var i = 0; i < 4; ++i)
          this._vectors[to * 4 + i] = this._vectors[at * 4 + i];
      }
  }

  // ---------------------------------------------------------------------------------------------
  // Motion compensation
  // ---------------------------------------------------------------------------------------------

  /// <summary>A reference picture's component with the half-pel planes derived from it.</summary>
  internal sealed class ReferencePlane(int width, int height, ushort[] fullPel) {
    internal readonly int Width = width;
    internal readonly int Height = height;

    /// <summary>[0] full-pel, [1] horizontal half-pel, [2] vertical half-pel, [3] centre half-pel.</summary>
    internal readonly ushort[][] Planes = [fullPel, [], [], []];

    internal bool Interpolated;

    internal int Read(int plane, int x, int y) {
      x = x < 0 ? 0 : x >= this.Width ? this.Width - 1 : x;
      y = y < 0 ? 0 : y >= this.Height ? this.Height - 1 : y;
      return this.Planes[plane][y * this.Width + x];
    }

    /// <summary>FFmpeg's <c>dirac_hpel_filter</c>: the eight-tap half-pel interpolation, each plane edge-extended.</summary>
    internal void Interpolate() {
      if (this.Interpolated)
        return;

      int w = this.Width, h = this.Height;
      var horizontal = new ushort[w * h];
      var vertical = new ushort[w * h];
      var centre = new ushort[w * h];
      for (var y = 0; y < h; ++y)
        for (var x = 0; x < w; ++x) {
          vertical[y * w + x] = _Filter(this.Read(0, x, y - 3), this.Read(0, x, y - 2), this.Read(0, x, y - 1), this.Read(0, x, y),
            this.Read(0, x, y + 1), this.Read(0, x, y + 2), this.Read(0, x, y + 3), this.Read(0, x, y + 4));
          horizontal[y * w + x] = _Filter(this.Read(0, x - 3, y), this.Read(0, x - 2, y), this.Read(0, x - 1, y), this.Read(0, x, y),
            this.Read(0, x + 1, y), this.Read(0, x + 2, y), this.Read(0, x + 3, y), this.Read(0, x + 4, y));
        }

      for (var y = 0; y < h; ++y) {
        var row = y * w;
        for (var x = 0; x < w; ++x) {
          int V(int c) => vertical[row + (c < 0 ? 0 : c >= w ? w - 1 : c)];
          centre[row + x] = _Filter(V(x - 3), V(x - 2), V(x - 1), V(x), V(x + 1), V(x + 2), V(x + 3), V(x + 4));
        }
      }

      this.Planes[1] = horizontal;
      this.Planes[2] = vertical;
      this.Planes[3] = centre;
      this.Interpolated = true;
    }

    private static ushort _Filter(int m3, int m2, int m1, int s0, int s1, int s2, int s3, int s4) {
      var value = (21 * (s0 + s1) - 7 * (m1 + s2) + 3 * (m2 + s3) - (m3 + s4) + 16) >> 5;
      return (ushort)(value < 0 ? 0 : value > 255 ? 255 : value);
    }
  }

  /// <summary>One of up to four sources a block prediction reads: a half-pel plane at an integer offset.</summary>
  private readonly record struct Source(int Plane, int X, int Y);

  /// <summary>
  /// Forms the motion-compensated prediction of one component and adds the inverse-transformed
  /// residue, writing the reconstructed eight-bit samples.
  /// </summary>
  internal void Compensate(
    int numRefs, ReferencePlane?[] references, int width, int height, int chromaShiftX, int chromaShiftY, bool chroma,
    int component, int[] residue, int residueOrigin, int residueStride, ushort[] output) {
    int xblen = this.XBlockLength >> (chroma ? chromaShiftX : 0), yblen = this.YBlockLength >> (chroma ? chromaShiftY : 0);
    int xbsep = this.XBlockSeparation >> (chroma ? chromaShiftX : 0), ybsep = this.YBlockSeparation >> (chroma ? chromaShiftY : 0);
    var xoffset = (xblen - xbsep) / 2;
    var yoffset = (yblen - ybsep) / 2;
    var copyWidth = xblen > 16 ? 32 : xblen > 8 ? 16 : 8;
    var weighted = this.WeightLog2Denominator > 1 || this.Weights[0] != 1 || this.Weights[1] != 1;

    for (var i = 0; i < numRefs; ++i)
      if (this.MvPrecision > 0)
        references[i]!.Interpolate();

    var accumulatorStride = this.BlockWidth * xbsep + 2 * xoffset + MaximumBlockSize * 2;
    var accumulatorRows = this.BlockHeight * ybsep + yblen + MaximumBlockSize;
    var accumulator = new ushort[accumulatorStride * accumulatorRows];
    var weights = new byte[3][];
    for (var i = 0; i < 3; ++i)
      weights[i] = new byte[MaximumBlockSize * MaximumBlockSize];
    var scratch = new int[2 * MaximumBlockSize * MaximumBlockSize];
    var geometry = new BlockGeometry(xblen, yblen, xoffset, yoffset, copyWidth);

    var dsty = -yoffset;
    for (var by = 0; by < this.BlockHeight; ++by) {
      var start = Math.Max(dsty, 0);
      var top = by == 0;
      var bottom = by == this.BlockHeight - 1;
      if (top || bottom || by == 1) {
        _InitialiseWeights(weights[0], geometry, left: true, right: false, top, bottom);
        _InitialiseWeights(weights[1], geometry, left: false, right: false, top, bottom);
        _InitialiseWeights(weights[2], geometry, left: false, right: true, top, bottom);
      }

      var rows = bottom || start + ybsep > height ? height - start : ybsep - (start - dsty);
      if (rows <= 0)
        break;

      var rowBase = by * ybsep * accumulatorStride;
      var dstx = -xoffset;
      for (var bx = 0; bx < this.BlockWidth; ++bx) {
        var weightSet = bx == 0 ? weights[0] : bx == this.BlockWidth - 1 ? weights[2] : weights[1];
        this._BlockPrediction(by * this.BlockWidth + bx, references, geometry, chroma, chromaShiftX, chromaShiftY, component,
          weighted, scratch, accumulator, rowBase + bx * xbsep, accumulatorStride, weightSet, dstx, dsty);
        dstx = bx == 0 ? xbsep - xoffset : dstx + xbsep;
      }

      for (var y = 0; y < rows; ++y) {
        var py = start + y;
        var accumulated = (py + yoffset) * accumulatorStride + xoffset;
        var residueRow = residueOrigin + py * residueStride;
        for (var x = 0; x < width; ++x) {
          var value = ((accumulator[accumulated + x] + 32) >> 6) + residue[residueRow + x];
          output[py * width + x] = (ushort)(value < 0 ? 0 : value > 255 ? 255 : value);
        }
      }

      dsty += ybsep;
    }
  }

  private readonly record struct BlockGeometry(int XLength, int YLength, int XOffset, int YOffset, int CopyWidth);

  private static int _Rolloff(int i, int offset) => offset == 1 ? (i != 0 ? 5 : 3) : 1 + (6 * i + offset - 1) / (2 * offset - 1);

  private static int _Weight(int i, int length, int offset) {
    if (i < 2 * offset)
      return _Rolloff(i, offset);
    if (i > length - 1 - 2 * offset)
      return _Rolloff(length - 1 - i, offset);
    return 8;
  }

  private static void _InitialiseWeights(byte[] weights, BlockGeometry g, bool left, bool right, bool top, bool bottom) {
    var y = 0;
    for (; top && y < g.YLength >> 1; ++y)
      _WeightRow(weights, y, g, left, right, 8);
    for (; y < g.YLength >> (bottom ? 1 : 0); ++y)
      _WeightRow(weights, y, g, left, right, _Weight(y, g.YLength, g.YOffset));
    for (; y < g.YLength; ++y)
      _WeightRow(weights, y, g, left, right, 8);
  }

  private static void _WeightRow(byte[] weights, int y, BlockGeometry g, bool left, bool right, int wy) {
    var row = y * MaximumBlockSize;
    var x = 0;
    for (; left && x < g.XLength >> 1; ++x)
      weights[row + x] = (byte)(wy * 8);
    for (; x < g.XLength >> (right ? 1 : 0); ++x)
      weights[row + x] = (byte)(wy * _Weight(x, g.XLength, g.XOffset));
    for (; x < g.XLength; ++x)
      weights[row + x] = (byte)(wy * 8);
    for (; x < MaximumBlockSize; ++x)
      weights[row + x] = 0;
  }

  private void _BlockPrediction(
    int block, ReferencePlane?[] references, BlockGeometry g, bool chroma, int chromaShiftX, int chromaShiftY, int component,
    bool weighted, int[] scratch, ushort[] accumulator, int at, int stride, byte[] weights, int dstx, int dsty) {
    var mode = this._refs[block] & 3;
    if (mode == 0) {
      var dc = this._vectors[block * 4 + component] + 128;
      for (var y = 0; y < g.YLength; ++y)
        for (var x = 0; x < (g.XLength + 1 & ~1); ++x)
          accumulator[at + y * stride + x] = unchecked((ushort)(accumulator[at + y * stride + x] + dc * weights[y * MaximumBlockSize + x]));
      return;
    }

    var w = g.CopyWidth;
    const int second = MaximumBlockSize * MaximumBlockSize;
    if (mode is 1 or 2) {
      this._Predict(block, mode - 1, references[mode - 1]!, g, chroma, chromaShiftX, chromaShiftY, dstx, dsty, scratch, 0, average: false);
      if (weighted)
        _WeightSingle(scratch, w, g.YLength, this.WeightLog2Denominator, this.Weights[0] + this.Weights[1]);
    } else {
      this._Predict(block, 0, references[0]!, g, chroma, chromaShiftX, chromaShiftY, dstx, dsty, scratch, 0, average: false);
      if (weighted) {
        this._Predict(block, 1, references[1]!, g, chroma, chromaShiftX, chromaShiftY, dstx, dsty, scratch, second, average: false);
        _WeightPair(scratch, second, w, g.YLength, this.WeightLog2Denominator, this.Weights[0], this.Weights[1]);
      } else
        this._Predict(block, 1, references[1]!, g, chroma, chromaShiftX, chromaShiftY, dstx, dsty, scratch, 0, average: true);
    }

    for (var y = 0; y < g.YLength; ++y)
      for (var x = 0; x < w; ++x)
        accumulator[at + y * stride + x] = unchecked((ushort)(accumulator[at + y * stride + x]
          + scratch[y * MaximumBlockSize + x] * weights[y * MaximumBlockSize + x]));
  }

  /// <summary>FFmpeg's <c>mc_subpel</c> and the pixel copy it selects, into <paramref name="scratch"/>.</summary>
  private void _Predict(
    int block, int reference, ReferencePlane plane, BlockGeometry g, bool chroma, int chromaShiftX, int chromaShiftY,
    int x, int y, int[] scratch, int scratchAt, bool average) {
    int motionX = this._vectors[block * 4 + 2 * reference];
    int motionY = this._vectors[block * 4 + 2 * reference + 1];
    if (chroma) {
      motionX >>= chromaShiftX;
      motionY >>= chromaShiftY;
    }

    var precision = this.MvPrecision;
    var mx = motionX & ~(-1 << precision);
    var my = motionY & ~(-1 << precision);
    motionX >>= precision;
    motionY >>= precision;
    mx <<= 3 - precision;
    my <<= 3 - precision;
    x += motionX;
    y += motionY;
    var eighth = ((mx | my) & 1) != 0;

    Span<Source> sources = stackalloc Source[4];
    var planes = 0;
    int w0 = 16, w1 = 0, w2 = 0, w3 = 0;
    if (((mx | my) & 3) == 0) {
      planes = 1;
      sources[0] = new((my >> 1) + (mx >> 2), x, y);
    } else {
      planes = 4;
      int[] sx = [x, x, x, x], sy = [y, y, y, y];
      if (mx > 4) {
        ++sx[0];
        ++sx[2];
      }
      if (my > 4) {
        ++sy[0];
        ++sy[1];
      }
      for (var i = 0; i < 4; ++i)
        sources[i] = new(i, sx[i], sy[i]);

      if (!eighth) {
        if ((mx & 3) == 0) {
          sources[mx == 0 ? 1 : 0] = sources[2 + (mx != 0 ? 1 : 0)];
          planes = 2;
        } else if ((my & 3) == 0) {
          var a = sources[my >> 1];
          var b = sources[(my >> 1) + 1];
          sources[0] = a;
          sources[1] = b;
          planes = 2;
        }
      } else {
        if (mx > 4) {
          (sources[0], sources[1]) = (sources[1], sources[0]);
          (sources[2], sources[3]) = (sources[3], sources[2]);
        }
        if (my > 4) {
          (sources[0], sources[2]) = (sources[2], sources[0]);
          (sources[1], sources[3]) = (sources[3], sources[1]);
        }
        w0 = DiracTables.EighthPelWeights[my & 3, mx & 3, 0];
        w1 = DiracTables.EighthPelWeights[my & 3, mx & 3, 1];
        w2 = DiracTables.EighthPelWeights[my & 3, mx & 3, 2];
        w3 = DiracTables.EighthPelWeights[my & 3, mx & 3, 3];
      }
    }

    var kind = (planes >> 1) + (eighth ? 1 : 0);
    for (var r = 0; r < g.YLength; ++r)
      for (var c = 0; c < g.CopyWidth; ++c) {
        int value;
        var s0 = plane.Read(sources[0].Plane, sources[0].X + c, sources[0].Y + r);
        switch (kind) {
          case 0:
            value = s0;
            break;
          case 1:
            value = (s0 + plane.Read(sources[1].Plane, sources[1].X + c, sources[1].Y + r) + 1) >> 1;
            break;
          case 2:
            value = (s0 + plane.Read(sources[1].Plane, sources[1].X + c, sources[1].Y + r)
                     + plane.Read(sources[2].Plane, sources[2].X + c, sources[2].Y + r)
                     + plane.Read(sources[3].Plane, sources[3].X + c, sources[3].Y + r) + 2) >> 2;
            break;
          default:
            value = (s0 * w0 + plane.Read(sources[1].Plane, sources[1].X + c, sources[1].Y + r) * w1
                     + plane.Read(sources[2].Plane, sources[2].X + c, sources[2].Y + r) * w2
                     + plane.Read(sources[3].Plane, sources[3].X + c, sources[3].Y + r) * w3 + 8) >> 4;
            break;
        }

        var to = scratchAt + r * MaximumBlockSize + c;
        scratch[to] = average ? (scratch[to] + value + 1) >> 1 : value;
      }
  }

  /// <summary>FFmpeg's <c>weight_dirac_pixels</c>, including its scaling of every sample but the first twice.</summary>
  private static void _WeightSingle(int[] block, int width, int rows, int log2Denominator, int weight) {
    var round = 1 << (log2Denominator - 1);
    for (var r = 0; r < rows; ++r) {
      var row = r * MaximumBlockSize;
      for (var x = 0; x < width; ++x) {
        block[row + x] = _ClipByte((block[row + x] * weight + round) >> log2Denominator);
        if (x + 1 < MaximumBlockSize)
          block[row + x + 1] = _ClipByte((block[row + x + 1] * weight + round) >> log2Denominator);
      }
    }
  }

  /// <summary>FFmpeg's <c>biweight_dirac_pixels</c>, including its applying the blend to every sample but the first twice.</summary>
  private static void _WeightPair(int[] block, int second, int width, int rows, int log2Denominator, int weightFirst, int weightSecond) {
    var round = 1 << (log2Denominator - 1);
    for (var r = 0; r < rows; ++r) {
      var row = r * MaximumBlockSize;
      for (var x = 0; x < width; ++x) {
        block[row + x] = _ClipByte((block[second + row + x] * weightSecond + block[row + x] * weightFirst + round) >> log2Denominator);
        if (x + 1 < MaximumBlockSize)
          block[row + x + 1] = _ClipByte((block[second + row + x + 1] * weightSecond + block[row + x + 1] * weightFirst + round) >> log2Denominator);
      }
    }
  }

  private static int _ClipByte(int value) => value < 0 ? 0 : value > 255 ? 255 : value;
}
