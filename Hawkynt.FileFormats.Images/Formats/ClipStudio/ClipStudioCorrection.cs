using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;

namespace FileFormat.ClipStudio;

/// <summary>The settings of a layer that changes the colours below it.</summary>
/// <remarks>Channels go from 0 to 255. Where one channel does not depend on the others, a table for each does the work.</remarks>
internal sealed class ClipStudioCorrection {

  private const int _TonePoints = 32;
  private const int _ToneCurveSize = 2 + 4 * _TonePoints;

  private readonly float[][]? _tables;
  private readonly Func<Vector3, Vector3>? _change;

  public ClipStudioCorrection(ReadOnlySpan<byte> data) {
    var settings = data.Length > 8 ? data[8..] : [];
    switch (_Number(data, 0)) {
      case 1: {
        var table = _BrightnessAndContrast(_Number(settings, 0), _Number(settings, 1));
        this._tables = [table, table, table];
        break;
      }
      case 2:
        this._tables = _WithMaster([_Levels(settings), _Levels(_From(settings, 10)), _Levels(_From(settings, 20)), _Levels(_From(settings, 30))]);
        break;
      case 3:
        this._tables = _WithMaster([
          _ToneCurve(settings),
          _ToneCurve(_From(settings, _ToneCurveSize)),
          _ToneCurve(_From(settings, 2 * _ToneCurveSize)),
          _ToneCurve(_From(settings, 3 * _ToneCurveSize))
        ]);
        break;
      case 4: {
        double hue = _Number(settings, 0), saturation = _Number(settings, 1) / 100.0, value = _Number(settings, 2) / 100.0;
        this._change = color => {
          var (r, g, b) = _ChangeSaturation(_ChangeHue(_ChangeValue((color.X, color.Y, color.Z), value), hue), saturation);
          return new((float)r, (float)g, (float)b);
        };
        break;
      }
      case 5: {
        var amounts = new int[9];
        for (var i = 0; i < amounts.Length; ++i)
          amounts[i] = Math.Clamp(_Number(settings, 1 + i), -100, 100);

        this._tables = _Number(settings, 0) != 0
          ? [_KeepingBalance(0, amounts), _KeepingBalance(1, amounts), _KeepingBalance(2, amounts)]
          : [_Balance(amounts[0], amounts[3], amounts[6]), _Balance(amounts[1], amounts[4], amounts[7]), _Balance(amounts[2], amounts[5], amounts[8])];
        break;
      }
      case 6: {
        var table = _Table(static v => 255 - v);
        this._tables = [table, table, table];
        break;
      }
      case 7: {
        var steps = Math.Clamp(_Number(settings, 0), 2, 256);
        var table = _Table(v => Math.Floor(Math.Floor(v * steps / 256.0) * 255 / (steps - 1)));
        this._tables = [table, table, table];
        break;
      }
      case 8: {
        var threshold = _Number(settings, 0);
        this._change = color => new(((306 * _Round(color.X) + 601 * _Round(color.Y) + 117 * _Round(color.Z)) >> 10) >= threshold ? 255 : 0);
        break;
      }
      case 9: {
        var ramp = new ClipStudioRamp(settings);
        this._change = color => {
          var (r, g, b, a) = ramp.At((0.299f * color.X + 0.587f * color.Y + 0.114f * color.Z) / 255);
          return Vector3.Lerp(color, 255 * new Vector3((float)r, (float)g, (float)b), (float)a);
        };
        break;
      }
      case var kind:
        throw new InvalidDataException($"The correction {kind} is not known.");
    }

    static int _Round(float value) => (int)Math.Clamp(MathF.Round(value, MidpointRounding.AwayFromZero), 0, 255);
  }

  public Vector3 Apply(Vector3 color) => Vector3.Clamp(
    this._tables is [var red, var green, var blue] ? new(_LookUp(red, color.X), _LookUp(green, color.Y), _LookUp(blue, color.Z)) : this._change!(color),
    Vector3.Zero, new(255)
  );

  private static int _Number(ReadOnlySpan<byte> data, int index) => (int)ClipStudioRamp.ReadNumber(data, 4 * index);

  private static ReadOnlySpan<byte> _From(ReadOnlySpan<byte> data, int offset) => offset <= data.Length ? data[offset..] : [];

  /// <summary>Reads a value that stands for 0 to 1.</summary>
  private static double _Share(ReadOnlySpan<byte> data, int offset)
    => offset <= data.Length - 2 ? BinaryPrimitives.ReadUInt16BigEndian(data[offset..]) / 65535.0 : throw new InvalidDataException("The settings of a correction are cut off.");

  private static float[] _Table(Func<double, double> function) => [.. Enumerable.Range(0, 256).Select(v => (float)Math.Clamp(function(v), 0, 255))];

  private static float _LookUp(float[] table, float value) {
    value = Math.Clamp(value, 0, 255);
    var index = Math.Min((int)value, 254);
    return table[index] + (table[index + 1] - table[index]) * (value - index);
  }

  /// <summary>Puts the first table, which is for all channels, behind the three others.</summary>
  private static float[][] _WithMaster(float[][] tables) => [.. tables[1..].Select(table => table.Select(v => _LookUp(tables[0], v)).ToArray())];

  /// <summary>Contrast works around the middle; more of it comes after the brightness, less of it before.</summary>
  private static float[] _BrightnessAndContrast(double brightness, double contrast) => _Table(v => contrast switch {
    >= 100 => v + brightness > 127.5 ? 255 : 0,
    > 0 => (v + brightness - 127.5) / (1 - contrast / 100) + 127.5,
    _ => (v - 127.5) * (1 + contrast / 100) + 127.5 + brightness
  });

