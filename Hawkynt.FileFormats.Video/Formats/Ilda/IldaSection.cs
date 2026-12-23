using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ilda;

/// <summary>The fixed header of an ILDA IDTF section (revision 011).</summary>
internal readonly record struct IldaSection(byte Format, ushort Count, ushort Number, ushort Total, byte Projector, int RecordSize) {

  internal const int HeaderSize = 32;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("ILDA");
  internal bool IsPalette => this.Format == 2;
  internal bool IsTerminal => this.Count == 0;
  internal int Length => HeaderSize + this.Count * this.RecordSize;
  internal int StatusOffset => this.Format is 0 or 4 ? 6 : 4;
  internal bool IsTrueColor => this.Format is 4 or 5;

  internal static byte? RasterFormat(string? codecId) => codecId switch {
    "ILDA/0" => 0, "ILDA/1" => 1, "ILDA/4" => 4, "ILDA/5" => 5, _ => null,
  };

  internal static void WriteHeader(Span<byte> data, byte format, ushort count, ushort number, ushort total, byte projector) {
    var header = data[..HeaderSize];
    header.Clear();
    "ILDA"u8.CopyTo(header);
    header[7] = format;
    BinaryPrimitives.WriteUInt16BigEndian(header[24..], count);
    BinaryPrimitives.WriteUInt16BigEndian(header[26..], number);
    BinaryPrimitives.WriteUInt16BigEndian(header[28..], total);
    header[30] = projector;
  }

  internal static IldaSection Read(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data[..4].SequenceEqual("ILDA"u8))
      throw new InvalidDataException("ILDA section header is truncated or has no ILDA signature.");

    var format = data[7];
    var size = format switch {
      0 or 5 => 8,
      1 => 6,
      2 => 3,
      4 => 10,
      _ => throw new NotSupportedException($"ILDA format {format} is not defined by revision 011."),
    };
    var count = BinaryPrimitives.ReadUInt16BigEndian(data[24..]);
    if (format == 2 && count is < 2 or > 256)
      throw new InvalidDataException($"ILDA palette has {count} entries; expected 2 through 256.");

    var section = new IldaSection(format, count, BinaryPrimitives.ReadUInt16BigEndian(data[26..]),
      BinaryPrimitives.ReadUInt16BigEndian(data[28..]), data[30], size);
    if (section.Length > data.Length)
      throw new InvalidDataException($"ILDA format {format} section has {count} records but is truncated.");
    return section;
  }

  internal static IldaSection ReadPacket(ReadOnlySpan<byte> data) {
    var section = Read(data);
    if (section.IsTerminal || section.Length != data.Length)
      throw new InvalidDataException("An ILDA packet must contain exactly one nonterminal section.");
    return section;
  }
}
