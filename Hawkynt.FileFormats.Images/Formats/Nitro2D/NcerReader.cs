using System;
using System.Buffers.Binary;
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
    var stem = NcerFile.CompanionTarget(file);
    NcgrFile? character = null;
    if (NitroG2d.ReadSibling(stem, ".ncgr") is { } chars)
      try {
        character = NcgrReader.FromSpan(chars);
      } catch (InvalidDataException) {
      }

    var palette = NitroG2d.ReadSibling(stem, ".nclr") is { } colors ? NcgrReader._TryPalette(colors) : null;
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
    var strings = BinaryPrimitives.ReadUInt32LittleEndian(bank[16..]);
    var extended = BinaryPrimitives.ReadUInt32LittleEndian(bank[20..]);
    if (mapping > 4)
      throw new InvalidDataException($"Mapping mode {mapping} is not one of 0–4.");

    var cellSize = (attributes & 1) != 0 ? 16 : 8;
    var oam = cells + (long)count * cellSize;
    if (count != 0 && cells < _CEBK_HEADER || oam > length)
      throw new InvalidDataException($"{count} cells do not fit the CEBK section.");

    NcerVramTransfer? vramTransfer = null;
    if (transfer != 0 && transfer != 0xFFFFFFFF) {
      if (transfer + 8L > length)
        throw new InvalidDataException("The VRAM transfer table lies outside the CEBK section.");

      long table = transfer + BinaryPrimitives.ReadUInt32LittleEndian(bank[(int)(transfer + 4)..]);
      if (table + count * 8L > length)
        throw new InvalidDataException("The VRAM transfer table runs past the CEBK section.");

      var entries = new NcerVramTransferEntry[count];
      for (var i = 0; i < count; ++i) {
        var entry = bank[(int)(table + i * 8)..];
        entries[i] = new(BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]));
      }

      vramTransfer = new(BinaryPrimitives.ReadUInt32LittleEndian(bank[(int)transfer..]), entries);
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
      var characterBase = vramTransfer == null ? 0
        : (int)(vramTransfer.Entries[i].SourceOffset / NcerFile.CharacterBoundary((int)mapping));
      result[i] = new(objs, cellAttributes, bounds, characterBase);
    }

    var runtimeStrings = _BankData(bank, strings, transfer, extended);
    var extension = _BankData(bank, extended, transfer, strings);
    var userAttributes = _UserAttributes(extension, count, out var extensionBytes);
    var labelSection = NitroG2d.FindSection(file, "LABL");
    var (labels, labelPadded) = labelSection is { } labl
      ? _Labels(file.AsSpan(labl.Start, labl.Length), count) : (Array.Empty<string>(), false);
    return new() {
      Version = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(6)),
      Cells = result,
      BankAttributes = attributes,
      MappingMode = (int)mapping,
      Labels = labels,
      HasLabelSection = labelSection != null,
      VramTransfer = vramTransfer,
      UseNullTransferSentinel = transfer == uint.MaxValue,
      RuntimeStringBank = runtimeStrings.IsEmpty ? null : runtimeStrings.ToArray(),
      UserAttributes = userAttributes,
      UnknownCellExtension = extensionBytes == extension.Length ? null : extension[extensionBytes..].ToArray(),
      UserExtension = NitroG2d.FindSection(file, "UEXT") is { } user ? file.AsSpan(user.Start, user.Length).ToArray() : null,
      LegacySectionLengths = NitroG2d.UsesLegacySectionLengths(file),
      PadCellBank = length % 4 == 0,
      PadLabelSection = labelPadded,
      Compression = data[0] is 0x10 or 0x11 ? (NcerCompression)data[0] : NcerCompression.None,
    };
  }

  private static ReadOnlySpan<byte> _BankData(ReadOnlySpan<byte> bank, uint start, uint other, uint last) {
    if (start == 0 || start == uint.MaxValue)
      return [];

    if (start < _CEBK_HEADER || start > bank.Length)
      throw new InvalidDataException("A CEBK extension offset lies outside the cell bank.");

    var end = (uint)bank.Length;
    if (other > start)
      end = Math.Min(end, other);

    if (last > start)
      end = Math.Min(end, last);

    return bank[(int)start..(int)end];
  }

  private static uint[][]? _UserAttributes(ReadOnlySpan<byte> extension, int cells, out int used) {
    used = 0;
    if (!extension.StartsWith("TACU"u8))
      return null;

    if (extension.Length < 16)
      throw new InvalidDataException("The UCAT record ends inside its header.");

    var size = BinaryPrimitives.ReadUInt32LittleEndian(extension[4..]);
    if (size < 16 || size > extension.Length)
      throw new InvalidDataException("The UCAT record has an invalid length.");

    var data = extension[8..(int)size];
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var words = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var table = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (count != cells || table + 4L * count > data.Length)
      throw new InvalidDataException("The UCAT table does not fit the cell bank.");

    // The total allocation may not exceed the sum of the actual attribute storage and pointers.
    if ((long)count * words * sizeof(uint) > data.Length)
      throw new InvalidDataException("The UCAT attribute arrays do not fit their record.");

    var result = new uint[count][];
    for (var i = 0; i < count; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data[((int)table + i * 4)..]);
      if (offset + 4L * words > data.Length)
        throw new InvalidDataException($"The UCAT attributes of cell {i} lie outside their record.");

      var values = new uint[words];
      for (var j = 0; j < words; ++j)
        values[j] = BinaryPrimitives.ReadUInt32LittleEndian(data[((int)offset + j * 4)..]);

      result[i] = values;
    }

    used = (int)size;
    return result;
  }

  private static (string[] Names, bool Padded) _Labels(ReadOnlySpan<byte> body, int cells) {
    // Names normally correspond to cells. Check that layout first so empty names are not mistaken for offsets.
    if (cells > 0 && _TryLabels(body, cells, out var labels, out var remaining) && remaining is >= 0 and <= 3)
      return (labels, remaining > 0);

    var count = 0;
    while ((count + 1L) * 4 < body.Length) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(body[(count * 4)..]);
      if ((count + 1L) * 4 + offset >= body.Length)
        break;

      ++count;
    }

    return _TryLabels(body, count, out labels, out remaining) ? (labels, remaining is > 0 and <= 3) : ([], false);
  }

  private static bool _TryLabels(ReadOnlySpan<byte> body, int count, out string[] labels, out int remaining) {
    labels = [];
    remaining = body.Length;
    if (count * 4L >= body.Length)
      return count == 0 && body.IsEmpty;

    var strings = body[(count * 4)..];
    var names = new string[count];
    var endOfNames = 0;
    for (var i = 0; i < count; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(body[(i * 4)..]);
      if (offset >= strings.Length || i == 0 && offset != 0)
        return false;

      var value = strings[(int)offset..];
      var end = value.IndexOf((byte)0);
      if (end < 0)
        return false;

      names[i] = Encoding.Latin1.GetString(value[..end]);
      endOfNames = Math.Max(endOfNames, (int)offset + end + 1);
    }

    labels = names;
    remaining = strings.Length - endOfNames;
    return true;
  }
}
