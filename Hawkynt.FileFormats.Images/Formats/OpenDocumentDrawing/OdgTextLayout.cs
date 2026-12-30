using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Characters of one look at their place in a line.</summary>
/// <param name="X">Where they begin.</param>
/// <param name="Codes">The characters.</param>
/// <param name="Advances">How far each leads on.</param>
/// <param name="Style">How they look.</param>
internal readonly record struct OdgPiece(double X, int[] Codes, double[] Advances, OdgRunStyle Style) {
  public double Width => this.Advances.Sum();
}

/// <summary>A line at its place in the text.</summary>
/// <param name="Baseline">Where the characters stand.</param>
/// <param name="Top">Where the line begins, for what lies behind its characters.</param>
/// <param name="Bottom">Where it ends.</param>
/// <param name="Pieces">Its characters.</param>
/// <param name="Label">The picture in front of a paragraph in a list, and where it begins.</param>
internal sealed record OdgLine(double Baseline, double Top, double Bottom, IReadOnlyList<OdgPiece> Pieces, (OdgLabel Label, double X)? Label);

/// <summary>Text broken into lines, with its first line's top left corner at the origin.</summary>
/// <remarks>
/// Lengths are hundredths of a millimetre. The rules follow LibreOffice's: a line is as high as the
/// tallest characters in it, a distance of lines in percent changes the first line as well, and spaces at the end of a line take no room.
/// </remarks>
internal sealed class OdgTextLayout {

  /// <summary>The width text is given that is not to be broken.</summary>
  public const double Unlimited = 1e6;

  private readonly List<OdgLine> _lines = [];

  public IReadOnlyList<OdgLine> Lines => this._lines;
  public double Width { get; private set; }
  public double Height { get; private set; }

  private sealed record _Item(int Code, OdgRunStyle Style) {
    public double Advance;
    public bool IsSpace => this.Code is ' ' or 0x2003 or 0x2002 or 0x2009;
  }

  private sealed record _Broken(List<_Item> Items, OdgParagraph Paragraph, bool IsFirst, bool IsLast);

  /// <summary>Lays out paragraphs.</summary>
  /// <param name="paragraphs">The paragraphs.</param>
  /// <param name="least">The width lines are aligned in at least.</param>
  /// <param name="most">The width lines are broken at.</param>
  /// <param name="scale">How much larger the characters are than they say.</param>
  /// <param name="spacing">How much larger the distances of lines and paragraphs are.</param>
  public OdgTextLayout(IReadOnlyList<OdgParagraph> paragraphs, double least, double most, double scale = 1, double spacing = 1) {
    var broken = new List<_Broken>();
    foreach (var paragraph in paragraphs)
      _Break(paragraph, most, scale, broken);

    this.Width = Math.Max(least, Math.Min(most, broken.Select(line => _Natural(line) + _Left(line) + line.Paragraph.Right).DefaultIfEmpty(0).Max()));

    var (y, below) = (0.0, 0.0);
    foreach (var line in broken) {
      var paragraph = line.Paragraph;

      // Of the distances two paragraphs ask for the larger one counts.
      if (line.IsFirst && this._lines.Count > 0)
        y += Math.Max(paragraph.Above, below) * spacing;
      below = paragraph.Below;

      double ascent = 0, descent = 0;
      foreach (var item in line.Items)
        Reach(item.Style);
      if (line.Items.Count == 0 || line.Items.All(item => item.Code == OdgRun.Break))
        Reach(paragraph.EndStyle.Scaled(scale, scale));

      var height = ascent + descent;
      if (paragraph.FixedLine > 0) {
        ascent = Math.Max(0, ascent + paragraph.FixedLine - height);
        height = paragraph.FixedLine;
      } else {
        var share = paragraph.LineShare < 1 ? paragraph.LineShare : 1 + (paragraph.LineShare - 1) * spacing;
        if (spacing < 1 && paragraph.LineShare <= 1)
          share *= spacing;
        if (share != 1) {
          ascent += height * (share - 1);
          height *= share;
        }

        if (height < paragraph.LeastLine) {
          ascent += paragraph.LeastLine - height;
          height = paragraph.LeastLine;
        }
      }

      this._lines.Add(this._Place(line, y, ascent, height, scale));
      y += height + paragraph.Leading;

      void Reach(OdgRunStyle style) {
        // Raised and lowered characters make a line higher only as far as they reach out of it.
        ascent = Math.Max(ascent, Math.Max(style.Rise == 0 ? style.Face.Ascent * style.Size : 0, style.Face.Ascent * style.DrawnSize + style.Rise));
        descent = Math.Max(descent, Math.Max(style.Rise == 0 ? style.Face.Descent * style.Size : 0, style.Face.Descent * style.DrawnSize - style.Rise));
      }
    }

    this.Height = y;
  }

