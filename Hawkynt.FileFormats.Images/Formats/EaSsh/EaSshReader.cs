using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.EaSsh;

/// <summary>Reads EA PS2 shape archives, expanding RefPack where a whole file or an image is compressed.</summary>
public static class EaSshReader {

  private const int _FILE_HEADER_SIZE = 16;
  private const int _DIRECTORY_ENTRY_SIZE = 8;
  private const int _RECORD_HEADER_SIZE = 16;

  public static EaSshFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SSH file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static EaSshFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static EaSshFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static EaSshFile FromSpan(ReadOnlySpan<byte> data) {
    if (RefPack.IsCompressed(data))
      return _Parse(RefPack.Decompress(data));

    return _Parse(data);
  }

  private static EaSshFile _Parse(ReadOnlySpan<byte> data) {
    if (data.Length < _FILE_HEADER_SIZE)
      throw new InvalidDataException("Data too small for an SSH header.");

    if (data.StartsWith("ShpS"u8))
      throw new NotSupportedException("SSH 'ShpS' (the 2005+ layout with 32-byte entry headers) is not supported.");

    if (!data.StartsWith("SHPS"u8))
      throw new InvalidDataException("Invalid SSH signature: expected 'SHPS'.");

    var count = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    if (count < 1 || _FILE_HEADER_SIZE + (long)count * _DIRECTORY_ENTRY_SIZE > data.Length)
      throw new InvalidDataException($"SSH directory of {count} entries does not fit the file.");

    var version = Encoding.ASCII.GetString(data.Slice(12, 4));
    var offsets = new int[count];
    var tags = new string[count];
    for (var i = 0; i < count; ++i) {
      var at = _FILE_HEADER_SIZE + i * _DIRECTORY_ENTRY_SIZE;
      tags[i] = Encoding.ASCII.GetString(data.Slice(at, 4));
      offsets[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(at + 4)..]);
      if (offsets[i] < _FILE_HEADER_SIZE || offsets[i] + (long)_RECORD_HEADER_SIZE > data.Length)
        throw new InvalidDataException($"SSH entry {i} lies outside the file.");
    }

    // An entry runs to the next entry's start, or to the file's end less a CRCF trailer.
    var end = data.Length;
    if (end >= 12 && data[(end - 12)..].StartsWith("CRCF"u8))
      end -= 12;

    var sorted = (int[])offsets.Clone();
    Array.Sort(sorted);
    var entries = new List<EaSshEntry>(count);
    for (var i = 0; i < count; ++i) {
      var start = offsets[i];
      var limit = end;
      foreach (var other in sorted)
        if (other > start) {
          limit = Math.Min(limit, other);
          break;
        }

      if (limit < start + _RECORD_HEADER_SIZE)
        throw new InvalidDataException($"SSH entry {i} is cut off.");

      entries.Add(_ReadEntry(data[start..limit], tags[i]));
    }

    return new() { Version = version, Entries = entries };
  }

  private static EaSshEntry _ReadEntry(ReadOnlySpan<byte> block, string tag) {
    var record = block[0];
    var next = block[1] | block[2] << 8 | block[3] << 16;
    var dataEnd = next == 0 ? block.Length : next;
    if (dataEnd < _RECORD_HEADER_SIZE || dataEnd > block.Length)
      throw new InvalidDataException($"SSH entry {tag} links to an attachment outside its block.");

    var stored = block[_RECORD_HEADER_SIZE..dataEnd];
    var compressed = (record & 0x80) != 0;
    byte[] data;
    if (compressed)
      data = RefPack.IsCompressed(stored)
        ? RefPack.Decompress(stored)
        : throw new NotSupportedException($"SSH entry {tag} is compressed with something other than RefPack.");
    else
      data = stored.ToArray();

    var attachments = new List<EaSshAttachment>();
    var at = next;
    while (at != 0) {
      if (at + 4 > block.Length)
        throw new InvalidDataException($"SSH entry {tag} has a truncated attachment.");

      var id = block[at];
      var link = block[at + 1] | block[at + 2] << 8 | block[at + 3] << 16;
      var stop = link == 0 ? block.Length : at + link;
      if (link != 0 && (link < 4 || stop > block.Length))
        throw new InvalidDataException($"SSH entry {tag} has an attachment link outside its block.");

      attachments.Add(new(id, block[(at + 4)..stop].ToArray()));
      at = link == 0 ? 0 : stop;
    }

    return new() {
      Tag = tag,
      Type = (byte)(record & 0x7F),
      Compressed = compressed,
      Width = BinaryPrimitives.ReadUInt16LittleEndian(block[4..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(block[6..]),
      CenterX = BinaryPrimitives.ReadInt16LittleEndian(block[8..]),
      CenterY = BinaryPrimitives.ReadInt16LittleEndian(block[10..]),
      ShapeX = BinaryPrimitives.ReadUInt16LittleEndian(block[12..]),
      ShapeY = BinaryPrimitives.ReadUInt16LittleEndian(block[14..]),
      Data = data,
      Attachments = attachments,
    };
  }
}
