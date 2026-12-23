using System;
using System.Buffers.Binary;
using System.Text;
using FileFormat.Wad;

namespace FileFormat.DoomWad;

/// <summary>Writes a WAD as id's tools lay it out: header, lump data, directory at the end.</summary>
public static class DoomWadWriter {

  private const int _HEADER_SIZE = 12;
  private const int _ENTRY_SIZE = 16;
  private const int _NAME_SIZE = 8;

  public static byte[] ToBytes(DoomWadFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var lumps = file.Lumps;
    long dataSize = 0;
    foreach (var lump in lumps) {
      if (lump.Name.Length > _NAME_SIZE || Encoding.ASCII.GetByteCount(lump.Name) != lump.Name.Length)
        throw new ArgumentException($"Lump name '{lump.Name}' is not up to eight ASCII characters.", nameof(file));

      dataSize += lump.Data.Length;
    }

    var directory = _HEADER_SIZE + dataSize;
    var total = directory + (long)lumps.Count * _ENTRY_SIZE;
    if (total > int.MaxValue)
      throw new ArgumentException("A WAD is limited to 2 GiB by its 32-bit offsets.", nameof(file));

    var result = new byte[total];
    var span = result.AsSpan();
    (file.Type == WadType.Iwad ? "IWAD"u8 : "PWAD"u8).CopyTo(span);
    BinaryPrimitives.WriteInt32LittleEndian(span[4..], lumps.Count);
    BinaryPrimitives.WriteInt32LittleEndian(span[8..], (int)directory);
    var at = _HEADER_SIZE;
    for (var i = 0; i < lumps.Count; ++i) {
      var lump = lumps[i];
      var entry = span[((int)directory + i * _ENTRY_SIZE)..];
      // Empty lumps (markers) point at the directory, where id's tools leave them.
      BinaryPrimitives.WriteInt32LittleEndian(entry, lump.Data.Length == 0 ? (int)directory : at);
      BinaryPrimitives.WriteInt32LittleEndian(entry[4..], lump.Data.Length);
      Encoding.ASCII.GetBytes(lump.Name, entry.Slice(8, _NAME_SIZE));
      lump.Data.CopyTo(span[at..]);
      at += lump.Data.Length;
    }

    return result;
  }
}