  private OdgTextLayout(IEnumerable<OdgLine> lines) => this._lines.AddRange(lines);

  /// <summary>Some of the lines by themselves, where they are.</summary>
  public OdgTextLayout Of(IEnumerable<OdgLine> lines) => new(lines) { Width = this.Width, Height = this.Height };

  private static double _Left(_Broken line) => Math.Max(0, line.Paragraph.Left + (line.IsFirst ? line.Paragraph.Indent + _LabelWidth(line.Paragraph) : 0));

  /// <summary>The room in front of the first line that its label takes.</summary>
  private static double _LabelWidth(OdgParagraph paragraph) => paragraph.Label is { } label
    ? Math.Max(label.Width, label.Picture != null ? label.Size.Width : label.Run.Codes.Sum(label.Run.Style.Advance))
    : 0;

  /// <summary>The width of a line without the spaces at its end.</summary>
  private static double _Natural(_Broken line) {
    var count = line.Items.Count;
    while (count > 0 && (line.Items[count - 1].IsSpace || line.Items[count - 1].Code == OdgRun.Break))
      --count;

    return line.Items.Take(count).Sum(item => item.Advance);
  }

  private static void _Break(OdgParagraph paragraph, double most, double scale, List<_Broken> lines) {
    var items = new List<_Item>();
    foreach (var run in paragraph.Runs) {
      var style = scale == 1 ? run.Style : run.Style.Scaled(scale, scale);
      for (var i = 0; i < run.Codes.Length; ++i) {
        var code = run.Codes[i];
        items.Add(new(code, style) { Advance = code is OdgRun.Tabulator or OdgRun.Break ? 0 : style.Advance(code) + (i + 1 < run.Codes.Length ? style.Kerning(code, run.Codes[i + 1]) : 0) });
      }
    }

    var isFirst = true;
    for (var start = 0;;) {
      var left = Math.Max(0, paragraph.Left + (isFirst ? paragraph.Indent + _LabelWidth(paragraph) : 0));
      var room = Math.Max(1, most - left - paragraph.Right);
      var (x, at, chance) = (0.0, start, -1);
      var isForced = false;
      for (; at < items.Count; ++at) {
        var item = items[at];
        if (item.Code == OdgRun.Break) {
          ++at;
          isForced = true;
          break;
        }

        if (item.Code == OdgRun.Tabulator)
          item.Advance = Math.Max(0, _Stop(paragraph, items, at, left + x, left + room) - left - x);

        // A hundredth of a millimetre of rounding does not break a line that was measured to fit.
        if (x + item.Advance > room + 1 && !item.IsSpace && at > start)
          break;

        x += item.Advance;
        if (at + 1 < items.Count && _MayBreak(item.Code, items[at + 1].Code))
          chance = at + 1;
      }

      if (at < items.Count && !isForced && chance > start)
        at = chance;

      var isLast = at >= items.Count && !(isForced && at == items.Count);
      lines.Add(new(items[start..at], paragraph, isFirst, isLast));
      isFirst = false;
      start = at;
      if (isLast)
        return;
    }
  }

  private static bool _MayBreak(int code, int next) {
    if (next is ' ' or OdgRun.Tabulator)
      return false;

    return code is ' ' or OdgRun.Tabulator or 0x2003 or 0x2002 or 0x2009 or 0x200B or 0x00AD
      || code is '-' or 0x2013 or 0x2014 && next is not (>= '0' and <= '9')
      || (IsIdeograph(code) || IsIdeograph(next)) && next is not (0x3001 or 0x3002 or 0xFF0C or 0xFF0E or 0xFF01 or 0xFF1F or 0x300D or 0x300F or 0xFF09 or ',' or '.' or ')') && code is not (0x300C or 0x300E or 0xFF08 or '(');
  }

  public static bool IsIdeograph(int code) => code is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

