using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.BdfFont;
using FileFormat.Core;
using FileFormat.PcScreenFont;
using FileFormat.TexFont;
using FileFormat.UnifontHex;

namespace FileFormat.GrubFont;

/// <summary>Reads fonts of GRUB 2.</summary>
public static class GrubFontReader {

  internal const int SectionHeaderSize = 8;
  internal const int IndexEntrySize = 9;
  internal const int GlyphHeaderSize = 10;

  internal const int JoiningShift = 30;

  private const uint _CodePointMask = (1u << JoiningShift) - 1;

  private const byte _CompressionFlags = 0x07;

  /// <summary>Sheets up to this many bytes are drawn however short the file is.</summary>
  private const long _AlwaysAllowed = 1 << 24;

  /// <summary>Beyond that, how many bytes of sheet one byte of the file may ask for.</summary>
  /// <remarks>Of 14 fonts the most any asks for is 9.</remarks>
  private const long _MaximumExpansion = 256;

  internal static ReadOnlySpan<byte> Magic => "FILE\0\0\0\x04PFF2"u8;

  public static GrubFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GRUB font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static GrubFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static GrubFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GrubFontFile FromSpan(ReadOnlySpan<byte> data) {
    var sections = _ReadSections(data, out var start);
    var places = _ReadPlaces(data, sections, start);
    _SheetSize(places, data.Length);

    var glyphs = new GrubFontGlyph[places.Length];
    for (var i = 0; i < glyphs.Length; ++i) {
      var (code, box, advance, offset) = places[i];
      glyphs[i] = new() {
        CodePoint = (int)(code & _CodePointMask),
        Joining = (GrubFontJoining)(code >> JoiningShift),
        Box = box,
        AdvanceWidth = advance,
        Bitmap = box.IsEmpty ? [] : PackedRows.Unpack(data.Slice(offset, (int)PackedRows.Size(box.Width, box.Height)), box.Width, box.Height),
      };
    }

    return new() {
      Name = _Text(sections, "NAME"),
      Family = _Text(sections, "FAMI"),
      Weight = _Text(sections, "WEIG"),
      Slant = _Text(sections, "SLAN"),
      PointSize = _Number(sections, "PTSZ"),
      Ascent = _Number(sections, "ASCE"),
      Descent = _Number(sections, "DESC"),
      OtherSections = [.. sections.Where(static section => !_known.Contains(section.Name))],
      Glyphs = glyphs,
    };
  }

  internal static (int Width, int Height) ReadSheetSize(ReadOnlySpan<byte> data) {
    var sections = _ReadSections(data, out var start);
    return _SheetSize(_ReadPlaces(data, sections, start), data.Length);
  }

  /// <summary>The names the format defines.</summary>
  private static readonly HashSet<string> _known = ["FILE", "NAME", "FAMI", "WEIG", "SLAN", "PTSZ", "MAXW", "MAXH", "ASCE", "DESC", "CHIX", "DATA"];

  /// <summary>Whether a section has a meaning of its own here.</summary>
  internal static bool IsKnown(string name) => _known.Contains(name);

  /// <summary>Reads the sections in front of <c>DATA</c>, and where its contents start.</summary>
  private static List<GrubFontSection> _ReadSections(ReadOnlySpan<byte> data, out int start) {
    if (!data.StartsWith(Magic))
      throw new InvalidDataException("A GRUB font starts with a section FILE that holds PFF2.");

    var sections = new List<GrubFontSection>();
    var names = new HashSet<string> { "FILE" };
    for (var offset = Magic.Length; ;) {
      if (data.Length - offset < SectionHeaderSize)
        throw new InvalidDataException("The GRUB font ends before its section DATA.");

      var name = Encoding.Latin1.GetString(data.Slice(offset, 4));
      var length = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
      offset += SectionHeaderSize;
      if (name == "DATA") {
        start = offset;
        return sections;
      }

      if (length > data.Length - offset)
        throw new InvalidDataException($"Section {name} of the GRUB font is cut off.");
      if (!names.Add(name))
        throw new InvalidDataException($"The GRUB font has two sections {name}.");

      sections.Add(new(name, data.Slice(offset, (int)length).ToArray()));
      offset += (int)length;
    }
  }

