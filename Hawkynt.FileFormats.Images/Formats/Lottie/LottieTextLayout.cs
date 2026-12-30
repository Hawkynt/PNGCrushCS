using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FileFormat.Lottie;

/// <summary>A letter, ready to be painted.</summary>
internal sealed record LottieLetter(List<LottiePath> Paths, LottieMatrix Matrix, double Opacity, double[]? Fill, double[]? Stroke, double StrokeWidth);

/// <summary>Puts the letters of a text layer in their places.</summary>
internal sealed class LottieTextLayout {

  private const int _MaximumLetters = 100_000;

  private sealed class Letter(string text, bool isBreak, double width, int line) {
    public string Text => text;
    public bool IsBreak => isBreak;
    public double Width { get; } = width;
    public int Line => line;

    /// <summary>How wide what it turns about with is, and how much of that comes before it.</summary>
    public double GroupWidth { get; set; } = width;

    public double Before { get; set; }

    /// <summary>What it belongs to: itself, a word or a line.</summary>
    public int Group { get; set; }

    /// <summary>Its number for each of the animators.</summary>
    public int[] Numbers { get; set; } = [];

    public double Shift { get; set; }
  }

  private readonly LottieText _text;
  private readonly LottieWording _wording;
  private readonly LottieFonts _fonts;
  private readonly double _time, _tracking, _lineHeight;
  private readonly List<Letter> _letters = [];
  private readonly List<double> _lineWidths = [];
  private readonly int[] _counts;

  private LottieTextLayout(LottieText text, LottieWording wording, LottieFonts fonts, double time) {
    (this._text, this._wording, this._fonts, this._time) = (text, wording, fonts, time);
    this._tracking = wording.Tracking / 1000 * wording.Size;
    this._lineHeight = wording.LineHeight > 0 ? wording.LineHeight : wording.Size * 1.2;
    this._counts = new int[text.Animators.Count];
    this._Measure();
    this._Group();
    this._Number();
  }

  /// <summary>The letters as they stand at a moment.</summary>
  /// <param name="text">What the layer says.</param>
  /// <param name="fonts">Where the outlines come from.</param>
  /// <param name="time">The frame.</param>
  /// <param name="path">The line they walk along, or null.</param>
  /// <param name="isComplete">Whether there was an outline for every letter.</param>
  public static List<LottieLetter> Letters(LottieText text, LottieFonts fonts, double time, LottiePath? path, out bool isComplete) {
    isComplete = true;
    return text.At(time) is { } wording ? new LottieTextLayout(text, wording, fonts, time)._Place(path, out isComplete) : [];
  }

  private static bool _IsBreak(string letter) => letter[0] is '\r' or '\n' or '\u0003';

  private double _WidthOf(string letter) => this._fonts.Width(this._wording.Font, letter) * this._wording.Size;

  /// <summary>Breaks the text into lines and measures them.</summary>
  private void _Measure() {
    var letters = new List<string>();
    var elements = StringInfo.GetTextElementEnumerator(this._wording.Text);
    while (elements.MoveNext()) {
      letters.Add(elements.GetTextElement() is "\r\n" ? "\n" : elements.GetTextElement());
      if (letters.Count > _MaximumLetters)
        throw new InvalidDataException($"A text has more than {_MaximumLetters} letters.");
    }

    if (this._wording.Box is { } box) {
      var (width, space, broken) = (0.0, -1, new List<string>());
      foreach (var letter in letters) {
        if (_IsBreak(letter)) {
          (width, space) = (0, -1);
          broken.Add(letter);
          continue;
        }

        var own = this._WidthOf(letter);
        if (letter == " ")
          space = broken.Count;
        else if (width + own > box.Width && width > 0) {
          // The last space gives way to the new line; a word longer than the line is cut.
          if (space < 0)
            broken.Add("\r");
          else
            broken[space] = "\r";

          width = 0;
          if (space >= 0)
            for (var i = space + 1; i < broken.Count; ++i)
              width += this._WidthOf(broken[i]) + this._tracking;
          space = -1;
        }

        broken.Add(letter);
        width += own + this._tracking;
      }

      letters = broken;
    }

    // Spaces at the end of a line do not count.
    var (line, spaces) = (-this._tracking, 0.0);
    foreach (var letter in letters) {
      var isBreak = _IsBreak(letter);
      var width = isBreak ? 0 : this._WidthOf(letter);
      if (isBreak) {
        this._lineWidths.Add(line);
        (line, spaces) = (-this._tracking, 0);
      } else if (letter == " ")
        spaces += width + this._tracking;
      else {
        line += width + this._tracking + spaces;
        spaces = 0;
      }

      this._letters.Add(new(letter, isBreak, width, isBreak ? this._lineWidths.Count - 1 : this._lineWidths.Count));
    }

    this._lineWidths.Add(line);
  }

