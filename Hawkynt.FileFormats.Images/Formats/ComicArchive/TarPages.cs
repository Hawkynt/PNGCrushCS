using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using FileFormat.Codecs.Archives;
using FileFormat.Codecs.Lzma;
using FileFormat.Codecs.Zstd;

namespace FileFormat.ComicArchive;

/// <summary>A TAR archive, alone or packed as a whole.</summary>
internal sealed class TarPages : PageArchive {

  private const int _BLOCK = 512;

  private readonly List<ArchiveMember> _members = [];
  private readonly List<byte[]> _contents = [];

  public TarPages(byte[] data) {
    var archive = _Unpack(data);
    using var reader = new TarReader(new MemoryStream(archive, false));
    while (reader.GetNextEntry() is { } entry) {
      if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile))
        continue;

      if (entry.Length > archive.Length)
        throw new InvalidDataException($"The TAR archive ends inside \"{entry.Name}\".");

      var content = new byte[entry.Length];
      entry.DataStream?.ReadExactly(content);
      this._members.Add(new(CleanName(entry.Name), content.Length));
      this._contents.Add(content);
    }
  }

  public override ComicArchiveKind Kind => ComicArchiveKind.Tar;
  public override IReadOnlyList<ArchiveMember> Members => this._members;
  public override byte[] Read(int index) => this._contents[index];

  /// <summary>Whether data starts as a TAR archive or as a file one may be packed in.</summary>
  public static bool IsTar(ReadOnlySpan<byte> data) => _IsHeader(data) || _IsPacked(data);

  private static bool _IsPacked(ReadOnlySpan<byte> data)
    => data.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B, 0x08]) || data.StartsWith((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00])
      || data.StartsWith((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD]) || Bzip2Decoder.IsStream(data);

  /// <summary>Whether a block is the header of a file: its checksum is the sum of its bytes, with blanks where it stands itself.</summary>
  private static bool _IsHeader(ReadOnlySpan<byte> data) {
    if (data.Length < _BLOCK || data[0] == 0)
      return false;

    var sum = 8 * ' ';
    for (var i = 0; i < _BLOCK; ++i)
      sum += i is >= 148 and < 156 ? 0 : data[i];
    var stated = 0;
    var digits = 0;
    foreach (var c in data.Slice(148, 8))
      if (c is >= (byte)'0' and <= (byte)'7')
        (stated, digits) = (stated << 3 | c - '0', digits + 1);
      else if (digits > 0 || c != ' ')
        break;
    return digits > 0 && stated == sum;
  }

  private static byte[] _Unpack(byte[] data) {
    const string NAME = "the TAR archive";
    var most = (int)Math.Min(Array.MaxLength, data.Length * 4096L + (1 << 20));
    byte[] result;
    if (data[0] == 0x1F)
      result = _Limited(new GZipStream(new MemoryStream(data, false), CompressionMode.Decompress), most);
    else if (data[0] == 0xFD)
      result = XzCodec.Decompress(data, CheckSize(NAME, XzCodec.UnpackedLength(data), data.Length));
    else if (data[0] == 0x28 && data[1] == 0xB5)
      result = _Zstandard(data, most);
    else if (Bzip2Decoder.IsStream(data))
      result = Bzip2Decoder.Decompress(data, most);
    else
      return data;

    return _IsHeader(result) ? result : throw new InvalidDataException("The packed data is no TAR archive.");
  }

  private static byte[] _Zstandard(byte[] data, int most) {
    using var result = new MemoryStream();
    var decoder = new ZstdDecompressor(new MemoryStream(data, false), most);
    var buffer = new byte[1 << 16];
    while (decoder.Read(buffer, 0, buffer.Length) is > 0 and var count)
      result.Write(buffer, 0, count);
    return result.ToArray();
  }

  private static byte[] _Limited(Stream stream, int most) {
    using (stream) {
      using var result = new MemoryStream();
      var buffer = new byte[1 << 16];
      while (stream.Read(buffer) is > 0 and var count) {
        if (result.Length + count > most)
          throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The TAR archive unpacks to more than {most} bytes."));
        result.Write(buffer, 0, count);
      }

      return result.ToArray();
    }
  }
}
