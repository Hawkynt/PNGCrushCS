namespace FileFormat.Embroidery;

/// <summary>A thread a stitch list names for one of its colour blocks.</summary>
/// <param name="Color">The thread colour, packed 0xRRGGBB.</param>
/// <param name="Description">The thread's name, possibly empty.</param>
/// <param name="Catalog">The maker's catalogue number, possibly empty.</param>
/// <param name="Brand">The maker, possibly empty.</param>
/// <param name="Chart">The thread chart (maker or range) it comes from, possibly empty; pyembroidery keeps it apart from the brand.</param>
public sealed record EmbroideryThread(int Color, string Description = "", string Catalog = "", string Brand = "", string Chart = "");
