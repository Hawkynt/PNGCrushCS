using System;
using System.IO;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>One coding unit as its syntax describes it, before and while it is reconstructed.</summary>
internal sealed class Rv60CodingUnit {

  internal int X;
  internal int Y;
  internal int PartitionPosition;
  internal int BlockPosition;
  internal Rv60CodingUnitType Type;
  internal Rv60PartitionType Partition;
  internal readonly Rv60IntraSignal[] IntraSignal = new Rv60IntraSignal[4];
  internal readonly int[] IntraParameter = new int[4];

  /// <summary>Per prediction unit: the coded vector differences, or for a skip unit the candidate in <c>[0].Reference</c>.</summary>
  internal readonly Rv60Motion[] Motion = new Rv60Motion[4];

  internal readonly Rv60IntraEdges Edges = new();

  internal void Place(Rv60Picture picture, int x, int y) {
    this.X = x;
    this.Y = y;
    this.PartitionPosition = (x >> 3) + (y >> 3) * picture.PartitionStride;
    this.BlockPosition = (x >> 2) + (y >> 2) * picture.BlockStride;
  }
}

/// <summary>
/// The state of one RealVideo 6 picture while it is reconstructed: the planes, the per-block side
/// information neighbours are predicted from, and the deblocking strengths.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/rv60dec.c</c> (Copyright 2007 Mike Melanson and Konstantin
/// Shishkov, 2023 Peter Ross; LGPL-2.1-or-later). Parsing lives in <see cref="Rv60SliceDecoder"/>; this
/// class holds everything both directions share, so the encoder reconstructs its references with the
/// same code the decoder does.
/// </remarks>
internal sealed class Rv60Picture {

  internal const int TRANSFORM_NONE = 0;
  internal const int TRANSFORM_16X16 = 1;
  internal const int TRANSFORM_8X8 = 2;
  internal const int TRANSFORM_4X4 = 3;

  private readonly Rv60Frame? _previous;
  private readonly Rv60Frame? _next;

  private readonly Rv60CodingUnitType[] _unitType;
  private readonly Rv60PartitionType[] _partition;
  private readonly byte[] _intraMode;
  private readonly Rv60Motion[] _motion;
  private readonly byte[] _topStrength;
  private readonly byte[] _leftStrength;
  private readonly int _deblockStride;

  private readonly byte[] _average = new byte[64 * 64 + 32 * 32 * 2];

  /// <summary>Whether each 64x64 unit's split decisions, in traversal order, split.</summary>
  internal readonly bool[] Splits = new bool[1 + 4 + 16 + 64];
  internal int SplitPosition;

  /// <summary>Which 8x8 areas of the current 64x64 unit carry coded coefficients.</summary>
  internal readonly bool[] CodedBlocks = new bool[64];

  internal Rv60Picture(Rv60FrameHeader header, Rv60Frame target, Rv60Frame? previous, Rv60Frame? next) {
    this.Header = header;
    this.Target = target;
    this._previous = previous;
    this._next = next;
    this.AlignedWidth = target.AlignedWidth;
    this.AlignedHeight = target.AlignedHeight;
    this.UnitsAcross = (header.Width + 63) >> 6;
    this.UnitsDown = (header.Height + 63) >> 6;
    this.PartitionStride = this.UnitsAcross << 3;
    this.BlockStride = this.UnitsAcross << 4;

    this._unitType = new Rv60CodingUnitType[this.PartitionStride * (this.UnitsDown << 3)];
    this._partition = new Rv60PartitionType[this._unitType.Length];
    this._intraMode = new byte[this.BlockStride * (this.UnitsDown << 4)];
    this._motion = new Rv60Motion[this._intraMode.Length];

    this._deblockStride = this.AlignedWidth >> 2;
    var strengths = header.Deblock ? this._deblockStride * (this.AlignedHeight >> 2) : 0;
    this._topStrength = new byte[strengths];
    this._leftStrength = new byte[strengths];
  }

  internal Rv60FrameHeader Header { get; }

  internal Rv60Frame Target { get; }

  internal int AlignedWidth { get; }

  internal int AlignedHeight { get; }

  internal int UnitsAcross { get; }

  internal int UnitsDown { get; }

  internal int PartitionStride { get; }

  internal int BlockStride { get; }

  internal Rv60Motion MotionAt(int blockPosition) => this._motion[blockPosition];

  internal int IntraModeAt(int blockPosition) => this._intraMode[blockPosition];

  // ------------------------------------------------------------------------------------------
  // Neighbour availability
  // ------------------------------------------------------------------------------------------

