using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>How <c>DrawString</c> sets its lines.</summary>
/// <remarks>What a record leaves out is what GDI+ uses then: a sixth of an em on either side and no wider spacing.</remarks>
internal sealed record EmfStringFormat {
  public uint Flags { get; init; }
  public uint Alignment { get; init; }
  public uint LineAlignment { get; init; }
  public int HotkeyPrefix { get; init; }
  public double LeadingMargin { get; init; } = 1 / 6.0;
  public double TrailingMargin { get; init; } = 1 / 6.0;
  public double Tracking { get; init; } = 1.03;
  public uint Trimming { get; init; }
  public double FirstTab { get; init; }
  public double[] Tabs { get; init; } = [];

  public bool IsRightToLeft => (this.Flags & 0x1) != 0;
  public bool IsVertical => (this.Flags & 0x2) != 0;
  public bool Wraps => (this.Flags & 0x1000) == 0;
  public bool WholeLinesOnly => (this.Flags & 0x2000) != 0;
  public bool ReachesOut => (this.Flags & 0x4000) != 0;

  public static EmfStringFormat Read(ref EmfCursor data) {
    data.Skip(4);
    var flags = data.U32();
    data.Skip(4);
    var (alignment, lineAlignment) = (data.U32(), data.U32());
    data.Skip(8);
    var firstTab = data.F32();
    var hotkey = data.I32();
    var (leading, trailing, tracking) = (data.F32(), data.F32(), data.F32());
    var trimming = data.U32();
    var tabs = new double[data.Count(4)];
    data.Skip(4);
    if (tabs.Length > data.Remaining / 4)
      throw new InvalidDataException($"A text format announces {tabs.Length} tab stops and is too short for them.");

    for (var i = 0; i < tabs.Length; ++i)
      tabs[i] = data.F32();

    return new() {
      Flags = flags, Alignment = alignment, LineAlignment = lineAlignment, FirstTab = firstTab, HotkeyPrefix = hotkey,
      LeadingMargin = leading, TrailingMargin = trailing, Tracking = tracking, Trimming = trimming, Tabs = tabs
    };
  }
}

/// <summary>Sets text into a box, as <c>DrawString</c> has it done.</summary>
/// <remarks>
/// Letters stand one after the other from left to right in the order of the text. Scripts that run
/// the other way or join their letters need more than that and come out in the wrong order.
/// </remarks>
internal static class EmfTextLayout {

  private const int _Ellipsis = 0x2026;

  public static EmfPath Set(EmfFace face, double em, string text, (double X, double Y, double Width, double Height) box, EmfStringFormat format, bool underline, bool strikeOut) {
    var path = new EmfPath();
    if (em <= 0)
      return path;

    var (across, down) = format.IsVertical ? (box.Height, box.Width) : (box.Width, box.Height);
    var height = face.LineHeight * em;
    var room = across > 0 ? across - (format.LeadingMargin + format.TrailingMargin) * em : double.PositiveInfinity;
    var lines = _Lines(face, em, text, room, format);
    if (down > 0 && (format.WholeLinesOnly || !format.ReachesOut)) {
      var fitting = (int)Math.Clamp(format.WholeLinesOnly ? Math.Floor(down / height + 1e-6) : Math.Ceiling(down / height - 1e-6), 1, int.MaxValue);
      if (lines.Count > fitting)
        lines.RemoveRange(fitting, lines.Count - fitting);
    }

    var top = format.LineAlignment switch {
      1 => (down - lines.Count * height) / 2,
      2 => down - lines.Count * height,
      _ => 0
    };
    foreach (var line in lines) {
      var width = _Width(face, em, line, format);
      var near = format.IsRightToLeft ? 2u : 0u;
      var alignment = format.Alignment == 1 ? 1 : format.Alignment == 2 ? 2 - near : near;
      var left = alignment switch {
        1 => (across + (format.LeadingMargin - format.TrailingMargin) * em - width) / 2,
        2 => across - format.TrailingMargin * em - width,
        _ => format.LeadingMargin * em
      };

      // Standing on its side, a line runs down and the tops of its letters point to the right.
      var place = format.IsVertical
        ? new Matrix2D(0, 1, -1, 0, box.X + top + height, box.Y)
        : Matrix2D.Translation(box.X, box.Y + top);
      _Line(path, face, em, line, Matrix2D.Translation(left, face.Ascent * em).Then(place), format, underline, strikeOut, width);
      top += height;
    }

    return path;
  }

