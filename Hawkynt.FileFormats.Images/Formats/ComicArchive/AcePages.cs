using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using FileFormat.Codecs.Archives;

namespace FileFormat.ComicArchive;

/// <summary>An ACE archive of version 1 or 2.</summary>
/// <remarks>The headers follow acefile (BSD-2-Clause); its notice is beside the decoder in <c>Codecs/Archives/Ace</c>.</remarks>
internal sealed class AcePages : PageArchive {

  private const int _MAIN = 0, _FILE32 = 1, _FILE64 = 3;
  private const int _HAS_DATA = 1, _IS_64_BIT = 1 << 2, _VOLUMES = 1 << 11, _FROM_PREVIOUS = 1 << 12, _INTO_NEXT = 1 << 13, _ENCRYPTED = 1 << 14, _SOLID = 1 << 15;

  private readonly record struct _Entry(int Start, int Packed, int Method, int DictionaryBits, uint Checksum, int Flags);

  private readonly byte[] _data;
  private readonly bool _isSolid;
  private readonly List<ArchiveMember> _members = [];
  private readonly List<_Entry> _entries = [];

  // In a solid archive a file builds on all before it: what has been unpacked is kept, as pages are read one after another.
  private AceDecompressor _decoder = new();
  private readonly List<byte[]> _unpacked = [];

  public AcePages(byte[] data) {
    this._data = data;
    var at = 0;
    var main = _ReadHeader(data, ref at);
    if (main.IsEmpty || main[0] != _MAIN)
      throw new InvalidDataException("The ACE archive does not start with its main header.");

    var flags = BinaryPrimitives.ReadUInt16LittleEndian(main[1..]);
    if ((flags & _VOLUMES) != 0)
      throw new NotSupportedException("The ACE archive is one of several volumes, which are not read.");

    this._isSolid = (flags & _SOLID) != 0;
    while (_ReadHeader(data, ref at) is { IsEmpty: false } header) {
      var type = header[0];
      flags = BinaryPrimitives.ReadUInt16LittleEndian(header[1..]);
      long packed = 0;
      var wide = (flags & _IS_64_BIT) != 0;
      if ((flags & _HAS_DATA) != 0)
        packed = wide ? BinaryPrimitives.ReadInt64LittleEndian(header[3..]) : BinaryPrimitives.ReadUInt32LittleEndian(header[3..]);
      if (packed < 0 || packed > data.Length - at)
        throw new InvalidDataException("The ACE archive ends inside a file.");

      if (type is _FILE32 or _FILE64) {
        var size = wide ? BinaryPrimitives.ReadInt64LittleEndian(header[11..]) : BinaryPrimitives.ReadUInt32LittleEndian(header[7..]);
        var rest = header[(wide ? 19 : 11)..];
        var attributes = BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
        var name = CleanName(CodePages.Oem.GetString(rest.Slice(20, BinaryPrimitives.ReadUInt16LittleEndian(rest[18..]))));
        // Folders build on nothing and nothing builds on them.
        if ((attributes & 0x10) == 0) {
          this._members.Add(new(name, size));
          this._entries.Add(new(at, (int)packed, rest[12], (BinaryPrimitives.ReadUInt16LittleEndian(rest[14..]) & 15) + 10, BinaryPrimitives.ReadUInt32LittleEndian(rest[8..]), flags));
        }
      }

      at += (int)packed;
    }
  }

  public override ComicArchiveKind Kind => ComicArchiveKind.Ace;
  public override IReadOnlyList<ArchiveMember> Members => this._members;

  /// <summary>Reads a header and checks it: two bytes of checksum, two of length, and its contents.</summary>
  private static ReadOnlySpan<byte> _ReadHeader(ReadOnlySpan<byte> data, ref int at) {
    if (at > data.Length - 4)
      return [];

    var checksum = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]);
    if (length < 3 || length > data.Length - at - 4)
      throw new InvalidDataException("The ACE archive ends inside a header.");

    var header = data.Slice(at + 4, length);
    if ((ushort)_Checksum(header) != checksum)
      throw new InvalidDataException("The checksum of an ACE header does not match.");
    at += 4 + length;
    return header;
  }

  /// <summary>CRC-32 without the inversion at its end.</summary>
  private static uint _Checksum(ReadOnlySpan<byte> data) => ~Crc32.HashToUInt32(data);

  public override byte[] Read(int index) {
    if (!this._isSolid)
      return this._Unpack(index, new());

    lock (this._unpacked) {
      while (this._unpacked.Count <= index)
        this._unpacked.Add(this._Unpack(this._unpacked.Count, this._decoder));
      return this._unpacked[index];
    }
  }

  private byte[] _Unpack(int index, AceDecompressor decoder) {
    var (name, stated) = this._members[index];
    var entry = this._entries[index];
    if ((entry.Flags & _ENCRYPTED) != 0)
      throw new NotSupportedException($"\"{name}\" is encrypted.");
    if ((entry.Flags & (_FROM_PREVIOUS | _INTO_NEXT)) != 0)
      throw new NotSupportedException($"A part of \"{name}\" is in another volume.");

    var size = CheckSize(name, stated, entry.Packed);
    var result = size == 0 ? [] : decoder.Decompress(this._data.AsMemory(entry.Start, entry.Packed), size, entry.Method, entry.DictionaryBits);
    return size == 0 || _Checksum(result) == entry.Checksum ? result : throw new InvalidDataException($"The checksum of \"{name}\" does not match.");
  }
}
