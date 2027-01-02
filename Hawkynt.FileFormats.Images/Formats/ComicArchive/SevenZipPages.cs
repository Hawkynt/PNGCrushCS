using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using FileFormat.Codecs.Archives;
using FileFormat.Codecs.Lzma;
using FileFormat.Codecs.Zstd;

namespace FileFormat.ComicArchive;

/// <summary>A 7z archive, by 7zFormat.txt of the public-domain LZMA SDK.</summary>
/// <remarks>Chains of coders with one stream each are read; the filters for programs, BCJ2 among them, and encryption are refused by name.</remarks>
internal sealed class SevenZipPages : PageArchive {

  private const int _SIGNATURE_HEADER = 32, _MOST_CODERS = 32;

  private const int _END = 0, _HEADER = 1, _ARCHIVE_PROPERTIES = 2, _ADDITIONAL_STREAMS = 3, _MAIN_STREAMS = 4, _FILES = 5, _PACKED_STREAMS = 6, _FOLDERS = 7, _SUBSTREAMS = 8,
    _SIZES = 9, _CHECKSUMS = 10, _FOLDER = 11, _UNPACKED_SIZES = 12, _SUBSTREAM_COUNTS = 13, _EMPTY_STREAMS = 14, _EMPTY_FILES = 15, _NAMES = 17, _ATTRIBUTES = 21, _PACKED_HEADER = 23;

  private readonly record struct _Coder(ulong Id, byte[] Properties);

  /// <summary>Files packed as one: the coders from the packed bytes to the files, and where the bytes are.</summary>
  private sealed record _Folder(_Coder[] Coders, string? Refusal, int PackedStreams) {
    /// <summary>What each coder puts out, in the order they are listed.</summary>
    public long[] Sizes { get; init; } = [];

    /// <summary>The order the bytes go through the coders.</summary>
    public int[] Order { get; init; } = [];

    /// <summary>The size of all files together; where the coders are refused, it is the largest of theirs.</summary>
    public long UnpackedSize => this.Order.Length > 0 ? this.Sizes[this.Order[^1]] : this.Sizes.Max();

    public uint? Checksum { get; set; }
    public long Start { get; set; }
    public long Packed { get; set; }
    public List<(long Size, uint? Checksum)> Files { get; } = [];
  }

  private readonly record struct _Entry(int Folder, long Start, uint? Checksum);

  private readonly byte[] _data;
  private readonly List<_Folder> _folders = [];
  private readonly List<ArchiveMember> _members = [];
  private readonly List<_Entry> _entries = [];

  // Pages are read one after another, and those of a folder come out together.
  private (int Folder, byte[] Data) _unpacked = (-1, []);
  private readonly object _gate = new();