  /// <summary>Where the text goes on after a tabulator, measured from where the paragraph's room begins.</summary>
  private static double _Stop(OdgParagraph paragraph, List<_Item> items, int at, double x, double right) {
    // Stops are counted from the paragraph's indent.
    foreach (var (position, type) in paragraph.TabStops) {
      var stop = position + paragraph.Left;
      if (stop <= x + 0.5)
        continue;
      if (type == "left")
        return stop;

      var width = 0.0;
      for (var i = at + 1; i < items.Count && items[i].Code is not (OdgRun.Tabulator or OdgRun.Break); ++i) {
        if (type == "char" && items[i].Code is '.' or ',')
          break;
        width += items[i].Advance;
      }

      return Math.Max(x, Math.Min(stop, right) - (type == "center" ? width / 2 : width));
    }

    var from = x - paragraph.Left;
    return paragraph.Left + (Math.Floor((from + 0.5) / paragraph.TabDistance) + 1) * paragraph.TabDistance;
  }

  private OdgLine _Place(_Broken line, double y, double ascent, double height, double scale) {
    var paragraph = line.Paragraph;
    var left = _Left(line);
    var free = this.Width - left - paragraph.Right - _Natural(line);
    var isMirrored = paragraph.IsRightToLeft;
    var align = paragraph.Align switch {
      "center" => 0.5,
      "end" => isMirrored ? 0 : 1,
      "right" => 1,
      "left" => 0,
      _ => isMirrored ? 1 : 0
    };
    var x = left + free * align;
    var stretch = 0.0;
    if (paragraph.Align == "justify" && !line.IsLast && free > 0 && line.Items is not [.., { Code: OdgRun.Break }]) {
      var count = line.Items.Count;
      while (count > 0 && line.Items[count - 1].IsSpace)
        --count;
      var gaps = line.Items.Take(count).Count(item => item.Code == ' ');
      stretch = gaps > 0 ? free / gaps : 0;
      x = left;
    }

    var pieces = new List<OdgPiece>();
    (OdgLabel, double)? picture = null;
    if (line.IsFirst && paragraph.Label is { } label) {
      var room = _LabelWidth(paragraph);
      var style = label.Run.Style.Scaled(scale, scale);
      var advances = Array.ConvertAll(label.Run.Codes, style.Advance);
      var width = label.Picture != null ? label.Size.Width : advances.Sum();
      var start = x - room + (label.Align switch { "center" => 0.5, "end" or "right" => 1, _ => 0 }) * (room - width);
      if (label.Picture != null)
        picture = (label, start);
      else {
        // A bullet stands in the middle of the line's height, a number on the line.
        if (label.IsBullet)
          style = style with { Rise = ascent - height / 2 - (style.Face.Ascent - style.Face.Descent) / 2 * style.Size };
        pieces.Add(new(start, label.Run.Codes, advances, style));
      }
    }

    for (var at = 0; at < line.Items.Count;) {
      var style = line.Items[at].Style;
      var end = at;
      while (end < line.Items.Count && ReferenceEquals(line.Items[end].Style, style) && line.Items[end].Code is not (OdgRun.Tabulator or OdgRun.Break))
        ++end;

      if (end == at) {
        x += line.Items[at++].Advance;
        continue;
      }

      var part = line.Items[at..end];
      var piece = new OdgPiece(x, [.. part.Select(item => item.Code)], [.. part.Select(item => item.Advance + (item.Code == ' ' ? stretch : 0))], style);
      pieces.Add(piece);
      x += piece.Width;
      at = end;
    }

    return new(y + ascent, y, y + height, isMirrored ? _Reordered(pieces) : pieces, picture);
  }

  /// <summary>Puts characters written from right to left into the order they are seen in.</summary>
  private static IReadOnlyList<OdgPiece> _Reordered(List<OdgPiece> pieces) {
    if (pieces.Count == 0)
      return pieces;

    var (from, to) = (pieces.Min(piece => piece.X), pieces.Max(piece => piece.X + piece.Width));
    return pieces.ConvertAll(piece => {
      var isMirrored = piece.Codes.Any(code => code is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFEFC);
      return piece with {
        X = from + to - piece.X - piece.Width,
        Codes = isMirrored ? [.. piece.Codes.AsEnumerable().Reverse()] : piece.Codes,
        Advances = isMirrored ? [.. piece.Advances.AsEnumerable().Reverse()] : piece.Advances
      };
    });
  }
}
