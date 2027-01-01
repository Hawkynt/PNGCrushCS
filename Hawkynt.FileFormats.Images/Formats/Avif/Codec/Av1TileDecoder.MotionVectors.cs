using System;
using System.IO;

namespace FileFormat.Avif.Codec;

/// <summary>Motion vector prediction, AV1 7.10, and the motion vector syntax of 5.11.26 and 5.11.32.</summary>
internal sealed partial class Av1TileDecoder {

  private const int _MAX_REF_MV_STACK_SIZE = 8;
  private const int _REF_CAT_LEVEL = 640;
  private const int _MV_BORDER = 128;
  private const int _LEAST_SQUARES_SAMPLES_MAX = 8;
  private const int _INTRABC_DELAY_PIXELS = 256;
  private const int _INTRABC_DELAY_SB64 = 4;

  // RefStackMv[ idx ][ 0 ] and [ 1 ] with the WeightStack; one entry of room for the extra search.
  private readonly Av1MotionVector[] _stack0 = new Av1MotionVector[_MAX_REF_MV_STACK_SIZE + 1];
  private readonly Av1MotionVector[] _stack1 = new Av1MotionVector[_MAX_REF_MV_STACK_SIZE + 1];
  private readonly int[] _stackWeight = new int[_MAX_REF_MV_STACK_SIZE + 1];

  /// <summary>CandList: source row and column, then destination row and column, per sample.</summary>
  private readonly int[] _warpSamples = new int[(_LEAST_SQUARES_SAMPLES_MAX + 1) * 4];

  private int _numMvFound;
  private bool _foundNewMv;
  private bool _foundMatch;
  private int _newMvContext;
  private int _refMvContext;
  private int _zeroMvContext;
  private int _refMvIndex;
  private int _numSamples;
  private int _numSamplesScanned;
  private Av1MotionVector _globalMv0;
  private Av1MotionVector _globalMv1;

  private bool _IsInside(int miRow, int miCol) =>
    miCol >= this._tileMiColStart && miCol < this._tileMiColEnd
    && miRow >= this._tileMiRowStart && miRow < this._tileMiRowEnd;

  /// <summary>AV1 7.10.2 find_mv_stack().</summary>
  private void _FindMvStack() {
    this._numMvFound = 0;
    this._foundNewMv = false;
    this._globalMv0 = this._SetupGlobalMv(this._refFrame0);
    if (this._IsCompound)
      this._globalMv1 = this._SetupGlobalMv(this._refFrame1);

    var foundAbove = this._ScanRow(-1);
    var foundLeft = this._ScanCol(-1);
    if (Math.Max(this._bw4, this._bh4) <= 16)
      foundAbove |= this._ScanPoint(-1, this._bw4);

    var closeMatches = (foundAbove ? 1 : 0) + (foundLeft ? 1 : 0);
    var numNearest = this._numMvFound;
    var foundNearNewMv = this._foundNewMv;
    for (var i = 0; i < numNearest; ++i)
      this._stackWeight[i] += _REF_CAT_LEVEL;

    this._zeroMvContext = 0;
    if (this._state.MotionField is { } field)
      this._ScanTemporal(field);

    foundAbove |= this._ScanPoint(-1, -1);
    foundAbove |= this._ScanRow(-3);
    foundLeft |= this._ScanCol(-3);
    if (this._bh4 > 1)
      foundAbove |= this._ScanRow(-5);
    if (this._bw4 > 1)
      foundLeft |= this._ScanCol(-5);

    var totalMatches = (foundAbove ? 1 : 0) + (foundLeft ? 1 : 0);
    this._SortStack(0, numNearest);
    this._SortStack(numNearest, this._numMvFound);
    if (this._numMvFound < 2)
      this._SearchExtra();

    for (var i = 0; i < this._numMvFound; ++i) {
      this._stack0[i] = this._Clamp(this._stack0[i]);
      if (this._IsCompound)
        this._stack1[i] = this._Clamp(this._stack1[i]);
    }

    var isNew = foundNearNewMv ? 1 : 0;
    (this._newMvContext, this._refMvContext) = closeMatches switch {
      0 => (Math.Min(totalMatches, 1), totalMatches),
      1 => (3 - isNew, 2 + totalMatches),
      _ => (5 - isNew, 5),
    };
  }

