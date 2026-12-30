using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.TrueType;

namespace FileFormat.FontCollection;

/// <summary>Writes a font collection, storing tables that several fonts have in common once.</summary>
public static class FontCollectionWriter {

  private const int _HeaderSize = 12, _SignatureFields = 12, _DirectoryStart = 12, _DirectoryRecord = 16;

  public static byte[] ToBytes(FontCollectionFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Fonts is not { Count: > 0 })
      throw new ArgumentException("A collection holds at least one font.", nameof(file));
    if (file.MajorVersion is not (1 or 2))
      throw new ArgumentException($"A font collection has version 1 or 2, not {file.MajorVersion}.", nameof(file));

    var directories = _HeaderSize + file.Fonts.Count * 4 + (file.MajorVersion == 2 ? _SignatureFields : 0);
    var at = checked(directories + file.Fonts.Sum(static font => _DirectoryStart + font.Tables.Count * _DirectoryRecord));

    var tables = new SharedTables();
    var offsets = new List<int>();
    var indices = file.Fonts.Select(font => {
      font.Checked();
      return font.Tables.Select(table => {
        var index = tables.Add(table);
        if (index == offsets.Count) {
          offsets.Add(at);
          at = checked(at + ((table.Data.Length + 3) & ~3));
        }

        return index;
      }).ToArray();
    }).ToArray();

    var result = new byte[at];
    var target = result.AsSpan();
    for (var i = 0; i < offsets.Count; ++i)
      tables[i].Data.Span.CopyTo(target[offsets[i]..]);

    var checksums = Enumerable.Range(0, offsets.Count).Select(i => TrueTypeWriter.TableChecksum(tables[i])).ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(target, TrueTypeFile.CollectionTag);
    BinaryPrimitives.WriteUInt16BigEndian(target[4..], (ushort)file.MajorVersion);
    BinaryPrimitives.WriteUInt32BigEndian(target[8..], (uint)file.Fonts.Count);

    at = directories;
    for (var i = 0; i < file.Fonts.Count; ++i) {
      BinaryPrimitives.WriteUInt32BigEndian(target[(_HeaderSize + i * 4)..], (uint)at);
      at = _Directory(target, at, file.Fonts[i], indices[i], offsets, checksums);
    }

    return result;
  }

  /// <summary>Writes the directory of one font, by tag, and gives back where the next one goes.</summary>
  private static int _Directory(Span<byte> target, int at, SfntFont font, int[] indices, List<int> offsets, uint[] checksums) {
    var count = font.Tables.Count;
    var log = (int)Math.Log2(count);
    BinaryPrimitives.WriteUInt32BigEndian(target[at..], font.Version);
    BinaryPrimitives.WriteUInt16BigEndian(target[(at + 4)..], checked((ushort)count));
    BinaryPrimitives.WriteUInt16BigEndian(target[(at + 6)..], (ushort)(16 << log));
    BinaryPrimitives.WriteUInt16BigEndian(target[(at + 8)..], (ushort)log);
    BinaryPrimitives.WriteUInt16BigEndian(target[(at + 10)..], (ushort)(count * 16 - (16 << log)));
    at += _DirectoryStart;

    foreach (var i in Enumerable.Range(0, count).OrderBy(i => font.Tables[i].Tag, StringComparer.Ordinal)) {
      var record = target[at..];
      Encoding.Latin1.GetBytes(font.Tables[i].Tag, record);
      BinaryPrimitives.WriteUInt32BigEndian(record[4..], checksums[indices[i]]);
      BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)offsets[indices[i]]);
      BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)font.Tables[i].Data.Length);
      at += _DirectoryRecord;
    }

    return at;
  }
}
