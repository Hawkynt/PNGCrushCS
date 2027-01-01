using System.Linq;
using FileFormat.TextMode;

namespace FileFormat.AnsiArt;

/// <summary>One picture of an animation, as large as the screen.</summary>
/// <param name="Cells">Character, two of 16 colours and blinking of every cell, row by row.</param>
/// <param name="TrueColors">The colours of 24 bits that cells have instead of those of 16, or null where the picture has none.</param>
public sealed record AnsiArtPicture(TextCell[] Cells, AnsiArtColors[]? TrueColors = null) {

  internal static AnsiArtPicture Of(AnsiArtCell[] cells) => new(
    [.. cells.Select(static c => c.Text)],
    cells.Any(static c => c.Colors != default) ? [.. cells.Select(static c => c.Colors)] : null);

  /// <summary>Whether another picture of the same size looks the same. Nobody sees the colour of a blank.</summary>
  internal bool ShowsTheSame(AnsiArtPicture other) {
    for (var i = 0; i < this.Cells.Length; ++i)
      if (_Seen(this, i) != _Seen(other, i))
        return false;

    return true;
  }

  private static AnsiArtCell _Seen(AnsiArtPicture picture, int index) {
    var (cell, colors) = (picture.Cells[index], picture.TrueColors?[index] ?? default);
    return cell.CodePoint == ' ' ? new(cell with { Foreground = 0 }, colors with { Letter = null }) : new(cell, colors);
  }
}