  /// <summary>DrlCtxStack of AV1 7.10.2.14.</summary>
  private int _DrlContext(int index) {
    if (index + 1 >= this._numMvFound)
      return 0;
    if (this._stackWeight[index] < _REF_CAT_LEVEL)
      return 2;
    return this._stackWeight[index + 1] < _REF_CAT_LEVEL ? 1 : 0;
  }

  /// <summary>AV1 7.10.2.1: the global motion at the middle of the block.</summary>
  private Av1MotionVector _SetupGlobalMv(int reference) {
    if (reference == Av1Constants.IntraFrame)
      return default;

    var type = this._fh.GmType[reference];
    if (type == Av1WarpType.Identity)
      return default;

    var model = this._fh.GmParams.AsSpan(reference * 6, 6);
    int row;
    int col;
    if (type == Av1WarpType.Translation) {
      row = model[0] >> (Av1Constants.WarpedModelPrecBits - 3);
      col = model[1] >> (Av1Constants.WarpedModelPrecBits - 3);
    } else {
      const int ONE = 1 << Av1Constants.WarpedModelPrecBits;
      long x = this._miCol * 4 + this._bw4 * 2 - 1;
      long y = this._miRow * 4 + this._bh4 * 2 - 1;
      var xc = (model[2] - ONE) * x + model[3] * y + model[0];
      var yc = model[4] * x + (model[5] - ONE) * y + model[1];
      var scale = this._fh.AllowHighPrecisionMv ? 1 : 2;
      var shift = Av1Constants.WarpedModelPrecBits - 4 + scale;
      row = (int)Av1WarpedMotion.RoundSigned(yc, shift) * scale;
      col = (int)Av1WarpedMotion.RoundSigned(xc, shift) * scale;
    }

    return this._LowerPrecision(new Av1MotionVector(
      (short)Math.Clamp(row, -short.MaxValue, short.MaxValue),
      (short)Math.Clamp(col, -short.MaxValue, short.MaxValue)));
  }

  private Av1MotionVector _LowerPrecision(Av1MotionVector mv) =>
    this._fh.AllowHighPrecisionMv ? mv : new(this._LowerPrecision(mv.Row), this._LowerPrecision(mv.Col));

  private short _LowerPrecision(short value) {
    if (this._fh.ForceIntegerMv) {
      var rounded = (Math.Abs((int)value) + 3) >> 3 << 3;
      return (short)(value > 0 ? rounded : -rounded);
    }

    return (value & 1) == 0 ? value : (short)(value > 0 ? value - 1 : value + 1);
  }

  private Av1MotionVector _Clamp(Av1MotionVector mv) => new(
    _ClampMv(mv.Row, this._miRow, this._bh4, this._miRows),
    _ClampMv(mv.Col, this._miCol, this._bw4, this._miCols));

  private static short _ClampMv(int value, int position, int size, int limit) {
    var border = _MV_BORDER + size * 32;
    return (short)Math.Clamp(value, -(position * 32) - border, (limit - size - position) * 32 + border);
  }

  #region spatial candidates

  /// <summary>AV1 7.10.2.2: the blocks along a row above; tells whether one matched.</summary>
  private bool _ScanRow(int deltaRow) {
    this._foundMatch = false;
    var end = Math.Min(Math.Min(this._bw4, this._miCols - this._miCol), 16);
    var deltaCol = 0;
    var minimum = this._bw4 >= 16 ? 4 : 1;
    if (deltaRow < -1) {
      deltaRow += this._miRow & 1;
      deltaCol = 1 - (this._miCol & 1);
      if (deltaRow < -1)
        minimum = Math.Max(2, minimum);
    }

    var row = this._miRow + deltaRow;
    for (var i = 0; i < end;) {
      var col = this._miCol + deltaCol + i;
      if (!this._IsInside(row, col))
        break;

      ref readonly var candidate = ref this._state.BlockAt(row, col);
      var length = Math.Max(minimum, Math.Min(this._bw4, Av1StructureTables.MiSizeWide[candidate.Size]));
      this._AddCandidate(candidate, length * 2);
      i += length;
    }

    return this._foundMatch;
  }