  /// <summary>Finds what turns about one point.</summary>
  private void _Group() {
    var grouping = this._text.Grouping;
    var (first, group) = (0, 0);
    for (var i = 0; i < this._letters.Count; ++i) {
      var letter = this._letters[i];
      var isEnd = i == this._letters.Count - 1 || grouping switch { 2 => letter.IsBreak || letter.Text == " ", 3 => letter.IsBreak, 4 => false, _ => true };
      if (!isEnd)
        continue;

      var width = 0.0;
      for (var k = first; k <= i; ++k) {
        this._letters[k].Before = width;
        this._letters[k].Group = group;
        if (k < i || letter is { IsBreak: false, Text: not " " } || grouping is not (2 or 3))
          width += this._letters[k].Width;
      }

      for (var k = first; k <= i; ++k)
        this._letters[k].GroupWidth = width;
      (first, group) = (i + 1, group + 1);
    }
  }

  /// <summary>Counts what each animator counts.</summary>
  private void _Number() {
    foreach (var letter in this._letters)
      letter.Numbers = new int[this._text.Animators.Count];
    for (var j = 0; j < this._text.Animators.Count; ++j) {
      var (animator, count) = (this._text.Animators[j], 0);
      for (var i = 0; i < this._letters.Count; ++i) {
        var letter = this._letters[i];
        letter.Numbers[j] = count;
        var isLast = i == this._letters.Count - 1;
        if (animator.Basis switch {
          2 => !letter.IsBreak && letter.Text != " ",
          3 => letter.IsBreak || letter.Text == " " || isLast,
          4 => letter.IsBreak || isLast,
          _ => !letter.IsBreak
        })
          ++count;
      }

      this._counts[j] = count;
      var order = animator.Order(count);
      foreach (var letter in this._letters)
        if (letter.Numbers[j] < count)
          letter.Numbers[j] = order[letter.Numbers[j]];
    }
  }

  private double _Share(int animator, Letter letter) => this._text.Animators[animator].Share(letter.Numbers[animator], this._counts[animator], this._time);

  /// <summary>Moves lines that are not set to the left by what the animators widen them.</summary>
  private void _Justify() {
    if (this._wording.Justification == 0)
      return;

    var part = this._wording.Justification == 2 ? -0.5 : -1;
    for (var first = 0; first < this._letters.Count;) {
      var (last, shift) = (first, 0.0);
      for (; last < this._letters.Count && !this._letters[last].IsBreak; ++last)
        for (var j = 0; j < this._counts.Length; ++j)
          if (this._text.Animators[j].Tracking is { } tracking)
            shift += tracking.Scalar(this._time) * this._Share(j, this._letters[last]) * part;
      for (; first < last; ++first)
        this._letters[first].Shift = shift;
      ++first;
    }
  }

