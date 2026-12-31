using System;
using System.IO;
using Ctx = FileFormat.Codecs.H266.H266Contexts;

namespace FileFormat.Codecs.H266;

/// <summary>The motion a coding unit is coded with (clauses 7.3.11.7 and 7.3.11.8).</summary>
internal sealed partial class H266PictureDecoder {

  private static ReadOnlySpan<sbyte> _BI_WEIGHTS => [4, 5, 3, 10, -2];

  private void _ReadInter() {
    var cu = this._cu;
    var cabac = this._cabac;
    cu.IsMerged = cu.IsSkipped || cabac.Flag(Ctx.GeneralMergeFlag);
    if (cu.Mode == H266CodingMode.BlockCopy) {
      this._ReadBlockCopy();
      return;
    }

    if (!cu.IsMerged)
      this._ReadVectors();
    else if (this._header.MaxSubblockMergeCandidates > 0 && cu.Width >= 8 && cu.Height >= 8
             && cabac.Flag(Ctx.MergeSubblockFlag + this._SubblockNeighbours())) {
      cu.IsSubblockMerged = true;
      this._MergeSubblocks(this._ReadMergeIndex(Ctx.MergeSubblockIdx, this._header.MaxSubblockMergeCandidates));
      (cu.PartsX, cu.PartsY) = cu.IsAffine ? (cu.Width >> 2, cu.Height >> 2) : (cu.Width >> 3, cu.Height >> 3);
    } else
      this._ReadMerge();

    if (!cu.IsGeometric && !cu.IsAffine && !cu.IsSubblockMerged) {
      this._FindRefinements();
      this._UpdateHistory();
    }

    this._KeepMotion();
  }

  private int _SubblockNeighbours() {
    var cu = this._cu;
    return ((this._Left(this._cuFlags, cu.X, cu.Y, H266BlockFlags.None) & H266BlockFlags.Subblock) != 0 ? 1 : 0)
      + ((this._Above(this._cuFlags, cu.X, cu.Y, H266BlockFlags.None) & H266BlockFlags.Subblock) != 0 ? 1 : 0);
  }

  private int _ReadMergeIndex(int context, int count)
    => count > 1 && this._cabac.Flag(context) ? this._cabac.Unary(1, count - 1) : 0;

  private void _ReadMerge() {
    var cu = this._cu;
    var cabac = this._cabac;
    var sps = this._sps;
    var isLarge = cu.Width == 128 || cu.Height == 128;
    var canCombine = sps.HasCiip && !cu.IsSkipped && cu.Width * cu.Height >= 64 && !isLarge;
    var canCut = sps.HasGpm && this._slice.Type == H266SliceType.B && cu.Width >= 8 && cu.Height >= 8
      && cu.Width < 8 * cu.Height && cu.Height < 8 * cu.Width && !isLarge;
    if ((canCombine || canCut) && !cabac.Flag(Ctx.RegularMergeFlag + (cu.IsSkipped ? 0 : 1))) {
      cu.IsCombined = canCombine && (!canCut || cabac.Flag(Ctx.CiipFlag));
      if (!cu.IsCombined) {
        cu.IsGeometric = true;
        cu.GeometricPartition = cabac.Bypass(6);
        var first = this._ReadMergeIndex(Ctx.MergeIdx, sps.MaxGpmCandidates);
        var second = this._ReadMergeIndex(Ctx.MergeIdx, sps.MaxGpmCandidates - 1);
        this._FindGeometricMotion(first, second);
        this._StoreGeometricMotion();
        return;
      }
    }

    var offset = default(H266Vector);
    int index;
    if (!cu.IsCombined && sps.HasMmvd && cabac.Flag(Ctx.MmvdMergeFlag)) {
      cu.HasMergeDifference = true;
      index = sps.MaxMergeCandidates > 1 ? cabac.Bit(Ctx.MmvdCandFlag) : 0;
      var distance = 1 << ((cabac.Flag(Ctx.MmvdDistanceIdx) ? cabac.Unary(1, 7) : 0) + (this._header.IsMmvdFullPelOnly ? 4 : 2));
      offset = cabac.Bypass(2) switch {
        0 => new(distance, 0),
        1 => new(-distance, 0),
        2 => new(0, distance),
        _ => new(0, -distance),
      };
    } else
      index = this._ReadMergeIndex(Ctx.MergeIdx, sps.MaxMergeCandidates);

    var motion = this._MergedMotion(index, cu.IsCombined);
    if (cu.HasMergeDifference)
      this._AddMergeDifference(ref motion, offset);

    if (motion.Prediction == H266Prediction.Both && cu.Width + cu.Height == 12) {
      motion.Prediction = H266Prediction.First;
      motion.Weight = 0;
    }

    this._FillMotion(motion);
    ref var info = ref cu.Info;
    info.Prediction = motion.Prediction;
    info.Weight = motion.Weight;
    info.IsHalfPel = motion.IsHalfPel;
    info.Reference = motion.Reference;
    info.Points[0] = motion.Vector[0];
    info.Points[3] = motion.Vector[1];
  }