  /// <summary>AV1 7.10.2.3: the blocks along a column to the left; tells whether one matched.</summary>
  private bool _ScanCol(int deltaCol) {
    this._foundMatch = false;
    var end = Math.Min(Math.Min(this._bh4, this._miRows - this._miRow), 16);
    var deltaRow = 0;
    var minimum = this._bh4 >= 16 ? 4 : 1;
    if (deltaCol < -1) {
      deltaCol += this._miCol & 1;
      deltaRow = 1 - (this._miRow & 1);
      if (deltaCol < -1)
        minimum = Math.Max(2, minimum);
    }

    var col = this._miCol + deltaCol;
    for (var i = 0; i < end;) {
      var row = this._miRow + deltaRow + i;
      if (!this._IsInside(row, col))
        break;

      ref readonly var candidate = ref this._state.BlockAt(row, col);
      var length = Math.Max(minimum, Math.Min(this._bh4, Av1StructureTables.MiSizeHigh[candidate.Size]));
      this._AddCandidate(candidate, length * 2);
      i += length;
    }

    return this._foundMatch;
  }

  /// <summary>AV1 7.10.2.4: one position, provided it has been decoded already.</summary>
  private bool _ScanPoint(int deltaRow, int deltaCol) {
    this._foundMatch = false;
    if (this._IsDecoded(this._miRow + deltaRow, this._miCol + deltaCol))
      this._AddCandidate(this._state.BlockAt(this._miRow + deltaRow, this._miCol + deltaCol), 4);
    return this._foundMatch;
  }

  private bool _IsDecoded(int row, int col) =>
    this._IsInside(row, col) && this._state.Grid[row * this._miCols + col] != 0;

  /// <summary>AV1 7.10.2.7 to 7.10.2.9.</summary>
  private void _AddCandidate(in Av1BlockInfo candidate, int weight) {
    if (!candidate.IsInter)
      return;

    var mode = (Av1PredictionMode)candidate.YMode;
    var usesGlobal = mode is Av1PredictionMode.GlobalMv or Av1PredictionMode.GlobalGlobalMv
      && Math.Min(Av1StructureTables.BlockWidth[candidate.Size], Av1StructureTables.BlockHeight[candidate.Size]) >= 8;
    if (this._IsCompound) {
      if (candidate.RefFrame0 != this._refFrame0 || candidate.RefFrame1 != this._refFrame1)
        return;

      this._foundMatch = true;
      this._foundNewMv |= _HasNewMv(mode);
      this._Push(
        usesGlobal && this._fh.GmType[this._refFrame0] > Av1WarpType.Translation
          ? this._globalMv0 : this._LowerPrecision(candidate.Mv0),
        usesGlobal && this._fh.GmType[this._refFrame1] > Av1WarpType.Translation
          ? this._globalMv1 : this._LowerPrecision(candidate.Mv1),
        weight);
      return;
    }

    for (var list = 0; list < 2; ++list) {
      if (candidate.RefFrame(list) != this._refFrame0)
        continue;

      this._foundMatch = true;
      this._foundNewMv |= _HasNewMv(mode);
      this._Push(
        usesGlobal && this._fh.GmType[this._refFrame0] > Av1WarpType.Translation
          ? this._globalMv0 : this._LowerPrecision(candidate.Mv(list)),
        default, weight);
    }
  }

