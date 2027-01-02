using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.MetaRaster;

/// <summary>Reads rasters in the Meta Raster Format: the header with the files it names, or an archive of them.</summary>
public static class MetaRasterReader {

  internal const string HeaderExtension = ".mrf";
  internal const string IndexExtension = ".idx";

  private const int _BLOCK = 512;

  /// <summary>Whether bytes are the start of a header or of an archive that starts with one.</summary>
  internal static bool IsStart(ReadOnlySpan<byte> data)
    => MetaRasterHeader.IsStart(data) || data.Length > _BLOCK + 10 && data.Slice(257, 5).SequenceEqual("ustar"u8) && MetaRasterHeader.IsStart(data[_BLOCK..]);

  /// <summary>Reads a raster, given its header or an archive.</summary>
  public static MetaRasterFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Raster not found.", file.FullName);

    using (var stream = file.OpenRead()) {
      var start = new byte[Math.Min(stream.Length, 2 * _BLOCK)];
      stream.ReadExactly(start);
      if (!MetaRasterHeader.IsStart(start))
        return FromSpan(File.ReadAllBytes(file.FullName));
    }

    if (file.Length > MetaRasterHeader.LargestSize)
      throw new InvalidDataException($"The raster's header has {file.Length} bytes, too many for one.");

    var header = MetaRasterHeader.Parse(Encoding.UTF8.GetString(File.ReadAllBytes(file.FullName)));
    var index = _Beside(file, header.IndexFile, IndexExtension);
    var data = _Beside(file, header.DataFile, header.DataExtension);
    var needed = MetaRasterFile.IndexSize(header);
    var entries = index == null ? null : _ReadIndex(index, header.IndexOffset, needed);
    if (data != null)
      return new(header, new(data, entries));

    // A raster of nothing but empty tiles may have no data at all.
    return entries != null && !entries.AsSpan().ContainsAnyExcept((byte)0)
      ? new(header, new([], entries))
      : throw new FileNotFoundException($"The raster needs the file with its tiles, {header.DataFile ?? header.DataExtension}, beside it.", Path.ChangeExtension(file.FullName, header.DataExtension));
  }

  private static byte[] _ReadIndex(FileInfo file, long offset, long needed) {
    using var stream = file.OpenRead();
    var result = new byte[Math.Clamp(stream.Length - offset, 0, Math.Min(needed, Array.MaxLength))];
    stream.Position = Math.Min(offset, stream.Length);
    stream.ReadExactly(result);
    return result;
  }

  /// <summary>The file a header names, or the one called like it.</summary>
  /// <remarks>Of a full path only the last part counts: it was true elsewhere, and might lead to another machine.</remarks>
  private static FileInfo? _Beside(FileInfo header, string? name, string extension) {
    var folder = header.DirectoryName ?? ".";
    IEnumerable<string> places = string.IsNullOrEmpty(name) || name.Contains('\0')
      ? [Path.ChangeExtension(header.FullName, extension), Path.ChangeExtension(header.FullName, extension.ToUpperInvariant())]
      : name[0] is '/' or '\\' || name.Contains(':')
        ? [Path.Combine(folder, _LastPart(name))]
        : [Path.Combine(folder, name.Replace('\\', '/')), Path.Combine(folder, _LastPart(name))];
    return places.Select(static p => new FileInfo(p)).FirstOrDefault(static f => f.Exists);
  }

  private static string _LastPart(string name) => name[(name.LastIndexOfAny(['/', '\\']) + 1)..];

  /// <summary>Reads an archive of header, index and data.</summary>
  public static MetaRasterFile FromSpan(ReadOnlySpan<byte> data) {
    if (MetaRasterHeader.IsStart(data))
      throw new InvalidDataException("This is the header of a raster. Its tiles are in files beside it, so that it has to be opened by name.");
    if (!IsStart(data))
      throw new InvalidDataException("This is no raster in the Meta Raster Format.");

    var members = new List<(string Name, byte[] Content)>();
    for (var at = 0; at + _BLOCK <= data.Length && data[at] != 0;) {
      var size = _Octal(data.Slice(at + 124, 12));
      var name = _LastPart(Encoding.UTF8.GetString(data.Slice(at, 100)).Split('\0')[0]);
      var isFile = data[at + 156] is 0 or (byte)'0';
      at += _BLOCK;
      if (size > data.Length - at)
        throw new InvalidDataException("The archive with the raster is cut off.");

      if (isFile)
        members.Add((name, data.Slice(at, (int)size).ToArray()));

      at = (int)Math.Min(data.Length, at + (size + _BLOCK - 1) / _BLOCK * _BLOCK);
    }

    if (members.Count == 0)
      throw new InvalidDataException("The archive with the raster holds no files.");

    var (headerName, text) = members[0];
    if (text.Length > MetaRasterHeader.LargestSize)
      throw new InvalidDataException($"The raster's header has {text.Length} bytes, too many for one.");

    var header = MetaRasterHeader.Parse(Encoding.UTF8.GetString(text));
    byte[]? Member(string? named, string extension) {
      var name = named == null ? Path.ChangeExtension(headerName, extension) : _LastPart(named);
      return members.Skip(1).FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Content;
    }

    var index = Member(header.IndexFile, IndexExtension);
    if (index != null && (header.IndexOffset > 0 || index.Length > MetaRasterFile.IndexSize(header)))
      index = index.AsSpan((int)Math.Min(index.Length, header.IndexOffset)) is var rest ? rest[..(int)Math.Min(rest.Length, MetaRasterFile.IndexSize(header))].ToArray() : index;

    return new(header, new(Member(header.DataFile, header.DataExtension) ?? (index != null && !index.AsSpan().ContainsAnyExcept((byte)0) ? [] : throw new InvalidDataException("The archive does not hold the tiles of the raster.")), index));
  }

  private static long _Octal(ReadOnlySpan<byte> digits) {
    var result = 0L;
    foreach (var digit in digits)
      if (digit is >= (byte)'0' and <= (byte)'7')
        result = result * 8 + digit - '0';
      else if (digit is not ((byte)' ' or 0))
        throw new InvalidDataException("The archive with the raster states a size that is no number.");

    return result;
  }
}
