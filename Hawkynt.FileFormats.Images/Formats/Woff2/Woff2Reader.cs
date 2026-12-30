using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.TrueType;
using FileFormat.Woff;

namespace FileFormat.Woff2;

/// <summary>Reads a WOFF2 file and puts the fonts in it together again.</summary>
public static class Woff2Reader {

  internal const int HeaderSize = 48;

  /// <summary>The version of <c>glyf</c> and <c>loca</c> that says they are stored as they are; for all others that is 0.</summary>
  internal const int OutlinesAsTheyAre = 3;

  /// <summary>
  /// How many times its size a file may unpack to. The reference implementation refuses more; here small fonts are let
  /// through, since a picture of nothing but paper can be packed better than that.
  /// </summary>
  private const int _MostExpansion = 100, _AlwaysAllowed = 1 << 24;

  /// <summary>An entry of the directory: a table, its size in a font, and where its data is once unpacked.</summary>
  private readonly record struct _Entry(string Tag, bool Transformed, uint Length, int Offset, int StoredLength);

  /// <summary>A font of the file: its version and the numbers of its directory entries.</summary>
  private readonly record struct _Member(uint Version, int[] Entries);

  /// <summary>What stands before the compressed data.</summary>
  private sealed record _Header(
    _Entry[] Entries, _Member[] Members, int CollectionVersion, uint DataLength, int DataStart, uint PackedLength,
    ushort Major, ushort Minor, (uint Offset, uint Length, uint Unpacked) Metadata, (uint Offset, uint Length) PrivateData
  );

  public static Woff2File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("WOFF2 font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static Woff2File FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static Woff2File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static Woff2File FromSpan(ReadOnlySpan<byte> data) {
    var header = _ReadHeader(data);
    var tables = _Unpack(data, header);
    var outlines = new Dictionary<int, Woff2Outlines>();
    var bearings = new Dictionary<(int, int, int), byte[]>();
    return new() {
      Fonts = [.. header.Members.Select((member, i) => _Font(header.Entries, member, i, header.CollectionVersion != 0, tables, outlines, bearings))],
      CollectionVersion = header.CollectionVersion,
      MajorVersion = header.Major,
      MinorVersion = header.Minor,
      Metadata = _Metadata(data, header),
      PrivateData = _Part(data, header.PrivateData.Offset, header.PrivateData.Length, "private data"),
    };
  }

  /// <summary>How many glyphs the first font has, and how many fonts there are, without putting outlines together.</summary>
  internal static (int Glyphs, int Fonts) Measure(ReadOnlySpan<byte> data) {
    var header = _ReadHeader(data);
    var tables = _Unpack(data, header);
    var entries = header.Members[0].Entries.Select(i => header.Entries[i]).Where(static e => e.Tag == "maxp");
    var font = new SfntFont { Tables = [.. entries.Select(e => new SfntTable(e.Tag, tables.AsMemory(e.Offset, e.StoredLength)))] };
    return (font.GlyphCount, header.Members.Length);
  }

  private static _Header _ReadHeader(ReadOnlySpan<byte> data) {
    var cursor = new Woff2Cursor(data);
    if (data.Length < HeaderSize || cursor.U32() != Woff2File.Signature)
      throw new InvalidDataException("A WOFF2 file opens with wOF2 and a header of 48 bytes, which this does not.");

    var version = cursor.U32();
    var length = cursor.U32();
    if (length > (uint)data.Length)
      throw new InvalidDataException($"The WOFF2 file is cut off: it states {length} bytes and has {data.Length}.");

    var count = cursor.U16();
    if (count == 0)
      throw new InvalidDataException("A font of no tables is not one this reads.");

    // A reserved number, and the size of the font, which is at best a hint.
    cursor.Take(6);
    var packedLength = cursor.U32();
    var (major, minor) = (cursor.U16(), cursor.U16());
    var metadata = (cursor.U32(), cursor.U32(), cursor.U32());
    var privateData = (cursor.U32(), cursor.U32());

    var entries = new _Entry[count];
    var offset = 0u;
    for (var i = 0; i < count; ++i)
      offset = checked(offset + (uint)(entries[i] = _ReadEntry(ref cursor, offset)).StoredLength);

    var collection = version == TrueTypeFile.CollectionTag;
    var collectionVersion = 0;
    _Member[] members;
    if (collection)
      members = _ReadMembers(ref cursor, entries, out collectionVersion);
    else if (count <= SfntFont.MaxTables)
      members = [new(version, [.. Enumerable.Range(0, count)])];
    else
      throw new InvalidDataException($"A font of {count} tables is not one this reads.");

    if (offset > _AlwaysAllowed && offset / _MostExpansion > (uint)data.Length)
      throw new InvalidDataException($"A file of {data.Length} bytes does not hold {offset} bytes of tables.");

    return new(entries, members, collectionVersion, offset, cursor.Position, packedLength, major, minor, metadata, privateData);
  }

  private static _Entry _ReadEntry(ref Woff2Cursor cursor, uint offset) {
    var flags = cursor.Byte();
    var known = flags & 0x3F;
    var tag = known == Woff2Tags.Other ? Encoding.Latin1.GetString(cursor.Take(4)) : Woff2Tags.Known[known];
    var version = flags >> 6;
    var transformed = (tag, version) switch {
      ("glyf" or "loca", 0) => true,
      ("glyf" or "loca", OutlinesAsTheyAre) => false,
      ("hmtx", 1) => true,
      (not ("glyf" or "loca"), 0) => false,
      _ => throw new InvalidDataException($"The {tag} table is stored in form {version}, which the format does not define."),
    };

    var length = cursor.Base128();
    var stored = transformed ? cursor.Base128() : length;
    if (transformed && tag == "loca" && stored != 0)
      throw new InvalidDataException($"The loca table follows from the outlines and has {stored} bytes of its own all the same.");
    if (stored > (uint)Array.MaxLength || offset > (uint)Array.MaxLength - stored)
      throw new InvalidDataException("The tables of the font are larger than can be held.");

    return new(tag, transformed, length, (int)offset, (int)stored);
  }

