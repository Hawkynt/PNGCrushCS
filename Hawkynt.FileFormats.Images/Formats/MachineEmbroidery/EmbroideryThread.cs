namespace FileFormat.MachineEmbroidery;

/// <summary>A thread a design names.</summary>
/// <param name="Color">The thread colour, packed 0xRRGGBB.</param>
/// <param name="Description">The thread's name, possibly empty.</param>
/// <param name="Catalog">The maker's catalogue number, possibly empty.</param>
/// <param name="Brand">The thread maker, possibly empty.</param>
public sealed record EmbroideryThread(int Color, string Description = "", string Catalog = "", string Brand = "");
