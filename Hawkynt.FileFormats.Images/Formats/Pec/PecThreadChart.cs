namespace FileFormat.Pec;

/// <summary>The Brother thread chart a PEC section indexes its colour blocks into.</summary>
/// <remarks>
/// Copied exactly from pyembroidery 1.5.1 <c>EmbThreadPec.py</c> (MIT). Entry 0 has no thread in
/// pyembroidery's chart; it is kept here as an unnamed black one. A colour index is taken modulo
/// <see cref="Count"/>.
/// </remarks>
internal static class PecThreadChart {

  /// <summary>How many entries the chart has.</summary>
  public const int Count = 65;

  /// <summary>Packed 0xRRGGBB.</summary>
  public static readonly int[] Colors = [
    0x000000, 0x0E1F7C, 0x0A55A3, 0x008777, 0x4B6BAF, 0xED171F, 0xD15C00, 0x913697,
    0xE49ACB, 0x915FAC, 0x9ED67D, 0xE8A900, 0xFEBA35, 0xFFFF00, 0x70BC1F, 0xBA9800,
    0xA8A8A8, 0x7D6F00, 0xFFFFB3, 0x4F5556, 0x000000, 0x0B3D91, 0x770176, 0x293133,
    0x2A1301, 0xF64A8A, 0xB27624, 0xFCBBC5, 0xFE370F, 0xF0F0F0, 0x6A1C8A, 0xA8DDC4,
    0x2584BB, 0xFEB343, 0xFFF36B, 0xD0A660, 0xD15400, 0x66BA49, 0x134A46, 0x878787,
    0xD8CCC6, 0x435607, 0xFDD9DE, 0xF993BC, 0x003822, 0xB2AFD4, 0x686AB0, 0xEFE3B9,
    0xF73866, 0xB54B64, 0x132B1A, 0xC70156, 0xFE9E32, 0xA8DEEB, 0x00673E, 0x4E2990,
    0x2F7E20, 0xFFCCCC, 0xFFD911, 0x095BA6, 0xF0F970, 0xE3F35B, 0xFF9900, 0xFFF08D,
    0xFFC8C8,
  ];

  /// <summary>The thread names.</summary>
  public static readonly string[] Names = [
    "",
    "Prussian Blue",
    "Blue",
    "Teal Green",
    "Cornflower Blue",
    "Red",
    "Reddish Brown",
    "Magenta",
    "Light Lilac",
    "Lilac",
    "Mint Green",
    "Deep Gold",
    "Orange",
    "Yellow",
    "Lime Green",
    "Brass",
    "Silver",
    "Russet Brown",
    "Cream Brown",
    "Pewter",
    "Black",
    "Ultramarine",
    "Royal Purple",
    "Dark Gray",
    "Dark Brown",
    "Deep Rose",
    "Light Brown",
    "Salmon Pink",
    "Vermilion",
    "White",
    "Violet",
    "Seacrest",
    "Sky Blue",
    "Pumpkin",
    "Cream Yellow",
    "Khaki",
    "Clay Brown",
    "Leaf Green",
    "Peacock Blue",
    "Gray",
    "Warm Gray",
    "Dark Olive",
    "Flesh Pink",
    "Pink",
    "Deep Green",
    "Lavender",
    "Wisteria Violet",
    "Beige",
    "Carmine",
    "Amber Red",
    "Olive Green",
    "Dark Fuchsia",
    "Tangerine",
    "Light Blue",
    "Emerald Green",
    "Purple",
    "Moss Green",
    "Flesh Pink",
    "Harvest Gold",
    "Electric Blue",
    "Lemon Yellow",
    "Fresh Green",
    "Orange",
    "Cream Yellow",
    "Applique",
  ];
}
