using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.FontCollection;
using FileFormat.TrueType;
using FileFormat.Woff;

namespace FileFormat.Woff2;

/// <summary>Packs a font, or several as a collection, into a WOFF2 file.</summary>
/// <remarks>
/// The tables are put in the order the reference implementation puts them in: by tag, with <c>loca</c> right after its
/// <c>glyf</c>. Tables that fonts of a collection have in common are stored once.
/// </remarks>
public static class Woff2Writer {

  /// <summary>Brotli's best level takes minutes for the largest fonts, those of CJK scripts; the one used for them costs a few percent.</summary>
  private const int _BestQuality = 11, _FastQuality = 6, _LargeFont = 1 << 23;

  private const int _Window = 22;

  /// <summary>The bit in the second byte of the flags in <c>head</c> that says the font was converted without loss.</summary>
  private const int _FlagsByte = 16, _ConvertedBit = 0x08, _IndexFormatByte = 51;

  /// <summary>An entry of the directory: a table as it will be in the font, and how it is stored.</summary>
  private readonly record struct _Entry(SfntTable Table, ReadOnlyMemory<byte> Stored, bool Transformed);

  /// <summary>The outlines of a font as it will come out, and what is stored of them; that is null where they are stored as they are.</summary>
  private sealed record _PackedOutlines(byte[]? Packed, ReadOnlyMemory<byte> Glyf, ReadOnlyMemory<byte> Loca, short[]? LeftEdges, bool LongOffsets);

  public static byte[] ToBytes(Woff2File file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Fonts is not { Count: > 0 })
      throw new ArgumentException("A WOFF2 file holds at least one font.", nameof(file));
    if (file.CollectionVersion is < 0 or > 2)
      throw new ArgumentException($"A font collection has version 1 or 2, not {file.CollectionVersion}.", nameof(file));

    // Several fonts are a collection, whether the file was read from one or not.
    var collectionVersion = file.Fonts.Count > 1 ? Math.Max(file.CollectionVersion, 1) : file.CollectionVersion;
    var entries = new List<_Entry>();
    var members = _Entries(file.Fonts, collectionVersion != 0, entries);
    if (entries.Count > ushort.MaxValue)
      throw new ArgumentException($"A WOFF2 file holds {ushort.MaxValue} different tables, and the fonts have {entries.Count}.", nameof(file));

    var directory = new List<byte>();
    foreach (var entry in entries)
      _Write(directory, entry);

    var size = 12 + 16 * entries.Count;
    if (collectionVersion != 0) {
      directory.U32((uint)collectionVersion << 16);
      directory.Short255(file.Fonts.Count);
      for (var i = 0; i < members.Length; ++i) {
        directory.Short255(members[i].Length);
        directory.U32(file.Fonts[i].Version);
        foreach (var index in members[i])
          directory.Short255(index);
      }

      size = 12 + 4 * members.Length + (collectionVersion == 2 ? 12 : 0) + members.Sum(static member => 12 + 16 * member.Length);
    }

    size = entries.Aggregate(size, static (sum, entry) => checked(sum + WoffBlocks.Padded(entry.Table.Data.Length)));
    var data = _Compress(_Join(entries));
    var metadata = file.Metadata.IsEmpty ? [] : _Compress(file.Metadata.ToArray());
    var dataEnd = WoffBlocks.Padded(Woff2Reader.HeaderSize + directory.Count + data.Length);
    var metadataOffset = metadata.Length == 0 ? 0 : dataEnd;
    var metadataEnd = metadata.Length == 0 ? dataEnd : dataEnd + metadata.Length;
    var privateOffset = file.PrivateData.IsEmpty ? 0 : WoffBlocks.Padded(metadataEnd);
    var length = file.PrivateData.IsEmpty ? metadataEnd : checked(privateOffset + file.PrivateData.Length);

    var header = new List<byte>(Woff2Reader.HeaderSize);
    header.U32(Woff2File.Signature);
    header.U32(collectionVersion != 0 ? TrueTypeFile.CollectionTag : file.Fonts[0].Version);
    header.U32((uint)length);
    header.U16(entries.Count);
    header.U16(0);
    header.U32((uint)size);
    header.U32((uint)data.Length);
    header.U16(file.MajorVersion);
    header.U16(file.MinorVersion);
    header.U32((uint)metadataOffset);
    header.U32((uint)metadata.Length);
    header.U32((uint)file.Metadata.Length);
    header.U32((uint)privateOffset);
    header.U32((uint)file.PrivateData.Length);

