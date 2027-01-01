using System;

namespace FileFormat.Codecs.H266;

internal sealed partial class H266PictureDecoder {

  /// <summary>How the vectors of an affine block change from sample to sample, with seven more bits of precision.</summary>
  private readonly record struct AffineField(int BaseX, int BaseY, int XByX, int YByX, int XByY, int YByY) {

    /// <summary>The field between three corners, or two when the third follows from them.</summary>
    internal static AffineField Between(H266Vector first, H266Vector second, H266Vector third, bool hasThird, int log2Width, int log2Height) {
      var xByX = (second.X - first.X) << (7 - log2Width);
      var yByX = (second.Y - first.Y) << (7 - log2Width);
      return new(
        first.X << 7, first.Y << 7, xByX, yByX,
        hasThird ? (third.X - first.X) << (7 - log2Height) : -yByX,
        hasThird ? (third.Y - first.Y) << (7 - log2Height) : xByX);
    }

    internal H266Vector At(int x, int y)
      => new H266Vector(this.BaseX + this.XByX * x + this.XByY * y, this.BaseY + this.YByX * x + this.YByY * y).Rounded(0, 7).Clipped();

    internal bool IsConstant => (this.XByX | this.YByX | this.XByY | this.YByY) == 0;

    /// <summary>Whether one vector has to serve the whole block, the memory it would need being too much (clause 8.5.5.9).</summary>
    internal bool IsTooSpread(int prediction) {
      var a = 4 * (2048 + this.XByX);
      var b = 4 * this.XByY;
      var c = 4 * (2048 + this.YByY);
      var d = 4 * this.YByX;
      if (prediction == H266Prediction.Both)
        return _Span(a, b) * _Span(c, d) > 225;

      return _Size(a) * _Size(d) > 165 || _Size(b) * _Size(c) > 165;

      static int _Span(int a, int b)
        => ((Math.Max(0, Math.Max(a, Math.Max(b, a + b))) - Math.Min(0, Math.Min(a, Math.Min(b, a + b)))) >> 11) + 9;

      static int _Size(int value) => (Math.Abs(value) >> 11) + 9;
    }
  }

  private ref H266ControlPoints _ControlPointsAt(int x, int y) => ref this._controlPoints[(y >> 3) * this._controlStride + (x >> 3)];

  /// <summary>Spreads the corner vectors of a block over its subblocks (clause 8.5.5.9).</summary>
  private void _StoreAffineMotion() {
    var cu = this._cu;
    ref var info = ref cu.Info;
    this._ControlPointsAt(cu.X, cu.Y) = info.Points;
    var motion = new H266Motion {
      AffineX = (byte)(cu.X & this._ctbMask),
      AffineY = (byte)(cu.Y & this._ctbMask),
      Prediction = info.Prediction,
      Weight = info.Weight,
      IsHalfPel = info.IsHalfPel,
      Reference = info.Reference,
    };
    var log2Width = H266Math.Log2(cu.Width);
    var log2Height = H266Math.Log2(cu.Height);
    Span<AffineField> fields = stackalloc AffineField[2];
    Span<bool> varies = [false, false];
    for (var list = 0; list < 2; ++list) {
      cu.HasRefinement[list] = false;
      if ((info.Prediction & (1 << list)) == 0)
        continue;

      var field = fields[list] = AffineField.Between(
        info.Points[3 * list], info.Points[3 * list + 1], info.Points[3 * list + 2], info.Model == 2, log2Width, log2Height);
      varies[list] = !field.IsConstant && !field.IsTooSpread(info.Prediction);
      motion.Vector[list] = field.At(cu.Width >> 1, cu.Height >> 1);
      if (!varies[list] || !this._header.HasProf || this._references[list][info.Reference[list]].IsScaled)
        continue;

      cu.HasRefinement[list] = true;
      for (var i = 0; i < 16; ++i) {
        var x = 4 * (i & 3) - 6;
        var y = 4 * (i >> 2) - 6;
        var difference = new H266Vector(x * field.XByX + y * field.XByY, x * field.YByX + y * field.YByY).Rounded(0, 8);
        cu.RefinementX[list][i] = H266Math.Clip(difference.X, -31, 31);
        cu.RefinementY[list][i] = H266Math.Clip(difference.Y, -31, 31);
      }
    }

    this._FillMotion(motion);
    if (!varies[0] && !varies[1])
      return;

    for (var y = 0; y < cu.Height; y += 4)
    for (var x = 0; x < cu.Width; x += 4) {
      ref var part = ref this._MotionAt(cu.X + x, cu.Y + y);
      for (var list = 0; list < 2; ++list)
        if (varies[list])
          part.Vector[list] = fields[list].At(x + 2, y + 2);
    }
  }