  private static byte[]? _Find(List<GrubFontSection> sections, string name) {
    foreach (var section in sections)
      if (section.Name == name)
        return section.Data;

    return null;
  }

  private static string? _Text(List<GrubFontSection> sections, string name)
    => _Find(sections, name) is not { } data ? null : Encoding.UTF8.GetString(data is [.. var text, 0] ? text : data);

  private static int? _Number(List<GrubFontSection> sections, string name)
    => _Find(sections, name) switch {
      null => null,
      { Length: 2 } data => BinaryPrimitives.ReadUInt16BigEndian(data),
      var data => throw new InvalidDataException($"Section {name} of the GRUB font holds {data.Length} bytes instead of 2."),
    };

  /// <summary>Reads what the index and the heads of the glyphs state.</summary>
  private static (uint Code, BdfFontBox Box, int Advance, int Offset)[] _ReadPlaces(ReadOnlySpan<byte> data, List<GrubFontSection> sections, int start) {
    if (_Find(sections, "CHIX") is not { Length: > 0 } index || index.Length % IndexEntrySize != 0)
      throw new InvalidDataException("The GRUB font has no index of its characters, or a broken one.");

    var places = new (uint, BdfFontBox, int, int)[index.Length / IndexEntrySize];
    var total = 0L;
    for (var i = 0; i < places.Length; ++i) {
      var entry = index.AsSpan(i * IndexEntrySize, IndexEntrySize);
      var code = BinaryPrimitives.ReadUInt32BigEndian(entry);
      if ((code & _CodePointMask) > UnicodeNumbering.Last)
        throw new InvalidDataException($"The GRUB font has a character {code:X}, which is not in Unicode.");
      if ((entry[4] & _CompressionFlags) != 0)
        throw new InvalidDataException($"The glyph of {code:X4} is compressed, in a way the format never defined.");

      var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[5..]);
      if (offset < start || offset > data.Length - GlyphHeaderSize)
        throw new InvalidDataException($"The glyph of {code:X4} lies outside of the GRUB font.");

      var head = data.Slice((int)offset, GlyphHeaderSize);
      var box = new BdfFontBox(
        BinaryPrimitives.ReadUInt16BigEndian(head),
        BinaryPrimitives.ReadUInt16BigEndian(head[2..]),
        BinaryPrimitives.ReadInt16BigEndian(head[4..]),
        BinaryPrimitives.ReadInt16BigEndian(head[6..]));
      var size = PackedRows.Size(box.Width, box.Height);
      if (size > data.Length - offset - GlyphHeaderSize)
        throw new InvalidDataException($"The glyph of {code:X4} is cut off.");

      // Glyphs that overlap could make far more of a file than it holds.
      total += GlyphHeaderSize + size;
      if (total > data.Length - start)
        throw new InvalidDataException("The glyphs of the GRUB font take more bytes than there are.");

      places[i] = (code, box, BinaryPrimitives.ReadInt16BigEndian(head[8..]), (int)offset + GlyphHeaderSize);
    }

    return places;
  }

  /// <summary>How large the sheet is. Refuses one that is out of all proportion to the file.</summary>
  private static (int Width, int Height) _SheetSize((uint Code, BdfFontBox Box, int Advance, int Offset)[] places, int length) {
    var cell = TexBitmapFont.CellOf(places.Select(static place => place.Box));
    var (width, height) = ((long)cell.Width * Math.Min(places.Length, PcScreenFontFile.SheetColumns), (places.Length + PcScreenFontFile.SheetColumns - 1L) / PcScreenFontFile.SheetColumns * cell.Height);
    return width > int.MaxValue || height > int.MaxValue || width * height / 8 > Math.Max(_AlwaysAllowed, length * _MaximumExpansion)
      ? throw new InvalidDataException($"{places.Length} glyphs on a sheet of {width}x{height} are more than {length} bytes can describe.")
      : ((int)width, (int)height);
  }
}
