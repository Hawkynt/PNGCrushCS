using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace FileFormat.Nitro2D;

/// <summary>Writes NITRO-System cell banks and their character and palette companions.</summary>
public static class NcerWriter {

  public static byte[] ToBytes(NcerFile file) {
    ArgumentNullException.ThrowIfNull(file);
    List<(string Name, byte[] Body)> sections = [("CEBK", _CellBank(file))];
    if (file.Labels.Count != 0 || file.HasLabelSection)
      sections.Add(("LABL", _Labels(file.Labels, file.PadLabelSection)));

    if (file.UserExtension is { } extension)
      sections.Add(("UEXT", extension));

    var bytes = NitroG2d.Build(NcerFile.Magic, file.Version, sections, padSections: false,
      legacySectionLengths: file.LegacySectionLengths);
    return file.Compression switch {
      NcerCompression.None => bytes,
      NcerCompression.Lz10 => Lz.Compress10(bytes),
      NcerCompression.Lz11 => Lz.Compress11(bytes),
      _ => throw new ArgumentOutOfRangeException(nameof(file), file.Compression, "Unknown NCER compression."),
    };
  }

  public static void WriteCompanions(NcerFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    var stem = NcerFile.CompanionTarget(target);
    var characters = file.Character is { } character ? NcgrWriter.ToBytes(character) : null;
    var colors = file.Palette is { } palette ? NclrWriter.ToBytes(palette) : null;
    if (characters != null)
      File.WriteAllBytes(Path.ChangeExtension(stem.FullName, ".ncgr"), characters);

    if (colors != null)
      File.WriteAllBytes(Path.ChangeExtension(stem.FullName, ".nclr"), colors);
  }

  private static byte[] _CellBank(NcerFile file) {
    const int headerSize = 24;
    var cells = file.Cells;
    var transfer = file.VramTransfer;
    if (cells.Count > ushort.MaxValue || file.MappingMode is < 0 or > 4)
      throw new ArgumentException("The cell count and mapping mode must fit a NITRO cell bank.", nameof(file));

    if (transfer != null && transfer.Entries.Count != cells.Count)
      throw new ArgumentException("The VRAM transfer table must have one entry per cell.", nameof(file));

    var hasBounds = (file.BankAttributes & 1) != 0;
    var cellSize = hasBounds ? 16 : 8;
    var oamStart = headerSize + cells.Count * cellSize;
    var oamEnd = oamStart;
    foreach (var cell in cells) {
      if (cell.Objs.Count > ushort.MaxValue || cell.Bounds.HasValue != hasBounds)
        throw new ArgumentException("The OBJ count and bounds must match the cell bank layout.", nameof(file));

      if (transfer == null && cell.CharacterBase != 0)
        throw new ArgumentException("A cell with a character base requires a VRAM transfer table.", nameof(file));

      oamEnd = checked(oamEnd + cell.Objs.Count * 6);
    }

    var transferStart = transfer != null ? _Aligned(oamEnd) : 0;
    var end = transfer != null ? checked(transferStart + 8 + cells.Count * 8) : oamEnd;
    var stringStart = file.RuntimeStringBank is { Length: > 0 } ? _Aligned(end) : 0;
    if (stringStart != 0)
      end = checked(stringStart + file.RuntimeStringBank!.Length);

    var attributes = _UserAttributes(file.UserAttributes, cells.Count);
    var opaque = file.UnknownCellExtension ?? [];
    var extensionStart = attributes.Length != 0 || opaque.Length != 0 ? _Aligned(end) : 0;
    if (extensionStart != 0)
      end = checked(extensionStart + attributes.Length + opaque.Length);

    var bank = new byte[file.PadCellBank ? _Aligned(end) : end];
    WriteUInt16LittleEndian(bank, (ushort)cells.Count);
    WriteUInt16LittleEndian(bank.AsSpan(2), file.BankAttributes);
    WriteUInt32LittleEndian(bank.AsSpan(4), headerSize);
    WriteUInt32LittleEndian(bank.AsSpan(8), (uint)file.MappingMode);
    WriteUInt32LittleEndian(bank.AsSpan(12), transfer == null && file.UseNullTransferSentinel ? uint.MaxValue : (uint)transferStart);
    WriteUInt32LittleEndian(bank.AsSpan(16), (uint)stringStart);
    WriteUInt32LittleEndian(bank.AsSpan(20), (uint)extensionStart);

    var oam = oamStart;
    for (var i = 0; i < cells.Count; ++i) {
      var cell = cells[i];
      var entry = bank.AsSpan(headerSize + i * cellSize, cellSize);
      WriteUInt16LittleEndian(entry, (ushort)cell.Objs.Count);
      WriteUInt16LittleEndian(entry[2..], cell.Attributes);
      WriteUInt32LittleEndian(entry[4..], (uint)(oam - oamStart));
      if (cell.Bounds is { } bounds) {
        WriteInt16LittleEndian(entry[8..], bounds.MaxX);
        WriteInt16LittleEndian(entry[10..], bounds.MaxY);
        WriteInt16LittleEndian(entry[12..], bounds.MinX);
        WriteInt16LittleEndian(entry[14..], bounds.MinY);
      }

      foreach (var obj in cell.Objs) {
        WriteUInt16LittleEndian(bank.AsSpan(oam), obj.Attribute0);
        WriteUInt16LittleEndian(bank.AsSpan(oam + 2), obj.Attribute1);
        WriteUInt16LittleEndian(bank.AsSpan(oam + 4), obj.Attribute2);
        oam += 6;
      }
    }

    if (transfer != null) {
      WriteUInt32LittleEndian(bank.AsSpan(transferStart), transfer.MaximumSize);
      WriteUInt32LittleEndian(bank.AsSpan(transferStart + 4), 8);
      var at = transferStart + 8;
      foreach (var entry in transfer.Entries) {
        WriteUInt32LittleEndian(bank.AsSpan(at), entry.SourceOffset);
        WriteUInt32LittleEndian(bank.AsSpan(at + 4), entry.Size);
        at += 8;
      }
    }

    if (stringStart != 0)
      file.RuntimeStringBank!.CopyTo(bank, stringStart);

    if (extensionStart != 0) {
      attributes.CopyTo(bank, extensionStart);
      opaque.CopyTo(bank, extensionStart + attributes.Length);
    }

    return bank;
  }

