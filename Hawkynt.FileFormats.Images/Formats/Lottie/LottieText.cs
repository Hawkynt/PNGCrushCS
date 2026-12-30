using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>What a text layer says and how its letters move.</summary>
internal sealed class LottieText {

  private readonly LottieKeyframe<LottieWording>[] _wordings;

  public LottieText(JsonElement element, LottieContext context) {
    // Old files have the wording itself where newer ones have keyframes of it.
    var wording = context.Resolve(element.Member("d"));
    this._wordings = wording.Member("k").ValueKind == JsonValueKind.Array
      ? LottieTimeline.Read(wording.Member("k"), Wording)
      : Wording(wording) is { } single ? [new(0, single, single, true, [LottieEase.Linear], null)] : [];

    foreach (var animator in element.Member("a").Items())
      this.Animators.Add(new(animator, context));
    this.Grouping = element.Member("m").Member("g").Integer(1);
    this.Alignment = LottieProperty.Read(element.Member("m").Member("a"), context, 0, 0);
    if (element.Member("p").Member("m").Number() is { } mask)
      this.Path = new((int)mask, element.Member("p"), context);

    return;

    static LottieWording? Wording(JsonElement value) => value.ValueKind == JsonValueKind.Object ? new(value) : null;
  }

  public List<LottieTextAnimator> Animators { get; } = [];

  /// <summary>What letters turn about together: 1 each alone, 2 words, 3 lines, 4 all.</summary>
  public int Grouping { get; }

  /// <summary>By how much the point they turn about is moved, in percent.</summary>
  public LottieProperty Alignment { get; }

  /// <summary>The mask the letters walk along.</summary>
  public LottieTextPath? Path { get; }

  public LottieWording? At(double time) => this._wordings.Length == 0 ? null : LottieTimeline.At(this._wordings, time).Keyframe.Start;
}

/// <summary>The letters of a text, their font, size, colours and place.</summary>
internal sealed class LottieWording(JsonElement element) {
  public string Text { get; } = element.Member("ca").Integer() == 1 ? (element.Member("t").Text() ?? "").ToUpperInvariant() : element.Member("t").Text() ?? "";
  public string Font { get; } = element.Member("f").Text() ?? "";
  public double Size { get; } = element.Member("s").Number(0);

  /// <summary>1 to the right, 2 in the middle, otherwise to the left.</summary>
  public int Justification { get; } = element.Member("j").Integer() switch { 1 or 4 => 1, 2 or 5 => 2, _ => 0 };

  /// <summary>What is added between two letters, in thousandths of the size.</summary>
  public double Tracking { get; } = element.Member("tr").Number(0);

  public double LineHeight { get; } = element.Member("lh").Number(0);

  /// <summary>How far the letters stand above the line.</summary>
  public double Rise { get; } = element.Member("ls").Number(0);

  public double[]? Fill { get; } = _Colour(element.Member("fc"));
  public double[]? Stroke { get; } = _Colour(element.Member("sc"));
  public double StrokeWidth { get; } = element.Member("sw").Number(0);

  /// <summary>Whether the outline lies on the letters and not below them.</summary>
  public bool IsStrokeOnTop { get; } = !element.Member("of").Exists() || element.Member("of").Flag();

  /// <summary>The box the lines are broken in.</summary>
  public (double X, double Y, double Width, double Height)? Box { get; }
    = element.Member("sz").Numbers() is { Length: >= 2 } size && (size[0] != 0 || size[1] != 0)
      ? element.Member("ps").Numbers() is { Length: >= 2 } place ? (place[0], place[1], size[0], size[1]) : (0, 0, size[0], size[1])
      : null;

  private static double[]? _Colour(JsonElement value) => value.Numbers() is { Length: >= 3 } colour ? colour : null;
}

/// <summary>How letters walk along a mask.</summary>
internal sealed class LottieTextPath(int mask, JsonElement element, LottieContext context) {
  public int Mask => mask;

  /// <summary>Whether they are spread over the whole length.</summary>
  public LottieProperty IsSpread { get; } = LottieProperty.Read(element.Member("a"), context, 0);

  public LottieProperty Margin { get; } = LottieProperty.Read(element.Member("f"), context, 0);

  /// <summary>Whether they stand upright on the line.</summary>
  public LottieProperty IsPerpendicular { get; } = LottieProperty.Read(element.Member("p"), context, 1);

  public LottieProperty IsReversed { get; } = LottieProperty.Read(element.Member("r"), context, 0);
}

/// <summary>Changes a part of the letters.</summary>
internal sealed class LottieTextAnimator {

  private const double _Degree = Math.PI / 180;

  private readonly LottieProperty _start, _end, _offset, _amount, _easeHigh, _easeLow, _smoothness;
  private readonly int _shape;
  private readonly bool _isCounted, _isRandom;

