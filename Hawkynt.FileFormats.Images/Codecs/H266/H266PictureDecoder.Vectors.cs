using System;

namespace FileFormat.Codecs.H266;

internal sealed partial class H266PictureDecoder {

  private const int _MAX_HISTORY = 5;
  private const int _MAX_MERGE = 6;

  // The neighbours of a block in the order clause 8.5.2.3 numbers them.
  private const int _A0 = 0;
  private const int _A1 = 1;
  private const int _A2 = 2;
  private const int _B0 = 3;
  private const int _B1 = 4;
  private const int _B2 = 5;
  private const int _B3 = 6;

  private readonly H266Motion[] _history = new H266Motion[_MAX_HISTORY];
  private readonly H266Motion[] _copyHistory = new H266Motion[_MAX_HISTORY];
  private readonly H266Motion[] _candidates = new H266Motion[_MAX_MERGE + 1];
  private readonly H266Vector[] _copyCandidates = new H266Vector[_MAX_MERGE + _MAX_HISTORY];
  private readonly int[] _neighbourX = new int[7];
  private readonly int[] _neighbourY = new int[7];
  private readonly sbyte[] _neighbourState = new sbyte[7];
  private int _historyCount;
  private int _copyHistoryCount;

  private ref H266Motion _MotionAt(int x, int y) => ref this._motion[(y >> 2) * this._motionStride + (x >> 2)];

  private void _FillMotion(int x, int y, int width, int height, in H266Motion motion) {
    var at = (y >> 2) * this._motionStride + (x >> 2);
    for (var row = (height + 3) >> 2; row > 0; --row, at += this._motionStride)
      this._motion.AsSpan(at, (width + 3) >> 2).Fill(motion);
  }

  private void _FillMotion(in H266Motion motion) => this._FillMotion(this._cu.X, this._cu.Y, this._cu.Width, this._cu.Height, motion);

  private void _StoreMotionInfo() {
    ref var info = ref this._cu.Info;
    var motion = new H266Motion { IsHalfPel = info.IsHalfPel, Weight = info.Weight, Prediction = info.Prediction };
    for (var i = 0; i < 2; ++i) {
      if ((info.Prediction & (1 << i)) == 0)
        continue;

      motion.Vector[i] = info.Points[3 * i];
      motion.Reference[i] = info.Reference[i];
    }

    this._FillMotion(motion);
  }

  /// <summary>Finds the neighbours of the current block.</summary>
  private void _LocateNeighbours() {
    var cu = this._cu;
    this._FindAvailability(cu.X, cu.Y, cu.Width, cu.Height);
    _Set(_A0, cu.X - 1, cu.Y + cu.Height, this._IsBelowLeftAvailable());
    _Set(_A1, cu.X - 1, cu.Y + cu.Height - 1, this._hasLeft);
    _Set(_A2, cu.X - 1, cu.Y, this._hasLeft);
    _Set(_B0, cu.X + cu.Width, cu.Y - 1, this._hasAboveRight);
    _Set(_B1, cu.X + cu.Width - 1, cu.Y - 1, this._hasAbove);
    _Set(_B2, cu.X - 1, cu.Y - 1, this._hasAboveLeft);
    _Set(_B3, cu.X, cu.Y - 1, this._hasAbove);
    return;

    void _Set(int index, int x, int y, bool canExist) {
      this._neighbourX[index] = x;
      this._neighbourY[index] = y;
      this._neighbourState[index] = (sbyte)(canExist ? -1 : 0);
    }
  }

  private bool _IsBelowLeftAvailable() {
    var cu = this._cu;
    if ((cu.X & this._ctbMask) == 0 && !this._hasCtbLeft)
      return false;

    var y = cu.Y + cu.Height;
    return y < Math.Min(this._pps.Height, ((cu.Y >> this._ctbLog2) + 1) << this._ctbLog2) && this._IsDecoded(cu.X - 1, y);
  }

  private bool _IsDecoded(int x, int y) => this._cbWidth[0][(y >> this._minCbLog2) * this._cbStride + (x >> this._minCbLog2)] != 0;