  private static byte[] _UserAttributes(IReadOnlyList<IReadOnlyList<uint>>? attributes, int cellCount) {
    if (attributes == null)
      return [];

    if (attributes.Count != cellCount)
      throw new ArgumentException("The UCAT record must have one entry per cell.", nameof(attributes));

    var words = cellCount == 0 ? 0 : attributes[0].Count;
    if (words > ushort.MaxValue)
      throw new ArgumentException("Each cell can have at most 65535 user attributes.", nameof(attributes));

    var data = new byte[checked(16 + cellCount * 4 * (words + 1))];
    "TACU"u8.CopyTo(data);
    WriteUInt32LittleEndian(data.AsSpan(4), (uint)data.Length);
    WriteUInt16LittleEndian(data.AsSpan(8), (ushort)cellCount);
    WriteUInt16LittleEndian(data.AsSpan(10), (ushort)words);
    WriteUInt32LittleEndian(data.AsSpan(12), 8);
    var at = 16 + cellCount * 4;
    for (var i = 0; i < cellCount; ++i) {
      var values = attributes[i];
      if (values.Count != words)
        throw new ArgumentException("Every cell must have the same number of user attributes.", nameof(attributes));

      WriteUInt32LittleEndian(data.AsSpan(16 + i * 4), (uint)(at - 8));
      foreach (var value in values) {
        WriteUInt32LittleEndian(data.AsSpan(at), value);
        at += 4;
      }
    }

    return data;
  }

  private static byte[] _Labels(IReadOnlyList<string> labels, bool pad) {
    var strings = checked(labels.Count * 4);
    var length = strings;
    foreach (var label in labels) {
      foreach (var character in label)
        if (character is '\0' or > '\u00FF')
          throw new ArgumentException("Cell labels must be NUL-free byte strings.", nameof(labels));

      length = checked(length + label.Length + 1);
    }

    var body = new byte[pad ? _Aligned(length) : length];
    var at = strings;
    for (var i = 0; i < labels.Count; ++i) {
      WriteUInt32LittleEndian(body.AsSpan(i * 4), (uint)(at - strings));
      at += Encoding.Latin1.GetBytes(labels[i], body.AsSpan(at)) + 1;
    }

    return body;
  }

  private static int _Aligned(int bytes) => checked(bytes + 3) & ~3;
}
