using System;
using System.Globalization;

namespace FileFormat.SrtmHgt;

/// <summary>The degree square a tile covers, named by its south-west corner as in <c>N43W080</c>.</summary>
/// <param name="South">Latitude of the southern edge in whole degrees, -99 to 99.</param>
/// <param name="West">Longitude of the western edge in whole degrees, -999 to 999.</param>
public readonly record struct SrtmHgtTile(int South, int West) {

  /// <summary>How many characters a tile's name has.</summary>
  internal const int NameLength = 7;

  /// <summary>Reads the tile a file name opens with; whatever follows it has to start with a dot.</summary>
  public static SrtmHgtTile? FromFileName(ReadOnlySpan<char> name) {
    if (name.Length < NameLength || name.Length > NameLength && name[NameLength] != '.')
      return null;

    if (_Sign(name[0], 'N', 'S') is not { } north || _Sign(name[3], 'E', 'W') is not { } east)
      return null;

    return int.TryParse(name[1..3], NumberStyles.None, CultureInfo.InvariantCulture, out var latitude)
      && int.TryParse(name[4..7], NumberStyles.None, CultureInfo.InvariantCulture, out var longitude)
      ? new(latitude * north, longitude * east)
      : null;
  }

  private static int? _Sign(char letter, char positive, char negative) {
    letter = char.ToUpperInvariant(letter);
    return letter == positive ? 1 : letter == negative ? -1 : null;
  }

  /// <summary>The name a file of this tile goes by, without an extension.</summary>
  public override string ToString()
    => string.Create(CultureInfo.InvariantCulture, $"{(this.South < 0 ? 'S' : 'N')}{Math.Abs(this.South):00}{(this.West < 0 ? 'W' : 'E')}{Math.Abs(this.West):000}");
}