  private static bool _HasNewMv(Av1PredictionMode mode) => mode is Av1PredictionMode.NewMv
    or Av1PredictionMode.NewNewMv or Av1PredictionMode.NearNewMv or Av1PredictionMode.NewNearMv
    or Av1PredictionMode.NearestNewMv or Av1PredictionMode.NewNearestMv;

  /// <summary>Adds the weight to an equal entry of the stack, or a new entry while there is room.</summary>
  private void _Push(Av1MotionVector first, Av1MotionVector second, int weight) {
    var isCompound = this._IsCompound;
    for (var i = 0; i < this._numMvFound; ++i)
      if (this._stack0[i] == first && (!isCompound || this._stack1[i] == second)) {
        this._stackWeight[i] += weight;
        return;
      }

    if (this._numMvFound >= _MAX_REF_MV_STACK_SIZE)
      return;

    this._stack0[this._numMvFound] = first;
    this._stack1[this._numMvFound] = second;
    this._stackWeight[this._numMvFound++] = weight;
  }

  /// <summary>AV1 7.10.2.11: a stable sort by falling weight.</summary>
  private void _SortStack(int start, int end) {
    while (end > start) {
      var newEnd = start;
      for (var i = start + 1; i < end; ++i) {
        if (this._stackWeight[i - 1] >= this._stackWeight[i])
          continue;

        (this._stackWeight[i - 1], this._stackWeight[i]) = (this._stackWeight[i], this._stackWeight[i - 1]);
        (this._stack0[i - 1], this._stack0[i]) = (this._stack0[i], this._stack0[i - 1]);
        (this._stack1[i - 1], this._stack1[i]) = (this._stack1[i], this._stack1[i - 1]);
        newEnd = i;
      }

      end = newEnd;
    }
  }

  #endregion

  #region temporal candidates

  /// <summary>AV1 7.10.2.5.</summary>
  private void _ScanTemporal(Av1MotionField field) {
    var bw4 = this._bw4;
    var bh4 = this._bh4;
    var stepW = bw4 >= 16 ? 4 : 2;
    var stepH = bh4 >= 16 ? 4 : 2;
    for (var row = 0; row < Math.Min(bh4, 16); row += stepH)
      for (var col = 0; col < Math.Min(bw4, 16); col += stepW)
        this._AddTemporal(field, row, col);

    if (bh4 is < 2 or >= 16 || bw4 is < 2 or >= 16)
      return;

    this._AddTemporalBeside(field, bh4, -2);
    this._AddTemporalBeside(field, bh4, bw4);
    this._AddTemporalBeside(field, bh4 - 2, bw4);
  }

  private void _AddTemporalBeside(Av1MotionField field, int deltaRow, int deltaCol) {
    var row = (this._miRow & 15) + deltaRow;
    var col = (this._miCol & 15) + deltaCol;
    if (row is >= 0 and < 16 && col is >= 0 and < 16)
      this._AddTemporal(field, deltaRow, deltaCol);
  }

  /// <summary>AV1 7.10.2.6 add_tpl_ref_mv().</summary>
  private void _AddTemporal(Av1MotionField field, int deltaRow, int deltaCol) {
    var row = (this._miRow + deltaRow) | 1;
    var col = (this._miCol + deltaCol) | 1;
    if (!this._IsInside(row, col))
      return;

    var isFirst = deltaRow == 0 && deltaCol == 0;
    if (isFirst)
      this._zeroMvContext = 1;

    var first = field.Project(row >> 1, col >> 1, this._refFrame0);
    if (first.IsInvalid)
      return;

    first = this._LowerPrecision(first);
    var second = default(Av1MotionVector);
    if (this._IsCompound)
      second = this._LowerPrecision(field.Project(row >> 1, col >> 1, this._refFrame1));

    if (isFirst)
      this._zeroMvContext = _IsFar(first, this._globalMv0) || (this._IsCompound && _IsFar(second, this._globalMv1)) ? 1 : 0;
    this._Push(first, second, 2);
  }