  private bool _IsNeighbourAvailable(int index, bool isMerge) {
    ref var state = ref this._neighbourState[index];
    if (state >= 0)
      return state > 0;

    var x = this._neighbourX[index];
    var y = this._neighbourY[index];
    var cu = this._cu;
    var isAvailable = (!this._sps.HasWavefront || x >> this._ctbLog2 <= cu.X >> this._ctbLog2) && this._IsDecoded(x, y);
    if (isAvailable) {
      var mode = this._MotionAt(x, y).Prediction switch {
        H266Prediction.Intra => H266CodingMode.Intra,
        H266Prediction.BlockCopy => H266CodingMode.BlockCopy,
        H266Prediction.Palette => H266CodingMode.Palette,
        _ => H266CodingMode.Inter,
      };
      isAvailable = mode == cu.Mode;
    }

    if (isAvailable && isMerge) {
      // Blocks of one parallel merge region do not see each other.
      var level = this._sps.ParallelMergeLog2;
      isAvailable = x >> level != cu.X >> level || y >> level != cu.Y >> level;
    }

    state = (sbyte)(isAvailable ? 1 : 0);
    return isAvailable;
  }

  private bool _TryNeighbour(int index, bool isMerge, out H266Motion motion) {
    if (!this._IsNeighbourAvailable(index, isMerge)) {
      motion = default;
      return false;
    }

    motion = this._MotionAt(this._neighbourX[index], this._neighbourY[index]);
    return true;
  }

  // ---- Temporal motion (clauses 8.5.2.11 and 8.5.2.12) ----

  private bool _TryStoredVector(int x, int y, int reference, int list, bool isSubblock, out H266Vector vector) {
    vector = default;
    var collocated = this._collocated!;
    ref readonly var stored = ref collocated.Motion[(y >> 3) * collocated.MotionStride + (x >> 3)];
    if (stored.Prediction == 0)
      return false;

    int from;
    if (isSubblock) {
      if ((stored.Prediction & (1 << list)) != 0)
        from = list;
      else if (this._hasNoBackward)
        from = list ^ 1;
      else
        return false;
    } else
      from = stored.Prediction != H266Prediction.Both ? stored.Prediction - 1
        : this._hasNoBackward ? list
        : this._slice.IsCollocatedFromFirst ? 1 : 0;

    var target = this._references[list][reference];
    if (target.IsLongTerm != (from == 0 ? stored.IsFirstLongTerm : stored.IsSecondLongTerm))
      return false;

    var distance = collocated.Poc - (from == 0 ? stored.FirstPoc : stored.SecondPoc);
    var wanted = this._picture.Poc - target.Poc;
    vector = target.IsLongTerm || distance == wanted
      ? stored.Vector[from].Clipped()
      : stored.Vector[from].Scaled(distance, wanted);
    return true;
  }

  private bool _TryTemporalVector(int reference, int list, bool checkCentre, out H266Vector vector) {
    vector = default;
    var cu = this._cu;
    if (this._collocated == null || !this._header.HasTemporalMvp || cu.Width * cu.Height <= 32)
      return false;

    var x = cu.X + cu.Width;
    var y = cu.Y + cu.Height;
    if (cu.Y >> this._ctbLog2 == y >> this._ctbLog2 && x < this._subpictureRight && y < this._subpictureBottom
        && this._TryStoredVector(x, y, reference, list, false, out vector))
      return true;

    return checkCentre && this._TryStoredVector(cu.X + (cu.Width >> 1), cu.Y + (cu.Height >> 1), reference, list, false, out vector);
  }

  // ---- Merge mode (clause 8.5.2.2) ----

  private void _FindMergeCandidates(int index) {
    var candidates = this._candidates;
    var count = 0;
    this._LocateNeighbours();
    var hasB1 = this._TryNeighbour(_B1, true, out var b1);
    if (hasB1) {
      candidates[count] = b1;
      if (index == count++)
        return;
    }

    var hasA1 = this._TryNeighbour(_A1, true, out var a1);
    if (hasA1 && !(hasB1 && a1.HasSameMotion(b1))) {
      candidates[count] = a1;
      if (index == count++)
        return;
    }

    if (this._TryNeighbour(_B0, true, out var b0) && !(hasB1 && b0.HasSameMotion(b1))) {
      candidates[count] = b0;
      if (index == count++)
        return;
    }

    if (this._TryNeighbour(_A0, true, out var a0) && !(hasA1 && a0.HasSameMotion(a1))) {
      candidates[count] = a0;
      if (index == count++)
        return;
    }

    if (count != 4 && this._TryNeighbour(_B2, true, out var b2)
        && !(hasA1 && b2.HasSameMotion(a1)) && !(hasB1 && b2.HasSameMotion(b1))) {
      candidates[count] = b2;
      if (index == count++)
        return;
    }

    var isBidirectional = this._slice.Type == H266SliceType.B;
    var temporal = new H266Motion();
    for (var list = 0; list < (isBidirectional ? 2 : 1); ++list)
      if (this._TryTemporalVector(0, list, true, out var vector)) {
        temporal.Vector[list] = vector;
        temporal.Prediction |= (byte)(1 << list);
      }

    if (temporal.Prediction != 0) {
      candidates[count] = temporal;
      if (index == count++)
        return;
    }

    var maximum = this._sps.MaxMergeCandidates;
    for (var i = 1; i <= this._historyCount && count < maximum - 1; ++i) {
      ref readonly var past = ref this._history[this._historyCount - i];
      if (i <= 2 && ((hasA1 && past.HasSameMotion(a1)) || (hasB1 && past.HasSameMotion(b1))))
        continue;

      candidates[count] = past;
      if (index == count++)
        return;
    }

    if (count > 1) {
      candidates[count] = _Average(candidates[0], candidates[1], isBidirectional ? 2 : 1);
      if (candidates[count].Prediction != 0 && index == count++)
        return;
    }

    var references = isBidirectional
      ? Math.Min(this._slice.ActiveReferences[0], this._slice.ActiveReferences[1])
      : this._slice.ActiveReferences[0];
    for (var zero = 0; count <= index; ++count, ++zero) {
      var motion = new H266Motion { Prediction = (byte)(isBidirectional ? H266Prediction.Both : H266Prediction.First) };
      motion.Reference[0] = motion.Reference[1] = (sbyte)(zero < references ? zero : 0);
      candidates[count] = motion;
    }
  }