  private List<LottieLetter> _Place(LottiePath? path, out bool isComplete) {
    this._Justify();
    isComplete = true;
    var result = new List<LottieLetter>();
    var way = path != null && this._text.Path != null ? new LottieTextWay(path, this._text.Path, this._time) : null;
    var box = this._wording.Box;
    var alignment = this._text.Alignment.Point(this._time) * 0.01;
    var height = this._wording.Size * 1.2 * 0.714;
    var widest = 0.0;
    foreach (var width in this._lineWidths)
      widest = Math.Max(widest, width);
    var spread = way is { IsSpread: true } && this._letters.Count > 1 ? (way.Length - way.Margin - (this._letters[0].GroupWidth + this._letters[^1].GroupWidth) / 2) / (this._letters.Count - 1) : (double?)null;

    var (x, y) = (0.0, 0.0);
    foreach (var letter in this._letters) {
      if (letter.IsBreak) {
        // As lottie-web does, which sets everything below the first line one unit lower.
        (x, y) = (0, y + this._lineHeight + (y == 0 ? 1 : 0));
        continue;
      }

      var shares = new double[this._counts.Length];
      for (var j = 0; j < shares.Length; ++j)
        shares[j] = this._Share(j, letter);

      for (var j = 0; j < shares.Length; ++j)
        if (this._text.Animators[j].Tracking is { } tracking && (x != 0 || this._wording.Justification != 0))
          x += tracking.Scalar(this._time) * shares[j];

      // The point the letter turns about, seen from its own beginning.
      var turning = new LottiePoint(letter.GroupWidth * (0.5 + alignment.X) - letter.Before, alignment.Y * height);
      var matrix = LottieMatrix.Translation(-turning.X, -turning.Y);
      var (opacity, strokeWidth) = (1.0, this._wording.StrokeWidth);
      var (fill, stroke) = (this._wording.Fill?[..], this._wording.Stroke?[..]);
      for (var j = 0; j < shares.Length; ++j)
        if (this._text.Animators[j].Anchor?.At(this._time) is { } anchor)
          matrix = matrix.Then(LottieMatrix.Translation(-anchor[0] * shares[j], -anchor[1] * shares[j], anchor[2] * shares[j]));
      for (var j = 0; j < shares.Length; ++j)
        if (this._text.Animators[j].Scale?.At(this._time) is { } scale)
          matrix = matrix.Then(LottieMatrix.Scaling(1 + (scale[0] / 100 - 1) * shares[j], 1 + (scale[1] / 100 - 1) * shares[j]));
      for (var j = 0; j < shares.Length; ++j) {
        var (animator, share) = (this._text.Animators[j], shares[j]);
        matrix = animator.Turned(matrix, share, this._time);
        if (animator.Opacity != null)
          opacity += (animator.Opacity.Scalar(this._time) / 100 - opacity) * share;
        if (animator.StrokeWidth != null)
          strokeWidth += animator.StrokeWidth.Scalar(this._time) * share;
        if (animator.Stroke != null)
          stroke = LottieHues.Towards(stroke ?? [0, 0, 0], animator.Stroke.At(this._time), share);
        if (fill == null)
          continue;

        if (animator.Fill != null)
          fill = LottieHues.Towards(fill, animator.Fill.At(this._time), share);

        // One after the other, as lottie-web does: a black that is made saturated is still black, and made bright then white rather than red.
        if (animator.Hue != null)
          fill = LottieHues.Shifted(fill, animator.Hue.Scalar(this._time) * share / 360, 0, 0);
        if (animator.Saturation != null)
          fill = LottieHues.Shifted(fill, 0, animator.Saturation.Scalar(this._time) * share / 100, 0);
        if (animator.Brightness != null)
          fill = LottieHues.Shifted(fill, 0, 0, animator.Brightness.Scalar(this._time) * share / 100);
      }

      var moved = new LottiePoint(0, 0);
      var depth = 0.0;
      for (var j = 0; j < shares.Length; ++j)
        if (this._text.Animators[j].Place?.At(this._time) is { } place) {
          moved += new LottiePoint(place[0], place[1]) * shares[j];
          depth -= place[2] * shares[j];
        }

      if (way != null) {
        // The letters go along the line and stand off it by what moves them up or down.
        var free = way.Length - way.Margin - this._lineWidths[letter.Line];
        var along = way.Margin + moved.X + (spread is { } step ? this._letters[0].GroupWidth / 2 + step * letter.Group : turning.X + x + this._wording.Justification switch { 1 => free, 2 => free / 2, _ => 0 });
        matrix = matrix.Then(LottieMatrix.Translation(0, moved.Y - this._wording.Rise + turning.Y + y, depth)).Then(way.At(along));
      } else {
        var left = letter.Shift + this._wording.Justification switch {
          1 => (box?.Width ?? 0) - this._lineWidths[letter.Line],
          2 => ((box?.Width ?? 0) - this._lineWidths[letter.Line]) / 2,
          _ => 0
        };
        var top = box is { } frame ? frame.Y + this._fonts.Ascent(this._wording.Font) * this._wording.Size : 0;
        matrix = matrix.Then(LottieMatrix.Translation(turning.X + moved.X + x + left + (box?.X ?? 0), turning.Y + moved.Y + y + top - this._wording.Rise, depth));
      }

      x += letter.Width + this._tracking;
      if (this._fonts.Outline(this._wording.Font, letter.Text, this._wording.Size) is { } outline)
        result.Add(new(outline, matrix, Math.Clamp(opacity, 0, 1), fill, stroke, Math.Max(0, strokeWidth)));
      else if (!string.IsNullOrWhiteSpace(letter.Text))
        isComplete = false;
    }

    return result;
  }
}

