using System.Collections.Generic;
using FileFormat.Dst;

namespace FileFormat.Hus;

/// <summary>The 29 Husqvarna Viking threads a HUS names its colours by.</summary>
/// <remarks>
/// Copied exactly, in order, with names and catalogue numbers, from pyembroidery's
/// <c>EmbThreadHus.py</c> (MIT). A HUS stores only an index into this chart.
/// </remarks>
internal static class HusThreadChart {

  /// <summary>The chart, indexed by the 16-bit value a HUS stores per colour.</summary>
  public static readonly DstThread[] Threads = [
    new(0x000000, "Black", "026"),
    new(0x0000E7, "Blue", "005"),
    new(0x00C600, "Green", "002"),
    new(0xFF0000, "Red", "014"),
    new(0x840084, "Purple", "008"),
    new(0xFFFF00, "Yellow", "020"),
    new(0x848484, "Grey", "024"),
    new(0x8484E7, "Light Blue", "006"),
    new(0x00FF84, "Light Green", "003"),
    new(0xFF7B31, "Orange", "017"),
    new(0xFF8CA5, "Pink", "011"),
    new(0x845200, "Brown", "028"),
    new(0xFFFFFF, "White", "022"),
    new(0x000084, "Dark Blue", "004"),
    new(0x008400, "Dark Green", "001"),
    new(0x7B0000, "Dark Red", "013"),
    new(0xFF6384, "Light Red", "015"),
    new(0x522952, "Dark Purple", "007"),
    new(0xFF00FF, "Light Purple", "009"),
    new(0xFFDE00, "Dark Yellow", "019"),
    new(0xFFFF9C, "Light Yellow", "021"),
    new(0x525252, "Dark Grey", "025"),
    new(0xD6D6D6, "Light Grey", "023"),
    new(0xFF5208, "Dark Orange", "016"),
    new(0xFF9C5A, "Light Orange", "018"),
    new(0xFF52B5, "Dark Pink", "010"),
    new(0xFFC6DE, "Light Pink", "012"),
    new(0x523100, "Dark Brown", "027"),
    new(0xB5A584, "Light Brown", "029"),
  ];

  /// <summary>The chart's colours alone, packed 0xRRGGBB.</summary>
  public static readonly IReadOnlyList<int> Colors = System.Array.ConvertAll(Threads, static t => t.Color);
}
