using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.OpenTypeCff;

namespace FileFormat.TrueType;

/// <summary>A font as the tables it is made of, whichever container it came in and whichever outlines it has.</summary>
/// <remarks>
/// Font collections, WOFF and WOFF2 all carry whole fonts and differ only in how they pack the tables. This is what
/// they have in common. Every table is kept as it is, including those that say nothing about outlines, so names,
/// characters, hints and layout survive from one container to the next.
/// </remarks>
public sealed record SfntFont {

  private const int _DirectoryStart = 12, _DirectoryRecord = 16;

  /// <summary>How many tables a font may have.</summary>
  internal const int MaxTables = 512;

  /// <summary>What the font states as its version: <c>0x00010000</c>, or one of the tags <c>true</c> and <c>OTTO</c>.</summary>
  public uint Version { get; init; } = TrueTypeFile.TrueTypeVersion;

  /// <summary>The tables, in the order their data is stored in. The directory of a font lists them by tag instead.</summary>
  public IReadOnlyList<SfntTable> Tables { get; init; } = [];

  /// <summary>How many glyphs the font holds, from <c>maxp</c>.</summary>
  public int GlyphCount {
    get {
      var maxp = this._Required("maxp", 6).Span;
      var count = BinaryPrimitives.ReadUInt16BigEndian(maxp[4..]);
      return count > 0 ? count : throw new InvalidDataException("A font of no glyphs has nothing to draw.");
    }
  }

  /// <summary>Whether the outlines are Type 2 charstrings in a <c>CFF </c> or <c>CFF2</c> table rather than <c>glyf</c> ones.</summary>
  /// <remarks>A font that has both, as some do while CFF2 is new, is what its version says.</remarks>
  public bool HasCffOutlines {
    get {
      var hasCff = this.Find("CFF ") != null || this.Find("CFF2") != null;
      return hasCff && (this.Version == OpenTypeCffFile.OttoTag || this.Find("glyf") == null);
    }
  }

  /// <summary>The content of a table, or null where the font has none of that tag.</summary>
  public ReadOnlyMemory<byte>? Find(string tag) {
    foreach (var table in this.Tables)
      if (table.Tag == tag)
        return table.Data;

    return null;
  }

  /// <summary>Reads the font whose directory is at an offset; the offsets in a directory always count from the start of the file.</summary>
  public static SfntFont FromBytes(ReadOnlyMemory<byte> file, int directory = 0) {
    var data = file.Span;
    if (directory < 0 || directory > data.Length - _DirectoryStart)
      throw new InvalidDataException($"A font directory at {directory} is outside a file of {data.Length} bytes.");

    var version = BinaryPrimitives.ReadUInt32BigEndian(data[directory..]);
    var count = BinaryPrimitives.ReadUInt16BigEndian(data[(directory + 4)..]);
    if (count is 0 or > MaxTables)
      throw new InvalidDataException($"A font of {count} tables is not one this reads.");
    if (directory + _DirectoryStart + count * _DirectoryRecord > data.Length)
      throw new InvalidDataException($"A directory of {count} tables at {directory} runs past the end of a file of {data.Length} bytes.");

    var tables = new (uint Offset, SfntTable Table)[count];
    for (var i = 0; i < count; ++i) {
      var record = data[(directory + _DirectoryStart + i * _DirectoryRecord)..];
      var tag = Encoding.Latin1.GetString(record[..4]);
      var offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
      var length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
      if (offset > (uint)data.Length || length > (uint)data.Length - offset)
        throw new InvalidDataException($"The {tag} table is stated at {offset} for {length} bytes, past the end of a file of {data.Length}.");

      tables[i] = (offset, new(tag, file.Slice((int)offset, (int)length)));
    }

    return new SfntFont { Version = version, Tables = [.. tables.OrderBy(static t => t.Offset).Select(static t => t.Table)] }.Checked();
  }

  /// <summary>The font as a file of its own, .ttf or .otf, with every checksum worked out anew.</summary>
  public byte[] ToBytes() {
    this.Checked();
    return TrueTypeWriter.SfntInOrder(this.Tables, this.Version);
  }

  /// <summary>Makes sure the font is one a sheet can be drawn of, as far as that shows without reading an outline.</summary>
  internal SfntFont Checked() {
    if (this.Version is not (TrueTypeFile.TrueTypeVersion or TrueTypeFile.AppleTag or OpenTypeCffFile.OttoTag))
      throw new InvalidDataException($"A version of 0x{this.Version:X8} is not one a TrueType or OpenType font states.");

    var tags = new HashSet<string>(StringComparer.Ordinal);
    foreach (var table in this.Tables) {
      if (table.Tag is not { Length: 4 } || table.Tag.Any(static c => c > 0xFF))
        throw new InvalidDataException($"A table is named by four bytes, which '{table.Tag}' is not.");
      if (!tags.Add(table.Tag))
        throw new InvalidDataException($"The font has two tables named {table.Tag}.");
    }

    var head = this._Required("head", 54).Span;
    if (BinaryPrimitives.ReadUInt32BigEndian(head[12..]) != TrueTypeFile.HeadMagic)
      throw new InvalidDataException("The head table does not carry its magic number, so this is not the table it claims to be.");

    _ = this.GlyphCount;
    if (!this.HasCffOutlines && (this.Find("glyf") == null || this.Find("loca") == null))
      throw new InvalidDataException("The font has no outlines: neither glyf and loca nor a CFF table.");

    return this;
  }

  /// <summary>How big the sheet of the font is, in pixels.</summary>
  internal (int Width, int Height) SheetSize => TrueTypeRenderer.SheetSize(this.GlyphCount);

  /// <summary>Draws the sheet a .ttf or .otf file of this font is drawn as.</summary>
  internal RawImage Draw() {
    // Only what the outlines need goes into the font that is drawn: a layout table can be larger than all of them.
    var cff = this.HasCffOutlines;
    string[] needed = cff ? ["CFF ", "CFF2", "head", "maxp"] : ["glyf", "head", "loca", "maxp"];
    var font = TrueTypeWriter.SfntInOrder(
      [.. this.Tables.Where(table => needed.Contains(table.Tag))],
      cff ? OpenTypeCffFile.OttoTag : TrueTypeFile.TrueTypeVersion
    );

    return cff
      ? OpenTypeCffRenderer.Render(OpenTypeCffReader.FromSpan(font, TrueTypeFile.SheetGlyphs))
      : TrueTypeRenderer.Render(TrueTypeReader.FromSpan(font, TrueTypeFile.SheetGlyphs));
  }

  /// <summary>Makes a font of a picture, as the TrueType writer does.</summary>
  internal static SfntFont FromRawImage(RawImage image) => FromBytes(TrueTypeWriter.ToBytes(TrueTypeWriter.FromRawImage(image)));

  private ReadOnlyMemory<byte> _Required(string tag, int length) {
    var table = this.Find(tag) ?? throw new InvalidDataException($"A font has a {tag} table, and this one has none.");
    return table.Length >= length
      ? table
      : throw new InvalidDataException($"A {tag} table of {table.Length} bytes is shorter than the {length} it takes.");
  }
}