  /// <summary>Stretches what is between black and white, so that the middle point comes to one half.</summary>
  private static float[] _Levels(ReadOnlySpan<byte> data) {
    var (black, middle, white, lowest, highest) = (_Share(data, 0), _Share(data, 2), _Share(data, 4), _Share(data, 6), _Share(data, 8));
    var range = Math.Max(white - black, 1e-6);
    var gamma = Math.Log(0.5) / Math.Log(Math.Clamp((middle - black) / range, 1e-6, 1 - 1e-6));
    return _Table(v => (lowest + (highest - lowest) * Math.Pow(Math.Clamp((v / 255 - black) / range, 0, 1), gamma)) * 255);
  }

  private static float[] _ToneCurve(ReadOnlySpan<byte> data) {
    _ = _Share(data, 0);
    var points = new (double, double)[Math.Min((int)BinaryPrimitives.ReadUInt16BigEndian(data), _TonePoints)];
    for (var i = 0; i < points.Length; ++i)
      points[i] = (_Share(data, 2 + 4 * i), _Share(data, 4 + 4 * i));
    return new ClipStudioCurve(points).ToTable();
  }

  /// <summary>Balance of one channel by itself. The amounts were fitted to what the application makes of ±30, ±50 and ±100.</summary>
  private static float[] _Balance(double shadows, double middle, double highlights) {
    var (bend, black, white) = (0.0, 0.0, 255.0);
    switch (shadows) {
      case > 0:
        bend -= 0.00225 * shadows;
        break;
      case < 0:
        bend += 0.0034 * -shadows + 3.4e-6 * shadows * shadows;
        black = -shadows * (0.99 + 0.00032 * shadows);
        break;
    }

    bend += middle > 0 ? -0.0055 * middle : 0.00466 * -middle + 1.88e-5 * middle * middle;
    if (highlights > 0) {
      bend -= 0.00331 * highlights;
      white -= 0.9575 * highlights;
    } else
      bend += 0.0024 * -highlights;

    return _Bent(black, white, Math.Exp(bend));
  }

  /// <summary>Balance that keeps the brightness: what one channel gains, the two others lose.</summary>
  private static float[] _KeepingBalance(int channel, int[] amounts) {
    var black = Math.Min(_Sum(0, -1), 254);
    var white = Math.Max(255 - _Sum(6, 1), black + 1);
    var mean = (amounts[3] + amounts[4] + amounts[5]) / 3.0;
    return _Bent(black, white, Math.Exp(-0.0064 * (amounts[3 + channel] - mean)));

    // The channel counts with one sign, the others with the opposite one.
    int _Sum(int first, int sign) => Enumerable.Range(0, 3).Sum(i => Math.Max(amounts[first + i] * (i == channel ? sign : -sign), 0));
  }

  private static float[] _Bent(double black, double white, double gamma) => _Table(v => 255 * Math.Pow(Math.Clamp((v - black) / (white - black), 0, 1), gamma));

  private static (double R, double G, double B) _Each((double R, double G, double B) color, Func<double, double> change) => (change(color.R), change(color.G), change(color.B));

  private static double _Highest((double R, double G, double B) color) => Math.Max(color.R, Math.Max(color.G, color.B));

  private static double _Lowest((double R, double G, double B) color) => Math.Min(color.R, Math.Min(color.G, color.B));

  /// <summary>Darker takes every channel down; brighter takes the highest up and the others nearer to it.</summary>
  private static (double R, double G, double B) _ChangeValue((double R, double G, double B) color, double amount) {
    if (amount <= 0)
      return _Each(color, v => v * (1 + amount));

    var highest = _Highest(color);
    var target = highest + (255 - highest) * amount;
    return _Each(color, v => target - (highest > 0 ? (highest - v) / highest : 0) * (1 - amount) * target);
  }

  /// <summary>Turns the hue and keeps the highest and the lowest channel.</summary>
  private static (double R, double G, double B) _ChangeHue((double R, double G, double B) color, double degrees) {
    var (highest, lowest) = (_Highest(color), _Lowest(color));
    var chroma = highest - lowest;
    if (degrees == 0 || chroma <= 0)
      return color;

    var sector = highest == color.R ? (color.G - color.B) / chroma : highest == color.G ? (color.B - color.R) / chroma + 2 : (color.R - color.G) / chroma + 4;
    var hue = (sector + degrees / 60) % 6;
    if (hue < 0)
      hue += 6;

    var second = chroma * (1 - Math.Abs(hue % 2 - 1));
    var (r, g, b) = hue switch {
      < 1 => (chroma, second, 0.0),
      < 2 => (second, chroma, 0.0),
      < 3 => (0.0, chroma, second),
      < 4 => (0.0, second, chroma),
      < 5 => (second, 0.0, chroma),
      _ => (chroma, 0.0, second)
    };
    return (r + lowest, g + lowest, b + lowest);
  }

  private static (double R, double G, double B) _ChangeSaturation((double R, double G, double B) color, double amount) {
    var (highest, lowest) = (_Highest(color), _Lowest(color));
    var chroma = highest - lowest;
    if (amount == 0 || chroma <= 0 || highest <= 0)
      return color;

    var saturation = chroma / highest;
    if (amount < 0)
      return _Each(color, v => (highest - (highest - v) * (1 + amount)) * (1 + amount * saturation / 2));

    // Colour and brightness grow together until the highest channel is full.
    var gain = Math.Min(amount, saturation < 1 ? (255 / highest - 1) / (1 - saturation) : double.PositiveInfinity) * (1 - saturation);
    var newHighest = highest * (1 + gain);
    var newLowest = newHighest * (1 - saturation - gain);
    return _Each(color, v => newLowest + (v - lowest) / chroma * (newHighest - newLowest));
  }
}
