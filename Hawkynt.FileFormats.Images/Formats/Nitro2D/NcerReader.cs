using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Nitro2D;

/// <summary>Reads NCER cell banks, LZ-compressed ones included.</summary>
public static class NcerReader {

  private const int _CEBK_HEADER = 0x18;

  /// <summary>Reads the file and the <c>.ncgr</c> and <c>.nclr</c> of the same name beside it, when they are there.</summary>
  public static NcerFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var result = FromSpan(File.ReadAllBytes(file.FullName));
    NcgrFile? character = null;
    if (NitroG2d.ReadSibling(file, ".ncgr") is { } chars)
      try {
        character = NcgrReader.FromSpan(chars);
      } catch (InvalidDataException) {
      }

    var palette = NitroG2d.ReadSibling(file, ".nclr") is { } colors ? NcgrReader._TryPalette(colors) : null;
    return result with { Character = character, Palette = palette };
  }

  public static NcerFile FromSpan(ReadOnlySpan<byte> data) {
    var file = NitroG2d.Open(data, NcerFile.Magic);
    var (start, length) = NitroG2d.RequireSection(file, "CEBK", _CEBK_HEADER);
    var bank = file.AsSpan(start, length);

    var count = BinaryPrimitives.ReadUInt16LittleEndian(bank);
    var attributes = BinaryPrimitives.ReadUInt16LittleEndian(bank[2..]);
    long cells = BinaryPrimitives.ReadUInt32LittleEndian(bank[4..]);
    var mapping = BinaryPrimitives.ReadUInt32LittleEndian(bank[8..]);
    var transfer = BinaryPrimitives.ReadUInt32LittleEndian(bank[12..]);
    if (mapping > 4)
      throw new InvalidDataException($"Mapping mode {mapping} is not one of 0–4.");

    var cellSize = (attributes & 1) != 0 ? 16 : 8;
    var oam = cells + (long)count * cellSize;
    if (cells < 0 || oam > length)
      throw new InvalidDataException($"{count} cells do not fit the CEBK section.");

    var bases = new int[count];
    if (transfer != 0 && transfer != 0xFFFFFFFF) {
      if (transfer + 8L > length)
        throw new InvalidDataException("The VRAM transfer table lies outside the CEBK section.");

      long table = transfer + BinaryPrimitives.ReadUInt32LittleEndian(bank[(int)(transfer + 4)..]);
      if (table + count * 8L > length)
        throw new InvalidDataException("The VRAM transfer table runs past the CEBK section.");

      var boundary = mapping == 4 ? 32 : 32 << (int)mapping;
      for (var i = 0; i < count; ++i)
        bases[i] = (int)(BinaryPrimitives.ReadUInt32LittleEndian(bank[(int)(table + i * 8)..]) / boundary);
    }

    var result = new NcerCell[count];
    for (var i = 0; i < count; ++i) {
      var entry = bank[(int)(cells + i * cellSize)..];
      var objCount = BinaryPrimitives.ReadUInt16LittleEndian(entry);
      var cellAttributes = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
      long at = oam + BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
      if (at + objCount * 6L > length)
        throw new InvalidDataException($"The OBJs of cell {i} run past the CEBK section.");

      var objs = new NcerObj[objCount];
      for (var o = 0; o < objCount; ++o) {
        var attr = bank[(int)(at + o * 6)..];
        objs[o] = new(
          BinaryPrimitives.ReadUInt16LittleEndian(attr),
          BinaryPrimitives.ReadUInt16LittleEndian(attr[2..]),
          BinaryPrimitives.ReadUInt16LittleEndian(attr[4..]));
      }

      (short, short, short, short)? bounds = cellSize == 16
        ? (BinaryPrimitives.ReadInt16LittleEndian(entry[8..]), BinaryPrimitives.ReadInt16LittleEndian(entry[10..]),
          BinaryPrimitives.ReadInt16LittleEndian(entry[12..]), BinaryPrimitives.ReadInt16LittleEndian(entry[14..]))
        : null;
      result[i] = new(objs, cellAttributes, bounds, bases[i]);
    }

    return new() {
      Version = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(6)),
      Cells = result,
      BankAttributes = attributes,
      MappingMode = (int)mapping,
      Labels = _Labels(file),
    };
  }

  // LABL: offsets into the names that follow them; as nitrogfx does, the offsets end at the first word larger than the section.
  private static string[] _Labels(byte[] file) {
    if (NitroG2d.FindSection(file, "LABL") is not { } labl)
      return [];

    var body = file.AsSpan(labl.Start, labl.Length);
    var offsets = new List<uint>();
    for (var at = 0; at + 4 <= body.Length; at += 4) {
      var value = BinaryPrimitives.ReadUInt32LittleEndian(body[at..]);
      if (value > body.Length)
        break;

      offsets.Add(value);
    }

    var names = new List<string>();
    var strings = offsets.Count * 4;
    foreach (var offset in offsets) {
      var start = strings + offset;
      if (start >= body.Length)
        break;

      var end = body[(int)start..].IndexOf((byte)0);
      if (end < 0)
        break;

      names.Add(Encoding.ASCII.GetString(body.Slice((int)start, end)));
    }

    return [.. names];
  }
}
