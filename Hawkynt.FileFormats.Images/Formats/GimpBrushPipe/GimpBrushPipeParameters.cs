using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace FileFormat.GimpBrushPipe;

/// <summary>What the second line of a brush pipe says behind the number of brushes.</summary>
/// <remarks>Converted from <c>gimp_pixpipe_params_parse</c> and <c>_build</c> of libgimpbase; see the notice beside this file.</remarks>
public sealed record GimpBrushPipeParameters {

  /// <summary>The most dimensions a pipe can have.</summary>
  public const int MaximumDimensions = 4;

  private const string _DEFAULT_SELECTION = "random";

  /// <summary>How many brushes there are.</summary>
  public int CellCount { get; init; } = 1;

  /// <summary>The width of a cell in the picture the pipe was cut from; a brush may have another.</summary>
  public int CellWidth { get; init; } = 1;

  /// <summary>The height of a cell in the picture the pipe was cut from; a brush may have another.</summary>
  public int CellHeight { get; init; } = 1;

  /// <summary>The distance between dabs in percent. GIMP goes by the spacing of the brushes instead.</summary>
  public int Step { get; init; } = 100;

  /// <summary>How many cells each layer of the picture the pipe was cut from had side by side.</summary>
  public int Columns { get; init; } = 1;

  /// <summary>How many cells each layer of the picture the pipe was cut from had one below the other.</summary>
  public int Rows { get; init; } = 1;

  /// <summary>How dabs are placed, <c>constant</c> or <c>random</c>. GIMP keeps it without going by it.</summary>
  public string Placement { get; init; } = "constant";

  /// <summary>The dimensions, the slowest first: one to four.</summary>
  public IReadOnlyList<GimpBrushPipeDimension> Dimensions { get; init; } = [new(1, _DEFAULT_SELECTION)];

  /// <summary>Reads the words of a parameter line. Unknown words are passed over, what is not said has GIMP's default.</summary>
  public static GimpBrushPipeParameters Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var result = new GimpBrushPipeParameters();
    var count = 1;
    int[] ranks = [1, 0, 0, 0];
    var selections = Enumerable.Repeat(_DEFAULT_SELECTION, MaximumDimensions).ToArray();

    foreach (var word in text.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) {
      var colon = word.IndexOf(':');
      if (colon < 0)
        continue;

      var value = word[(colon + 1)..];
      switch (word[..colon]) {
        case "ncells": result = result with { CellCount = _Number(value) }; break;
        case "cellwidth": result = result with { CellWidth = _Number(value) }; break;
        case "cellheight": result = result with { CellHeight = _Number(value) }; break;
        case "step": result = result with { Step = _Number(value) }; break;
        case "cols": result = result with { Columns = _Number(value) }; break;
        case "rows": result = result with { Rows = _Number(value) }; break;
        case "placement": result = result with { Placement = value }; break;
        case "dim": count = Math.Clamp(_Number(value), 1, MaximumDimensions); break;

        // A dimension beyond the number stated so far does not count, so "dim" has to come first.
        case var key when key.StartsWith("rank", StringComparison.Ordinal) && _Number(key[4..]) is var i && i >= 0 && i < count:
          ranks[i] = _Number(value);
          break;
        case var key when key.StartsWith("sel", StringComparison.Ordinal) && _Number(key[3..]) is var i && i >= 0 && i < count:
          selections[i] = value;
          break;
      }
    }

    return result with { Dimensions = [.. ranks.Zip(selections, static (rank, selection) => new GimpBrushPipeDimension(rank, selection)).Take(count)] };
  }

  /// <summary>The words as GIMP writes them.</summary>
  public override string ToString() {
    var result = new StringBuilder();
    result.Append(CultureInfo.InvariantCulture, $"ncells:{this.CellCount} cellwidth:{this.CellWidth} cellheight:{this.CellHeight} ");
    result.Append(CultureInfo.InvariantCulture, $"step:{this.Step} dim:{this.Dimensions.Count} cols:{this.Columns} rows:{this.Rows} placement:{this.Placement}");
    for (var i = 0; i < this.Dimensions.Count; ++i)
      result.Append(CultureInfo.InvariantCulture, $" rank{i}:{this.Dimensions[i].Rank} sel{i}:{this.Dimensions[i].Selection}");

    return result.ToString();
  }

  /// <summary>The whole number a text starts with, 0 where there is none, as C's <c>atoi</c> has it.</summary>
  private static int _Number(string text) {
    var negative = text.StartsWith('-');
    var value = 0L;
    foreach (var digit in text.AsSpan(negative || text.StartsWith('+') ? 1 : 0)) {
      if (!char.IsAsciiDigit(digit))
        break;

      value = Math.Min(value * 10 + digit - '0', int.MaxValue);
    }

    return (int)(negative ? -value : value);
  }
}
