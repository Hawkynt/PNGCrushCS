using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace FileFormat.EsriCompactCache;

/// <summary>The files a cache is made of: a folder, a ZIP package, or one or two files held in memory.</summary>
internal abstract class CompactCacheStorage {

  /// <summary>Stands for the size of a tile that is a file of its own.</summary>
  public const int WholeFile = -2;

  private const int _LARGEST_TEXT = 64 << 20;

  /// <summary>Uses the files: gives a function that opens one by its name.</summary>
  protected abstract T Use<T>(Func<Func<string, Stream>, T> action);

  /// <summary>The names of all files that may belong to a cache, with slashes between folders.</summary>
  public abstract IReadOnlyList<string> Names { get; }

  private T _Guarded<T>(Func<Func<string, Stream>, T> action) {
    try {
      return this.Use(action);
    } catch (Exception failure) when (failure is NotSupportedException || failure is IOException and not FileNotFoundException and not EndOfStreamException) {
      throw new InvalidDataException($"The cache is damaged: {failure.Message}", failure);
    }
  }

  /// <summary>Reads a whole small file.</summary>
  public byte[] ReadAll(string name) => this._Guarded(open => {
    using var stream = open(name);
    return _Read(stream, _LARGEST_TEXT + 1) is var data && data.Length <= _LARGEST_TEXT ? data : throw new InvalidDataException($"{name} is too large.");
  });

  /// <summary>Reads the start of several files.</summary>
  public IReadOnlyList<byte[]> ReadStarts(IReadOnlyList<string> names, int length) => this._Guarded(open => {
    List<byte[]> result = new(names.Count);
    foreach (var name in names) {
      using var stream = open(name);
      result.Add(_Read(stream, length));
    }

    return result;
  });

  /// <summary>Reads the data of tiles. Places that share their data get the same array.</summary>
  /// <param name="tiles">The file, offset and size of each; see <see cref="WholeFile"/>.</param>
  public byte[][] ReadTiles(IReadOnlyList<(string Name, long Offset, int Length)> tiles) => this._Guarded(open => {
    var result = new byte[tiles.Count][];
    foreach (var group in Enumerable.Range(0, tiles.Count).GroupBy(i => tiles[i].Name)) {
      using var stream = open(group.Key);
      var source = _Seekable(stream, _EndOf(group.Select(i => tiles[i])));
      Dictionary<(long, int), byte[]> known = [];
      var total = 0L;
      foreach (var i in group) {
        var (_, offset, length) = tiles[i];
        if (!known.TryGetValue((offset, length), out var data)) {
          known[(offset, length)] = data = _ReadTile(source, offset, length);
          // Tiles lie beside each other, so together they are no larger than the file.
          if ((total += data.Length) > source.Length)
            throw new InvalidDataException($"Tiles of {group.Key} lie upon each other.");
        }

        result[i] = data;
      }
    }

    return result;
  });

  /// <summary>Reads the numbers of four bytes at so many offsets of a file.</summary>
  public uint[] ReadNumbers(string name, long[] offsets) => this._Guarded(open => {
    using var stream = open(name);
    var source = _Seekable(stream, long.MaxValue);
    var result = new uint[offsets.Length];
    Span<byte> number = stackalloc byte[sizeof(uint)];
    for (var i = 0; i < offsets.Length; ++i) {
      if (offsets[i] > source.Length - number.Length)
        throw new InvalidDataException($"A tile lies behind the end of {name}.");

      source.Position = offsets[i];
      source.ReadExactly(number);
      result[i] = BinaryPrimitives.ReadUInt32LittleEndian(number);
    }

    return result;
  });

  /// <summary>What is unpacked can only be read onwards, so that much of it is kept.</summary>
  private static Stream _Seekable(Stream stream, long end) => stream.CanSeek ? stream : new MemoryStream(_Read(stream, end), false);