/// <summary>A line that letters walk along.</summary>
internal sealed class LottieTextWay {

  private readonly List<(LottiePoint From, LottiePoint To, double Before)> _sides = [];
  private readonly bool _isPerpendicular, _isClosed;

  public LottieTextWay(LottiePath path, LottieTextPath options, double time) {
    var outline = new LottieOutline();
    path.Flatten(outline, FileFormat.Core.Vector.Matrix2D.Identity, 16);
    var points = new List<LottiePoint>(outline.Points);
    if (path.IsClosed && points.Count > 0)
      points.Add(points[0]);
    if (options.IsReversed.Scalar(time) != 0)
      points.Reverse();

    for (var i = 1; i < points.Count; ++i) {
      if (points[i] == points[i - 1])
        continue;

      this._sides.Add((points[i - 1], points[i], this.Length));
      this.Length += LottiePoint.Distance(points[i - 1], points[i]);
    }

    this._isClosed = path.IsClosed;
    this.Margin = options.Margin.Scalar(time);
    this.IsSpread = options.IsSpread.Scalar(time) != 0;
    this._isPerpendicular = options.IsPerpendicular.Scalar(time) != 0;
  }

  public double Length { get; }
  public double Margin { get; }
  public bool IsSpread { get; }

  /// <summary>Stands something on the line at a distance from its beginning. Before and after the line it goes straight on.</summary>
  public LottieMatrix At(double distance) {
    if (this._sides.Count == 0)
      return LottieMatrix.Identity;

    if (this._isClosed)
      distance -= Math.Floor(distance / this.Length) * this.Length;
    var (low, high) = (0, this._sides.Count - 1);
    while (low < high) {
      var middle = (low + high + 1) / 2;
      if (this._sides[middle].Before <= distance)
        low = middle;
      else
        high = middle - 1;
    }

    var (from, to, before) = this._sides[low];
    var along = to - from;
    var at = from + along * ((distance - before) / along.Length);
    var matrix = LottieMatrix.Translation(at.X, at.Y);
    return this._isPerpendicular ? LottieMatrix.RotationZ(Math.Atan2(along.Y, along.X)).Then(matrix) : matrix;
  }
}

/// <summary>Changes colours by hue, saturation and brightness.</summary>
internal static class LottieHues {

  public static double[] Towards(double[] colour, double[] other, double share) {
    var result = new double[3];
    for (var i = 0; i < 3; ++i)
      result[i] = colour[i] + (other[i] - colour[i]) * share;
    return result;
  }

  public static double[] Shifted(double[] colour, double hue, double saturation, double brightness) {
    var (red, green, blue) = (colour[0], colour[1], colour[2]);
    var (high, low) = (Math.Max(red, Math.Max(green, blue)), Math.Min(red, Math.Min(green, blue)));
    var range = high - low;
    var turn = range <= 0 ? 0 : high == red ? (green - blue) / range : high == green ? (blue - red) / range + 2 : (red - green) / range + 4;
    turn += hue * 6;
    turn -= Math.Floor(turn / 6) * 6;
    var rich = Math.Clamp((high <= 0 ? 0 : range / high) + saturation, 0, 1);
    var bright = Math.Clamp(high + brightness, 0, 1);
    return [Channel(5), Channel(3), Channel(1)];

    double Channel(int n) {
      var k = (n + turn) % 6;
      return bright - bright * rich * Math.Clamp(Math.Min(k, 4 - k), 0, 1);
    }
  }
}