    var result = new byte[length];
    header.CopyTo(result);
    directory.CopyTo(result, header.Count);
    data.CopyTo(result, header.Count + directory.Count);
    metadata.CopyTo(result, metadataOffset);
    file.PrivateData.CopyTo(result.AsMemory(privateOffset));
    return result;
  }

  /// <summary>Works out the directory, and which of its entries each font has.</summary>
  private static int[][] _Entries(IReadOnlyList<SfntFont> fonts, bool collection, List<_Entry> entries) {
    var shared = new SharedTables();
    var plain = new Dictionary<int, int>();
    var pairs = new Dictionary<(int Glyf, int Loca), int>();
    var packed = new Dictionary<(int Glyf, int Loca, int Count, bool Long), _PackedOutlines>();
    return [.. fonts.Select(font => {
      font.Checked();
      var glyf = font.Find("glyf");
      var loca = font.Find("loca");
      _PackedOutlines? outlines = null;
      if (glyf is { } g && loca is { } l) {
        var longOffsets = font.Find("head")!.Value.Span[_IndexFormatByte] != 0;
        var key = (shared.Add(new("glyf", g)), shared.Add(new("loca", l)), font.GlyphCount, longOffsets);
        if (!packed.TryGetValue(key, out outlines))
          packed.Add(key, outlines = _Pack(g, l, font.GlyphCount, longOffsets));
      }

      font = _Converted(font, outlines, collection);
      var indices = new List<int>();
      foreach (var table in font.Tables) {
        if (outlines != null && table.Tag is ("glyf" or "loca")) {
          // They are stored as a pair, which the first of them brings in.
          if (table.Tag == "loca")
            continue;

          var pair = (shared.Add(table), shared.Add(new("loca", outlines.Loca)));
          if (!pairs.TryGetValue(pair, out var first)) {
            pairs.Add(pair, first = entries.Count);
            var transformed = outlines.Packed != null;
            entries.Add(new(table, transformed ? outlines.Packed : table.Data, transformed));
            entries.Add(new(new("loca", outlines.Loca), transformed ? default : outlines.Loca, transformed));
          }

          indices.Add(first);
          indices.Add(first + 1);
          continue;
        }

        var number = shared.Add(table);
        if (!plain.TryGetValue(number, out var index)) {
          plain.Add(number, index = entries.Count);
          // In a collection the same side bearings may belong to several outlines, so there they stay as they are.
          var bearings = !collection && table.Tag == "hmtx" && outlines?.LeftEdges != null && font.Find("hhea") is { Length: >= 36 } hhea
            ? Woff2Hmtx.Pack(table.Data.Span, Woff2Hmtx.Advances(hhea.Span), outlines.LeftEdges)
            : null;
          entries.Add(new(table, bearings ?? table.Data, bearings != null));
        }

        indices.Add(index);
      }

      return indices.ToArray();
    })];
  }

  /// <summary>Takes the outlines apart, and puts them together again to know what a reader will get.</summary>
  private static _PackedOutlines _Pack(ReadOnlyMemory<byte> glyf, ReadOnlyMemory<byte> loca, int count, bool longOffsets) {
    // Glyphs are padded to four bytes when they are put together, which may take more than short offsets reach.
    bool[] outputs = longOffsets ? [true] : [false, true];
    foreach (var longOutput in outputs)
      try {
        var packed = Woff2GlyfPacker.Pack(glyf.Span, loca.Span, count, longOffsets, longOutput);
        var outlines = Woff2GlyfUnpacker.Unpack(packed, (uint)(count + 1) * (longOutput ? 4u : 2u));
        return new(packed, outlines.Glyf, outlines.Loca, outlines.LeftEdges, longOutput);
      } catch (InvalidDataException) {
        // Either the short offsets do not reach, or the outlines do not follow the rules and are stored as they are.
      }

    return new(null, glyf, loca, null, longOffsets);
  }

  /// <summary>The font as a reader will get it, its tables in the order they are stored in.</summary>
  private static SfntFont _Converted(SfntFont font, _PackedOutlines? outlines, bool collection) {
    var result = font with {
      Tables = [.. font.Tables
        .Where(static table => table.Tag != "DSIG")
        .OrderBy(static table => table.Tag == "loca" ? "glyf" : table.Tag, StringComparer.Ordinal)
        .ThenBy(static table => table.Tag, StringComparer.Ordinal)
        .Select(table => table.Tag switch {
          "head" => new(table.Tag, _Head(table.Data, outlines)),
          "glyf" when outlines != null => new(table.Tag, outlines.Glyf),
          "loca" when outlines != null => new(table.Tag, outlines.Loca),
          _ => table,
        })],
    };

    // The adjustment in head is for the font as a file of its own, which is what comes out unless it is a collection.
    return collection ? result : SfntFont.FromBytes(result.ToBytes());
  }

  private static byte[] _Head(ReadOnlyMemory<byte> head, _PackedOutlines? outlines) {
    var result = head.ToArray();
    result[_FlagsByte] |= _ConvertedBit;
    if (outlines != null)
      result[_IndexFormatByte] = (byte)(outlines.LongOffsets ? 1 : 0);

    return result;
  }

  private static void _Write(List<byte> directory, _Entry entry) {
    var tag = entry.Table.Tag;
    var known = Array.IndexOf(Woff2Tags.Known, tag);
    var version = tag is "glyf" or "loca" ? entry.Transformed ? 0 : Woff2Reader.OutlinesAsTheyAre : entry.Transformed ? 1 : 0;
    directory.Add((byte)((known < 0 ? Woff2Tags.Other : known) | (version << 6)));
    if (known < 0)
      directory.AddRange(Encoding.Latin1.GetBytes(tag));

    directory.Base128((uint)entry.Table.Data.Length);
    if (entry.Transformed)
      directory.Base128((uint)entry.Stored.Length);
  }

  private static byte[] _Join(List<_Entry> entries) {
    var result = new byte[entries.Aggregate(0, static (sum, entry) => checked(sum + entry.Stored.Length))];
    var at = 0;
    foreach (var entry in entries) {
      entry.Stored.CopyTo(result.AsMemory(at));
      at += entry.Stored.Length;
    }

    return result;
  }

  private static byte[] _Compress(byte[] data) {
    var result = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
    if (!BrotliEncoder.TryCompress(data, result, out var length, data.Length < _LargeFont ? _BestQuality : _FastQuality, _Window))
      throw new InvalidOperationException("Brotli did not compress the font.");

    return result[..length];
  }
}