  private static H266Motion _Average(in H266Motion a, in H266Motion b, int lists) {
    var result = new H266Motion { IsHalfPel = a.IsHalfPel == b.IsHalfPel && a.IsHalfPel };
    for (var i = 0; i < lists; ++i) {
      var mask = 1 << i;
      if ((a.Prediction & mask) != 0) {
        result.Reference[i] = a.Reference[i];
        result.Vector[i] = (b.Prediction & mask) != 0 ? (a.Vector[i] + b.Vector[i]).Rounded(0, 1) : a.Vector[i];
      } else if ((b.Prediction & mask) != 0) {
        result.Reference[i] = b.Reference[i];
        result.Vector[i] = b.Vector[i];
      } else
        continue;

      result.Prediction |= (byte)mask;
    }

    return result;
  }

  private H266Motion _MergedMotion(int index, bool isCombined) {
    this._FindMergeCandidates(index);
    return this._candidates[index] with { IsCombined = isCombined };
  }

  /// <summary>Both motions of a block split by a line (clause 8.5.4.2).</summary>
  private void _FindGeometricMotion(int first, int second) {
    if (second >= first)
      ++second;

    this._FindMergeCandidates(Math.Max(first, second));
    for (var i = 0; i < 2; ++i) {
      ref readonly var candidate = ref this._candidates[i == 0 ? first : second];
      var list = (i == 0 ? first : second) & 1;
      if ((candidate.Prediction & (1 << list)) == 0)
        list ^= 1;

      var motion = new H266Motion { Prediction = (byte)(1 << list) };
      motion.Reference[list] = candidate.Reference[list];
      motion.Vector[list] = candidate.Vector[list];
      this._cu.GeometricMotion[i] = motion;
    }
  }

  /// <summary>Keeps the motion of a block split by a line (clause 8.5.7.3).</summary>
  private void _StoreGeometricMotion() {
    var cu = this._cu;
    var angle = H266Tables.GpmAngle[cu.GeometricPartition];
    var distance = H266Tables.GpmDistance[cu.GeometricPartition];
    var stepX = H266Tables.GpmDistanceLut[angle];
    var stepY = H266Tables.GpmDistanceLut[(angle + 8) % 32];
    var isFlipped = angle is >= 13 and <= 27;
    var isVertical = angle % 16 == 8 || (angle % 16 != 0 && cu.Height >= cu.Width);
    var sign = angle < 16 ? 1 : -1;
    var offsetX = -cu.Width >> 1;
    var offsetY = -cu.Height >> 1;
    if (isVertical)
      offsetY += sign * ((distance * cu.Height) >> 3);
    else
      offsetX += sign * ((distance * cu.Width) >> 3);

    var first = cu.GeometricMotion[0];
    var second = cu.GeometricMotion[1];
    var both = second;
    if (first.Prediction != second.Prediction) {
      var list = second.Prediction - 1;
      both = first;
      both.Prediction = H266Prediction.Both;
      both.Reference[list] = second.Reference[list];
      both.Vector[list] = second.Vector[list];
    }

    for (var y = 0; y < cu.Height; y += 4)
    for (var x = 0; x < cu.Width; x += 4) {
      var place = (2 * (x + offsetX) + 5) * stepX + (2 * (y + offsetY) + 5) * stepY;
      this._MotionAt(cu.X + x, cu.Y + y) = Math.Abs(place) < 32 ? both : place <= 0 != isFlipped ? second : first;
    }
  }