  private static bool _IsFar(Av1MotionVector a, Av1MotionVector b) =>
    Math.Abs(a.Row - b.Row) >= 16 || Math.Abs(a.Col - b.Col) >= 16;

  #endregion

  #region extra candidates

  /// <summary>AV1 7.10.2.12: neighbours with other references, then the global motion.</summary>
  private void _SearchExtra() {
    Span<Av1MotionVector> same = stackalloc Av1MotionVector[4];
    Span<Av1MotionVector> other = stackalloc Av1MotionVector[4];
    Span<int> sameCount = stackalloc int[2];
    Span<int> otherCount = stackalloc int[2];
    sameCount.Clear();
    otherCount.Clear();

    var width = Math.Min(Math.Min(16, this._bw4), this._miCols - this._miCol);
    var height = Math.Min(Math.Min(16, this._bh4), this._miRows - this._miRow);
    var length = Math.Min(width, height);
    for (var pass = 0; pass < 2; ++pass)
      for (var i = 0; i < length && this._numMvFound < 2;) {
        var row = pass == 0 ? this._miRow - 1 : this._miRow + i;
        var col = pass == 0 ? this._miCol + i : this._miCol - 1;
        if (!this._IsInside(row, col))
          break;

        ref readonly var candidate = ref this._state.BlockAt(row, col);
        if (this._IsCompound)
          this._AddExtraCompound(candidate, same, sameCount, other, otherCount);
        else
          this._AddExtraSingle(candidate);
        i += pass == 0 ? Av1StructureTables.MiSizeWide[candidate.Size] : Av1StructureTables.MiSizeHigh[candidate.Size];
      }

    if (!this._IsCompound) {
      for (var i = this._numMvFound; i < 2; ++i)
        this._stack0[i] = this._globalMv0;
      return;
    }

    Span<Av1MotionVector> combined = stackalloc Av1MotionVector[4];
    for (var list = 0; list < 2; ++list) {
      var count = 0;
      for (var i = 0; i < sameCount[list]; ++i)
        combined[count++ * 2 + list] = same[list * 2 + i];
      for (var i = 0; i < otherCount[list] && count < 2; ++i)
        combined[count++ * 2 + list] = other[list * 2 + i];
      while (count < 2)
        combined[count++ * 2 + list] = list == 0 ? this._globalMv0 : this._globalMv1;
    }

    if (this._numMvFound == 1) {
      var use = combined[0] == this._stack0[0] && combined[1] == this._stack1[0] ? 2 : 0;
      this._Append(combined[use], combined[use + 1]);
      return;
    }

    this._Append(combined[0], combined[1]);
    this._Append(combined[2], combined[3]);
  }

  private void _Append(Av1MotionVector first, Av1MotionVector second) {
    this._stack0[this._numMvFound] = first;
    this._stack1[this._numMvFound] = second;
    this._stackWeight[this._numMvFound++] = 2;
  }

  private void _AddExtraSingle(in Av1BlockInfo candidate) {
    for (var list = 0; list < 2; ++list) {
      var reference = candidate.RefFrame(list);
      if (reference <= Av1Constants.IntraFrame)
        continue;

      var mv = this._Align(candidate.Mv(list), reference, this._refFrame0);
      if (this._stack0.AsSpan(0, this._numMvFound).Contains(mv))
        continue;

      this._Append(mv, default);
    }
  }

  private void _AddExtraCompound(
    in Av1BlockInfo candidate,
    Span<Av1MotionVector> same, Span<int> sameCount, Span<Av1MotionVector> other, Span<int> otherCount
  ) {
    for (var candidateList = 0; candidateList < 2; ++candidateList) {
      var reference = candidate.RefFrame(candidateList);
      if (reference <= Av1Constants.IntraFrame)
        continue;

      for (var list = 0; list < 2; ++list) {
        var target = list == 0 ? this._refFrame0 : this._refFrame1;
        var mv = candidate.Mv(candidateList);
        if (reference == target && sameCount[list] < 2)
          same[list * 2 + sameCount[list]++] = mv;
        else if (otherCount[list] < 2)
          other[list * 2 + otherCount[list]++] = this._Align(mv, reference, target);
      }
    }
  }

