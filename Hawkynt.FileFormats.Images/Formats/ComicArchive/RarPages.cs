using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Text;
using FileFormat.Codecs.Archives;

namespace FileFormat.ComicArchive;

/// <summary>A RAR archive of version 1.5 to 4 or of version 5 and later.</summary>
/// <remarks>
/// The headers follow the technical note of RAR and the readers of CompressionWorkbench (same author, LGPL-3.0-or-later),
/// without what comic books have no use for: volumes, passwords, and streams of NTFS. Those are refused by name.
/// </remarks>
internal sealed class RarPages : PageArchive {

  private const int _SIGNATURE4 = 7, _SIGNATURE5 = 8;

  /// <summary>A file, or a folder or record of the archive that is not listed.</summary>
  private sealed record _Entry(string Name, long Size, int Start, int Packed, bool IsListed) {
    public uint? Checksum { get; init; }
    public int Method { get; init; }
    public int Version { get; init; }
    public long Dictionary { get; init; }
    public bool IsSolid { get; init; }
    public string? Refusal { get; init; }

    /// <summary>The file this one is a copy of, which stands in its place.</summary>
    public string? CopyOf { get; init; }

    /// <summary>Whether its bytes go through the decoder, and so into what later files build on.</summary>
    public bool IsCompressed => this.Method != 0 && (this.Size != 0 || this.Packed > 0);
  }

  private readonly byte[] _data;
  private readonly bool _isVersion5;
  private readonly List<_Entry> _entries = [];
  private readonly List<ArchiveMember> _members = [];
  private readonly List<int> _places = [];

  // Solid archives: the files unpacked one after another, and the decoder that holds what the next one builds on.
  private readonly Dictionary<int, byte[]> _unpacked = [];
  private object? _decoder;
  private int _last = -1;

  public RarPages(byte[] data) {
    this._data = data;
    this._isVersion5 = data.Length > _SIGNATURE5 && data[6] == 1;
    if (this._isVersion5 ? data[7] != 0 : data[6] != 0)
      throw new NotSupportedException("The archive is of a RAR version that is not known.");

    if (this._isVersion5)
      this._ReadHeaders5();
    else
      this._ReadHeaders4();

    for (var i = 0; i < this._entries.Count; ++i)
      if (this._entries[i].IsListed) {
        this._members.Add(new(this._entries[i].Name, this._entries[i].Size));
        this._places.Add(i);
      }
  }

  public override ComicArchiveKind Kind => ComicArchiveKind.Rar;
  public override IReadOnlyList<ArchiveMember> Members => this._members;

  #region headers up to version 4