  /// <summary>Reads which tables make up which font of a collection.</summary>
  private static _Member[] _ReadMembers(ref Woff2Cursor cursor, _Entry[] entries, out int version) {
    version = (int)(cursor.U32() >> 16);
    if (version is not (1 or 2))
      throw new InvalidDataException($"A font collection has version 1 or 2, not {version}.");

    var members = new _Member[cursor.Short255()];
    if (members.Length == 0)
      throw new InvalidDataException("A collection holds at least one font.");

    for (var i = 0; i < members.Length; ++i) {
      var count = cursor.Short255();
      if (count is 0 or > SfntFont.MaxTables)
        throw new InvalidDataException($"A font of {count} tables is not one this reads.");

      var fontVersion = cursor.U32();
      var indices = new int[count];
      foreach (ref var index in indices.AsSpan())
        if ((index = cursor.Short255()) >= entries.Length)
          throw new InvalidDataException($"Font {i} of the collection has table {index} of {entries.Length}.");

      members[i] = new(fontVersion, [.. indices.Order()]);
    }

    return members;
  }

  private static byte[] _Unpack(ReadOnlySpan<byte> data, _Header header)
    => _Brotli(_Part(data, (uint)header.DataStart, header.PackedLength, "font data"), header.DataLength, "font data");

  private static byte[] _Brotli(byte[] packed, uint length, string what) {
    using var brotli = new BrotliStream(new MemoryStream(packed, false), CompressionMode.Decompress);
    return WoffBlocks.Unpack(brotli, length, what);
  }

  private static byte[] _Part(ReadOnlySpan<byte> data, uint offset, uint length, string what)
    => offset <= (uint)data.Length && length <= (uint)data.Length - offset
      ? data.Slice((int)offset, (int)length).ToArray()
      : throw new InvalidDataException($"The {what} is stated at {offset} for {length} bytes, past the end of a file of {data.Length}.");

  /// <summary>The metadata, or nothing where it is damaged: a reader has to treat such a file as one without.</summary>
  private static ReadOnlyMemory<byte> _Metadata(ReadOnlySpan<byte> data, _Header header) {
    var (offset, length, unpacked) = header.Metadata;
    var packed = _Part(data, offset, length, "metadata");
    if (packed.Length == 0)
      return default;

    try {
      return _Brotli(packed, unpacked, "metadata");
    } catch (InvalidDataException) {
      return default;
    }
  }

  private static SfntFont _Font(
    _Entry[] entries, _Member member, int number, bool inCollection, byte[] tables,
    Dictionary<int, Woff2Outlines> known, Dictionary<(int Hmtx, int Hhea, int Glyf), byte[]> knownBearings
  ) {
    var glyf = _Find(entries, member, "glyf");
    var loca = _Find(entries, member, "loca");
    Woff2Outlines? outlines = null;
    if (glyf >= 0 && loca >= 0) {
      if (entries[glyf].Transformed != entries[loca].Transformed)
        throw new InvalidDataException($"Font {number} has only one of glyf and loca in packed form.");
      if (inCollection && loca != glyf + 1)
        throw new InvalidDataException($"Font {number} has the offsets of other outlines than its own.");
    } else if (glyf >= 0 && entries[glyf].Transformed || loca >= 0 && entries[loca].Transformed)
      throw new InvalidDataException($"Font {number} has only one of glyf and loca.");

    if (glyf >= 0 && entries[glyf].Transformed && !known.TryGetValue(glyf, out outlines))
      known.Add(glyf, outlines = Woff2GlyfUnpacker.Unpack(_Stored(entries[glyf], tables).Span, entries[loca].Length));

    var result = new SfntFont {
      Version = member.Version,
      Tables = [.. member.Entries.Select(index => new SfntTable(entries[index].Tag, entries[index] switch {
        { Transformed: false } entry => _Stored(entry, tables),
        { Tag: "glyf" } => outlines!.Glyf,
        { Tag: "loca" } => outlines!.Loca,
        _ => Bearings(index),
      }))],
    }.Checked();

    if (outlines != null && outlines.LeftEdges.Length != result.GlyphCount)
      throw new InvalidDataException($"maxp says font {number} has {result.GlyphCount} glyphs, and its outlines are {outlines.LeftEdges.Length}.");

    return result;

    // Fonts of a collection that share all three tables share the outcome as well.
    byte[] Bearings(int hmtx) {
      var hhea = _Find(entries, member, "hhea");
      if (hhea < 0 || outlines == null)
        throw new InvalidDataException("The hmtx table is packed by way of hhea and packed outlines, and one of them is missing.");

      if (!knownBearings.TryGetValue((hmtx, hhea, glyf), out var bearings))
        knownBearings.Add((hmtx, hhea, glyf), bearings = Woff2Hmtx.Unpack(
          _Stored(entries[hmtx], tables).Span, Woff2Hmtx.Advances(_Stored(entries[hhea], tables).Span), outlines.LeftEdges
        ));

      return bearings;
    }
  }

  private static ReadOnlyMemory<byte> _Stored(_Entry entry, byte[] tables) => tables.AsMemory(entry.Offset, entry.StoredLength);

  /// <summary>The number of the entry a font has for a tag, or -1.</summary>
  private static int _Find(_Entry[] entries, _Member member, string tag) {
    foreach (var index in member.Entries)
      if (entries[index].Tag == tag)
        return index;

    return -1;
  }
}