  /// <summary>Turns a vector around when its reference lies on the other side in time.</summary>
  private Av1MotionVector _Align(Av1MotionVector mv, int reference, int target) =>
    this._fh.RefFrameSignBias[reference] == this._fh.RefFrameSignBias[target] ? mv : new((short)-mv.Row, (short)-mv.Col);

  #endregion

  #region reading

  /// <summary>AV1 5.11.26 assign_mv() for a block with a reference frame.</summary>
  private void _AssignMv(bool isCompound) {
    this._block.Mv0 = this._AssignMv(_ModeOf(this._yMode, 0), this._stack0, this._globalMv0);
    if (isCompound)
      this._block.Mv1 = this._AssignMv(_ModeOf(this._yMode, 1), this._stack1, this._globalMv1);
  }

  private Av1MotionVector _AssignMv(Av1PredictionMode mode, Av1MotionVector[] stack, Av1MotionVector global) => mode switch {
    Av1PredictionMode.GlobalMv => global,
    Av1PredictionMode.NearestMv => stack[0],
    Av1PredictionMode.NewMv => this._ReadMv(stack[this._numMvFound <= 1 ? 0 : this._refMvIndex], false),
    _ => stack[this._refMvIndex],
  };

  /// <summary>AV1 5.11.30 get_mode(): the single mode behind each half of a compound mode.</summary>
  private static Av1PredictionMode _ModeOf(Av1PredictionMode mode, int list) => mode switch {
    < Av1PredictionMode.NearestNearestMv => mode,
    Av1PredictionMode.NearestNearestMv => Av1PredictionMode.NearestMv,
    Av1PredictionMode.NearNearMv => Av1PredictionMode.NearMv,
    Av1PredictionMode.NearestNewMv => list == 0 ? Av1PredictionMode.NearestMv : Av1PredictionMode.NewMv,
    Av1PredictionMode.NewNearestMv => list == 0 ? Av1PredictionMode.NewMv : Av1PredictionMode.NearestMv,
    Av1PredictionMode.NearNewMv => list == 0 ? Av1PredictionMode.NearMv : Av1PredictionMode.NewMv,
    Av1PredictionMode.NewNearMv => list == 0 ? Av1PredictionMode.NewMv : Av1PredictionMode.NearMv,
    Av1PredictionMode.GlobalGlobalMv => Av1PredictionMode.GlobalMv,
    _ => Av1PredictionMode.NewMv,
  };

  private void _AssignIntraBcMv() {
    var predicted = this._stack0[0];
    if (predicted == default)
      predicted = this._stack0[1];
    if (predicted == default)
      predicted = this._miRow - this._sbSize4 < this._tileMiRowStart
        ? new(0, (short)(-(this._sbSize4 * _MI_SIZE + _INTRABC_DELAY_PIXELS) * 8))
        : new((short)-(this._sbSize4 * _MI_SIZE * 8), 0);

    this._block.Mv0 = this._ReadMv(predicted, true);
    if (!this._IsIntraBcMvValid(this._block.Mv0))
      throw new InvalidDataException("AV1: intra block copy points outside the decoded part of the tile.");
  }

