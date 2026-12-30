using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.ClipStudio;

/// <summary>A row of colours with the way from each to the next, as gradients and gradient maps have it.</summary>
internal sealed class ClipStudioRamp {

  private enum Mixing {
    /// <summary>The values as they are stored.</summary>
    Plain,

    /// <summary>The application's own, in which the darker colour weighs more. Only an approximation of it is known.</summary>
    Perceptual,

    /// <summary>Björn Ottosson's Oklab.</summary>
    Oklab,

    /// <summary>In amounts of light.</summary>
    Linear
  }

  private readonly record struct Color(double R, double G, double B, double A);

  private sealed record Stop(Color Color, double Position, ClipStudioCurve Curve);

  private const int _MaximumStops = 256;
  private const int _MaximumCurvePoints = 64;
  private const int _HasCurve = 0x10;

  /// <summary>The way between two colours that brings no curve of its own.</summary>
  private static readonly ClipStudioCurve _DefaultCurve = new([(0, 0), (0.25, 0.1), (0.75, 0.9), (1, 1)]);

  private readonly Stop[] _stops;
  private readonly Mixing _mixing;
  private readonly int _brightening;

  public ClipStudioRamp(ReadOnlySpan<byte> data) {
    var headerSize = ReadNumber(data, 4);
    var stopSize = ReadNumber(data, 8);
    var count = ReadNumber(data, 12);
    if (stopSize is < 28 or > 1024 || count is 0 or > _MaximumStops || headerSize > data.Length)
      throw new InvalidDataException($"A gradient has {count} colours of {stopSize} bytes.");

    if (headerSize >= 24) {
      this._mixing = ReadNumber(data, 20) is var mixing and >= 1 and <= 3 ? (Mixing)mixing : Mixing.Plain;
      this._brightening = (int)ReadNumber(data, 24);
    }

    var first = 4 + (int)headerSize;
    var curveOffset = first + (int)(count * stopSize);
    var stops = new List<Stop>();
    for (var i = 0; i < count; ++i) {
      var at = first + i * (int)stopSize;
      var curve = _DefaultCurve;
      if ((ReadNumber(data, at + 16) & _HasCurve) != 0) {
        var points = new (double, double)[Math.Min(ReadNumber(data, at + 24), _MaximumCurvePoints)];
        for (var p = 0; p < points.Length; ++p, curveOffset += 16)
          points[p] = (ReadReal(data, curveOffset), ReadReal(data, curveOffset + 8));
        curve = new(points);
      }

      stops.Add(new(
        new(_Channel(data, at), _Channel(data, at + 4), _Channel(data, at + 8), _Channel(data, at + 12)),
        Math.Clamp(ReadNumber(data, at + 20) / 32768.0, 0, 1),
        curve
      ));
    }

    this._stops = [.. stops.OrderBy(static s => s.Position)];

    static double _Channel(ReadOnlySpan<byte> data, int offset) => (ReadNumber(data, offset) >> 16) / 65535.0;
  }

  internal static uint ReadNumber(ReadOnlySpan<byte> data, int offset)
    => offset >= 0 && offset <= data.Length - 4 ? BinaryPrimitives.ReadUInt32BigEndian(data[offset..]) : throw new InvalidDataException("The settings of a layer are cut off.");

  /// <summary>Reads a number that has to be one.</summary>
  internal static double ReadReal(ReadOnlySpan<byte> data, int offset) {
    if (offset < 0 || offset > data.Length - 8)
      throw new InvalidDataException("The settings of a layer are cut off.");

    var result = BinaryPrimitives.ReadDoubleBigEndian(data[offset..]);
    return double.IsFinite(result) ? result : throw new InvalidDataException("The settings of a layer have a value that is no number.");
  }

  /// <summary>The first colour, which is the one a filled layer has.</summary>
  public (double R, double G, double B, double A) First => _Tuple(this._stops[0].Color);

  /// <summary>The colour at a place between 0 and 1, with its opacity.</summary>
  public (double R, double G, double B, double A) At(double place) {
    if (!(place > this._stops[0].Position))
      return this.First;

    for (var i = 1; i < this._stops.Length; ++i) {
      var (from, to) = (this._stops[i - 1], this._stops[i]);
      if (place > to.Position)
        continue;

      var span = to.Position - from.Position;
      return _Tuple(this._Mix(from.Color, to.Color, from.Curve.At(span > 0 ? Math.Clamp((place - from.Position) / span, 0, 1) : 1)));
    }

    return _Tuple(this._stops[^1].Color);
  }

  private static (double, double, double, double) _Tuple(Color color) => (color.R, color.G, color.B, color.A);

  private Color _Mix(Color from, Color to, double share) {
    var alpha = from.A + (to.A - from.A) * share;

    // A colour that cannot be seen takes on the other, so that only the opacity changes.
    if (from.A <= 0)
      from = to;
    else if (to.A <= 0)
      to = from;

    var result = this._mixing switch {
      Mixing.Linear => _Each(_Lerp(_Each(from, _ToLight), _Each(to, _ToLight), share), _FromLight),
      Mixing.Oklab => _FromOklab(_Lerp(_ToOklab(from), _ToOklab(to), share)),
      Mixing.Perceptual => this._MixPerceptually(_ToOklab(from), _ToOklab(to), share),
      _ => _Lerp(from, to, share)
    };
    return new(Math.Clamp(result.R, 0, 1), Math.Clamp(result.G, 0, 1), Math.Clamp(result.B, 0, 1), alpha);
  }

  /// <summary>Lets each colour weigh by how dark it is. The amounts were fitted to ramps from black to white.</summary>
  private Color _MixPerceptually(Color from, Color to, double share) {
    var ratio = Math.Pow(Math.Clamp(0.195 + 0.104 * this._brightening, 0.05, 1), to.R - from.R);
    var total = 1 - share + share * ratio;
    return _FromOklab(_Lerp(from, to, total > 0 ? share * ratio / total : share));
  }

  private static Color _Lerp(Color from, Color to, double share)
    => new(from.R + (to.R - from.R) * share, from.G + (to.G - from.G) * share, from.B + (to.B - from.B) * share, 0);

  private static Color _Each(Color color, Func<double, double> change) => new(change(color.R), change(color.G), change(color.B), color.A);

  private static double _ToLight(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);

  private static double _FromLight(double value) => value <= 0.0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;

  // Coefficients: https://bottosson.github.io/posts/oklab/
  private static Color _ToOklab(Color color) {
    var (r, g, b, _) = _Each(color, _ToLight);
    var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
    var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
    var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
    return new(
      0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
      1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
      0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s,
      0
    );
  }

  private static Color _FromOklab(Color color) {
    var l = _Cube(color.R + 0.3963377774 * color.G + 0.2158037573 * color.B);
    var m = _Cube(color.R - 0.1055613458 * color.G - 0.0638541728 * color.B);
    var s = _Cube(color.R - 0.0894841775 * color.G - 1.2914855480 * color.B);
    return new(
      _FromLight(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s),
      _FromLight(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s),
      _FromLight(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s),
      0
    );

    static double _Cube(double value) => value * value * value;
  }
}
