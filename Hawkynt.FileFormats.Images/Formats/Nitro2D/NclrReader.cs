using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Nitro2D;

/// <summary>Reads NCLR palettes, LZ-compressed ones included.</summary>
public static class NclrReader {

  private const int _PLTT_HEADER = 0x10;
  private const int _PCMP_HEADER = 0x08;

  public static NclrFile FromSpan(ReadOnlySpan<byte> data) {
    var file = NitroG2d.Open(data, NclrFile.Magic);
    var (start, length) = NitroG2d.RequireSection(file, "PLTT", _PLTT_HEADER);
    var body = file.AsSpan(start, length);

    var depthCode = BinaryPrimitives.ReadUInt32LittleEndian(body);
    var depth = depthCode switch {
      3 => 4,
      4 => 8,
      _ => throw new InvalidDataException($"Palette depth code {depthCode} is neither 3 (4-bit) nor 4 (8-bit)."),
    };

    var extended = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]) != 0;
    var sizeField = BinaryPrimitives.ReadUInt32LittleEndian(body[8..]);
    long size = sizeField;
    long offset = BinaryPrimitives.ReadUInt32LittleEndian(body[12..]);
    if (offset < _PLTT_HEADER || offset > length)
      throw new InvalidDataException($"The colours start at {offset}, outside the PLTT section.");

    // Some files store 0x200 minus the size; the section length is the one to trust then, as nitrogfx does.
    var available = length - offset;
    if (size > available)
      size = 0x200 - size is var inverted && inverted >= 0 && inverted <= available ? inverted : available;

    var stored = new ushort[size / 2];
    for (var i = 0; i < stored.Length; ++i)
      stored[i] = BinaryPrimitives.ReadUInt16LittleEndian(body[(int)(offset + i * 2)..]);

    ushort[]? ids = null;
    var colors = stored;
    if (NitroG2d.FindSection(file, "PCMP") is { } pcmp && pcmp.Length >= _PCMP_HEADER) {
      var p = file.AsSpan(pcmp.Start, pcmp.Length);
      var count = BinaryPrimitives.ReadUInt16LittleEndian(p);
      long table = BinaryPrimitives.ReadUInt32LittleEndian(p[4..]);
      if (table + count * 2L > pcmp.Length)
        throw new InvalidDataException("The PCMP palette list runs past its section.");

      var perPalette = 1 << depth;
      ids = new ushort[count];
      var slots = depth == 4 || extended ? 16 : 1;
      colors = new ushort[slots * perPalette];
      for (var i = 0; i < count; ++i) {
        ids[i] = BinaryPrimitives.ReadUInt16LittleEndian(p[(int)(table + i * 2)..]);
        if (ids[i] >= slots)
          throw new InvalidDataException($"PCMP names palette {ids[i]}, beyond the {slots} there are.");

        var from = i * perPalette;
        var take = Math.Max(0, Math.Min(perPalette, stored.Length - from));
        Array.Copy(stored, from, colors, ids[i] * perPalette, take);
      }
    }

    return new() {
      Version = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(6)),
      BitDepth = depth,
      Extended = extended,
      Colors = colors,
      PaletteIds = ids,
      StoredDataSize = sizeField == stored.Length * 2 ? null : sizeField,
    };
  }
}