  /// <summary>The corners a block would have in the motion of an affine neighbour (clause 8.5.5.5).</summary>
  private void _ExtendAffine(int x, int y, in H266Motion neighbour, int list, ref H266ControlPoints points, int at, int count) {
    var cu = this._cu;
    var cell = (y >> this._minCbLog2) * this._cbStride + (x >> this._minCbLog2);
    int width = this._cbWidth[0][cell];
    int height = this._cbHeight[0][cell];
    var left = (x & ~this._ctbMask) + neighbour.AffineX;
    var top = (y & ~this._ctbMask) + neighbour.AffineY;
    var log2Width = H266Math.Log2(width);
    AffineField field;
    if (((top + height) & this._ctbMask) == 0 && top + height == cu.Y) {
      // Of the row of coding tree blocks above, only the lowest vectors are kept.
      field = AffineField.Between(
        this._MotionAt(left, top + height - 1).Vector[list], this._MotionAt(left + width - 1, top + height - 1).Vector[list],
        default, false, log2Width, 0);
      top = cu.Y;
    } else {
      ref readonly var corners = ref this._ControlPointsAt(left, top);
      field = AffineField.Between(
        corners[3 * list], corners[3 * list + 1], corners[3 * list + 2],
        this._cuFlags[cell].Model() == 2, log2Width, H266Math.Log2(height));
    }

    points[at] = field.At(cu.X - left, cu.Y - top);
    points[at + 1] = field.At(cu.X + cu.Width - left, cu.Y - top);
    if (count == 3)
      points[at + 2] = field.At(cu.X - left, cu.Y + cu.Height - top);
  }

  private int _AffineModelAt(int x, int y)
    => this._cuFlags[(y >> this._minCbLog2) * this._cbStride + (x >> this._minCbLog2)].Model();

  // ---- Subblock merge mode (clause 8.5.5.2) ----

  private void _MergeSubblocks(int index) {
    var cu = this._cu;
    this._LocateNeighbours();
    var count = 0;
    if (this._TryTemporalSubblocks(index == 0) && index == count++)
      return;

    cu.IsAffine = true;
    if (this._sps.HasAffine) {
      if ((this._TryAffineNeighbour([_A0, _A1]) && index == count++)
          || (this._TryAffineNeighbour([_B0, _B1, _B2]) && index == count++)
          || this._TryConstructedAffine(index, ref count)) {
        this._StoreAffineMotion();
        return;
      }
    }

    cu.Info = new() {
      Prediction = (byte)(this._slice.Type == H266SliceType.B ? H266Prediction.Both : H266Prediction.First),
      Model = 1,
    };
    this._StoreAffineMotion();
  }

  private bool _TryAffineNeighbour(ReadOnlySpan<byte> neighbours) {
    foreach (var neighbour in neighbours) {
      if (!this._TryNeighbour(neighbour, true, out var motion))
        continue;

      var x = this._neighbourX[neighbour];
      var y = this._neighbourY[neighbour];
      var model = this._AffineModelAt(x, y);
      if (model == 0)
        continue;

      ref var info = ref this._cu.Info;
      info = new() { Prediction = motion.Prediction, Weight = motion.Weight, Model = (byte)model, Reference = motion.Reference };
      for (var list = 0; list < 2; ++list)
        if ((motion.Prediction & (1 << list)) != 0)
          this._ExtendAffine(x, y, motion, list, ref info.Points, 3 * list, model + 1);

      return true;
    }

    return false;
  }