  internal bool HasTopBlock(int x, int y, int dx, int dy, int size) => y + dy != 0 && x + dx + size <= this.AlignedWidth;

  internal bool HasLeftBlock(int x, int y, int dx, int dy, int size) => x + dx != 0 && y + dy + size <= this.AlignedHeight;

  private bool _HasTopRightBlock(int x, int y, int dx, int dy, int size) {
    if (!this.HasTopBlock(x, y, dx, dy, size * 2))
      return false;

    var log = Rv60IntraPrediction.Log2(size);
    var column = ((x + dx) & 63) >> log;
    var row = ((y + dy) & 63) >> log;
    return (Rv60Tables.AvailabilityMask[column] & row) == 0;
  }

  private bool _HasLeftDownBlock(int x, int y, int dx, int dy, int size) {
    if (!this.HasLeftBlock(x, y, dx, dy, size * 2))
      return false;

    var log = Rv60IntraPrediction.Log2(size);
    var column = (~(x + dx) & 63) >> log;
    var row = (~(y + dy) & 63) >> log;
    return (Rv60Tables.AvailabilityMask[column] & row) != 0;
  }

  // ------------------------------------------------------------------------------------------
  // Intra
  // ------------------------------------------------------------------------------------------

  /// <summary>Gathers the samples bordering a block (FFmpeg's <c>populate_ipred</c>).</summary>
  internal void PopulateEdges(Rv60CodingUnit unit, int planeIndex, int xOffset, int yOffset, int size) {
    var isLuma = planeIndex == 0;
    var plane = this.Target.Plane(planeIndex);
    var stride = this.Target.Stride(planeIndex);
    var source = isLuma
      ? (unit.Y + yOffset) * stride + unit.X + xOffset
      : (unit.Y >> 1) * stride + (unit.X >> 1);

    var edges = unit.Edges;
    edges.Reset();

    if (unit.Y + yOffset > 0) {
      edges.HasTop = true;
      plane.AsSpan(source - stride, size).CopyTo(edges.Top.AsSpan(1));

      if (isLuma ? this._HasTopRightBlock(unit.X, unit.Y, xOffset, yOffset, size) : this._HasTopRightBlock(unit.X, unit.Y, 0, 0, size << 1)) {
        edges.HasTopRight = true;
        plane.AsSpan(source - stride + size, size).CopyTo(edges.Top.AsSpan(size + 1));
      } else
        edges.Top.AsSpan(size + 1, size).Fill(edges.Top[size]);

      if (unit.X + xOffset > 0)
        edges.Top[0] = plane[source - stride - 1];
    }

    if (unit.X + xOffset > 0) {
      edges.HasLeft = true;
      for (var y = 0; y < size; ++y)
        edges.Left[y + 1] = plane[source + y * stride - 1];

      if (isLuma ? this._HasLeftDownBlock(unit.X, unit.Y, xOffset, yOffset, size) : this._HasLeftDownBlock(unit.X, unit.Y, 0, 0, size << 1)) {
        edges.HasLeftDown = true;
        for (var y = size; y < size * 2; ++y)
          edges.Left[y + 1] = plane[source + y * stride - 1];
      } else
        edges.Left.AsSpan(size + 1, size).Fill(edges.Left[size]);

      if (unit.Y + yOffset > 0)
        edges.Left[0] = plane[source - stride - 1];
    }
  }

  /// <summary>
  /// The three most probable modes of an intra block: those of the blocks above, left and above-left
  /// where they are intra, padded from a fixed list (FFmpeg's <c>reconstruct_intra</c> candidate list).
  /// </summary>
  internal int CandidateModes(Rv60CodingUnit unit, int size, int sub, Span<int> list) {
    var count = 0;

    void Add(Span<int> into, ref int filled, int mode) {
      if (filled == 3)
        return;

      for (var i = 0; i < filled; ++i)
        if (into[i] == mode)
          return;

      into[filled++] = mode;
    }

    if (this.HasTopBlock(unit.X, unit.Y, (sub & 1) * 4, 0, size)
        && this._unitType[unit.PartitionPosition - this.PartitionStride] == Rv60CodingUnitType.Intra)
      Add(list, ref count, this._intraMode[unit.BlockPosition - this.BlockStride + (sub & 1)]);

    var blockPosition = unit.BlockPosition + (sub >> 1) * this.BlockStride + (sub & 1);

    if (this.HasLeftBlock(unit.X, unit.Y, 0, (sub & 2) * 2, size)
        && this._unitType[unit.PartitionPosition - 1] == Rv60CodingUnitType.Intra)
      Add(list, ref count, this._intraMode[blockPosition - 1 - (sub & 1)]);

    var cornerX = (sub & 2) == 0 ? unit.X + (sub & 1) * 4 : unit.X;
    var cornerY = unit.Y + (sub & 2) * 4;
    if (cornerX > 0 && cornerY > 0) {
      var partition = sub switch {
        0 => unit.PartitionPosition - this.PartitionStride - 1,
        1 => unit.PartitionPosition - this.PartitionStride,
        _ => unit.PartitionPosition - 1,
      };

      if (this._unitType[partition] == Rv60CodingUnitType.Intra)
        Add(list, ref count, sub != 3
          ? this._intraMode[blockPosition - this.BlockStride - 1]
          : this._intraMode[blockPosition - this.BlockStride - 2]);
    }

    foreach (var mode in Rv60Tables.CandidateIntraAngles)
      Add(list, ref count, mode);

    return count;
  }