  // ---- Vector prediction (clause 8.5.2.8) ----

  /// <summary>The vector a neighbour uses for the wanted picture, whichever list names it.</summary>
  private bool _TryVectorFor(in H266Motion motion, int list, H266Reference target, out H266Vector vector, out int from) {
    for (var i = 0; i < 2; ++i) {
      from = i == 0 ? list : list ^ 1;
      if ((motion.Prediction & (1 << from)) == 0 || this._references[from][motion.Reference[from]].Poc != target.Poc)
        continue;

      vector = motion.Vector[from];
      return true;
    }

    vector = default;
    from = 0;
    return false;
  }

  private bool _TryPredictor(ReadOnlySpan<byte> neighbours, int list, int reference, int shift, out H266Vector vector) {
    var target = this._references[list][reference];
    foreach (var neighbour in neighbours)
      if (this._TryNeighbour(neighbour, false, out var motion) && this._TryVectorFor(motion, list, target, out vector, out _)) {
        vector = vector.Rounded(shift, shift);
        return true;
      }

    vector = default;
    return false;
  }

  private H266Vector _PredictVector(int index, int list, int reference, int shift) {
    var count = 0;
    var hasA = this._TryPredictor([_A0, _A1], list, reference, shift, out var a);
    if (hasA && index == count++)
      return a;

    if (this._TryPredictor([_B0, _B1, _B2], list, reference, shift, out var b) && !(hasA && a == b) && index == count++)
      return b;

    if (count < 2 && this._TryTemporalVector(reference, list, true, out var temporal) && index == count++)
      return temporal.Rounded(shift, shift);

    var target = this._references[list][reference];
    for (var i = 0; i < Math.Min(4, this._historyCount); ++i)
    for (var j = 0; j < 2; ++j) {
      var from = list ^ j;
      ref readonly var past = ref this._history[i];
      if ((past.Prediction & (1 << from)) != 0 && this._references[from][past.Reference[from]].IsSamePicture(target) && index == count++)
        return past.Vector[from].Rounded(shift, shift);
    }

    return default;
  }

  // ---- Intra block copy (clause 8.6.2) ----

  private H266Vector _PredictBlockVector(int index) {
    var cu = this._cu;
    var isLarge = cu.Width * cu.Height > 16;
    var candidates = this._copyCandidates;
    var count = 0;
    if (isLarge) {
      this._LocateNeighbours();
      if (this._TryNeighbour(_A1, false, out var left))
        candidates[count++] = left.Vector[0];

      if (this._TryNeighbour(_B1, false, out var above) && (count == 0 || candidates[0] != above.Vector[0]))
        candidates[count++] = above.Vector[0];
    }

    var spatial = count;
    for (var i = 1; i <= this._copyHistoryCount && count <= index; ++i) {
      var vector = this._copyHistory[this._copyHistoryCount - i].Vector[0];
      if (isLarge && i == 1 && candidates.AsSpan(0, spatial).Contains(vector))
        continue;

      candidates[count++] = vector;
    }

    return index < count ? candidates[index] : default;
  }

  // ---- History (clause 8.5.2.16) ----

  private void _UpdateHistory() {
    var cu = this._cu;
    var motion = this._MotionAt(cu.X, cu.Y);
    if (cu.Mode == H266CodingMode.BlockCopy) {
      if (cu.Width * cu.Height > 16)
        _Remember(this._copyHistory, ref this._copyHistoryCount, motion, static (a, b) => a.Vector[0] == b.Vector[0]);

      return;
    }

    var level = this._sps.ParallelMergeLog2;
    if ((cu.X + cu.Width) >> level > cu.X >> level && (cu.Y + cu.Height) >> level > cu.Y >> level)
      _Remember(this._history, ref this._historyCount, motion, static (a, b) => a.HasSameMotion(b));
  }

  private static void _Remember(H266Motion[] history, ref int count, in H266Motion motion, Func<H266Motion, H266Motion, bool> isSame) {
    var at = 0;
    while (at < count && !isSame(motion, history[at]))
      ++at;

    if (at == _MAX_HISTORY)
      at = 0;

    if (at < count) {
      Array.Copy(history, at + 1, history, at, count - at - 1);
      --count;
    }

    history[count++] = motion;
  }
}
