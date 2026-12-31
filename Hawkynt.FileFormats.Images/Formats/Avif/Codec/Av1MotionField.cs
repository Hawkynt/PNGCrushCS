using System;
using System.Collections.Generic;

namespace FileFormat.Avif.Codec;

/// <summary>
/// The motion field estimation of AV1 7.9: motion vectors saved with the reference frames, moved to
/// where their blocks are in the current frame.
/// </summary>
/// <remarks>
/// The specification projects each vector onto all seven references at once. Here a position keeps the
/// saved vector with the distance it covers, and <see cref="Project"/> scales it for the reference a
/// block asks about.
/// </remarks>
internal sealed class Av1MotionField {

  private const int _MAX_FRAME_DISTANCE = 31;
  private const int _MFMV_STACK_SIZE = 3;
  private const int _MAX_OFFSET_WIDTH = 8;
  private const int _MAX_OFFSET_HEIGHT = 0;
  private const int _REFMVS_LIMIT = (1 << 12) - 1;

  private readonly int _columns;
  private readonly int _rows;
  private readonly Av1MotionVector[] _vectors;
  private readonly byte[] _distances;

  /// <summary>Distance from the current frame to each reference frame, by ref_frame.</summary>
  private readonly int[] _toReference = new int[Av1Constants.NumRefFrames];

  private Av1MotionField(int columns, int rows) {
    this._columns = columns;
    this._rows = rows;
    this._vectors = new Av1MotionVector[columns * rows];
    this._distances = new byte[columns * rows];
  }

  /// <summary>AV1 7.9.1 for a frame with use_ref_frame_mvs.</summary>
  public static Av1MotionField Estimate(
    Av1SequenceHeader seq, Av1FrameHeader fh, IReadOnlyList<Av1ReferenceFrame?> slots
  ) {
    var field = new Av1MotionField(fh.MiCols >> 1, fh.MiRows >> 1);
    for (var i = Av1Constants.LastFrame; i <= Av1Constants.AltRefFrame; ++i)
      field._toReference[i] = seq.RelativeDistance(fh.OrderHint, fh.OrderHints[i]);

    var last = slots[fh.RefFrameIndices[0]];
    if (last is not null && last.Header.OrderHints[Av1Constants.AltRefFrame] != fh.OrderHints[Av1Constants.GoldenFrame])
      field._Add(seq, fh, slots, Av1Constants.LastFrame, -1);

    var remaining = _MFMV_STACK_SIZE - 2;
    foreach (var source in (ReadOnlySpan<int>)[Av1Constants.BwdRefFrame, Av1Constants.AltRef2Frame, Av1Constants.AltRefFrame])
      if (seq.RelativeDistance(fh.OrderHints[source], fh.OrderHint) > 0
          && (source != Av1Constants.AltRefFrame || remaining >= 0)
          && field._Add(seq, fh, slots, source, 1))
        --remaining;

    if (remaining >= 0)
      field._Add(seq, fh, slots, Av1Constants.Last2Frame, -1);
    return field;
  }

  /// <summary>AV1 7.19: what a decoded frame keeps for the frames that will refer to it, one entry per
  /// 8x8 luma block.</summary>
  public static Av1SavedMotion[]? Save(Av1FrameState state) {
    var fh = state.Header;
    if (fh.IsIntraFrame)
      return null;

    var columns = state.MiCols >> 1;
    var rows = state.MiRows >> 1;
    var result = new Av1SavedMotion[columns * rows];
    Span<bool> isPast = stackalloc bool[Av1Constants.NumRefFrames];
    for (var i = Av1Constants.LastFrame; i <= Av1Constants.AltRefFrame; ++i)
      isPast[i] = state.Sequence.RelativeDistance(fh.OrderHints[i], fh.OrderHint) < 0;

    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < columns; ++x) {
        ref readonly var block = ref state.BlockAt(2 * y + 1, 2 * x + 1);
        for (var list = 0; list < 2; ++list) {
          var reference = block.RefFrame(list);
          if (reference <= Av1Constants.IntraFrame || !isPast[reference])
            continue;

          var mv = block.Mv(list);
          if (Math.Abs((int)mv.Row) <= _REFMVS_LIMIT && Math.Abs((int)mv.Col) <= _REFMVS_LIMIT)
            result[y * columns + x] = new(mv, (sbyte)reference);
        }
      }

