using System;
using System.Collections.Generic;

namespace FileFormat.Visio;

/// <summary>The value of a cell: a number, and the characters where it is not one. Colours are 0xRRGGBB.</summary>
internal readonly record struct VisioValue(double Number, string? Text = null);

/// <summary>A set of cells, some of which may be missing.</summary>
internal sealed class VisioCells {

  /// <summary>The text of a colour that a quick style takes from the theme.</summary>
  public const string Themed = nameof(Themed);

  private readonly Dictionary<VisioCell, VisioValue> _values = [];

  public bool IsEmpty => this._values.Count == 0;

  public bool Has(VisioCell cell) => this._values.ContainsKey(cell);

  public string? Text(VisioCell cell) => this._values.TryGetValue(cell, out var value) ? value.Text : null;

  public double? Number(VisioCell cell) => this._values.TryGetValue(cell, out var value) ? value.Number : null;

  public double Number(VisioCell cell, double otherwise) => this.Number(cell) ?? otherwise;

  public int Integer(VisioCell cell, int otherwise = 0) => this._values.TryGetValue(cell, out var value) ? (int)value.Number : otherwise;

  public bool IsSet(VisioCell cell) => this.Number(cell) is { } value && value != 0;

  public VisioCells Set(VisioCell cell, double number, string? text = null) {
    this._values[cell] = new(number, text);
    return this;
  }

  /// <summary>Lays the cells of another set over these.</summary>
  public VisioCells Lay(VisioCells? other, Func<VisioCell, bool>? which = null) {
    if (other != null)
      foreach (var (cell, value) in other._values)
        if (which == null || which(cell))
          this._values[cell] = value;
    return this;
  }

  /// <summary>These cells over those of another set, both left as they are.</summary>
  public VisioCells Over(VisioCells? below) => below == null ? this : new VisioCells().Lay(below).Lay(this);

  public static bool IsOfLine(VisioCell cell) => cell is >= VisioCell.LineWeight and <= VisioCell.QuickStyleLineMatrix;
  public static bool IsOfFill(VisioCell cell) => cell is >= VisioCell.FillForegnd and <= VisioCell.QuickStyleShadowColor;
  public static bool IsOfTextBlock(VisioCell cell) => cell is >= VisioCell.LeftMargin and <= VisioCell.TextDirection;
  public static bool IsColour(VisioCell cell) => cell is VisioCell.LineColor or VisioCell.FillForegnd or VisioCell.FillBkgnd or VisioCell.ShdwForegnd or VisioCell.GradientStopColor or VisioCell.TextBkgnd or VisioCell.Color;
  public static bool IsText(VisioCell cell) => cell is VisioCell.Font or VisioCell.BulletFont or VisioCell.BulletStr or VisioCell.LayerMember or VisioCell.Name;
}