  /// <summary>The motion the collocated picture has where the left neighbour points (clauses 8.5.5.3 and 8.5.5.4).</summary>
  private bool _TryTemporalSubblocks(bool isWanted) {
    var cu = this._cu;
    if (!this._header.HasTemporalMvp || !this._sps.HasSubblockTemporalMvp || this._collocated == null || cu.Width < 8 || cu.Height < 8)
      return false;

    var shift = default(H266Vector);
    if (this._TryNeighbour(_A1, true, out var left))
      for (var list = 0; list < 2; ++list)
        if ((left.Prediction & (1 << list)) != 0
            && ReferenceEquals(this._references[list][left.Reference[list]].Picture, this._collocated)) {
          shift = left.Vector[list].Rounded(0, 4);
          break;
        }

    var centre = this._TemporalSubblock(cu.X + (cu.Width >> 1), cu.Y + (cu.Height >> 1), shift);
    if (centre.Prediction == 0)
      return false;

    if (!isWanted)
      return true;

    for (var y = 0; y < cu.Height; y += 8)
    for (var x = 0; x < cu.Width; x += 8) {
      var motion = this._TemporalSubblock(cu.X + x + 4, cu.Y + y + 4, shift);
      this._FillMotion(cu.X + x, cu.Y + y, 8, 8, motion.Prediction != 0 ? motion : centre);
    }

    return true;
  }

  private H266Motion _TemporalSubblock(int x, int y, H266Vector shift) {
    var cu = this._cu;
    var left = cu.X & ~this._ctbMask;
    var top = cu.Y & ~this._ctbMask;
    x = H266Math.Clip(x + shift.X, left, Math.Min(this._subpictureRight - 1, left + this._sps.CtbSize + 3));
    y = H266Math.Clip(y + shift.Y, top, Math.Min(this._subpictureBottom - 1, top + this._sps.CtbSize - 1));
    var motion = new H266Motion();
    for (var list = 0; list < (this._slice.Type == H266SliceType.B ? 2 : 1); ++list)
      if (this._TryStoredVector(x, y, 0, list, true, out var vector)) {
        motion.Vector[list] = vector;
        motion.Prediction |= (byte)(1 << list);
      }

    return motion;
  }

  /// <summary>Affine motion put together from the corners of the block (clause 8.5.5.6).</summary>
  private bool _TryConstructedAffine(int index, ref int count) {
    var cu = this._cu;
    var has0 = _Corner([_B2, _B3, _A2], out var c0);
    var has1 = _Corner([_B1, _B0], out var c1);
    var has2 = _Corner([_A1, _A0], out var c2);
    if (this._sps.HasSixParameterAffine) {
      if (has0 && has1 && has2 && this._TryCorners(c0, c1, c2, c0, 0) && index == count++)
        return true;

      var c3 = new H266Motion();
      if (this._header.HasTemporalMvp)
        for (var list = 0; list < (this._slice.Type == H266SliceType.B ? 2 : 1); ++list)
          if (this._TryTemporalVector(0, list, false, out var vector)) {
            c3.Vector[list] = vector;
            c3.Prediction |= (byte)(1 << list);
          }

      if (c3.Prediction != 0
          && ((has0 && has1 && this._TryCorners(c0, c1, c3, c0, 1) && index == count++)
              || (has0 && has2 && this._TryCorners(c0, c2, c3, c0, 2) && index == count++)
              || (has1 && has2 && this._TryCorners(c1, c2, c3, c1, 3) && index == count++)))
        return true;
    }

    return (has0 && has1 && this._TryCorners(c0, c1, c1, c0, 4) && index == count++)
      || (has0 && has2 && this._TryCorners(c0, c2, c2, c0, 5) && index == count++);

    bool _Corner(ReadOnlySpan<byte> neighbours, out H266Motion motion) {
      foreach (var neighbour in neighbours)
        if (this._TryNeighbour(neighbour, true, out motion))
          return true;

      motion = default;
      return false;
    }
  }