  private int _ReconstructIntraMode(Rv60CodingUnit unit, int size, int sub) {
    if (unit.IntraSignal[0] == Rv60IntraSignal.Dc64)
      return 1;

    if (unit.IntraSignal[0] == Rv60IntraSignal.Plane64)
      return 0;

    Span<int> list = stackalloc int[3];
    this.CandidateModes(unit, size, sub, list);

    if (unit.IntraSignal[sub] == Rv60IntraSignal.Index)
      return list[unit.IntraParameter[sub]];

    list.Sort();
    var mode = unit.IntraParameter[sub];
    for (var i = 0; i < 3; ++i)
      if (mode >= list[i])
        ++mode;

    return mode;
  }

  // ------------------------------------------------------------------------------------------
  // Motion
  // ------------------------------------------------------------------------------------------

  /// <summary>The four merge candidates of a skip or merge unit (FFmpeg's <c>fill_mv_skip_cand</c>).</summary>
  internal void SkipCandidates(Rv60CodingUnit unit, int size, Span<Rv60Motion> list) {
    var count = 0;
    var vectorSize = size >> 2;

    void Add(Span<Rv60Motion> into, ref int filled, Rv60Motion motion) {
      if (motion.Reference == Rv60Reference.None || filled == 4)
        return;

      for (var i = 0; i < filled; ++i)
        if (into[i] == motion)
          return;

      into[filled++] = motion;
    }

    var at = unit.BlockPosition;
    var stride = this.BlockStride;
    if (unit.X != 0)
      Add(list, ref count, this._motion[at - 1]);
    if (unit.Y != 0)
      Add(list, ref count, this._motion[at - stride]);
    if (unit.Y != 0 && unit.X + size < this.AlignedWidth)
      Add(list, ref count, this._motion[at - stride + vectorSize]);
    if (unit.X != 0 && unit.Y + size < this.AlignedHeight)
      Add(list, ref count, this._motion[at + stride * vectorSize - 1]);
    if (unit.X != 0)
      Add(list, ref count, this._motion[at + stride * (vectorSize - 1) - 1]);
    if (unit.Y != 0)
      Add(list, ref count, this._motion[at - stride + vectorSize - 1]);
    if (unit.X != 0 && unit.Y != 0)
      Add(list, ref count, this._motion[at - stride - 1]);

    for (var i = count; i < 4; ++i)
      list[i] = Rv60Motion.ZeroPrevious;
  }

  internal static (int Width, int Height) PartDimensions(Rv60PartitionType partition, int part, int size) {
    var vectorSize = size >> 2;
    return partition switch {
      Rv60PartitionType.Full => (vectorSize, vectorSize),
      Rv60PartitionType.HalvesHorizontal => (vectorSize, vectorSize >> 1),
      Rv60PartitionType.HalvesVertical => (vectorSize >> 1, vectorSize),
      Rv60PartitionType.Quarters => (vectorSize >> 1, vectorSize >> 1),
      Rv60PartitionType.QuarterAboveRest => (vectorSize, part == 0 ? vectorSize >> 2 : (3 * vectorSize) >> 2),
      Rv60PartitionType.RestAboveQuarter => (vectorSize, part == 0 ? (3 * vectorSize) >> 2 : vectorSize >> 2),
      Rv60PartitionType.QuarterLeftOfRest => (part == 0 ? vectorSize >> 2 : (3 * vectorSize) >> 2, vectorSize),
      _ => (part == 0 ? (3 * vectorSize) >> 2 : vectorSize >> 2, vectorSize),
    };
  }

  internal static int PartCount(Rv60PartitionType partition) => partition switch {
    Rv60PartitionType.Full => 1,
    Rv60PartitionType.Quarters => 4,
    _ => 2,
  };

