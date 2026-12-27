using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace FileFormat.SrtmHgt;

/// <summary>Reads SRTM tiles, plain, under gzip or in a zip archive.</summary>
public static class SrtmHgtReader {

  /// <summary>What a zip entry's local header has before its name.</summary>
  private const int _ZIP_ENTRY_HEAD = 30;

  /// <summary>What a gzip stream has before the name of what it holds.</summary>
  private const int _GZIP_HEAD = 10;

  /// <summary>How many bytes one of a Deflate stream can become at most.</summary>
  private const int _LARGEST_RATIO = 1032;

  /// <summary>The names a tile goes by inside an archive.</summary>
  private static readonly string[] _entryExtensions = [".hgt", ".hgts", ".raw", ".swb"];

  /// <summary>Whether a file's name and size make it a tile that lies in no archive.</summary>
  /// <remarks>
  /// Such a file opens with heights, and heights can look like any signature: 474 metres twice is the start of an
  /// SGI picture, and 1 metre before the open sea that of a TrueType font. So this is asked before the signatures.
  /// </remarks>
  public static bool IsBareTile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Extension.ToLowerInvariant() is ".hgt" or ".hgts" or ".swb" && file.Exists && SrtmHgtLayout.OfSize(file.Length) != null;
  }

  /// <summary>Reads a tile from a file, whose name says where the tile lies.</summary>
  public static SrtmHgtFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SRTM tile not found.", file.FullName);

    // The size settles what is no tile before any of it is read.
    using var stream = file.OpenRead();
    if (SrtmHgtLayout.OfSize(stream.Length) == null) {
      var head = new byte[4];
      var length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
      if (!IsGzip(head.AsSpan(0, length)) && !IsZip(head.AsSpan(0, length)))
        throw _WrongSize("file", stream.Length);
    }

    stream.Position = 0;
    var data = new byte[stream.Length];
    stream.ReadExactly(data);
    var tile = FromSpan(data);
    return SrtmHgtTile.FromFileName(file.Name) is { } place ? tile.At(place) : tile;
  }

  /// <summary>Reads a tile from bytes. An archive names the tile inside it; bare posts do not say where they lie.</summary>
  public static SrtmHgtFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a tile from bytes. An archive names the tile inside it; bare posts do not say where they lie.</summary>
  public static SrtmHgtFile FromSpan(ReadOnlySpan<byte> data) {
    // Size first: a bare tile may well begin with an archive's magic, and an archive is not a tile's size.
    if (SrtmHgtLayout.OfSize(data.Length) is { } layout)
      return _Parse(data, layout, SrtmHgtContainer.None, null);
    if (IsGzip(data))
      return _FromGzip(data);
    if (IsZip(data))
      return _FromZip(data);

    throw _WrongSize("file", data.Length);
  }

  internal static bool IsGzip(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0x1F && data[1] == 0x8B && data[2] == 8;

  internal static bool IsZip(ReadOnlySpan<byte> data) => data.StartsWith("PK\x03\x04"u8);

  /// <summary>The name of the first thing in an archive, if so much of it is there.</summary>
  internal static string? PeekName(ReadOnlySpan<byte> data) {
    if (IsGzip(data)) {
      const int hasExtra = 4;
      const int hasName = 8;
      if (data.Length <= _GZIP_HEAD || (data[3] & hasName) == 0)
        return null;

      var start = _GZIP_HEAD;
      if ((data[3] & hasExtra) != 0)
        start = data.Length < start + 2 ? data.Length : start + 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[start..]);
      if (start >= data.Length)
        return null;

      var length = data[start..].IndexOf((byte)0);
      return length < 0 ? null : Encoding.Latin1.GetString(data.Slice(start, length));
    }

    if (!IsZip(data) || data.Length < _ZIP_ENTRY_HEAD)
      return null;

    var size = BinaryPrimitives.ReadUInt16LittleEndian(data[26..]);
    return data.Length < _ZIP_ENTRY_HEAD + size ? null : Encoding.Latin1.GetString(data.Slice(_ZIP_ENTRY_HEAD, size));
  }

  /// <summary>Whether something in an archive is called what a tile is called.</summary>
  internal static bool IsTileName(string name) => _entryExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

  private static InvalidDataException _WrongSize(string what, long size)
    => new($"This {what} has {size} bytes, and an SRTM tile has {string.Join(", ", SrtmHgtLayout.All.Select(static l => $"{l.Size} ({l.Width}x{l.Height}, {l.SampleType})"))}.");

  private static SrtmHgtFile _FromGzip(ReadOnlySpan<byte> data) {
    // The stream ends with the size it unpacks to, so that what is no tile need not be unpacked.
    var size = data.Length < 4 ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(data[^4..]);
    if (SrtmHgtLayout.OfSize(size) is not { } layout)
      throw _WrongSize("gzip stream", size);

    using var gzip = new GZipStream(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);
    return _Parse(_Unpack(gzip, layout.Size, data.Length), layout, SrtmHgtContainer.Gzip, PeekName(data));
  }

  private static SrtmHgtFile _FromZip(ReadOnlySpan<byte> data) {
    using var archive = _Open(data);
    var tiles = archive.Entries.Where(static e => IsTileName(e.Name)).Take(2).ToArray();
    if (tiles.Length != 1)
      throw new InvalidDataException(tiles.Length == 0 ? "The zip archive holds no SRTM tile." : "The zip archive holds several SRTM tiles, and a file is one of them.");

    if (SrtmHgtLayout.OfSize(tiles[0].Length) is not { } layout)
      throw _WrongSize("zip entry", tiles[0].Length);

    try {
      using var entry = tiles[0].Open();
      return _Parse(_Unpack(entry, layout.Size, data.Length), layout, SrtmHgtContainer.Zip, tiles[0].Name);
    } catch (NotSupportedException failure) {
      throw new InvalidDataException($"The zip archive's tile does not unpack: {failure.Message}", failure);
    }
  }

  private static ZipArchive _Open(ReadOnlySpan<byte> data) {
    try {
      return new(new MemoryStream(data.ToArray(), false), ZipArchiveMode.Read);
    } catch (Exception failure) when (failure is ArgumentException or IOException or NotSupportedException) {
      throw new InvalidDataException($"The zip archive cannot be opened: {failure.Message}", failure);
    }
  }

  /// <summary>Unpacks exactly so many bytes.</summary>
  private static byte[] _Unpack(Stream source, int size, int packed) {
    if (size > (long)packed * _LARGEST_RATIO)
      throw new InvalidDataException($"The archive states {size} bytes for its SRTM tile, more than its own {packed} can hold.");

    var result = new byte[size];
    try {
      var length = source.ReadAtLeast(result, size, throwOnEndOfStream: false);
      if (length < size)
        throw new InvalidDataException($"it ends after {length} of {size} bytes");
      if (source.ReadByte() >= 0)
        throw new InvalidDataException($"it goes on after {size} bytes");
    } catch (Exception failure) when (failure is InvalidDataException or IOException) {
      throw new InvalidDataException($"The archive around this SRTM tile does not unpack: {failure.Message}", failure);
    }

    return result;
  }

  private static SrtmHgtFile _Parse(ReadOnlySpan<byte> data, SrtmHgtLayout layout, SrtmHgtContainer container, string? name) {
    var tile = SrtmHgtTile.FromFileName(name);
    switch (layout.SampleType) {
      case SrtmHgtSampleType.Byte:
        return new(layout, tile, container) { Bytes = data.ToArray() };
      case SrtmHgtSampleType.Int16: {
        var elevations = MemoryMarshal.Cast<byte, short>(data).ToArray();
        if (BitConverter.IsLittleEndian)
          BinaryPrimitives.ReverseEndianness(elevations, elevations);

        return new(layout, tile, container) { Elevations = elevations };
      }
      default: {
        var bits = MemoryMarshal.Cast<byte, int>(data).ToArray();
        if (BitConverter.IsLittleEndian)
          BinaryPrimitives.ReverseEndianness(bits, bits);

        return new(layout, tile, container) { FractionalElevations = MemoryMarshal.Cast<int, float>(bits).ToArray() };
      }
    }
  }
}