  private static void _Line(EmfPath path, EmfFace face, double em, List<int> line, Matrix2D place, EmfStringFormat format, bool underline, bool strikeOut, double width) {
    var x = 0.0;
    foreach (var code in line) {
      if (code != '\t')
        face.Draw(path, code & 0xFFFFFF, new Matrix2D(em, 0, 0, em, x, 0).Then(place));

      var next = _Next(face, em, code, x, format);
      if ((code & _Marked) != 0)
        _Rule(path, x, next - x, EmfFace.Underline * em, em, place);
      x = next;
    }

    if (underline)
      _Rule(path, 0, width, EmfFace.Underline * em, em, place);
    if (strikeOut)
      _Rule(path, 0, width, EmfFace.StrikeOut * em, em, place);
  }

  /// <summary>A character that is underlined because it is the key to press.</summary>
  private const int _Marked = 1 << 24;

  private static void _Rule(EmfPath path, double x, double width, double y, double em, Matrix2D place) {
    var half = EmfFace.LineWidth * em / 2;
    path.AddPolygon([place.Apply(x, y - half), place.Apply(x + width, y - half), place.Apply(x + width, y + half), place.Apply(x, y + half)]);
  }

  private static double _Next(EmfFace face, double em, int code, double x, EmfStringFormat format) {
    if (code != '\t')
      return x + face.Advance(code & 0xFFFFFF) * em * format.Tracking;

    var stop = format.FirstTab;
    foreach (var distance in format.Tabs) {
      stop += distance;
      if (stop > x + 1e-6)
        return stop;
    }

    // Beyond the last stop, and where there are none, the last distance goes on repeating.
    var step = format.Tabs is [.., > 0 and var last] ? last : 4 * em;
    return stop + (Math.Floor((x - stop) / step + 1e-6) + 1) * step;
  }

  private static double _Width(EmfFace face, double em, List<int> line, EmfStringFormat format) {
    var x = 0.0;
    foreach (var code in line)
      x = _Next(face, em, code, x, format);

    return x;
  }

  private static List<List<int>> _Lines(EmfFace face, double em, string text, double room, EmfStringFormat format) {
    var lines = new List<List<int>>();
    foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) {
      var rest = _Marks(EmfFace.Codes(paragraph.TrimEnd('\0')), format.HotkeyPrefix);
      if (double.IsPositiveInfinity(room) || !format.Wraps) {
        lines.Add(_Trimmed(face, em, rest, room, format));
        continue;
      }

      do {
        var count = _Fitting(face, em, rest, room, format);
        var line = rest.GetRange(0, count);
        rest.RemoveRange(0, count);
        while (rest.Count > 0 && line is [.., ' '])
          line.RemoveAt(line.Count - 1);
        lines.Add(line);
      } while (rest.Count > 0);
    }

    return lines;
  }

  /// <summary>How many characters go on a line: up to the last gap between words, or as many as there is room for.</summary>
  private static int _Fitting(EmfFace face, double em, List<int> codes, double room, EmfStringFormat format) {
    var (x, gap) = (0.0, 0);
    for (var i = 0; i < codes.Count; ++i) {
      if (codes[i] == ' ') {
        x = _Next(face, em, ' ', x, format);
        gap = i + 1;
        continue;
      }

      x = _Next(face, em, codes[i], x, format);
      if (x > room + 1e-6)
        return gap > 0 ? gap : Math.Max(1, i);
    }

    return codes.Count;
  }

  private static List<int> _Trimmed(EmfFace face, double em, List<int> codes, double room, EmfStringFormat format) {
    if (format.Trimming is 0 or > 5 || _Width(face, em, codes, format) <= room + 1e-6)
      return codes;

    var hasEllipsis = format.Trimming >= 3;
    var space = room - (hasEllipsis ? face.Advance(_Ellipsis) * em : 0);
    var (x, count) = (0.0, 0);
    while (count < codes.Count && (x = _Next(face, em, codes[count], x, format)) <= space)
      ++count;

    if (format.Trimming is 2 or 4 && codes.LastIndexOf(' ', Math.Max(0, count - 1)) is > 0 and var gap)
      count = gap;

    var line = codes.GetRange(0, count);
    if (hasEllipsis)
      line.Add(_Ellipsis);
    return line;
  }

  /// <summary>Takes out the ampersands that mark a key and remembers the letters behind them.</summary>
  private static List<int> _Marks(int[] codes, int prefix) {
    if (prefix is not (1 or 2))
      return [.. codes];

    var result = new List<int>(codes.Length);
    for (var i = 0; i < codes.Length; ++i) {
      if (codes[i] != '&' || i + 1 == codes.Length) {
        result.Add(codes[i]);
        continue;
      }

      ++i;
      result.Add(codes[i] == '&' || prefix == 2 ? codes[i] : codes[i] | _Marked);
    }

    return result;
  }
}