  private static bool _HasHorizontalSplit(Rv60PartitionType partition)
    => partition is Rv60PartitionType.HalvesHorizontal or Rv60PartitionType.QuarterAboveRest
      or Rv60PartitionType.RestAboveQuarter or Rv60PartitionType.Quarters;

  private static bool _HasVerticalSplit(Rv60PartitionType partition)
    => partition is Rv60PartitionType.HalvesVertical or Rv60PartitionType.QuarterLeftOfRest
      or Rv60PartitionType.RestLeftOfQuarter or Rv60PartitionType.Quarters;

  internal void NextPart(int width, int height, Rv60PartitionType partition, int part, ref int position, ref int x, ref int y) {
    if (partition == Rv60PartitionType.Quarters) {
      if (part != 1) {
        position += width;
        x += width;
      } else {
        position += height * this.BlockStride - width;
        x -= width;
        y += height;
      }
    } else if (_HasHorizontalSplit(partition)) {
      position += height * this.BlockStride;
      y += height;
    } else if (_HasVerticalSplit(partition)) {
      position += width;
      x += width;
    }
  }

  private static bool _MatchesForward(Rv60Motion a, Rv60Motion b) => a.Reference == b.Reference || (a.IsPrevious && b.IsPrevious);

  private static bool _MatchesBackward(Rv60Motion a, Rv60Motion b) => a.IsBackward && b.IsBackward;

  private static int _Median(int a, int b, int c) {
    if (a < b)
      return b < c ? b : a < c ? c : a;

    return b < c ? (a < c ? a : c) : b;
  }

  /// <summary>
  /// The vector predictor of a prediction unit: the left, above and above-right neighbours with the
  /// same kind of reference, as one, the mean of two, or the median of three (FFmpeg's
  /// <c>predict_mv</c>, which adds it to the coded difference).
  /// </summary>
  internal (int ForwardX, int ForwardY, int BackwardX, int BackwardY) PredictVector(int vectorX, int vectorY, int vectorWidth, Rv60Motion coded) {
    var position = vectorY * this.BlockStride + vectorX;
    int fx = 0, fy = 0, bx = 0, by = 0;

    if (coded.IsForward)
      (fx, fy) = this._Predict(position, vectorX, vectorY, vectorWidth, coded, forward: true);

    if (coded.IsBackward)
      (bx, by) = this._Predict(position, vectorX, vectorY, vectorWidth, coded, forward: false);

    return (fx, fy, bx, by);
  }

  private (int X, int Y) _Predict(int position, int vectorX, int vectorY, int vectorWidth, Rv60Motion coded, bool forward) {
    Span<int> xs = stackalloc int[3];
    Span<int> ys = stackalloc int[3];
    var count = 0;

    void Consider(Rv60Motion neighbour, Span<int> cx, Span<int> cy, ref int n) {
      if (forward ? _MatchesForward(neighbour, coded) : _MatchesBackward(neighbour, coded)) {
        cx[n] = forward ? neighbour.ForwardX : neighbour.BackwardX;
        cy[n] = forward ? neighbour.ForwardY : neighbour.BackwardY;
        ++n;
      }
    }

    if (vectorX > 0)
      Consider(this._motion[position - 1], xs, ys, ref count);
    if (vectorY > 0)
      Consider(this._motion[position - this.BlockStride], xs, ys, ref count);
    if (this.HasTopBlock(vectorX << 2, vectorY << 2, vectorWidth << 2, 0, 4))
      Consider(this._motion[position - this.BlockStride + vectorWidth], xs, ys, ref count);

    return count switch {
      1 => (xs[0], ys[0]),
      2 => ((xs[0] + xs[1]) >> 1, (ys[0] + ys[1]) >> 1),
      3 => (_Median(xs[0], xs[1], xs[2]), _Median(ys[0], ys[1], ys[2])),
      _ => (0, 0),
    };
  }

  /// <summary>
  /// Returns a unit's area to the state a fresh picture has, so an encoder that tried one coding of
  /// it leaves nothing behind when it settles on another.
  /// </summary>
  internal void ClearUnit(Rv60CodingUnit unit, int size) {
    for (var y = 0; y < size >> 2; ++y) {
      this._motion.AsSpan(unit.BlockPosition + y * this.BlockStride, size >> 2).Clear();
      this._intraMode.AsSpan(unit.BlockPosition + y * this.BlockStride, size >> 2).Clear();
    }
  }

