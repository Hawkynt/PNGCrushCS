using System.Collections.Generic;
using System.Text.Json;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>How figures are painted: filled or drawn as a line, in one colour or in a gradient.</summary>
internal sealed class LottieStyle : LottieItem {

  private readonly LottieProperty _colour;
  private readonly List<(bool IsOffset, LottieProperty Length)> _dashes = [];

  /// <param name="element">The entry.</param>
  /// <param name="context">What is known about the animation.</param>
  /// <param name="isStroke">Whether it is a line.</param>
  /// <param name="hasGradient">Whether it has a gradient.</param>
  public LottieStyle(JsonElement element, LottieContext context, bool isStroke, bool hasGradient) {
    this.IsStroke = isStroke;
    this.Rule = element.Member("r").Integer(1) == 2 ? FillRule.EvenOdd : FillRule.NonZero;
    this.BlendMode = element.Member("bm").Integer();
    this.Opacity = LottieProperty.Read(element.Member("o"), context, 100);
    this._colour = LottieProperty.Read(element.Member("c"), context, 0, 0, 0);
    this.ColourRange = context.IsOlderThan(4, 1, 9) ? 255 : 1;
    if (hasGradient)
      this.Gradient = new(element, context);
    if (!isStroke)
      return;

    this.Width = LottieProperty.Read(element.Member("w"), context, 0);
    this.Cap = (LottieCap)element.Member("lc").Integer(2);
    this.Join = (LottieJoin)element.Member("lj").Integer(2);
    this.MiterLimit = LottieProperty.Read(element.Member("ml2").Exists() ? element.Member("ml2") : element.Member("ml"), context, 4);
    foreach (var dash in element.Member("d").Items())
      this._dashes.Add((dash.Member("n").Text() == "o", LottieProperty.Read(dash.Member("v"), context, 0)));
  }

  public bool IsStroke { get; }
  public FillRule Rule { get; }
  public int BlendMode { get; }
  public override bool HasBlending => this.BlendMode != LottieBlending.Normal;
  public LottieProperty Opacity { get; }
  public double ColourRange { get; }
  public LottieGradient? Gradient { get; }
  public LottieProperty Width { get; } = LottieProperty.Fixed(0);
  public LottieCap Cap { get; }
  public LottieJoin Join { get; }
  public LottieProperty MiterLimit { get; } = LottieProperty.Fixed(4);

  public (double Red, double Green, double Blue) Colour(double time) {
    var colour = this._colour.At(time);
    return (colour[0] / this.ColourRange, colour[1] / this.ColourRange, colour[2] / this.ColourRange);
  }

  /// <summary>How a line is broken: the lengths drawn and left out in turn, and where in them it begins.</summary>
  public (double[] Lengths, double Offset) Dashes(double time) {
    var (lengths, offset) = (new List<double>(this._dashes.Count), 0.0);
    foreach (var (isOffset, length) in this._dashes)
      if (isOffset)
        offset = length.Scalar(time);
      else
        lengths.Add(length.Scalar(time));
    return ([.. lengths], offset);
  }
}

/// <summary>How a line ends.</summary>
internal enum LottieCap { Flat = 1, Round = 2, Square = 3 }

/// <summary>How a line turns a corner.</summary>
internal enum LottieJoin { Miter = 1, Round = 2, Bevel = 3 }