  public SevenZipPages(byte[] data) {
    this._data = data;
    if (data.Length < _SIGNATURE_HEADER || Crc32.HashToUInt32(data.AsSpan(12, 20)) != BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)))
      throw new InvalidDataException("The start of the 7z archive is damaged.");

    var (start, length) = (BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(12)), BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(20)));
    if (length == 0)
      return;
    if (start < 0 || length < 0 || start > data.Length - _SIGNATURE_HEADER || length > data.Length - _SIGNATURE_HEADER - start)
      throw new InvalidDataException("The 7z archive ends before its list of files.");

    var header = data.AsSpan((int)(_SIGNATURE_HEADER + start), (int)length).ToArray();
    if (Crc32.HashToUInt32(header) != BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28)))
      throw new InvalidDataException("The checksum of the list of files of the 7z archive does not match.");

    for (var depth = 0;; ++depth) {
      var reader = new _Reader(header);
      var type = reader.Byte();
      if (type == _HEADER) {
        this._ReadHeader(reader);
        return;
      }

      if (type != _PACKED_HEADER || depth == 4)
        throw new InvalidDataException("The 7z archive has no list of files.");

      var folders = _ReadStreams(reader);
      if (folders.Count != 1)
        throw new InvalidDataException("The list of files of the 7z archive is not packed as one.");
      header = this._Unpack(folders[0]);
    }
  }

  public override ComicArchiveKind Kind => ComicArchiveKind.SevenZip;
  public override IReadOnlyList<ArchiveMember> Members => this._members;

  #region the list of files

  private void _ReadHeader(_Reader reader) {
    var type = reader.Number();
    if (type == _ARCHIVE_PROPERTIES) {
      while (reader.Number() != _END)
        reader.Skip(reader.Number());
      type = reader.Number();
    }

    if (type == _ADDITIONAL_STREAMS) {
      _ReadStreams(reader);
      type = reader.Number();
    }

    if (type == _MAIN_STREAMS) {
      this._folders.AddRange(_ReadStreams(reader));
      type = reader.Number();
    }

    if (type != _FILES)
      return;

    var count = reader.Count();
    var names = new string[count];
    var attributes = new uint[count];
    bool[] isEmpty = new bool[count], isEmptyFile = [];
    for (type = reader.Number(); type != _END; type = reader.Number()) {
      var field = reader.Slice(reader.Number());
      switch (type) {
        case _EMPTY_STREAMS:
          isEmpty = field.Bits(count);
          break;
        case _EMPTY_FILES:
          isEmptyFile = field.Bits(isEmpty.Count(static e => e));
          break;
        case _NAMES:
          field.RefuseExternal();
          for (var i = 0; i < count; ++i)
            names[i] = field.Text();
          break;
        case _ATTRIBUTES:
          var defined = field.OptionalBits(count);
          field.RefuseExternal();
          for (var i = 0; i < count; ++i)
            if (defined[i])
              attributes[i] = field.UInt32();
          break;
      }
    }

    var streams = this._folders.SelectMany(static (f, i) => {
      var at = 0L;
      return f.Files.Select(file => {
        var entry = new _Entry(i, at, file.Checksum);
        at += file.Size;
        return (Entry: entry, file.Size);
      });
    }).ToList();
    var (next, empty) = (0, 0);
    for (var i = 0; i < count; ++i) {
      var name = CleanName(names[i] ?? "");
      if (isEmpty[i]) {
        // What is no empty file is a folder.
        if (empty < isEmptyFile.Length && isEmptyFile[empty++]) {
          this._members.Add(new(name, 0));
          this._entries.Add(new(-1, 0, null));
        }

        continue;
      }

      if (next >= streams.Count)
        throw new InvalidDataException("The 7z archive lists more files than it has.");

      var (entry, size) = streams[next++];
      const uint UNIX = 0x8000, LINK = 0xA000;
      if ((attributes[i] & UNIX) != 0 && (attributes[i] >> 16 & 0xF000) == LINK)
        continue;
      this._members.Add(new(name, size));
      this._entries.Add(entry);
    }
  }

  private static List<_Folder> _ReadStreams(_Reader reader) {
    List<_Folder> folders = [];
    long start = 0;
    long[] packed = [];
    var hasFiles = false;
    for (var type = reader.Number(); type != _END; type = reader.Number())
      switch (type) {
        case _PACKED_STREAMS:
          start = reader.Number();
          packed = new long[reader.Count()];
          for (type = reader.Number(); type != _END; type = reader.Number())
            if (type == _SIZES)
              for (var i = 0; i < packed.Length; ++i)
                packed[i] = reader.Number();
            else if (type == _CHECKSUMS)
              reader.Checksums(packed.Length);
            else
              reader.Skip(reader.Number());
          break;
        case _FOLDERS:
          if (reader.Number() != _FOLDER)
            throw new InvalidDataException("The 7z archive does not say how its files are packed.");
          var count = reader.Count();
          reader.RefuseExternal();
          for (var i = 0; i < count; ++i)
            folders.Add(_ReadFolder(reader));
          for (type = reader.Number(); type != _END; type = reader.Number())
            if (type == _UNPACKED_SIZES)
              foreach (var folder in folders)
                for (var i = 0; i < folder.Sizes.Length; ++i)
                  folder.Sizes[i] = reader.Number();
            else if (type == _CHECKSUMS) {
              var checksums = reader.Checksums(count);
              for (var i = 0; i < count; ++i)
                folders[i].Checksum = checksums[i];
            } else
              reader.Skip(reader.Number());
          break;
        case _SUBSTREAMS:
          _ReadFiles(reader, folders);
          hasFiles = true;
          break;
        default:
          throw new InvalidDataException($"The 7z archive has a record 0x{type:X} where none belongs.");
      }

    var (at, stream) = (_SIGNATURE_HEADER + start, 0);
    foreach (var folder in folders) {
      if (folder.PackedStreams > packed.Length - stream)
        throw new InvalidDataException("The 7z archive has fewer packed streams than its folders use.");
      (folder.Start, folder.Packed) = (at, packed[stream]);
      for (var i = 0; i < folder.PackedStreams; ++i)
        at = checked(at + packed[stream++]);
      if (!hasFiles)
        folder.Files.Add((folder.UnpackedSize, folder.Checksum));
    }

    return folders;
  }

  /// <summary>Reads the coders, and puts them in the order the bytes take through them.</summary>
  private static _Folder _ReadFolder(_Reader reader) {
    var count = reader.Count();
    if (count is 0 or > _MOST_CODERS)
      throw new InvalidDataException("The 7z archive packs its files with no coder, or too many.");

    var coders = new _Coder[count];
    var (inputs, outputs) = (0, 0);
    for (var i = 0; i < count; ++i) {
      var flags = reader.Byte();
      ulong id = 0;
      for (var j = 0; j < (flags & 15); ++j)
        id = id << 8 | reader.Byte();
      if ((flags & 0x10) != 0) {
        inputs += reader.Count();
        outputs += reader.Count();
      } else
        (inputs, outputs) = (inputs + 1, outputs + 1);
      coders[i] = new(id, (flags & 0x20) != 0 ? reader.Bytes(reader.Number()) : []);
    }

    if (outputs == 0 || inputs < outputs || inputs > _MOST_CODERS * 4)
      throw new InvalidDataException("The coders of the 7z archive do not fit together.");

    var bonds = new (long Input, long Output)[outputs - 1];
    for (var i = 0; i < bonds.Length; ++i)
      bonds[i] = (reader.Number(), reader.Number());
    var packedStreams = inputs - bonds.Length;
    if (packedStreams > 1)
      for (var i = 0; i < packedStreams; ++i)
        reader.Number();

    var refusal = coders.Select(static c => _RefusalOf(c.Id)).FirstOrDefault(static r => r != null);
    if (refusal == null && (inputs != count || outputs != count))
      refusal = "a coder of several streams";
    if (refusal != null)
      return new(coders, refusal, packedStreams) { Sizes = new long[outputs] };

    // The coder whose input no other one fills starts; each other one takes what the one before it puts out.
    List<int> order = [Enumerable.Range(0, count).FirstOrDefault(i => bonds.All(b => b.Input != i), -1)];
    while (order[^1] >= 0 && order.Count < count)
      order.Add(bonds.Where(b => b.Output == order[^1]).Select(static b => (int)b.Input).FirstOrDefault(-1));
    return order.Distinct().Count() == count && order[^1] >= 0 && order[^1] < count
      ? new(coders, null, 1) { Sizes = new long[outputs], Order = [.. order] }
      : throw new InvalidDataException("The coders of the 7z archive do not fit together.");
  }

  private static void _ReadFiles(_Reader reader, List<_Folder> folders) {
    var counts = Enumerable.Repeat(1, folders.Count).ToArray();
    var type = reader.Number();
    for (; type is not (_END or _SIZES or _CHECKSUMS); type = reader.Number())
      if (type == _SUBSTREAM_COUNTS)
        for (var i = 0; i < counts.Length; ++i)
          counts[i] = reader.Count();
      else
        reader.Skip(reader.Number());

    // Of each folder the size of the last file is what the others leave.
    for (var i = 0; i < folders.Count; ++i) {
      var left = folders[i].UnpackedSize;
      for (var j = 1; j <= counts[i]; ++j) {
        var size = j == counts[i] ? left : type == _SIZES ? reader.Number() : throw new InvalidDataException("The 7z archive does not state the sizes of its files.");
        if (size < 0 || size > left)
          throw new InvalidDataException("The files of the 7z archive are larger than what they are packed in.");
        left -= size;
        folders[i].Files.Add((size, counts[i] == 1 ? folders[i].Checksum : null));
      }
    }

    if (type == _SIZES)
      type = reader.Number();
    for (; type != _END; type = reader.Number())
      if (type == _CHECKSUMS) {
        var unknown = folders.Where(static f => f.Files.Count != 1 || f.Checksum == null).ToList();
        var checksums = reader.Checksums(unknown.Sum(static f => f.Files.Count));
        var at = 0;
        foreach (var folder in unknown)
          for (var i = 0; i < folder.Files.Count; ++i)
            folder.Files[i] = folder.Files[i] with { Checksum = checksums[at++] };
      } else
        reader.Skip(reader.Number());
  }

  #endregion

  #region unpacking

  private const ulong _COPY = 0, _DELTA = 3, _LZMA2 = 0x21, _LZMA = 0x030101, _PPMD = 0x030401, _DEFLATE = 0x040108, _BZIP2 = 0x040202, _ZSTANDARD = 0x04F71101;

  private static string? _RefusalOf(ulong id) => id switch {
    _COPY or _DELTA or _LZMA2 or _LZMA or _PPMD or _DEFLATE or _BZIP2 or _ZSTANDARD => null,
    0x06F10701 => "encryption",
    0x04 or 0x05 or 0x06 or 0x07 or 0x08 or 0x09 or 0x0A or 0x0B or >= 0x03030103 and <= 0x03030805 => "a filter for programs",
    0x040109 => "Deflate64",
    _ => $"the unknown method {id:X}"
  };

  public override byte[] Read(int index) {
    var (name, size) = this._members[index];
    var entry = this._entries[index];
    if (entry.Folder < 0)
      return [];

    byte[] result;
    lock (this._gate) {
      if (this._unpacked.Folder != entry.Folder)
        this._unpacked = (entry.Folder, this._Unpack(this._folders[entry.Folder]));
      result = this._unpacked.Data.AsSpan((int)entry.Start, (int)size).ToArray();
    }

    return entry.Checksum == null || Crc32.HashToUInt32(result) == entry.Checksum ? result : throw new InvalidDataException($"The checksum of \"{name}\" does not match.");
  }

  private byte[] _Unpack(_Folder folder) {
    if (folder.Refusal != null)
      throw new NotSupportedException($"The 7z archive uses {folder.Refusal}, which is not read.");
    if (folder.Packed < 0 || folder.Start < 0 || folder.Packed > this._data.Length || folder.Start > this._data.Length - folder.Packed)
      throw new InvalidDataException("The 7z archive ends inside its files.");

    var data = this._data.AsSpan((int)folder.Start, (int)folder.Packed).ToArray();
    foreach (var place in folder.Order) {
      var (id, properties) = folder.Coders[place];
      var size = id == _BZIP2 ? CheckGrowing("a folder", folder.Sizes[place]) : CheckSize("a folder", folder.Sizes[place], data.Length);
      try {
        data = id switch {
          _COPY => data,
          _DELTA => _UndoDelta(data, properties.Length == 1 ? properties[0] + 1 : 1),
          _LZMA2 => _Lzma2(data, size),
          _LZMA => _Lzma(properties, data, size),
          _PPMD => _Ppmd(properties, data, size),
          _DEFLATE => _Inflate(data, size),
          _BZIP2 => Bzip2Decoder.Decompress(data, size),
          _ => ZstdCodec.Decompress(data, size)
        };
      } catch (Exception failure) when (IsDamage(failure)) {
        throw new InvalidDataException("The files of the 7z archive are damaged: " + failure.Message, failure);
      }

      if (data.Length != size)
        throw new InvalidDataException($"The files of the 7z archive unpack to {data.Length} bytes where it states {size}.");
    }

    return folder.Checksum == null || Crc32.HashToUInt32(data) == folder.Checksum ? data : throw new InvalidDataException("The checksum of the files of the 7z archive does not match.");
  }

  private static byte[] _UndoDelta(byte[] data, int distance) {
    for (var i = distance; i < data.Length; ++i)
      data[i] += data[i - distance];
    return data;
  }

  private static byte[] _Lzma2(byte[] data, int size) {
    var result = new byte[size];
    return Lzma2Decoder.Decode(data, 0, data.Length, result).Written == size ? result : throw new InvalidDataException("The LZMA2 data ends too early.");
  }

  private static byte[] _Lzma(byte[] properties, byte[] data, int size) {
    if (properties.Length != 5)
      throw new InvalidDataException("The LZMA data has no properties.");
    var result = new byte[size];
    Lzma2Decoder.DecodeLzma(properties[0], data, 0, data.Length, result);
    return result;
  }

  private static byte[] _Ppmd(byte[] properties, byte[] data, int size) {
    const uint LEAST = 1 << 11, MOST = 1 << 30;
    if (properties.Length != 5 || properties[0] is < 2 or > 64 || BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)) is < LEAST or > MOST)
      throw new InvalidDataException("The PPMd data states no order and memory that can be.");

    var range = new SevenZipPpmdRangeDecoder(data);
    if (!range.IsValidStart)
      throw new InvalidDataException("The PPMd data does not start as it should.");

    var model = new Ppmd7();
    model.Allocate(BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)));
    model.Initialize(properties[0]);
    var result = new byte[size];
    for (var i = 0; i < size; ++i) {
      var value = model.DecodeSymbol(range);
      if (value < 0 || range.Overrun > 0)
        throw new InvalidDataException("The PPMd data is damaged or ends too early.");
      result[i] = (byte)value;
    }

    return result;
  }

  private static byte[] _Inflate(byte[] data, int size) {
    using var stream = new DeflateStream(new MemoryStream(data, false), CompressionMode.Decompress);
    var result = new byte[size];
    stream.ReadExactly(result);
    return result;
  }

  #endregion

  /// <summary>Reads the numbers and lists of a 7z header.</summary>
  private sealed class _Reader(ReadOnlyMemory<byte> data) {
    private int _at;

    public byte Byte() => this._at < data.Length ? data.Span[this._at++] : throw new InvalidDataException("The list of files of the 7z archive is cut short.");

    public byte[] Bytes(long count) => this.Slice(count).Rest;

    private byte[] Rest => data[this._at..].ToArray();

    public void Skip(long count) => this.Slice(count);

    public _Reader Slice(long count) {
      if (count < 0 || count > data.Length - this._at)
        throw new InvalidDataException("The list of files of the 7z archive is cut short.");
      var start = this._at;
      this._at += (int)count;
      return new(data.Slice(start, (int)count));
    }

    /// <summary>A number whose first byte says by its leading ones how many more follow, and has the highest bits behind them.</summary>
    public long Number() {
      var first = this.Byte();
      ulong result = 0;
      var mask = 0x80;
      for (var shift = 0; shift < 64; shift += 8, mask >>= 1) {
        if ((first & mask) == 0) {
          result |= (ulong)(first & mask - 1) << shift;
          break;
        }

        result |= (ulong)this.Byte() << shift;
      }

      return result <= long.MaxValue ? (long)result : throw new InvalidDataException("A number in the 7z archive is too large.");
    }

    /// <summary>A number of things of which each takes up a bit at least.</summary>
    public int Count() => this.Number() is var count && count <= data.Length * 8L ? (int)count : throw new InvalidDataException("The 7z archive states more files than it has room for.");

    public uint UInt32() => (uint)(this.Byte() | this.Byte() << 8 | this.Byte() << 16 | this.Byte() << 24);

    public void RefuseExternal() {
      if (this.Byte() != 0)
        throw new NotSupportedException("The 7z archive keeps its list of files in a place of its own, which is not read.");
    }

    public bool[] Bits(int count) {
      var result = new bool[count];
      byte held = 0;
      for (var i = 0; i < count; ++i) {
        if ((i & 7) == 0)
          held = this.Byte();
        result[i] = (held & 0x80 >> (i & 7)) != 0;
      }

      return result;
    }

    public bool[] OptionalBits(int count) {
      if (this.Byte() == 0)
        return this.Bits(count);
      var result = new bool[count];
      result.AsSpan().Fill(true);
      return result;
    }

    public uint?[] Checksums(int count) => [.. this.OptionalBits(count).Select(defined => defined ? this.UInt32() : (uint?)null)];

    public string Text() {
      StringBuilder result = new();
      while ((this.Byte() | this.Byte() << 8) is not 0 and var value)
        result.Append((char)value);
      return result.ToString();
    }
  }
}
