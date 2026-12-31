using System;
using System.Runtime.CompilerServices;

namespace FileFormat.Codecs.H266;

/// <summary>A motion vector in sixteenths of a luma sample.</summary>
internal readonly record struct H266Vector(int X, int Y) {

  /// <summary>Rounds away <paramref name="right"/> bits, halves toward zero, and appends <paramref name="left"/> (clause 8.5.2.14).</summary>
  internal H266Vector Rounded(int left, int right) {
    if (right == 0)
      return new(this.X << left, this.Y << left);

    var offset = (1 << (right - 1)) - 1;
    return new(((this.X + offset + (this.X < 0 ? 1 : 0)) >> right) << left, ((this.Y + offset + (this.Y < 0 ? 1 : 0)) >> right) << left);
  }

  /// <summary>Limits both parts to 18 bits.</summary>
  internal H266Vector Clipped() => new(H266Math.Clip(this.X, -(1 << 17), (1 << 17) - 1), H266Math.Clip(this.Y, -(1 << 17), (1 << 17) - 1));

  /// <summary>Lets both parts wrap around at 18 bits.</summary>
  internal H266Vector Wrapped() => new(this.X << 14 >> 14, this.Y << 14 >> 14);

  /// <summary>The form a vector is kept in for later pictures (clause 8.5.2.15).</summary>
  internal H266Vector Compressed() {
    return new(_Compress(this.X), _Compress(this.Y));

    static int _Compress(int value) {
      var shift = H266Math.Log2((value ^ (value >> 17)) | 31) - 4;
      return (value + ((1 << shift) >> 2)) & (-(1 << shift) >> 1);
    }
  }

  /// <summary>Scales a vector from one distance between pictures to another (clause 8.5.2.12).</summary>
  internal H266Vector Scaled(int from, int to) {
    from = H266Math.Clip(from, -128, 127);
    to = H266Math.Clip(to, -128, 127);
    if (from == 0)
      return this;

    var inverse = (0x4000 + (Math.Abs(from) >> 1)) / from;
    var factor = H266Math.Clip((to * inverse + 32) >> 6, -4096, 4095);
    return new(_Scale(this.X, factor), _Scale(this.Y, factor));

    static int _Scale(int value, int factor) {
      var product = factor * value;
      return H266Math.Clip((product + 127 + (product < 0 ? 1 : 0)) >> 8, -(1 << 17), (1 << 17) - 1);
    }
  }

  public static H266Vector operator +(H266Vector a, H266Vector b) => new(a.X + b.X, a.Y + b.Y);
  public static H266Vector operator -(H266Vector a, H266Vector b) => new(a.X - b.X, a.Y - b.Y);
  public static H266Vector operator -(H266Vector a) => new(-a.X, -a.Y);
}

/// <summary>What a block is predicted from; the two lists are bits.</summary>
internal static class H266Prediction {
  internal const int Intra = 0;
  internal const int First = 1;
  internal const int Second = 2;
  internal const int Both = 3;
  internal const int BlockCopy = 5;
  internal const int Palette = 8;
}

[InlineArray(2)]
internal struct H266VectorPair {
  private H266Vector _first;
}

[InlineArray(2)]
internal struct H266ReferencePair {
  private sbyte _first;
}

/// <summary>The motion of a 4x4 block.</summary>
internal struct H266Motion {
  internal H266VectorPair Vector;
  internal H266ReferencePair Reference;
  internal byte Prediction;
  internal byte Weight;
  internal bool IsHalfPel;
  internal bool IsCombined;

  /// <summary>Where the coding block begins within its coding tree block, for affine motion.</summary>
  internal byte AffineX;
  internal byte AffineY;

  /// <summary>Whether two blocks use the same pictures and vectors.</summary>
  internal readonly bool HasSameMotion(in H266Motion other) {
    if (this.Prediction != other.Prediction)
      return false;

    for (var i = 0; i < 2; ++i)
      if ((this.Prediction & (1 << i)) != 0 && (this.Reference[i] != other.Reference[i] || this.Vector[i] != other.Vector[i]))
        return false;

    return true;
  }
}

/// <summary>The motion of an 8x8 block as later pictures see it.</summary>
internal struct H266StoredMotion {
  internal H266VectorPair Vector;
  internal int FirstPoc;
  internal int SecondPoc;
  internal byte Prediction;
  internal bool IsFirstLongTerm;
  internal bool IsSecondLongTerm;
}

/// <summary>The vectors at the corners of an affine block, three per list.</summary>
[InlineArray(6)]
internal struct H266ControlPoints {
  private H266Vector _first;
}

/// <summary>An entry of a reference picture list (clause 8.3.2).</summary>
internal sealed class H266Reference {
  internal required H266Picture Picture { get; init; }
  internal required int Poc { get; init; }
  internal bool IsLongTerm { get; init; }
  internal bool IsScaled { get; init; }
  internal int ScaleX { get; init; }
  internal int ScaleY { get; init; }

  internal bool IsSamePicture(H266Reference other) => ReferenceEquals(this.Picture, other.Picture);
}