  /// <summary>AV1 6.10.25 is_mv_valid() for intra block copy.</summary>
  private bool _IsIntraBcMvValid(Av1MotionVector mv) {
    if (((mv.Row | mv.Col) & 7) != 0)
      return false;

    var top = this._miRow * _MI_SIZE + (mv.Row >> 3);
    var left = this._miCol * _MI_SIZE + (mv.Col >> 3);
    var bottom = top + this._bh4 * _MI_SIZE;
    var right = left + this._bw4 * _MI_SIZE;
    if (this._hasChroma) {
      if (this._bw4 == 1 && this._subX != 0)
        left -= 4;
      if (this._bh4 == 1 && this._subY != 0)
        top -= 4;
    }

    if (top < this._tileMiRowStart * _MI_SIZE || left < this._tileMiColStart * _MI_SIZE
        || bottom > this._tileMiRowEnd * _MI_SIZE || right > this._tileMiColEnd * _MI_SIZE)
      return false;

    var sbHeight = this._sbSize4 * _MI_SIZE;
    var activeSbRow = this._miRow * _MI_SIZE / sbHeight;
    var activeSb64Col = (this._miCol * _MI_SIZE) >> 6;
    var sourceSbRow = (bottom - 1) / sbHeight;
    var sourceSb64Col = (right - 1) >> 6;
    var perRow = ((this._tileMiColEnd - this._tileMiColStart - 1) >> 4) + 1;
    if (sourceSbRow * perRow + sourceSb64Col >= activeSbRow * perRow + activeSb64Col - _INTRABC_DELAY_SB64)
      return false;

    var gradient = 1 + _INTRABC_DELAY_SB64 + (this._seq.Use128x128Superblock ? 1 : 0);
    return sourceSbRow <= activeSbRow
      && sourceSb64Col < activeSb64Col - _INTRABC_DELAY_SB64 + gradient * (activeSbRow - sourceSbRow);
  }

  /// <summary>AV1 5.11.32 read_mv(): the difference to the predicted vector.</summary>
  private Av1MotionVector _ReadMv(Av1MotionVector predicted, bool isIntraBc) {
    var context = isIntraBc ? 1 : 0;
    var joint = this._reader.ReadSymbol(this._cdf.MvJoint, context * 5, 4);
    int row = predicted.Row;
    int col = predicted.Col;
    if (joint >= 2)
      row += this._ReadMvComponent(context * 2);
    if ((joint & 1) != 0)
      col += this._ReadMvComponent(context * 2 + 1);

    if (Math.Abs(row) >= 1 << 14 || Math.Abs(col) >= 1 << 14)
      throw new InvalidDataException("AV1: motion vector out of range.");
    return new((short)row, (short)col);
  }

  /// <summary>AV1 5.11.33 read_mv_component(); <paramref name="component"/> counts the row and column
  /// tables of both contexts.</summary>
  private int _ReadMvComponent(int component) {
    var reader = this._reader;
    var cdf = this._cdf;
    var isNegative = reader.ReadFlag(cdf.MvSign, component * 3);
    var mvClass = reader.ReadSymbol(cdf.MvClass, component * 12, 11);

    int magnitude;
    int integer;
    var fraction = 3;
    var highPrecision = 1;
    if (mvClass == 0) {
      integer = reader.ReadFlag(cdf.MvClass0Bit, component * 3) ? 1 : 0;
      if (!this._fh.ForceIntegerMv)
        fraction = reader.ReadSymbol(cdf.MvClass0Fr, (component * 2 + integer) * 5, 4);
      if (this._fh.AllowHighPrecisionMv)
        highPrecision = reader.ReadFlag(cdf.MvClass0Hp, component * 3) ? 1 : 0;
      magnitude = 0;
    } else {
      integer = 0;
      for (var i = 0; i < mvClass; ++i)
        if (reader.ReadFlag(cdf.MvBit, (component * 10 + i) * 3))
          integer |= 1 << i;
      if (!this._fh.ForceIntegerMv)
        fraction = reader.ReadSymbol(cdf.MvFr, component * 5, 4);
      if (this._fh.AllowHighPrecisionMv)
        highPrecision = reader.ReadFlag(cdf.MvHp, component * 3) ? 1 : 0;
      magnitude = 2 << (mvClass + 2);
    }

    magnitude += ((integer << 3) | (fraction << 1) | highPrecision) + 1;
    return isNegative ? -magnitude : magnitude;
  }

  #endregion

  #region overlapped and warped motion

