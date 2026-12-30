namespace FileFormat.Emf;

/// <summary>What a line does at its end, with the numbers EMF+ gives the kinds.</summary>
internal enum EmfLineCap {
  Flat = 0,
  Square = 1,
  Round = 2,
  Triangle = 3,
  NoAnchor = 0x10,
  SquareAnchor = 0x11,
  RoundAnchor = 0x12,
  DiamondAnchor = 0x13,
  ArrowAnchor = 0x14,
  Custom = 0xFF
}

/// <summary>What a line does at its corners, with the numbers EMF+ gives the kinds.</summary>
internal enum EmfLineJoin { Miter = 0, Bevel = 1, Round = 2, MiterClipped = 3 }

/// <summary>A drawn end of a line: a shape in units of the line's width whose y axis points out of the line.</summary>
internal sealed record EmfCustomCap(EmfPath Shape, bool IsFilled, double Inset, double WidthScale, EmfLineCap StartCap, EmfLineCap EndCap, EmfLineJoin Join, double MiterLimit);

/// <summary>The shape of a line; its colour is a matter of the brush it is painted with.</summary>
internal sealed record EmfPen {
  public double Width { get; init; }
  public EmfLineCap StartCap { get; init; }
  public EmfLineCap EndCap { get; init; }
  public EmfCustomCap? CustomStart { get; init; }
  public EmfCustomCap? CustomEnd { get; init; }

  /// <summary>The ends of the dashes, which only know flat, round and triangle.</summary>
  public EmfLineCap DashCap { get; init; }

  public EmfLineJoin Join { get; init; }
  public double MiterLimit { get; init; } = 10;

  /// <summary>Lengths drawn and left out in turn, in units of the width; empty for a whole line.</summary>
  public double[] Dashes { get; init; } = [];

  public double DashOffset { get; init; }

  /// <summary>Where the stripes of a compound line begin and end across its width, from nought to one.</summary>
  public double[] Stripes { get; init; } = [];

  /// <summary>Whether a closed shape is drawn with the line inside it rather than on its edge.</summary>
  public bool IsInset { get; init; }
}