  /// <summary>Splits the coded difference over both lists by their distances (clause 8.5.2.7).</summary>
  private void _AddMergeDifference(ref H266Motion motion, H266Vector offset) {
    if (motion.Prediction != H266Prediction.Both) {
      var list = motion.Prediction - 1;
      motion.Vector[list] = (motion.Vector[list] + offset).Clipped();
      return;
    }

    var references = this._references;
    var first = references[0][motion.Reference[0]];
    var second = references[1][motion.Reference[1]];
    var firstDistance = this._picture.Poc - first.Poc;
    var secondDistance = this._picture.Poc - second.Poc;
    var (a, b) = (offset, offset);
    if (firstDistance != secondDistance) {
      var isFirstFarther = Math.Abs(firstDistance) >= Math.Abs(secondDistance);
      var other = !first.IsLongTerm && !second.IsLongTerm
        ? isFirstFarther ? offset.Scaled(firstDistance, secondDistance) : offset.Scaled(secondDistance, firstDistance)
        : Math.Sign(firstDistance) != Math.Sign(secondDistance) ? -offset : offset;
      (a, b) = isFirstFarther ? (offset, other) : (other, offset);
    }

    motion.Vector[0] = (motion.Vector[0] + a).Clipped();
    motion.Vector[1] = (motion.Vector[1] + b).Clipped();
  }

  // ---- Coded vectors ----

  private H266Vector _ReadDifference() {
    var cabac = this._cabac;
    var hasX = cabac.Flag(Ctx.AbsMvdGreater0Flag);
    var hasY = cabac.Flag(Ctx.AbsMvdGreater0Flag);
    var isXLarge = hasX && cabac.Flag(Ctx.AbsMvdGreater1Flag);
    var isYLarge = hasY && cabac.Flag(Ctx.AbsMvdGreater1Flag);
    var x = _Read(hasX, isXLarge);
    return new(x, _Read(hasY, isYLarge));

    int _Read(bool isPresent, bool isLarge) {
      if (!isPresent)
        return 0;

      var value = isLarge ? 2 + cabac.LimitedExpGolomb(1, 15, 17) : 1;
      return cabac.Bypass() != 0 ? -value : value;
    }
  }

  private int _ReadPrediction() {
    var cu = this._cu;
    var cabac = this._cabac;
    if (this._slice.Type != H266SliceType.B)
      return H266Prediction.First;

    if (cu.Width + cu.Height > 12
        && cabac.Flag(Ctx.InterPredIdc + 7 - ((1 + H266Math.Log2(cu.Width) + H266Math.Log2(cu.Height)) >> 1)))
      return H266Prediction.Both;

    return H266Prediction.First + cabac.Bit(Ctx.InterPredIdc + 5);
  }

  private int _ReadReference(int list) {
    var limit = this._slice.ActiveReferences[list] - 1;
    var cabac = this._cabac;
    var index = 0;
    while (index < Math.Min(limit, 2) && cabac.Flag(Ctx.RefIdxLx + index))
      ++index;

    return index == 2 ? cabac.Unary(2, limit) : index;
  }