  private void _ReadHeaders4() {
    const int MAIN = 0x73, FILE = 0x74, SERVICE = 0x7A, END = 0x7B;
    ReadOnlySpan<byte> data = this._data;
    var isSolid = false;
    for (var at = _SIGNATURE4; at <= data.Length - 7;) {
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 5)..]);
      if (length < 7 || length > data.Length - at)
        throw new InvalidDataException("The RAR archive ends inside a header.");

      var header = data.Slice(at, length);
      var type = header[2];
      var flags = BinaryPrimitives.ReadUInt16LittleEndian(header[3..]);
      if (at == _SIGNATURE4) {
        // A comment of RAR 2 inside of this header is not part of what the checksum covers.
        if (type != MAIN || !Matches(header, length) && !(length > 13 && Matches(header, 13)))
          throw new InvalidDataException("The RAR archive does not start with its main header.");
        if ((flags & 0x0080) != 0)
          throw new NotSupportedException("The list of files of the RAR archive is encrypted.");
        if ((flags & 0x0001) != 0)
          throw new NotSupportedException("The RAR archive is one of several volumes, which are not read.");
        isSolid = (flags & 0x0008) != 0;
        at += length;
        continue;
      }

      if (type == END)
        return;

      at += length;
      long packed = (flags & 0x8000) != 0 && length >= 11 ? BinaryPrimitives.ReadUInt32LittleEndian(header[7..]) : 0;
      if (type is FILE or SERVICE) {
        if (length < 32)
          throw new InvalidDataException("The RAR archive has a file without the fields of one.");

        packed = BinaryPrimitives.ReadUInt32LittleEndian(header[7..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(header[11..]);
        var place = 32;
        if ((flags & 0x0100) != 0) {
          packed |= (long)BinaryPrimitives.ReadUInt32LittleEndian(header[32..]) << 32;
          size |= (long)BinaryPrimitives.ReadUInt32LittleEndian(header[36..]) << 32;
          place = 40;
        }

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
        var name = _DecodeName(header.Slice(place, nameLength), (flags & 0x0200) != 0, header[15] is 3 or 5);
        // The length of everything the checksum covers: a comment of the file may follow it.
        var covered = place + nameLength + ((flags & 0x0400) != 0 ? 8 : 0);
        if (!Matches(header, length) && !(covered <= length && Matches(header, covered)))
          throw new InvalidDataException($"The checksum of the RAR header of \"{name}\" does not match.");
        if (packed < 0 || packed > data.Length - at)
          throw new InvalidDataException($"The RAR archive ends inside \"{name}\".");

        var (host, attributes) = (header[15], BinaryPrimitives.ReadUInt32LittleEndian(header[28..]));
        var isFolder = (flags & 0x00E0) == 0x00E0 || host <= 2 && (attributes & 0x10) != 0 || host is 3 or 5 && (attributes & 0xF000) == 0x4000;
        var isLink = host == 3 && (attributes & 0xF000) == 0xA000;
        var version = header[24];
        if (type == FILE && !isFolder)
          this._entries.Add(new(CleanName(name), size, at, (int)packed, !isLink) {
            Checksum = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
            Method = header[25] - 0x30,
            Version = version,
            Dictionary = 1L << 16 + (flags >> 5 & 7),
            // RAR 1.5 says it once for the whole archive, later versions say it of every file.
            IsSolid = version <= 15 ? isSolid && this._entries.Count > 0 : (flags & 0x0010) != 0,
            Refusal = (flags & 0x0004) != 0 ? "is encrypted" : (flags & 0x0003) != 0 ? "continues in another volume, which is not read" : null
          });
      }

      if (packed < 0 || packed > data.Length - at)
        throw new InvalidDataException("The RAR archive ends inside a record.");
      at += (int)packed;
    }

    static bool Matches(ReadOnlySpan<byte> header, int length)
      => BinaryPrimitives.ReadUInt16LittleEndian(header) == (ushort)Crc32.HashToUInt32(header[2..length]);
  }

  /// <summary>A name as RAR 2.9 to 4 keep it: in the characters of DOS, and where those do not do, a second time in packed UTF-16.</summary>
  private static string _DecodeName(ReadOnlySpan<byte> field, bool isUnicode, bool isUnix) {
    var zero = field.IndexOf((byte)0);
    var plain = zero < 0 ? field : field[..zero];
    if (!isUnicode) {
      try {
        return (isUnix ? new UTF8Encoding(false, true) : CodePages.Oem).GetString(plain);
      } catch (DecoderFallbackException) {
        return CodePages.Oem.GetString(plain);
      }
    }

    return zero < 0 ? Encoding.UTF8.GetString(field) : _DecodeUnicode(plain, field[(zero + 1)..]) is { Length: > 0 } name ? name : CodePages.Oem.GetString(plain);
  }

  /// <summary>Two bits for every character say how it is kept: one byte, one with the common upper half, two, or a run taken from the plain name.</summary>
  private static string _DecodeUnicode(ReadOnlySpan<byte> plain, ReadOnlySpan<byte> packed) {
    StringBuilder result = new();
    if (packed.IsEmpty)
      return "";

    var upper = packed[0] << 8;
    var (at, flags, left) = (1, 0, 0);
    while (at < packed.Length) {
      if (left == 0) {
        flags = packed[at++];
        left = 8;
      }

      if (at >= packed.Length)
        break;

      left -= 2;
      var value = packed[at++];
      switch (flags >> left & 3) {
        case 0:
          result.Append((char)value);
          break;
        case 1:
          result.Append((char)(upper | value));
          break;
        case 2 when at < packed.Length:
          result.Append((char)(value | packed[at++] << 8));
          break;
        case 3:
          var (shift, high) = (value & 0x80) == 0 ? (0, 0) : at < packed.Length ? (packed[at++], upper) : (0, 0);
          for (var count = (value & 0x7F) + 2; count > 0 && result.Length < plain.Length; --count)
            result.Append((char)((byte)(plain[result.Length] + shift) | high));
          break;
      }
    }

    return result.ToString();
  }

  #endregion

  #region headers of version 5

  private void _ReadHeaders5() {
    const int MAIN = 1, FILE = 2, ENCRYPTION = 4, END = 5;
    ReadOnlySpan<byte> data = this._data;
    for (var at = _SIGNATURE5; at < data.Length;) {
      var place = at + 4;
      var length = _Number(data, ref place);
      if (length is < 2 or > 2 << 20 || length > data.Length - place)
        throw new InvalidDataException("The RAR archive ends inside a header.");
      var end = place + (int)length;
      if (Crc32.HashToUInt32(data[(at + 4)..end]) != BinaryPrimitives.ReadUInt32LittleEndian(data[at..]))
        throw new InvalidDataException("The checksum of a RAR header does not match.");

      var isFirst = at == _SIGNATURE5;
      at = end;
      var header = data[..end];
      var type = _Number(header, ref place);
      var flags = _Number(header, ref place);
      var extra = (flags & 1) != 0 ? _Number(header, ref place) : 0;
      var packed = (flags & 2) != 0 ? _Number(header, ref place) : 0;
      if (extra > end - place || extra < 0 || packed < 0 || packed > data.Length - at)
        throw new InvalidDataException("The RAR archive ends inside a file.");

      switch (type) {
        case ENCRYPTION:
          throw new NotSupportedException("The list of files of the RAR archive is encrypted.");
        case MAIN when (_Number(header, ref place) & 1) != 0:
          throw new NotSupportedException("The RAR archive is one of several volumes, which are not read.");
        case END:
          return;
        case FILE:
          this._ReadFile5(header, place, end - (int)extra, (flags & 0x18) != 0, at, (int)packed);
          break;
        case not MAIN when isFirst:
          throw new InvalidDataException("The RAR archive does not start with its main header.");
      }

      at += (int)packed;
    }
  }

  private void _ReadFile5(ReadOnlySpan<byte> header, int place, int extra, bool isSplit, int start, int packed) {
    var flags = _Number(header, ref place);
    var size = _Number(header, ref place);
    _Number(header, ref place);
    if ((flags & 2) != 0)
      place += 4;
    uint? checksum = null;
    if ((flags & 4) != 0) {
      checksum = BinaryPrimitives.ReadUInt32LittleEndian(header[place..]);
      place += 4;
    }

    var packing = _Number(header, ref place);
    _Number(header, ref place);
    var nameLength = _Number(header, ref place);
    if (nameLength < 0 || nameLength > extra - place)
      throw new InvalidDataException("The RAR archive has a file without a name.");
    var name = CleanName(Encoding.UTF8.GetString(header.Slice(place, (int)nameLength)));
    if ((flags & 1) != 0)
      return;

    var version = (int)(packing & 0x3F);
    var refusal = isSplit ? "continues in another volume, which is not read"
      : (flags & 8) != 0 ? "does not state its size"
      : version > 1 ? $"is packed by version {version} of a method that is not known" : null;
    string? copyOf = null;
    var isLink = false;
    for (var at = extra; at < header.Length;) {
      var length = _Number(header, ref at);
      if (length <= 0 || length > header.Length - at)
        break;

      var record = header[..(at + (int)length)];
      var next = record.Length;
      switch (_Number(record, ref at)) {
        case 1:
          refusal = "is encrypted";
          break;
        case 5:
          var kind = _Number(record, ref at);
          _Number(record, ref at);
          var targetLength = _Number(record, ref at);
          if (targetLength >= 0 && targetLength <= record.Length - at && kind is 4 or 5)
            copyOf = CleanName(Encoding.UTF8.GetString(record.Slice(at, (int)targetLength)));
          else
            isLink = true;
          break;
      }

      at = next;
    }

    this._entries.Add(new(name, size, start, packed, !isLink) {
      Checksum = checksum,
      Method = (int)(packing >> 7 & 7),
      // Version 1 differs by larger dictionaries; a bit says where its packing is that of version 0 nevertheless.
      Version = version == 1 && (packing & 0x100000) == 0 ? 1 : 0,
      Dictionary = version == 0 ? 0x20000L << (int)(packing >> 10 & 15) : (32L + (packing >> 15 & 31)) << 12 + (int)(packing >> 10 & 31),
      IsSolid = (packing & 0x40) != 0,
      Refusal = refusal,
      CopyOf = copyOf
    });
  }

  /// <summary>A number in groups of seven bits, the lowest first.</summary>
  private static long _Number(ReadOnlySpan<byte> data, ref int at) {
    ulong result = 0;
    for (var shift = 0; shift < 70; shift += 7) {
      if (at >= data.Length)
        throw new InvalidDataException("The RAR archive ends inside a number.");
      var value = data[at++];
      result |= (ulong)(value & 0x7F) << shift;
      if (value < 0x80)
        return (long)result;
    }

    throw new InvalidDataException("A number in the RAR archive does not end.");
  }

  #endregion

  public override byte[] Read(int index) {
    lock (this._unpacked)
      return this._Read(this._places[index]);
  }

  private byte[] _Read(int place) {
    var entry = this._entries[place];
    if (entry.CopyOf is { } original) {
      var source = this._entries.FindLastIndex(place, e => e.CopyOf == null && e.Name == original);
      return source >= 0 ? this._Read(source) : throw new InvalidDataException($"\"{entry.Name}\" is a copy of \"{original}\", which the archive does not have.");
    }

    if (this._unpacked.TryGetValue(place, out var known))
      return known;
    if (!entry.IsCompressed || !entry.IsSolid && !this._IsContinued(place))
      return this._Unpack(place, false);

    // Back to the first file of the row, or on from where the decoder stands.
    var first = place;
    while (this._entries[first].IsSolid && this._Previous(first) is >= 0 and var previous)
      first = previous;
    if (this._last >= first && this._last < place)
      first = this._last + 1;
    else
      this._last = -1;
    for (var i = first; i <= place; ++i)
      if (this._entries[i].IsCompressed)
        this._unpacked[i] = this._Unpack(i, true);
    return this._unpacked[place];
  }

  private int _Previous(int place) => place == 0 ? -1 : this._entries.FindLastIndex(place - 1, place, static e => e.IsCompressed);

  private bool _IsContinued(int place) => this._entries.FindIndex(place + 1, static e => e.IsCompressed) is >= 0 and var next && this._entries[next].IsSolid;

  private byte[] _Unpack(int place, bool isRow) {
    var entry = this._entries[place];
    if (entry.Refusal != null)
      throw new NotSupportedException($"\"{entry.Name}\" {entry.Refusal}.");

    var size = CheckSize(entry.Name, entry.Size, entry.Packed);
    var packed = this._data.AsSpan(entry.Start, entry.Packed);
    byte[] result;
    if (entry.Method == 0)
      result = packed.ToArray();
    else {
      var decoder = isRow && entry.IsSolid && this._last >= 0 ? this._decoder : null;
      try {
        result = this._isVersion5 ? this._Unpack5(entry, place, packed, size, ref decoder, isRow) : _Unpack4(entry, packed, size, ref decoder);
      } catch (Exception failure) when (failure is InvalidDataException || IsDamage(failure)) {
        this._last = -1;
        throw new InvalidDataException($"\"{entry.Name}\" is damaged: {failure.Message}", failure);
      }

      if (isRow)
        (this._decoder, this._last) = (decoder, place);
    }

    return result.Length == size && (entry.Checksum == null || Crc32.HashToUInt32(result) == entry.Checksum) ? result : throw new InvalidDataException($"The checksum of \"{entry.Name}\" does not match.");
  }

  private static byte[] _Unpack4(_Entry entry, ReadOnlySpan<byte> packed, int size, ref object? decoder) {
    switch (entry.Version) {
      case <= 15:
        var first = decoder as Rar1Decoder ?? new();
        decoder = first;
        return first.Decompress(packed, size);
      case <= 20 or 26:
        var second = decoder as Rar2Decoder ?? new();
        decoder = second;
        return second.Decompress(packed, size);
      case <= 36:
        var third = decoder as Rar3Decoder ?? new();
        decoder = third;
        using (MemoryStream input = new(packed.ToArray(), false), output = new()) {
          third.Decompress(input, packed.Length, size, output, (int)long.Log2(Math.Min(entry.Dictionary, 1 << 22)));
          return output.ToArray();
        }
      default:
        throw new NotSupportedException($"\"{entry.Name}\" is packed for version {entry.Version / 10m} of RAR, which is not known.");
    }
  }

  private byte[] _Unpack5(_Entry entry, int place, ReadOnlySpan<byte> packed, int size, ref object? decoder, bool isRow) {
    if (entry.Version != 0)
      throw new NotSupportedException($"\"{entry.Name}\" is packed with the large dictionaries of RAR 7, which are not read.");

    var isContinued = decoder is Rar5Unpacker;
    if (decoder is not Rar5Unpacker unpacker) {
      // The window need not be larger than all that will go through it.
      var total = entry.Size;
      if (isRow)
        for (var i = place + 1; i < this._entries.Count && this._entries[i] is var next && (!next.IsCompressed || next.IsSolid); ++i)
          if (next.IsCompressed)
            total += CheckSize(next.Name, next.Size, next.Packed);
      decoder = unpacker = new(Rar5Unpacker.WindowFor(entry.Dictionary, total));
    }

    using MemoryStream input = new(packed.ToArray(), false), output = new();
    unpacker.Unpack(input, packed.Length, size, output, isContinued);
    return output.ToArray();
  }
}
