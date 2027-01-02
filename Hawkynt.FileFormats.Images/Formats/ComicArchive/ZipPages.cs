using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using FileFormat.Codecs.Archives;
using FileFormat.Codecs.Lzma;
using FileFormat.Codecs.Zstd;

namespace FileFormat.ComicArchive;

/// <summary>A ZIP archive, by PKWARE's APPNOTE.TXT.</summary>
/// <remarks>The list is read here and not by <see cref="ZipArchive"/>, as that refuses the newer packings: bzip2, LZMA, xz, Zstandard and PPMd.</remarks>
internal sealed class ZipPages : PageArchive {

  private const int _END_RECORD = 22, _ENTRY = 46, _LOCAL_HEADER = 30, _BZIP2 = 12;

  private readonly record struct _Entry(long Header, long Packed, long Size, uint Checksum, int Method, bool IsEncrypted, int Place);

  private readonly byte[] _data;
  private readonly List<ArchiveMember> _members = [];
  private readonly List<_Entry> _entries = [];

  public ZipPages(byte[] data) {
    this._data = data;
    ReadOnlySpan<byte> bytes = data;
    var end = _FindEnd(bytes);
    this.Comment = bytes.Slice(end + _END_RECORD, BinaryPrimitives.ReadUInt16LittleEndian(bytes[(end + 20)..])).ToArray();

    long count = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(end + 10)..]);
    long size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(end + 12)..]);
    long start = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(end + 16)..]);
    var directoryEnd = end;
    if ((count == ushort.MaxValue || size == uint.MaxValue || start == uint.MaxValue) && end >= 20 && bytes[(end - 20)..].StartsWith("PK\u0006\u0007"u8)) {
      directoryEnd = checked((int)BinaryPrimitives.ReadInt64LittleEndian(bytes[(end - 12)..]));
      if (directoryEnd < 0 || directoryEnd > end - 56 || !bytes[directoryEnd..].StartsWith("PK\u0006\u0006"u8))
        throw new InvalidDataException("The ZIP64 end of the archive is not where it should be.");
      count = BinaryPrimitives.ReadInt64LittleEndian(bytes[(directoryEnd + 32)..]);
      size = BinaryPrimitives.ReadInt64LittleEndian(bytes[(directoryEnd + 40)..]);
      start = BinaryPrimitives.ReadInt64LittleEndian(bytes[(directoryEnd + 48)..]);
    }

    if (size < 0 || start < 0 || size > directoryEnd || start > directoryEnd - size)
      throw new InvalidDataException("The list of files of the ZIP archive is not inside it.");

    // What precedes the archive, as in one that unpacks itself, shifts every place by as much.
    var shift = directoryEnd - size - start;
    var at = (int)(directoryEnd - size);
    for (var i = 0L; i < count; ++i) {
      if (at > directoryEnd - _ENTRY || !bytes[at..].StartsWith("PK\u0001\u0002"u8))
        throw new InvalidDataException($"The ZIP archive states {count} files and lists {i}.");

      var entry = bytes[at..];
      var flags = BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]);
      var (nameLength, extraLength, commentLength) = (BinaryPrimitives.ReadUInt16LittleEndian(entry[28..]), BinaryPrimitives.ReadUInt16LittleEndian(entry[30..]), BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]));
      var length = _ENTRY + nameLength + extraLength + commentLength;
      if (length > directoryEnd - at)
        throw new InvalidDataException("The list of files of the ZIP archive is cut short.");

      var nameBytes = entry.Slice(_ENTRY, nameLength);
      var sizes = new long[] { BinaryPrimitives.ReadUInt32LittleEndian(entry[24..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[42..]) };
      _ReadZip64(entry.Slice(_ENTRY + nameLength, extraLength), sizes);
      var name = CleanName(((flags & 0x800) != 0 ? Encoding.UTF8 : CodePages.Oem).GetString(nameBytes));
      if (!name.EndsWith('/') && name.Length > 0) {
        this._members.Add(new(name, sizes[0]));
        this._entries.Add(new(sizes[2] + shift, sizes[1], sizes[0], BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]), BinaryPrimitives.ReadUInt16LittleEndian(entry[10..]), (flags & 1) != 0, (int)i));
      }

      at += length;
    }
  }

  public override ComicArchiveKind Kind => ComicArchiveKind.Zip;
  public override IReadOnlyList<ArchiveMember> Members => this._members;
  public override byte[] Comment { get; }

  private static int _FindEnd(ReadOnlySpan<byte> data) {
    for (var at = data.Length - _END_RECORD; at >= 0 && at >= data.Length - _END_RECORD - ushort.MaxValue; --at)
      if (data[at..].StartsWith("PK\u0005\u0006"u8) && BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 20)..]) <= data.Length - at - _END_RECORD)
        return at;
    throw new InvalidDataException("The ZIP archive has no end: it is cut short.");
  }

  /// <summary>Takes the sizes and the place that do not fit 32 bits out of the field that has them, in the order they are stated.</summary>
  private static void _ReadZip64(ReadOnlySpan<byte> extra, long[] values) {
    while (extra.Length >= 4) {
      var length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]), extra.Length - 4);
      if (BinaryPrimitives.ReadUInt16LittleEndian(extra) == 1) {
        var field = extra.Slice(4, length);
        for (var i = 0; i < values.Length && field.Length >= 8; ++i)
          if (values[i] == uint.MaxValue) {
            values[i] = BinaryPrimitives.ReadInt64LittleEndian(field);
            field = field[8..];
          }

        return;
      }

      extra = extra[(4 + length)..];
    }
  }

  public override byte[] Read(int index) {
    var name = this._members[index].Name;
    var entry = this._entries[index];
    if (entry.IsEncrypted)
      throw new NotSupportedException($"\"{name}\" is encrypted.");

    ReadOnlySpan<byte> bytes = this._data;
    if (entry.Header < 0 || entry.Header > bytes.Length - _LOCAL_HEADER || !bytes[(int)entry.Header..].StartsWith("PK\u0003\u0004"u8))
      throw new InvalidDataException($"\"{name}\" is not where the ZIP archive says it is.");

    var header = bytes[(int)entry.Header..];
    var start = entry.Header + _LOCAL_HEADER + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
    if (entry.Packed < 0 || start > bytes.Length - entry.Packed)
      throw new InvalidDataException($"The ZIP archive ends inside \"{name}\".");

    var size = entry.Method == _BZIP2 ? CheckGrowing(name, entry.Size) : CheckSize(name, entry.Size, entry.Packed);
    var packed = this._data.AsMemory((int)start, (int)entry.Packed);
    byte[] result;
    try {
      result = entry.Method switch {
        0 => packed.ToArray(),
        8 => _Inflate(packed, size),
        9 => this._Deflate64(entry.Place, size),
        _BZIP2 => Bzip2Decoder.Decompress(packed, size),
        14 => _Lzma(packed.Span, size),
        93 => ZstdCodec.Decompress(packed.Span, size),
        95 => XzCodec.Decompress(packed.Span, size),
        _ => throw new NotSupportedException($"\"{name}\" is packed by method {entry.Method} of ZIP, which is not read.")
      };
    } catch (Exception failure) when (IsDamage(failure)) {
      throw new InvalidDataException($"\"{name}\" is damaged: {failure.Message}", failure);
    }

    return result.Length == size && Crc32.HashToUInt32(result) == entry.Checksum ? result : throw new InvalidDataException($"The checksum of \"{name}\" does not match.");
  }

  private static byte[] _Inflate(ReadOnlyMemory<byte> packed, int size) {
    using var stream = new DeflateStream(new MemoryStream(packed.ToArray(), false), CompressionMode.Decompress);
    var result = new byte[size];
    stream.ReadExactly(result);
    return result;
  }

  /// <summary>.NET has a decoder of Deflate64 and uses it only inside of an archive.</summary>
  private byte[] _Deflate64(int place, int size) {
    using var archive = new ZipArchive(new MemoryStream(this._data, false), ZipArchiveMode.Read);
    using var stream = archive.Entries[place].Open();
    var result = new byte[size];
    stream.ReadExactly(result);
    return result;
  }

  /// <summary>LZMA in ZIP: the version of its maker and the length of the properties, those, and the data.</summary>
  private static byte[] _Lzma(ReadOnlySpan<byte> packed, int size) {
    if (packed.Length < 9 || BinaryPrimitives.ReadUInt16LittleEndian(packed[2..]) != 5)
      throw new InvalidDataException("The LZMA data has no properties.");
    var result = new byte[size];
    Lzma2Decoder.DecodeLzma(packed[4], packed.ToArray(), 9, packed.Length - 9, result);
    return result;
  }
}