  /// <summary>How many bits of the vectors are not coded (clause 7.4.12.7).</summary>
  private int _ReadVectorShift(bool isPresent) {
    var cu = this._cu;
    var cabac = this._cabac;
    var isCopy = cu.Mode == H266CodingMode.BlockCopy;
    if (!isPresent || (!isCopy && !cabac.Flag(Ctx.AmvrFlag + (cu.IsAffine ? 1 : 0))))
      return 2;

    if (cu.IsAffine)
      return 4 * cabac.Bit(Ctx.AmvrPrecisionIdx + 2);

    if (isCopy)
      return 4 + 2 * cabac.Bit(Ctx.AmvrPrecisionIdx + 1);

    return !cabac.Flag(Ctx.AmvrPrecisionIdx) ? 3 : !cabac.Flag(Ctx.AmvrPrecisionIdx + 1) ? 4 : 6;
  }

  private void _ReadVectors() {
    var cu = this._cu;
    var cabac = this._cabac;
    var sps = this._sps;
    ref var info = ref cu.Info;
    info.Prediction = (byte)this._ReadPrediction();
    if (sps.HasAffine && cu.Width >= 16 && cu.Height >= 16) {
      cu.IsAffine = cabac.Flag(Ctx.InterAffineFlag + this._SubblockNeighbours());
      if (cu.IsAffine)
        info.Model = (byte)(sps.HasSixParameterAffine && cabac.Flag(Ctx.CuAffineTypeFlag) ? 2 : 1);
    }

    var isBoth = info.Prediction == H266Prediction.Both;
    if (sps.HasSmvd && !this._header.IsSecondMvdZero && isBoth && !cu.IsAffine && this._symmetricReference[0] >= 0 && this._symmetricReference[1] >= 0)
      cu.IsSymmetric = cabac.Flag(Ctx.SymMvdFlag);

    var points = info.Model + 1;
    Span<H266Vector> differences = stackalloc H266Vector[6];
    differences.Clear();
    Span<int> predictors = [0, 0];
    for (var list = 0; list < 2; ++list) {
      if ((info.Prediction & (1 << list)) == 0)
        continue;

      info.Reference[list] = (sbyte)(cu.IsSymmetric ? this._symmetricReference[list] : this._ReadReference(list));
      if (list == 0 || !this._header.IsSecondMvdZero || !isBoth) {
        var first = differences[3 * list] = list == 1 && cu.IsSymmetric ? -differences[0] : this._ReadDifference();
        for (var i = 1; i < points; ++i)
          differences[3 * list + i] = this._ReadDifference() + first;
      }

      predictors[list] = cabac.Bit(Ctx.MvpLxFlag);
    }

    var hasDifference = false;
    foreach (var difference in differences)
      hasDifference |= difference != default;

    var shift = this._ReadVectorShift(hasDifference && (cu.IsAffine ? sps.HasAffineAmvr : sps.HasAmvr));
    info.IsHalfPel = shift == 3;
    if (sps.HasBcw && isBoth && cu.Width * cu.Height >= 256
        && !this._slice.Weights.IsWeighted(0, info.Reference[0]) && !this._slice.Weights.IsWeighted(1, info.Reference[1])
        && cabac.Flag(Ctx.BcwIdx))
      info.Weight = (byte)cabac.Unary(1, this._hasNoBackward ? 4 : 2);

    this._LocateNeighbours();
    for (var list = 0; list < 2; ++list) {
      if ((info.Prediction & (1 << list)) == 0)
        continue;

      if (cu.IsAffine)
        this._PredictAffine(predictors[list], list, shift);
      else
        info.Points[3 * list] = this._PredictVector(predictors[list], list, info.Reference[list], shift);

      for (var i = 0; i < points; ++i)
        info.Points[3 * list + i] = (info.Points[3 * list + i] + differences[3 * list + i].Rounded(shift, 0)).Wrapped();
    }

    if (cu.IsAffine) {
      (cu.PartsX, cu.PartsY) = (cu.Width >> 2, cu.Height >> 2);
      this._StoreAffineMotion();
    } else
      this._StoreMotionInfo();
  }