    return result;
  }

  /// <summary>MotionFieldMvs[ ref ][ y8 ][ x8 ], or <see cref="Av1MotionVector.Invalid"/> for a hole.</summary>
  public Av1MotionVector Project(int y8, int x8, int reference) {
    var index = y8 * this._columns + x8;
    var distance = this._distances[index];
    return distance == 0 ? Av1MotionVector.Invalid : _Project(this._vectors[index], this._toReference[reference], distance);
  }

  /// <summary>AV1 7.9.2: projects the vectors of one reference frame.</summary>
  private bool _Add(
    Av1SequenceHeader seq, Av1FrameHeader fh, IReadOnlyList<Av1ReferenceFrame?> slots, int source, int sign
  ) {
    var frame = slots[fh.RefFrameIndices[source - Av1Constants.LastFrame]];
    if (frame?.MotionField is not { } saved
        || frame.Header.IsIntraFrame
        || frame.Header.MiRows != fh.MiRows || frame.Header.MiCols != fh.MiCols)
      return false;

    // Not the negated distance the other way round: half the range of the order hints is negative both ways.
    var toCurrent = seq.RelativeDistance(fh.OrderHints[source], fh.OrderHint);
    if (Math.Abs(toCurrent) > _MAX_FRAME_DISTANCE)
      return true;

    Span<int> offsets = stackalloc int[Av1Constants.NumRefFrames];
    for (var i = Av1Constants.LastFrame; i <= Av1Constants.AltRefFrame; ++i)
      offsets[i] = seq.RelativeDistance(fh.OrderHints[source], frame.Header.OrderHints[i]);

    for (var y = 0; y < this._rows; ++y)
      for (var x = 0; x < this._columns; ++x) {
        var (vector, reference) = saved[y * this._columns + x];
        if (reference <= Av1Constants.IntraFrame || offsets[reference] is <= 0 or > _MAX_FRAME_DISTANCE)
          continue;

        var projected = _Project(vector, toCurrent * sign, offsets[reference]);
        if (!_TryMove(y, projected.Row, sign, this._rows, _MAX_OFFSET_HEIGHT, out var targetY)
            || !_TryMove(x, projected.Col, sign, this._columns, _MAX_OFFSET_WIDTH, out var targetX))
          continue;

        var index = targetY * this._columns + targetX;
        this._vectors[index] = vector;
        this._distances[index] = (byte)offsets[reference];
      }

    return true;
  }

  /// <summary>AV1 7.9.3 get_mv_projection().</summary>
  private static Av1MotionVector _Project(Av1MotionVector mv, int numerator, int denominator) {
    var factor = Math.Clamp(numerator, -_MAX_FRAME_DISTANCE, _MAX_FRAME_DISTANCE)
      * Av1InterTables.DivMult[Math.Min(_MAX_FRAME_DISTANCE, denominator)];
    return new(_Scale(mv.Row, factor), _Scale(mv.Col, factor));
  }

  private static short _Scale(int value, int factor) {
    const int LIMIT = (1 << 14) - 1;
    var product = value * factor;
    var scaled = product >= 0 ? (product + (1 << 13)) >> 14 : -((-product + (1 << 13)) >> 14);
    return (short)Math.Clamp(scaled, -LIMIT, LIMIT);
  }

  /// <summary>AV1 7.9.4 project(): a vector may leave its 64x64 area sideways by a little only.</summary>
  private static bool _TryMove(int position, int delta, int sign, int limit, int margin, out int result) {
    var start = position & ~7;
    var offset = delta >= 0 ? delta >> 6 : -(-delta >> 6);
    result = position + sign * offset;
    return result >= 0 && result < limit && result >= start - margin && result < start + 8 + margin;
  }
}