  private static long _EndOf(IEnumerable<(string Name, long Offset, int Length)> tiles)
    => tiles.Aggregate(0L, static (end, tile) => tile.Length < 0 || end == long.MaxValue ? long.MaxValue : Math.Max(end, tile.Offset + tile.Length));

  private static byte[] _ReadTile(Stream source, long offset, int length) {
    if (offset > source.Length)
      throw new InvalidDataException("A tile lies behind the end of its bundle.");

    source.Position = offset;
    if (length == WholeFile)
      length = (int)Math.Min(source.Length, int.MaxValue);

    if (length > source.Length - source.Position)
      throw new InvalidDataException("A tile ends behind the end of its bundle.");

    var data = new byte[length];
    source.ReadExactly(data);
    return data.AsSpan().StartsWith(_beheadedPng) ? [0x89, .. "PNG"u8, .. data.AsSpan(0, data.Length - sizeof(uint))] : data;
  }

  /// <summary>A PNG file from its fifth byte on. In Esri's sample package the size of some tiles was written over their first four bytes.</summary>
  private static ReadOnlySpan<byte> _beheadedPng => [0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

  /// <summary>Reads up to so many bytes, going by what comes and not by what is announced.</summary>
  private static byte[] _Read(Stream stream, long limit) {
    using var result = new MemoryStream();
    var buffer = new byte[1 << 16];
    for (int count; result.Length < limit && (count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - result.Length))) > 0;) {
      if (result.Length + count > Array.MaxLength)
        throw new InvalidDataException("A file of the cache is too large.");

      result.Write(buffer, 0, count);
    }

    return result.ToArray();
  }

  /// <summary>A package. It is opened for each use, so that no file stays open.</summary>
  public sealed class Package : CompactCacheStorage {

    private readonly Func<Stream> _open;

    public Package(Func<Stream> open) {
      this._open = open;
      this.Names = this._With(static archive => archive.Entries.Select(static e => e.FullName.Replace('\\', '/')).Distinct(StringComparer.Ordinal).ToList());
    }

    public override IReadOnlyList<string> Names { get; }

    private T _With<T>(Func<ZipArchive, T> action) {
      try {
        using var stream = this._open();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        return action(archive);
      } catch (Exception failure) when (failure is ArgumentException or NotSupportedException or EndOfStreamException) {
        throw new InvalidDataException($"The package is damaged: {failure.Message}", failure);
      }
    }

    protected override T Use<T>(Func<Func<string, Stream>, T> action) => this._With(archive => {
      Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
      foreach (var entry in archive.Entries)
        entries.TryAdd(entry.FullName.Replace('\\', '/'), entry);

      return action(name => entries[name].Open());
    });
  }

  /// <summary>A folder with a <c>conf.xml</c> in it.</summary>
  public sealed class Folder : CompactCacheStorage {

    private readonly DirectoryInfo _root;

    public Folder(DirectoryInfo root) {
      this._root = root;
      var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
      this.Names = [
        .. root.EnumerateFiles().Select(static f => f.Name),
        .. root.EnumerateDirectories().Where(static d => d.Name.Equals("_alllayers", StringComparison.OrdinalIgnoreCase))
          .SelectMany(d => d.EnumerateFiles("*", options)).Select(f => Path.GetRelativePath(root.FullName, f.FullName).Replace('\\', '/'))
      ];
    }

    public override IReadOnlyList<string> Names { get; }

    protected override T Use<T>(Func<Func<string, Stream>, T> action) => action(name => File.OpenRead(Path.Combine(this._root.FullName, name)));
  }

  /// <summary>A bundle alone, with its index beside it if it has one.</summary>
  public sealed class Memory(params (string Name, byte[] Data)[] files) : CompactCacheStorage {

    public override IReadOnlyList<string> Names { get; } = [.. files.Select(static f => f.Name)];

    protected override T Use<T>(Func<Func<string, Stream>, T> action) => action(name => new MemoryStream(files.First(f => f.Name == name).Data, false));
  }
}
