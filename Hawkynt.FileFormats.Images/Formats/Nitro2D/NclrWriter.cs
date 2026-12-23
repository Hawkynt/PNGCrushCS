using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace FileFormat.Nitro2D;

/// <summary>Writes NCLR palettes: a PLTT section, and a PCMP section when the palette lists its palette numbers.</summary>
public static class NclrWriter {

  public static byte[] ToBytes(NclrFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.BitDepth is not (4 or 8))
      throw new ArgumentException($"A palette is for 4- or 8-bit graphics, not {file.BitDepth}-bit.", nameof(file));

    var colors = file.Colors ?? [];
    if (colors.Length > NclrFile.MaxColors)
      throw new ArgumentException($"A palette holds at most {NclrFile.MaxColors} colours.", nameof(file));

    var stored = colors;
    if (file.PaletteIds is { } ids) {
      var perPalette = 1 << file.BitDepth;
      stored = new ushort[ids.Length * perPalette];
      for (var i = 0; i < ids.Length; ++i) {
        var from = ids[i] * perPalette;
        if (from < colors.Length)
          Array.Copy(colors, from, stored, i * perPalette, Math.Min(perPalette, colors.Length - from));
      }
    }

    var pltt = new byte[0x10 + stored.Length * 2];
    BinaryPrimitives.WriteUInt32LittleEndian(pltt, file.BitDepth == 4 ? 3u : 4u);
    BinaryPrimitives.WriteUInt32LittleEndian(pltt.AsSpan(4), file.Extended ? 1u : 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(pltt.AsSpan(8), file.StoredDataSize ?? (uint)(stored.Length * 2));
    BinaryPrimitives.WriteUInt32LittleEndian(pltt.AsSpan(12), 0x10);
    for (var i = 0; i < stored.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(pltt.AsSpan(0x10 + i * 2), stored[i]);

    var sections = new List<(string, byte[])> { ("PLTT", pltt) };
    if (file.PaletteIds is { } list) {
      var pcmp = new byte[8 + list.Length * 2];
      BinaryPrimitives.WriteUInt16LittleEndian(pcmp, (ushort)list.Length);
      BinaryPrimitives.WriteUInt16LittleEndian(pcmp.AsSpan(2), 0xBEEF);
      BinaryPrimitives.WriteUInt32LittleEndian(pcmp.AsSpan(4), 8);
      for (var i = 0; i < list.Length; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(pcmp.AsSpan(8 + i * 2), list[i]);

      sections.Add(("PCMP", pcmp));
    }

    return NitroG2d.Build(NclrFile.Magic, file.Version, sections);
  }
}