  /// <summary>AV1 7.10.3 has_overlappable_candidates().</summary>
  private bool _HasOverlappableCandidates() {
    if (this._availU)
      for (var col = this._miCol; col < Math.Min(this._miCols, this._miCol + this._bw4); col += 2)
        if (this._state.BlockAt(this._miRow - 1, col | 1).RefFrame0 > Av1Constants.IntraFrame)
          return true;

    if (this._availL)
      for (var row = this._miRow; row < Math.Min(this._miRows, this._miRow + this._bh4); row += 2)
        if (this._state.BlockAt(row | 1, this._miCol - 1).RefFrame0 > Av1Constants.IntraFrame)
          return true;

    return false;
  }

  /// <summary>AV1 7.10.4 find_warp_samples().</summary>
  private void _FindWarpSamples() {
    this._numSamples = 0;
    this._numSamplesScanned = 0;
    var useTopLeft = true;
    var useTopRight = true;

    if (this._availU) {
      int width = Av1StructureTables.MiSizeWide[this._above.Size];
      if (this._bw4 <= width) {
        var offset = -(this._miCol & (width - 1));
        useTopLeft &= offset >= 0;
        useTopRight &= offset + width <= this._bw4;
        this._AddWarpSample(-1, 0);
      } else
        for (var i = 0; i < Math.Min(this._bw4, this._miCols - this._miCol);) {
          width = Av1StructureTables.MiSizeWide[this._state.BlockAt(this._miRow - 1, this._miCol + i).Size];
          this._AddWarpSample(-1, i);
          i += Math.Min(this._bw4, width);
        }
    }

    if (this._availL) {
      int height = Av1StructureTables.MiSizeHigh[this._left.Size];
      if (this._bh4 <= height) {
        useTopLeft &= (this._miRow & (height - 1)) == 0;
        this._AddWarpSample(0, -1);
      } else
        for (var i = 0; i < Math.Min(this._bh4, this._miRows - this._miRow);) {
          height = Av1StructureTables.MiSizeHigh[this._state.BlockAt(this._miRow + i, this._miCol - 1).Size];
          this._AddWarpSample(i, -1);
          i += Math.Min(this._bh4, height);
        }
    }

    if (useTopLeft)
      this._AddWarpSample(-1, -1);
    if (useTopRight && Math.Max(this._bw4, this._bh4) <= 16)
      this._AddWarpSample(-1, this._bw4);
    if (this._numSamples == 0 && this._numSamplesScanned > 0)
      this._numSamples = 1;
  }

  /// <summary>AV1 7.10.4.2 add_sample().</summary>
  private void _AddWarpSample(int deltaRow, int deltaCol) {
    var row = this._miRow + deltaRow;
    var col = this._miCol + deltaCol;
    if (this._numSamplesScanned >= _LEAST_SQUARES_SAMPLES_MAX || !this._IsDecoded(row, col))
      return;

    ref readonly var candidate = ref this._state.BlockAt(row, col);
    if (candidate.RefFrame0 != this._refFrame0 || candidate.RefFrame1 != Av1Constants.NoneFrame)
      return;

    int width = Av1StructureTables.MiSizeWide[candidate.Size];
    int height = Av1StructureTables.MiSizeHigh[candidate.Size];
    var midY = (row & ~(height - 1)) * 4 + height * 2 - 1;
    var midX = (col & ~(width - 1)) * 4 + width * 2 - 1;
    var threshold = Math.Clamp(Math.Max(this._bw4, this._bh4) * 4, 16, 112);
    var mv = candidate.Mv0;
    var isValid = Math.Abs(mv.Row - this._block.Mv0.Row) + Math.Abs(mv.Col - this._block.Mv0.Col) <= threshold;

    ++this._numSamplesScanned;
    if (!isValid && this._numSamplesScanned > 1)
      return;

    var sample = this._warpSamples.AsSpan(this._numSamples * 4, 4);
    sample[0] = midY * 8;
    sample[1] = midX * 8;
    sample[2] = midY * 8 + mv.Row;
    sample[3] = midX * 8 + mv.Col;
    if (isValid)
      ++this._numSamples;
  }

  #endregion
}
