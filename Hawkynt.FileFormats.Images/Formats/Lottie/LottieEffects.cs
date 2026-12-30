using System;
using System.Collections.Generic;
using System.Numerics;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>What is done to a layer after it has been drawn.</summary>
internal static class LottieEffects {

  public const int Settings = 5, Tint = 20, Fill = 21, Tritone = 23, Shadow = 25, Matte = 28, Blur = 29, Transform = 35;

  private const double _Degree = Math.PI / 180;

  /// <summary>How many dots of standard deviation one unit of a blur is.</summary>
  private const double _PerBlur = 0.3;

  /// <summary>How many dots of standard deviation one unit of the softness of a shadow is.</summary>
  private const double _PerSoftness = 0.25;

  /// <summary>A second transform before that of the layer.</summary>
  public static LottieMatrix TransformOf(LottieEffect effect, double time) {
    var (anchor, place) = (effect.Numbers(0, time, 0, 0), effect.Numbers(1, time, 0, 0));
    var height = effect.Number(3, time, 100) / 100;
    var width = effect.Number(2, time, 1) == 1 ? height : effect.Number(4, time, 100) / 100;
    return LottieMatrix.Translation(-anchor[0], -anchor[1])
      .Then(LottieMatrix.Scaling(width, height))
      .Then(LottieMatrix.RotationZ(effect.Number(7, time) * _Degree))
      .Then(LottieMatrix.Skew(effect.Number(5, time) * _Degree, (effect.Number(6, time) + 90) * _Degree))
      .Then(LottieMatrix.Translation(place[0], place[1]));
  }

  /// <summary>How far beyond an edge the effects of a layer look, in dots; null where there is nothing to do.</summary>
  /// <param name="layer">The layer.</param>
  /// <param name="time">The frame.</param>
  /// <param name="matrix">Where the layer stands.</param>
  /// <param name="unknown">Collects the names of the effects that are left out.</param>
  public static double? Reach(LottieLayer layer, double time, Matrix2D matrix, ICollection<string> unknown) {
    double? reach = null;
    foreach (var effect in layer.Effects) {
      if (effect.IsOff)
        continue;

      switch (effect.Kind) {
        case Tint or Fill or Tritone:
          reach ??= 0;
          break;
        case Blur:
          reach = (reach ?? 0) + 3 * _PerBlur * Math.Abs(effect.Number(0, time)) * matrix.MeanScale;
          break;
        case Shadow:
          reach = (reach ?? 0) + (3 * _PerSoftness * Math.Abs(effect.Number(4, time)) + Math.Abs(effect.Number(3, time))) * matrix.MeanScale;
          break;
        case Settings or Matte or Transform:
          // Settings only serve expressions; the others are taken care of elsewhere.
          break;
        default:
          unknown.Add($"the effect '{effect.Name}' (kind {effect.Kind})");
          break;
      }
    }

    return reach;
  }

  /// <summary>Applies the effects of a layer one after the other.</summary>
  /// <returns>About how much work it was.</returns>
  public static long Apply(LottieLayer layer, double time, Matrix2D matrix, LottieSurface surface) {
    var work = 0L;
    foreach (var effect in layer.Effects) {
      if (effect.IsOff)
        continue;

      work += (long)surface.Box.Width * surface.Box.Height;
      switch (effect.Kind) {
        case Fill: {
          var colour = _Colour(effect, 2, time) * (float)Math.Clamp(effect.Number(6, time, 1), 0, 1);
          surface.Change(pixel => colour * pixel.W);
          break;
        }
        case Tint: {
          var (dark, light) = (_Colour(effect, 0, time), _Colour(effect, 1, time));
          var amount = (float)Math.Clamp(effect.Number(2, time, 100) / 100, 0, 1);
          surface.Change(pixel => Vector4.Lerp(pixel, Vector4.Lerp(dark, light, _Brightness(pixel)) * pixel.W, amount));
          break;
        }
        case Tritone: {
          var (light, middle, dark) = (_Colour(effect, 0, time), _Colour(effect, 1, time), _Colour(effect, 2, time));
          surface.Change(pixel => {
            var brightness = _Brightness(pixel) * 2;
            return (brightness < 1 ? Vector4.Lerp(dark, middle, brightness) : Vector4.Lerp(middle, light, brightness - 1)) * pixel.W;
          });
          break;
        }
        case Blur: {
          var deviation = Math.Abs(effect.Number(0, time)) * _PerBlur * matrix.MeanScale;
          var direction = (int)effect.Number(1, time, 1);
          surface.Blur(direction == 3 ? 0 : deviation, direction == 2 ? 0 : deviation);
          work += (long)surface.Box.Width * surface.Box.Height * 8;
          break;
        }
        case Shadow:
          _Shadow(effect, time, matrix, surface);
          work += (long)surface.Box.Width * surface.Box.Height * 8;
          break;
      }
    }

    return work;
  }

  private static void _Shadow(LottieEffect effect, double time, Matrix2D matrix, LottieSurface surface) {
    var colour = _Colour(effect, 0, time) * (float)Math.Clamp(effect.Number(1, time, 255) / 255, 0, 1);
    var (sin, cos) = Math.SinCos((effect.Number(2, time) - 90) * _Degree);
    var distance = effect.Number(3, time);
    var (x, y) = matrix.ApplyVector(cos * distance, sin * distance);
    var (across, down) = ((int)Math.Round(Math.Clamp(x, -1e6, 1e6)), (int)Math.Round(Math.Clamp(y, -1e6, 1e6)));

    using var shadow = new LottieSurface(surface.Box);
    shadow.Lay(surface, surface.Box, 1, LottieBlending.Normal);
    shadow.Change(pixel => colour * pixel.W);
    var deviation = Math.Abs(effect.Number(4, time)) * _PerSoftness * matrix.MeanScale;
    shadow.Blur(deviation, deviation);
    surface.LayBelow(shadow, across, down);
  }

  private static Vector4 _Colour(LottieEffect effect, int index, double time) {
    var colour = effect.Numbers(index, time, 0, 0, 0);
    return Vector4.Clamp(new((float)colour[0], (float)colour[1], (float)colour[2], 1), Vector4.Zero, Vector4.One);
  }

  private static float _Brightness(Vector4 pixel) => Math.Clamp((pixel.X + pixel.Y + pixel.Z) / (3 * pixel.W), 0, 1);
}