  /// <summary>Records a coding unit's modes and motion for its neighbours (FFmpeg's <c>reconstruct</c>).</summary>
  internal void Reconstruct(Rv60CodingUnit unit, int size) {
    var partitionSize = size >> 3;

    if (unit.Type == Rv60CodingUnitType.Intra && unit.Partition == Rv60PartitionType.Quarters) {
      this._unitType[unit.PartitionPosition] = unit.Type;
      this._partition[unit.PartitionPosition] = unit.Partition;
      for (var y = 0; y < 2; ++y)
        for (var x = 0; x < 2; ++x)
          this._intraMode[unit.BlockPosition + y * this.BlockStride + x] = (byte)this._ReconstructIntraMode(unit, 4, y * 2 + x);

      return;
    }

    switch (unit.Type) {
      case Rv60CodingUnitType.Intra: {
        var mode = (byte)this._ReconstructIntraMode(unit, size, 0);
        for (var y = 0; y < size >> 2; ++y)
          this._intraMode.AsSpan(unit.BlockPosition + y * this.BlockStride, size >> 2).Fill(mode);

        break;
      }

      case Rv60CodingUnitType.InterWithVector: {
        var vectorX = unit.X >> 2;
        var vectorY = unit.Y >> 2;
        var position = unit.BlockPosition;
        var parts = PartCount(unit.Partition);
        for (var part = 0; part < parts; ++part) {
          var (width, height) = PartDimensions(unit.Partition, part, size);
          var coded = unit.Motion[part];
          var (fx, fy, bx, by) = this.PredictVector(vectorX, vectorY, width, coded);
          var motion = new Rv60Motion(
            coded.Reference,
            unchecked((short)(coded.ForwardX + fx)), unchecked((short)(coded.ForwardY + fy)),
            unchecked((short)(coded.BackwardX + bx)), unchecked((short)(coded.BackwardY + by)));
          for (var y = 0; y < height; ++y)
            this._motion.AsSpan(position + y * this.BlockStride, width).Fill(motion);

          this.NextPart(width, height, unit.Partition, part, ref position, ref vectorX, ref vectorY);
        }

        break;
      }

      default: {
        Span<Rv60Motion> candidates = stackalloc Rv60Motion[4];
        this.SkipCandidates(unit, size, candidates);
        var motion = candidates[unit.Motion[0].Reference switch {
          Rv60Reference.Skip1 => 1,
          Rv60Reference.Skip2 => 2,
          Rv60Reference.Skip3 => 3,
          _ => 0,
        }];
        var vectorSize = size >> 2;
        for (var y = 0; y < vectorSize; ++y)
          this._motion.AsSpan(unit.BlockPosition + y * this.BlockStride, vectorSize).Fill(motion);

        break;
      }
    }

    for (var y = 0; y < partitionSize; ++y) {
      this._unitType.AsSpan(unit.PartitionPosition + y * this.PartitionStride, partitionSize).Fill(unit.Type);
      this._partition.AsSpan(unit.PartitionPosition + y * this.PartitionStride, partitionSize).Fill(unit.Partition);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Prediction of a whole unit
  // ------------------------------------------------------------------------------------------

  /// <summary>Predicts an intra unit's luma (unless it is four 4x4 blocks, which predict one by one) and chroma.</summary>
  internal void PredictIntra(Rv60CodingUnit unit, int size) {
    var mode = this._intraMode[unit.BlockPosition];
    if (!(size == 8 && unit.Partition == Rv60PartitionType.Quarters)) {
      this.PopulateEdges(unit, 0, 0, 0, size);
      Rv60IntraPrediction.Predict(unit.Edges, this.Target.Luma, unit.Y * this.Target.LumaStride + unit.X,
        this.Target.LumaStride, size, mode, true);
    }

    for (var plane = 1; plane < 3; ++plane) {
      this.PopulateEdges(unit, plane, 0, 0, size >> 1);
      Rv60IntraPrediction.Predict(unit.Edges, this.Target.Plane(plane),
        (unit.Y >> 1) * this.Target.ChromaStride + (unit.X >> 1), this.Target.ChromaStride, size >> 1, mode, false);
    }
  }

  /// <summary>Predicts one 4x4 block of a split 8x8 intra unit.</summary>
  internal void PredictIntraQuarter(Rv60CodingUnit unit, int index) {
    var xOffset = (index & 1) << 2;
    var yOffset = (index & 2) << 1;
    var mode = this._intraMode[unit.BlockPosition + (index >> 1) * this.BlockStride + (index & 1)];
    this.PopulateEdges(unit, 0, xOffset, yOffset, 4);
    Rv60IntraPrediction.Predict(unit.Edges, this.Target.Luma,
      (unit.Y + yOffset) * this.Target.LumaStride + unit.X + xOffset, this.Target.LumaStride, 4, mode, true);
  }

  /// <summary>Motion-compensates every prediction unit of an inter or skip unit.</summary>
  internal void PredictInter(Rv60CodingUnit unit, int size) {
    var vectorX = unit.X >> 2;
    var vectorY = unit.Y >> 2;
    var position = vectorY * this.BlockStride + vectorX;
    var parts = PartCount(unit.Partition);
    for (var part = 0; part < parts; ++part) {
      var motion = this._motion[position];
      var (width, height) = PartDimensions(unit.Partition, part, size);
      var blockWidth = width << 2;
      var blockHeight = height << 2;
      var blockX = vectorX << 2;
      var blockY = vectorY << 2;

      if ((((int)motion.Reference) & 2) == 0 && this._previous == null)
        throw new InvalidDataException("A RealVideo 6 block refers to a previous picture this stream has not decoded.");
      if ((((int)motion.Reference) & 6) != 0 && this._next == null)
        throw new InvalidDataException("A RealVideo 6 block refers to a picture this stream has not decoded.");

      switch (motion.Reference) {
        case Rv60Reference.Previous:
          this._Compensate(this._previous!, blockX, blockY, blockWidth, blockHeight, motion.ForwardX, motion.ForwardY, false);
          break;
        case Rv60Reference.SecondPrevious:
          this._Compensate(this._next!, blockX, blockY, blockWidth, blockHeight, motion.ForwardX, motion.ForwardY, false);
          break;
        case Rv60Reference.Next:
          this._Compensate(this._next!, blockX, blockY, blockWidth, blockHeight, motion.BackwardX, motion.BackwardY, false);
          break;
        case Rv60Reference.PreviousAndNext:
          this._Compensate(this._previous!, blockX, blockY, blockWidth, blockHeight, motion.ForwardX, motion.ForwardY, false);
          this._Compensate(this._next!, blockX, blockY, blockWidth, blockHeight, motion.BackwardX, motion.BackwardY, true);
          this._Average(blockX, blockY, blockWidth, blockHeight);
          break;
        default:
          throw new InvalidDataException("A RealVideo 6 inter block carries no reference.");
      }

      this.NextPart(width, height, unit.Partition, part, ref position, ref vectorX, ref vectorY);
    }
  }

  private void _Compensate(Rv60Frame reference, int x, int y, int width, int height, int vectorX, int vectorY, bool intoAverage) {
    var target = this.Target;
    Rv60MotionCompensation.Luma(
      intoAverage ? this._average : target.Luma,
      intoAverage ? 0 : y * target.LumaStride + x,
      intoAverage ? 64 : target.LumaStride,
      reference.Luma, reference.LumaStride, target.AlignedWidth, target.AlignedHeight,
      x, y, width, height, vectorX, vectorY);

    for (var plane = 1; plane < 3; ++plane)
      Rv60MotionCompensation.Chroma(
        intoAverage ? this._average : target.Plane(plane),
        intoAverage ? 64 * 64 + (plane - 1) * 32 * 32 : (y >> 1) * target.ChromaStride + (x >> 1),
        intoAverage ? 32 : target.ChromaStride,
        reference.Plane(plane), reference.ChromaStride, target.AlignedWidth >> 1, target.AlignedHeight >> 1,
        x >> 1, y >> 1, width >> 1, height >> 1, vectorX, vectorY);
  }

  private void _Average(int x, int y, int width, int height) {
    for (var plane = 0; plane < 3; ++plane) {
      var shift = plane == 0 ? 0 : 1;
      var destination = this.Target.Plane(plane);
      var stride = this.Target.Stride(plane);
      var at = (y >> shift) * stride + (x >> shift);
      var source = plane == 0 ? 0 : 64 * 64 + (plane - 1) * 32 * 32;
      var sourceStride = plane == 0 ? 64 : 32;
      for (var j = 0; j < height >> shift; ++j)
        for (var i = 0; i < width >> shift; ++i)
          destination[at + j * stride + i] = (byte)((destination[at + j * stride + i] + this._average[source + j * sourceStride + i]) >> 1);
    }
  }

  /// <summary>Which transform a unit's residual uses.</summary>
  internal static int TransformOf(Rv60CodingUnit unit, int size) {
    if (unit.Type == Rv60CodingUnitType.Skip)
      return TRANSFORM_NONE;
    if (size >= 32)
      return TRANSFORM_16X16;
    if (size == 16)
      return unit.Type == Rv60CodingUnitType.Intra || unit.Partition == Rv60PartitionType.Full ? TRANSFORM_16X16 : TRANSFORM_4X4;

    return unit.Partition == Rv60PartitionType.Full ? TRANSFORM_8X8 : TRANSFORM_4X4;
  }

  /// <summary>Adds one 16x16 cluster's residual: a 16x16 luma transform and an 8x8 per chroma plane.</summary>
  internal void AddCluster16(int x, int y, int pattern, short[] luma, short[] cb, short[] cr) {
    var target = this.Target;
    if ((pattern & 0xFFFF) != 0)
      Rv60Transform.Add16x16(luma, target.Luma, y * target.LumaStride + x, target.LumaStride);
    if (((pattern >> 16) & 0xF) != 0)
      Rv60Transform.Add8x8(cb, target.Cb, (y >> 1) * target.ChromaStride + (x >> 1), target.ChromaStride);
    if (((pattern >> 20) & 0xF) != 0)
      Rv60Transform.Add8x8(cr, target.Cr, (y >> 1) * target.ChromaStride + (x >> 1), target.ChromaStride);
  }

  /// <summary>Marks the four 8x8 areas of a 16x16 cluster as coded, for deblocking.</summary>
  internal void MarkCluster(int unitPosition, int clusterX, int clusterY) {
    var at = unitPosition + clusterY * 2 * 8 + clusterX * 2;
    this.CodedBlocks[at] = this.CodedBlocks[at + 1] = this.CodedBlocks[at + 8] = this.CodedBlocks[at + 9] = true;
  }

  // ------------------------------------------------------------------------------------------
  // Deblocking
  // ------------------------------------------------------------------------------------------

  private int _DeblockPosition(int x, int y) => (y >> 2) * this._deblockStride + (x >> 2);

  private void _SetStrength(int x, int y, int size, int quantiser, int strength) {
    var position = this._DeblockPosition(x, y);
    var count = size >> 2;
    var value = (byte)((quantiser << 2) + strength);

    for (var i = 0; i < count; ++i) {
      this._topStrength[position + i] = value;
      this._topStrength[position + (count - 1) * this._deblockStride + i] = value;
    }

    for (var i = 0; i < count; ++i) {
      this._leftStrength[position + i * this._deblockStride] = value;
      this._leftStrength[position + i * this._deblockStride + count - 1] = value;
    }
  }

  private static bool _IsDeblockCandidate(Rv60Motion a, Rv60Motion b) {
    if (a.Reference != b.Reference)
      return true;

    var difference = 0;
    if (a.IsForward)
      difference += Math.Abs(a.ForwardX - b.ForwardX) + Math.Abs(a.ForwardY - b.ForwardY);
    if (a.IsBackward)
      difference += Math.Abs(a.BackwardX - b.BackwardX) + Math.Abs(a.BackwardY - b.BackwardY);

    return difference > 4;
  }

  private void _DeriveStrength(int x, int y, int size) {
    var block = (y >> 2) * this.BlockStride + (x >> 2);
    var position = this._DeblockPosition(x, y);
    if (y > 0)
      for (var i = 0; i < size; ++i)
        if ((this._topStrength[position - this._deblockStride + i] & 3) == 0
            && _IsDeblockCandidate(this._motion[block + i], this._motion[block - this.BlockStride + i]))
          this._topStrength[position + i] |= 1;

    if (x > 0)
      for (var i = 0; i < size; ++i)
        if ((this._leftStrength[position + i * this._deblockStride - 1] & 3) == 0
            && _IsDeblockCandidate(this._motion[block + i * this.BlockStride], this._motion[block + i * this.BlockStride - 1]))
          this._leftStrength[position + i * this._deblockStride] |= 1;
  }

  private void _EdgeVertical(int x, int y, int left, int right) {
    var (modeA, modeB, limit1, limit2) = _Limits(left, right);
    var target = this.Target;
    Rv60Deblocking.FilterLuma(target.Luma, y * target.LumaStride + x, 1, target.LumaStride, modeA, modeB, limit1, limit2);
    if (((left | right) & 3) >= 2 && this.Header.DeblockChroma)
      for (var plane = 1; plane < 3; ++plane)
        Rv60Deblocking.FilterChroma(target.Plane(plane), (y >> 1) * target.ChromaStride + (x >> 1), 1, target.ChromaStride, modeA, modeB, limit1, limit2);
  }

  private void _EdgeHorizontal(int x, int y, int top, int down) {
    var (modeA, modeB, limit1, limit2) = _Limits(top, down);
    var target = this.Target;
    Rv60Deblocking.FilterLuma(target.Luma, y * target.LumaStride + x, target.LumaStride, 1, modeA, modeB, limit1, limit2);
    if (((top | down) & 3) >= 2 && this.Header.DeblockChroma)
      for (var plane = 1; plane < 3; ++plane)
        Rv60Deblocking.FilterChroma(target.Plane(plane), (y >> 1) * target.ChromaStride + (x >> 1), target.ChromaStride, 1, modeA, modeB, limit1, limit2);
  }

  private static (int ModeA, int ModeB, int Limit1, int Limit2) _Limits(int first, int second) {
    var limits = Rv60Tables.DeblockLimits;
    var quantiserA = first >> 2;
    var strengthA = first & 3;
    var quantiserB = second >> 2;
    var strengthB = second & 3;
    var modeA = strengthA != 0 ? limits[quantiserA * 4 + strengthA - 1] : 0;
    var modeB = strengthB != 0 ? limits[quantiserB * 4 + strengthB - 1] : 0;
    return (modeA, modeB, limits[quantiserB * 4 + 2], limits[quantiserB * 4 + 3] * 4);
  }

  private void _Deblock8x8(int x, int y, int position) {
    var stride = this._deblockStride;
    if (x > 0) {
      if (y > 0) {
        int left = this._leftStrength[position - stride - 1], right = this._leftStrength[position - stride];
        if (((left | right) & 3) != 0)
          this._EdgeVertical(x, y - 4, left, right);
      }

      {
        int left = this._leftStrength[position - 1], right = this._leftStrength[position];
        if (((left | right) & 3) != 0)
          this._EdgeVertical(x, y, left, right);
      }

      if (y + 8 >= this.AlignedHeight) {
        int left = this._leftStrength[position + stride - 1], right = this._leftStrength[position + stride];
        if (((left | right) & 3) != 0)
          this._EdgeVertical(x, y + 4, left, right);
      }
    }

    if (y > 0) {
      if (x > 0) {
        int top = this._topStrength[position - stride - 1], down = this._topStrength[position - 1];
        if (((top | down) & 3) != 0)
          this._EdgeHorizontal(x - 4, y, top, down);
      }

      {
        int top = this._topStrength[position - stride], down = this._topStrength[position];
        if (((top | down) & 3) != 0)
          this._EdgeHorizontal(x, y, top, down);
      }

      if (x + 8 >= this.AlignedWidth) {
        int top = this._topStrength[position - stride + 1], down = this._topStrength[position + 1];
        if (((top | down) & 3) != 0)
          this._EdgeHorizontal(x + 4, y, top, down);
      }
    }
  }

  private void _DeblockArea(int x, int y, int size, int position) {
    for (var i = 0; i < size >> 3; ++i)
      this._Deblock8x8(x + i * 8, y, position + i * 2);

    for (var j = 1; j < size >> 3; ++j)
      this._Deblock8x8(x, y + j * 8, position + j * 2 * this._deblockStride);
  }

  /// <summary>Deblocks one coding-unit tree, replaying the split decisions its decode recorded.</summary>
  internal void DeblockUnit(int x, int y, int logSize, int quantiser) {
    if (x >= this.AlignedWidth || y >= this.AlignedHeight)
      return;

    if (this.Splits[this.SplitPosition++]) {
      var half = 1 << (logSize - 1);
      --logSize;
      this.DeblockUnit(x, y, logSize, quantiser);
      this.DeblockUnit(x + half, y, logSize, quantiser);
      this.DeblockUnit(x, y + half, logSize, quantiser);
      this.DeblockUnit(x + half, y + half, logSize, quantiser);
      return;
    }

    var partition = (y >> 3) * this.PartitionStride + (x >> 3);
    var type = this._unitType[partition];
    var tileLog = logSize switch {
      3 => 3,
      4 => type != Rv60CodingUnitType.Intra && this._partition[partition] != Rv60PartitionType.Full ? 3 : 4,
      _ => 4,
    };

    var tiles = 1 << (logSize - tileLog);
    for (var ty = 0; ty < tiles; ++ty)
      for (var tx = 0; tx < tiles; ++tx) {
        var tileX = x + (tx << tileLog);
        var tileY = y + (ty << tileLog);
        var unitPosition = ((tileY & 63) >> 3) * 8 + ((tileX & 63) >> 3);

        if (type == Rv60CodingUnitType.Intra)
          this._SetStrength(tileX, tileY, 1 << tileLog, quantiser, 2);
        else if (type != Rv60CodingUnitType.Skip && this.CodedBlocks[unitPosition])
          this._SetStrength(tileX, tileY, 1 << tileLog, quantiser, 1);
        else {
          this._SetStrength(tileX, tileY, 1 << tileLog, quantiser, 0);
          this._DeriveStrength(tileX, tileY, 1 << (tileLog - 2));
        }

        this._DeblockArea(tileX, tileY, 1 << tileLog, this._DeblockPosition(tileX, tileY));
      }
  }
}