  private bool _TryCorners(in H266Motion a, in H266Motion b, in H266Motion c, in H266Motion lead, int kind) {
    ref var info = ref this._cu.Info;
    info = new() { Model = (byte)(kind < 4 ? 2 : 1) };
    for (var list = 0; list < 2; ++list) {
      var mask = 1 << list;
      if ((a.Prediction & b.Prediction & c.Prediction & mask) == 0
          || a.Reference[list] != b.Reference[list] || a.Reference[list] != c.Reference[list])
        continue;

      info.Prediction |= (byte)mask;
      info.Reference[list] = a.Reference[list];
      var (v0, v1, v2) = (a.Vector[list], b.Vector[list], c.Vector[list]);
      (v0, v1, v2) = kind switch {
        0 => (v0, v1, v2),
        1 => (v0, v1, (v2 + v0 - v1).Clipped()),
        2 => (v0, (v2 + v0 - v1).Clipped(), v1),
        3 => ((v0 + v1 - v2).Clipped(), v0, v1),
        4 => (v0, v1, default),
        _ => (v0, _Turn(v0, v1), default),
      };
      info.Points[3 * list] = v0;
      info.Points[3 * list + 1] = v1;
      info.Points[3 * list + 2] = v2;
    }

    if (info.Prediction == H266Prediction.Both)
      info.Weight = lead.Weight;

    return info.Prediction != 0;

    // The upper right corner that follows from the two on the left.
    H266Vector _Turn(H266Vector top, H266Vector bottom) {
      var shift = 7 + H266Math.Log2(this._cu.Width) - H266Math.Log2(this._cu.Height);
      return new H266Vector((top.X << 7) + ((bottom.Y - top.Y) << shift), (top.Y << 7) - ((bottom.X - top.X) << shift)).Rounded(0, 7).Clipped();
    }
  }

  // ---- Affine vector prediction (clause 8.5.5.7) ----

  private bool _TryAffinePredictor(ReadOnlySpan<byte> neighbours, int list, H266Reference target, int shift, ref H266ControlPoints points, int count) {
    foreach (var neighbour in neighbours) {
      if (!this._TryNeighbour(neighbour, false, out var motion))
        continue;

      var x = this._neighbourX[neighbour];
      var y = this._neighbourY[neighbour];
      if (this._AffineModelAt(x, y) == 0 || !this._TryVectorFor(motion, list, target, out _, out var from))
        continue;

      this._ExtendAffine(x, y, motion, from, ref points, 3 * list, count);
      for (var i = 0; i < count; ++i)
        points[3 * list + i] = points[3 * list + i].Rounded(shift, shift);

      return true;
    }

    return false;
  }

  private void _PredictAffine(int index, int list, int shift) {
    ref var info = ref this._cu.Info;
    ref var points = ref info.Points;
    var corners = info.Model + 1;
    var reference = info.Reference[list];
    var target = this._references[list][reference];
    var count = 0;
    if ((this._TryAffinePredictor([_A0, _A1], list, target, shift, ref points, corners) && index == count++)
        || (this._TryAffinePredictor([_B0, _B1, _B2], list, target, shift, ref points, corners) && index == count++))
      return;

    var has0 = this._TryPredictor([_B2, _B3, _A2], list, reference, shift, out var c0);
    var has1 = this._TryPredictor([_B1, _B0], list, reference, shift, out var c1);
    var has2 = this._TryPredictor([_A1, _A0], list, reference, shift, out var c2);
    if (has0 && has1 && (has2 || corners == 2) && index == count++) {
      points[3 * list] = c0;
      points[3 * list + 1] = c1;
      points[3 * list + 2] = c2;
      return;
    }

    var same = has2 && index == count++ ? c2
      : has1 && index == count++ ? c1
      : has0 && index == count++ ? c0
      : this._TryTemporalVector(reference, list, true, out var temporal) && index == count ? temporal.Rounded(shift, shift)
      : default;
    for (var i = 0; i < 3; ++i)
      points[3 * list + i] = same;
  }
}
