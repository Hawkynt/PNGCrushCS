using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.ClipStudio;

/// <summary>The settings of a layer that is filled with one colour or a gradient.</summary>
internal sealed class ClipStudioGradient {

  private const string _NamePrefix = "Gradation";

  /// <summary>What there is before the start and behind the end.</summary>
  private enum Beyond {
    /// <summary>The first and the last colour.</summary>
    Same,

    /// <summary>The gradient again from its start.</summary>
    Again,

    /// <summary>The gradient back and forth.</summary>
    Mirrored,
    Nothing
  }

  private readonly ClipStudioRamp _ramp;
  private readonly Beyond _beyond;
  private readonly bool _isFilled;
  private readonly bool _isCircular;
  private readonly double _radius;
  private readonly (double X, double Y) _start;
  private readonly (double X, double Y) _end;

  public ClipStudioGradient(ReadOnlySpan<byte> data) {
    var parts = _FindParts(data);
    this._ramp = new(_Part(data, "GradationData"));
    var settings = _Part(data, "GradationSetting");
    this._beyond = ClipStudioRamp.ReadNumber(settings, 0) is var beyond and <= 3 ? (Beyond)beyond : Beyond.Same;
    this._isCircular = ClipStudioRamp.ReadNumber(settings, 4) == 1;
    this._radius = ClipStudioRamp.ReadReal(settings, 12) / 2; // the height and the turn that follow have no effect
    this._start = (ClipStudioRamp.ReadReal(settings, 36), ClipStudioRamp.ReadReal(settings, 44));
    this._end = (ClipStudioRamp.ReadReal(settings, 52), ClipStudioRamp.ReadReal(settings, 60));
    this._isFilled = parts.TryGetValue("GradationSettingAdd0001", out var more) && more.Length >= 8 && ClipStudioRamp.ReadNumber(data.Slice(more.Offset, more.Length), 4) == 1;

    ReadOnlySpan<byte> _Part(ReadOnlySpan<byte> bytes, string name)
      => parts.TryGetValue(name, out var part) ? bytes.Slice(part.Offset, part.Length) : throw new InvalidDataException($"A gradient has no {name}.");
  }

  /// <summary>Finds the parts by their names, as their lengths are not told in the same way everywhere.</summary>
  private static Dictionary<string, (int Offset, int Length)> _FindParts(ReadOnlySpan<byte> data) {
    var end = (int)Math.Min(ClipStudioRamp.ReadNumber(data, 0), (uint)data.Length);
    Dictionary<string, (int, int)> result = [];
    var prefix = Encoding.BigEndianUnicode.GetBytes(_NamePrefix);
    var last = (Name: "", Start: 0);
    for (var position = 8; position + 4 + prefix.Length <= end;) {
      var length = ClipStudioRamp.ReadNumber(data, position);
      if (length < _NamePrefix.Length || length > (end - position - 4) / 2 || !data[(position + 4)..].StartsWith(prefix)) {
        position += 2;
        continue;
      }

      _Close(position);
      last = (Encoding.BigEndianUnicode.GetString(data.Slice(position + 4, 2 * (int)length)), position + 4 + 2 * (int)length);
      position = last.Start;
    }

    _Close(end);
    return result;

    void _Close(int position) {
      if (last.Name.Length > 0)
        result.TryAdd(last.Name, (last.Start, position - last.Start));
    }
  }

  /// <summary>Draws a region of the layer, whose own origin is at <paramref name="offset"/>, as straight red, green, blue and opacity.</summary>
  public byte[] Draw((long X, long Y) offset, long left, long top, int width, int height) {
    var result = new byte[4 * width * height];
    var (dx, dy) = (this._end.X - this._start.X, this._end.Y - this._start.Y);
    var square = dx * dx + dy * dy;
    for (int y = 0, at = 0; y < height; ++y)
      for (var x = 0; x < width; ++x, at += 4) {
        var px = left + x + 0.5 - offset.X - this._start.X;
        var py = top + y + 0.5 - offset.Y - this._start.Y;
        var place = this._isCircular
          ? this._radius > 0 ? Math.Sqrt(px * px + py * py) / this._radius : 0
          : square > 0 ? (px * dx + py * dy) / square : 0;
        if (this._beyond == Beyond.Nothing && !this._isFilled && (place < 0 || place > 1))
          continue;

        var (r, g, b, a) = this._isFilled ? this._ramp.First : this._ramp.At(this._beyond switch {
          Beyond.Again => place - Math.Floor(place),
          Beyond.Mirrored => 1 - Math.Abs(place - 2 * Math.Floor(place / 2) - 1),
          _ => Math.Clamp(place, 0, 1)
        });
        result[at] = _ToByte(r);
        result[at + 1] = _ToByte(g);
        result[at + 2] = _ToByte(b);
        result[at + 3] = _ToByte(a);
      }

    return result;

    static byte _ToByte(double value) => (byte)Math.Clamp(Math.Round(value * 255, MidpointRounding.AwayFromZero), 0, 255);
  }
}
