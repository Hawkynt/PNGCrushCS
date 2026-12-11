namespace FileFormat.Dst;

/// <summary>A thread named by a <c>TC:</c> line of an extended DST header.</summary>
/// <param name="Color">The thread colour, packed 0xRRGGBB.</param>
/// <param name="Description">The thread's name, possibly empty.</param>
/// <param name="Catalog">The maker's catalogue number, possibly empty.</param>
public sealed record DstThread(int Color, string Description = "", string Catalog = "");