  public LottieTextAnimator(JsonElement element, LottieContext context) {
    var (changes, range) = (element.Member("a"), element.Member("s"));
    this.Turn = Read("r");
    this.TurnX = Read("rx");
    this.TurnY = Read("ry");
    this.Skew = Read("sk");
    this.SkewAxis = Read("sa");
    this.Scale = Read("s", 100, 100, 100);
    this.Anchor = Read("a", 0, 0, 0);
    this.Place = Read("p", 0, 0, 0);
    this.Opacity = Read("o", 100);
    this.StrokeWidth = Read("sw");
    this.Stroke = Read("sc", 0, 0, 0);
    this.Fill = Read("fc", 0, 0, 0);
    this.Hue = Read("fh");
    this.Saturation = Read("fs");
    this.Brightness = Read("fb");
    this.Tracking = Read("t");

    this._start = LottieProperty.Read(range.Member("s"), context, 0);
    this._end = LottieProperty.Read(range.Member("e"), context, 100);
    this._offset = LottieProperty.Read(range.Member("o"), context, 0);
    this._amount = LottieProperty.Read(range.Member("a"), context, 100);
    this._easeHigh = LottieProperty.Read(range.Member("xe"), context, 0);
    this._easeLow = LottieProperty.Read(range.Member("ne"), context, 0);
    this._smoothness = LottieProperty.Read(range.Member("sm"), context, 100);
    this._shape = range.Member("sh").Integer(1);
    this._isCounted = range.Member("r").Integer(1) == 2;
    this._isRandom = range.Member("rn").Flag();
    this.Basis = range.Member("b").Integer(1);
    return;

    LottieProperty? Read(string name, params double[] otherwise)
      => changes.Member(name).Exists() ? LottieProperty.Read(changes.Member(name), context, otherwise.Length == 0 ? [0] : otherwise) : null;
  }

  public LottieProperty? Turn { get; }
  public LottieProperty? TurnX { get; }
  public LottieProperty? TurnY { get; }
  public LottieProperty? Skew { get; }
  public LottieProperty? SkewAxis { get; }
  public LottieProperty? Scale { get; }
  public LottieProperty? Anchor { get; }
  public LottieProperty? Place { get; }
  public LottieProperty? Opacity { get; }
  public LottieProperty? StrokeWidth { get; }
  public LottieProperty? Stroke { get; }
  public LottieProperty? Fill { get; }
  public LottieProperty? Hue { get; }
  public LottieProperty? Saturation { get; }
  public LottieProperty? Brightness { get; }
  public LottieProperty? Tracking { get; }

  /// <summary>What is counted: 1 letters and spaces, 2 letters, 3 words, 4 lines.</summary>
  public int Basis { get; }

  /// <summary>The order the letters, words or lines are taken in.</summary>
  public int[] Order(int count) {
    var order = Enumerable.Range(0, count).ToArray();

    // Any order will do, but it has to be the same in every frame.
    if (this._isRandom)
      new Random(count).Shuffle(order);
    return order;
  }

  /// <summary>How much of the change something gets.</summary>
  /// <param name="index">Which letter, word or line it is.</param>
  /// <param name="count">How many there are.</param>
  /// <param name="time">The frame.</param>
  public double Share(int index, int count, double time) {
    var unit = this._isCounted ? 1 : count / 100.0;
    var offset = this._offset.Scalar(time) * unit;
    var (start, end) = (this._start.Scalar(time) * unit + offset, this._end.Scalar(time) * unit + offset);
    if (start > end)
      (start, end) = (end, start);

    var (length, share) = (end - start, 0.0);
    var along = length > 0 ? Math.Clamp((index + 0.5 - start) / length, 0, 1) : index >= end ? 1 : 0;
    switch (this._shape) {
      case 2:
        share = along;
        break;
      case 3:
        share = 1 - along;
        break;
      case 4:
        share = length > 0 ? 1 - Math.Abs(2 * along - 1) : 0;
        break;
      case 5:
        share = length > 0 ? Math.Sqrt(Math.Max(0, 1 - (2 * along - 1) * (2 * along - 1))) : 0;
        break;
      case 6:
        share = length > 0 ? (1 - Math.Cos(2 * Math.PI * along)) / 2 : 0;
        break;
      default:
        if (index >= Math.Floor(start))
          share = Math.Clamp(index < start ? Math.Min(end, 1) - (start - index) : end - index, 0, 1);
        break;
    }

    var (low, high) = (Math.Clamp(this._easeLow.Scalar(time) / 100, -1, 1), Math.Clamp(this._easeHigh.Scalar(time) / 100, -1, 1));
    share = new LottieEase(Math.Max(0, low), Math.Max(0, -low), 1 - Math.Max(0, high), 1 + Math.Min(0, high)).At(share);
    if (this._smoothness.Scalar(time) / 100 is not 1 and var smoothness) {
      smoothness = Math.Max(1e-8, smoothness);
      share = Math.Clamp((share - (0.5 - smoothness / 2)) / smoothness, 0, 1);
    }

    return share * this._amount.Scalar(time) / 100;
  }

  /// <summary>Lays the turns, scales and moves of the letters around the point they turn about.</summary>
  public LottieMatrix Turned(LottieMatrix matrix, double share, double time) {
    if (this.Skew != null)
      matrix = matrix.Then(LottieMatrix.Skew(this.Skew.Scalar(time) * share * _Degree, (this.SkewAxis?.Scalar(time) ?? 0) * share * _Degree));
    if (this.Turn != null)
      matrix = matrix.Then(LottieMatrix.RotationZ(this.Turn.Scalar(time) * share * _Degree));
    if (this.TurnY != null)
      matrix = matrix.Then(LottieMatrix.RotationY(this.TurnY.Scalar(time) * share * _Degree));
    return this.TurnX == null ? matrix : matrix.Then(LottieMatrix.RotationX(this.TurnX.Scalar(time) * share * _Degree));
  }
}
