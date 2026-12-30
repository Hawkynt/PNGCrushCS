using System;
using System.Numerics;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>Tells the colour of every dot, premultiplied.</summary>
internal abstract class LottiePaint {
  /// <summary>The colour of the whole, where there is only one.</summary>
  public virtual Vector4? Single => null;

  /// <summary>The colours of a part of a row.</summary>
  public abstract void Row(int y, int left, Span<Vector4> colours);
}

internal sealed class LottiePlainPaint(Vector4 colour) : LottiePaint {
  public override Vector4? Single => colour;
  public override void Row(int y, int left, Span<Vector4> colours) => colours.Fill(colour);
}

/// <summary>A gradient whose place on the surface is given by the way back from there.</summary>
internal sealed class LottieGradientPaint(LottieGradient gradient, Vector4[] shades, double time, Matrix2D back) : LottiePaint {

  private readonly LottiePoint _from = gradient.From(time), _to = gradient.To(time);
  private readonly (double Share, double Angle) _highlight = gradient.Highlight(time);

  public override void Row(int y, int left, Span<Vector4> colours) {
    var along = this._to - this._from;
    var square = along.X * along.X + along.Y * along.Y;
    if (square <= 0) {
      colours.Fill(shades[^1]);
      return;
    }

    if (!gradient.IsRadial) {
      for (var i = 0; i < colours.Length; ++i) {
        var at = this._Place(left + i, y);
        colours[i] = this._Shade((at.X * along.X + at.Y * along.Y) / square);
      }

      return;
    }

    // The colours spread from the light to the circle, so what counts is where the ray through a dot leaves it.
    var angle = Math.Atan2(along.Y, along.X) + this._highlight.Angle;
    var reach = Math.Sqrt(square) * this._highlight.Share;
    var light = new LottiePoint(Math.Cos(angle) * reach, Math.Sin(angle) * reach);
    var rest = square - reach * reach;
    for (var i = 0; i < colours.Length; ++i) {
      var ray = this._Place(left + i, y) - light;
      var length = ray.X * ray.X + ray.Y * ray.Y;
      var towards = ray.X * light.X + ray.Y * light.Y;
      colours[i] = this._Shade((towards + Math.Sqrt(Math.Max(0, towards * towards + length * rest))) / rest);
    }
  }

  private LottiePoint _Place(int x, int y) {
    var (atX, atY) = back.Apply(x + 0.5, y + 0.5);
    return new LottiePoint(atX, atY) - this._from;
  }

  private Vector4 _Shade(double share) => shades[double.IsNaN(share) ? 0 : (int)(Math.Clamp(share, 0, 1) * (shades.Length - 1) + 0.5)];
}

/// <summary>A picture whose place on the surface is given by the way back from there, in dots of the picture.</summary>
internal sealed class LottiePicturePaint(LottiePicture picture, float opacity, Matrix2D back) : LottiePaint {

  public override void Row(int y, int left, Span<Vector4> colours) {
    var shrunk = Math.Sqrt(Math.Max(back.A * back.A + back.B * back.B, back.C * back.C + back.D * back.D));
    var level = picture.Level(shrunk);
    var scale = 1.0 / level.Shrunk;
    for (var i = 0; i < colours.Length; ++i) {
      var (x, v) = back.Apply(left + i + 0.5, y + 0.5);
      colours[i] = level.At(x * scale - 0.5, v * scale - 0.5) * opacity;
    }
  }
}