  private void _ReadBlockCopy() {
    var cu = this._cu;
    var cabac = this._cabac;
    ref var info = ref cu.Info;
    info.Prediction = H266Prediction.BlockCopy;
    if (cu.IsMerged)
      info.Points[0] = this._PredictBlockVector(this._ReadMergeIndex(Ctx.MergeIdx, this._sps.MaxIbcMergeCandidates));
    else {
      var difference = this._ReadDifference();
      var index = this._sps.MaxIbcMergeCandidates > 1 ? cabac.Bit(Ctx.MvpLxFlag) : 0;
      var shift = this._sps.HasAmvr && difference != default ? this._ReadVectorShift(true) : 4;
      info.Points[0] = (difference.Rounded(shift, 0) + this._PredictBlockVector(index).Rounded(shift, shift)).Wrapped();
    }

    if (((cu.Y + (info.Points[0].Y >> 4)) & this._ctbMask) + cu.Height > this._sps.CtbSize)
      throw new InvalidDataException("A block of an H.266 picture copies from two rows of coding tree blocks.");

    this._StoreMotionInfo();
    this._UpdateHistory();
  }

  /// <summary>Whether the decoder refines the vectors or the samples of the block itself (clauses 8.5.1 and 8.5.6.1).</summary>
  private void _FindRefinements() {
    var cu = this._cu;
    ref var info = ref cu.Info;
    if (info.Prediction != H266Prediction.Both || cu.IsCombined || info.Weight != 0 || cu.Width < 8 || cu.Height < 8 || cu.Width * cu.Height < 128
        || this._slice.Weights.IsWeighted(0, info.Reference[0]) || this._slice.Weights.IsWeighted(1, info.Reference[1]))
      return;

    var first = this._references[0][info.Reference[0]];
    var second = this._references[1][info.Reference[1]];
    var poc = this._picture.Poc;
    if (poc - first.Poc != second.Poc - poc || first.IsLongTerm || second.IsLongTerm || first.IsScaled || second.IsScaled)
      return;

    cu.HasOpticalFlow = this._header.HasBdof && !cu.IsSymmetric;
    cu.HasRefinedVectors = this._header.HasDmvr && cu.IsMerged && !cu.HasMergeDifference;
    if (cu.HasOpticalFlow || cu.HasRefinedVectors)
      (cu.PartsX, cu.PartsY) = (Math.Max(1, cu.Width >> 4), Math.Max(1, cu.Height >> 4));
  }

  // ---- What later pictures see (clause 8.5.2.15) ----

  private void _KeepMotion() {
    var cu = this._cu;
    for (var y = (cu.Y + 7) & ~7; y < cu.Y + cu.Height; y += 8)
    for (var x = (cu.X + 7) & ~7; x < cu.X + cu.Width; x += 8)
      this._KeepMotion(x, y, this._MotionAt(x, y));
  }

  private void _KeepMotion(int x, int y, in H266Motion motion) {
    ref var stored = ref this._picture.Motion[(y >> 3) * this._picture.MotionStride + (x >> 3)];
    stored = new() { Prediction = motion.Prediction };
    if ((motion.Prediction & H266Prediction.First) != 0) {
      var reference = this._references[0][motion.Reference[0]];
      stored.Vector[0] = motion.Vector[0].Compressed();
      stored.FirstPoc = reference.Poc;
      stored.IsFirstLongTerm = reference.IsLongTerm;
    }

    if ((motion.Prediction & H266Prediction.Second) == 0)
      return;

    var other = this._references[1][motion.Reference[1]];
    stored.Vector[1] = motion.Vector[1].Compressed();
    stored.SecondPoc = other.Poc;
    stored.IsSecondLongTerm = other.IsLongTerm;
  }
}
