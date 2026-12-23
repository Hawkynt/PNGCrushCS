namespace FileFormat.Nsbtx;

/// <summary>One named palette of a TEX0 block: where its BGR555 colours start in the palette data.</summary>
/// <remarks>
/// The file stores no palette lengths, and a compressed 4x4 texture addresses colours relative to
/// the palette's start anyway, so palettes are kept as offsets into <see cref="NsbtxFile.PaletteData"/>.
/// </remarks>
public sealed record NsbtxPalette {

  /// <summary>The name, up to 16 ASCII characters.</summary>
  public string Name { get; init; } = "";

  /// <summary>Byte offset of the first colour in <see cref="NsbtxFile.PaletteData"/>, a multiple of 8.</summary>
  public int Offset { get; init; }

  /// <summary>The second half-word of the palette's info entry (bit 0 is set for 4-colour palettes), kept as stored.</summary>
  public ushort Flags { get; init; }
}
