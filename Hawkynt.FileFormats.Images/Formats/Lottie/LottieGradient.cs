using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>Colours that change along a line or outwards from a point.</summary>
internal sealed class LottieGradient(JsonElement element, LottieContext context) {

  private const int _Shades = 1024;

  private readonly int? _count = element.Member("g").Member("p").Number() is { } count ? (int)Math.Clamp(count, 0, 1 << 16) : null;
  private readonly LottieProperty _stops = LottieProperty.Read(element.Member("g").Member("k"), context, []);
  private readonly LottieProperty _from = LottieProperty.Read(element.Member("s"), context, 0, 0);
  private readonly LottieProperty _to = LottieProperty.Read(element.Member("e"), context, 0, 0);
  private readonly LottieProperty _highlight = LottieProperty.Read(element.Member("h"), context, 0);
  private readonly LottieProperty _highlightAngle = LottieProperty.Read(element.Member("a"), context, 0);

  public bool IsRadial { get; } = element.Member("t").Integer(1) == 2;

  public LottiePoint From(double time) => this._from.Point(time);

  public LottiePoint To(double time) => this._to.Point(time);

  /// <summary>Where the light of a radial gradient sits: a share of the radius from the middle, and an angle.</summary>
  public (double Share, double Angle) Highlight(double time) => (Math.Clamp(this._highlight.Scalar(time) / 100, -0.99, 0.99), this._highlightAngle.Scalar(time) * Math.PI / 180);

  /// <summary>The colours from its beginning to its end, premultiplied.</summary>
  /// <remarks>First come the stops for the colour, four numbers each, then those for the opacity, two each.</remarks>
  public Vector4[] Shades(double time, double opacity) {
    var values = this._stops.At(time);
    var count = Math.Min(this._count ?? values.Length / 4, values.Length / 4);
    var colours = new List<(double At, Vector4 Value)>(count);
    for (var i = 0; i < count; ++i)
      colours.Add((values[i * 4], new((float)values[i * 4 + 1], (float)values[i * 4 + 2], (float)values[i * 4 + 3], 1)));

    var opacities = new List<(double At, Vector4 Value)>();
    for (var i = count * 4; i + 1 < values.Length; i += 2)
      opacities.Add((values[i], new((float)values[i + 1])));

    var result = new Vector4[_Shades];
    if (count == 0)
      return result;

    var (colour, alpha) = (0, 0);
    for (var i = 0; i < _Shades; ++i) {
      var at = i / (_Shades - 1.0);
      var share = opacities.Count == 0 ? 1 : Math.Clamp(Value(opacities, at, ref alpha).X, 0, 1);
      var value = Vector4.Clamp(Value(colours, at, ref colour), Vector4.Zero, Vector4.One) with { W = 1 };
      result[i] = value * (share * (float)opacity);
    }

    return result;

    static Vector4 Value(List<(double At, Vector4 Value)> stops, double at, ref int next) {
      while (next < stops.Count && stops[next].At <= at)
        ++next;
      if (next == 0)
        return stops[0].Value;
      if (next == stops.Count)
        return stops[^1].Value;

      var (before, after) = (stops[next - 1], stops[next]);
      return Vector4.Lerp(before.Value, after.Value, (float)((at - before.At) / (after.At - before.At)));
    }
  }
}
