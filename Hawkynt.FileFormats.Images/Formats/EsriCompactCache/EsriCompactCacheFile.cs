using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;
using FileFormat.TileSet;

namespace FileFormat.EsriCompactCache;

/// <summary>A map of ArcGIS cut into tiles: a tile package (<c>.tpkx</c>, <c>.tpk</c>), the folder of a cache by its <c>conf.xml</c>, or one bundle of it.</summary>
/// <remarks>Built from GDAL's <c>esric_dataset.cpp</c> (MIT) and Esri's descriptions; see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed partial class EsriCompactCacheFile :
    IImageFormatReader<EsriCompactCacheFile>, IImageToRawImage<EsriCompactCacheFile>,
    IImageFromRawImage<EsriCompactCacheFile>, IImageFormatWriter<EsriCompactCacheFile>,
    IImageInfoReader<EsriCompactCacheFile>, IMultiImageFileFormat<EsriCompactCacheFile> {

  private const int _SIDE = CompactCacheBundle.Side;
  private const int _TILE_SIZE = 256;
  private const int _FINEST_WRITTEN_LEVEL = 22;
  private const int _FINEST_LEVEL = 30; // what GDAL opens
  private const int _MOST_WRITTEN_BUNDLES = 1024;
  private const long _LARGEST_IN_MEMORY = 256 << 20;
  private const string _CONFIGURATION = "conf.xml";
  private const string _PREFIX = "EsriCompactCache.";

  static string IImageFormatMetadata<EsriCompactCacheFile>.PrimaryExtension => ".tpkx";
  static string[] IImageFormatMetadata<EsriCompactCacheFile>.FileExtensions => [".tpkx", ".tpk", ".bundle", ".bundlx"];
  static EsriCompactCacheFile IImageFormatReader<EsriCompactCacheFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static EsriCompactCacheFile IImageFormatReader<EsriCompactCacheFile>.FromFile(FileInfo file) => FromFile(file);
  static byte[] IImageFormatWriter<EsriCompactCacheFile>.ToBytes(EsriCompactCacheFile file) => ToBytes(file);
  static bool? IImageFormatMetadata<EsriCompactCacheFile>.MatchesSignature(ReadOnlySpan<byte> header) => MatchesSignature(header) ? true : null;

  /// <summary>Where the data of a tile is.</summary>
  private readonly record struct _Place(string Name, long Offset, int Length);

  private readonly Func<byte[]>? _original;
  private readonly CompactCacheStorage _storage;
  private readonly IReadOnlyDictionary<int, Dictionary<(long Column, long Row), _Place>> _places;
  private readonly bool _isIncomplete;

  private EsriCompactCacheFile(CompactCacheStorage storage, CompactCacheScheme? scheme, IReadOnlyList<_Source> sources, Func<byte[]>? original) {
    (this._storage, this.Scheme, this._original) = (storage, scheme, original);

    Dictionary<int, Dictionary<(long, long), _Place>> places = [];
    List<TileLevel> levels = [];
    (int Width, int Height)? size = scheme is { } stated ? (stated.TileWidth, stated.TileHeight) : null;
    var byLevel = sources.GroupBy(static s => s.Level).OrderByDescending(static g => g.Key).ToList();
    foreach (var level in byLevel) {
      // The names alone tell of most fine levels that they are too large, before anything is read.
      if (size is { } tile && scheme != null && _LeastPixels([.. level], tile) > TileLevel.MaximumPixels) {
        this._isIncomplete = true;
        continue;
      }

      var found = _Find(storage, [.. level]);
      if (found.Count == 0)
        continue;

      if (size == null || levels.Count == 0) {
        var first = found.First().Value;
        var data = storage.ReadTiles([(first.Name, first.Offset, first.Length)])[0];
        var actual = _CheckTile(data);
        if (size is { } expected && expected != actual)
          throw new InvalidDataException($"The cache says its tiles are {expected.Width} by {expected.Height} pixels. They are {actual.Width} by {actual.Height}.");

        size = actual;
        this.TileFormat = TilePicture.NameOf(data)!;
      }

      var made = new TileLevel(level.Key, size.Value.Width, size.Value.Height, found.Keys.Select(static k => new Tile(k.Column, k.Row, [])), scheme?.BoundsOf(level.Key));
      if (!made.IsPicture && scheme == null)
        levels.AddRange(_Blocks(made));
      else if (made.IsPicture)
        levels.Add(made);
      else {
        this._isIncomplete = true;
        continue;
      }

      places[level.Key] = found;
    }

    if (levels.Count == 0)
      throw new InvalidDataException(this._isIncomplete ? $"No level of the cache is a picture of at most {TileLevel.MaximumPixels} pixels." : "The cache has no tiles.");

    (this.Levels, this._places) = (levels, places);
  }

  /// <summary>How the map is divided, or <c>null</c> for a bundle alone.</summary>
  public CompactCacheScheme? Scheme { get; }

  /// <summary>The pictures: the levels that have tiles and are not too large, the finest first.</summary>
  /// <remarks>A bundle alone has one, or several blocks of 2^28 pixels at most.</remarks>
  public IReadOnlyList<TileLevel> Levels { get; }

  /// <summary>The format of the first tile: <c>PNG</c> or <c>JPEG</c>.</summary>
  public string TileFormat { get; } = "PNG";

  #region finding the tiles

  /// <summary>A bundle or a single tile by its name.</summary>
  private readonly record struct _Source(int Level, long Column, long Row, string Name, string? Index, bool IsTile);

  [GeneratedRegex(@"^L(\d{2,4})/R([0-9a-f]{4,8})C([0-9a-f]{4,8})\.(bundle|bundlx)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex _BundleName();

  [GeneratedRegex(@"^L(\d{2,4})/R([0-9a-f]{8})/C([0-9a-f]{8})\.(png|jpg|jpeg)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex _TileName();

  private static long _Hex(Group group) => long.Parse(group.ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

  private static List<_Source> _SourcesBelow(CompactCacheStorage storage, string folder) {
    Dictionary<(int, long, long), (string? Bundle, string? Index)> bundles = [];
    List<_Source> result = [];
    foreach (var name in storage.Names) {
      if (!name.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
        continue;

      var rest = name[folder.Length..];
      if (_BundleName().Match(rest) is { Success: true } bundle) {
        var key = (int.Parse(bundle.Groups[1].ValueSpan, CultureInfo.InvariantCulture), _Hex(bundle.Groups[3]), _Hex(bundle.Groups[2]));
        var pair = bundles.GetValueOrDefault(key);
        bundles[key] = bundle.Groups[4].ValueSpan[^1] is 'x' or 'X' ? pair with { Index = name } : pair with { Bundle = name };
      } else if (_TileName().Match(rest) is { Success: true } tile)
        result.Add(new(int.Parse(tile.Groups[1].ValueSpan, CultureInfo.InvariantCulture), _Hex(tile.Groups[3]), _Hex(tile.Groups[2]), name, null, true));
    }

    foreach (var ((level, column, row), (bundle, index)) in bundles)
      if (bundle != null && column % _SIDE == 0 && row % _SIDE == 0)
        result.Add(new(level, column, row, bundle, index, false));
    return result;
  }

  /// <summary>The least a level can have: bundles on its edges have at least one tile.</summary>
  private static double _LeastPixels(List<_Source> sources, (int Width, int Height) tile) {
    double Least(Func<_Source, long> place) {
      var (first, last) = (sources.Min(place), sources.Max(place));
      return last == first ? 1 : sources[0].IsTile ? last - first + 1 : last - first - _SIDE + 2;
    }

    return Least(static s => s.Column) * tile.Width * Least(static s => s.Row) * tile.Height;
  }

  private static Dictionary<(long Column, long Row), _Place> _Find(CompactCacheStorage storage, List<_Source> sources) {
    Dictionary<(long, long), _Place> result = [];
    foreach (var source in sources.Where(static s => s.IsTile))
      result.TryAdd((source.Column, source.Row), new(source.Name, 0, CompactCacheStorage.WholeFile));

    var bundles = sources.Where(static s => !s.IsTile).ToList();
    var starts = storage.ReadStarts([.. bundles.Select(static b => b.Name)], CompactCacheBundle.IndexedLength);
    for (var i = 0; i < bundles.Count; ++i) {
      var bundle = bundles[i];
      var entries = CompactCacheBundle.VersionOf(starts[i]) switch {
        2 => CompactCacheBundle.ReadIndex(starts[i]),
        1 => CompactCacheBundle.ReadIndex(
          storage.ReadAll(bundle.Index ?? throw new InvalidDataException($"The index of {bundle.Name}, a .bundlx, is not beside it.")), offsets => storage.ReadNumbers(bundle.Name, offsets)),
        _ => throw new InvalidDataException($"{bundle.Name} is no bundle of tiles.")
      };
      foreach (var entry in entries)
        result.TryAdd((bundle.Column + entry.Column, bundle.Row + entry.Row), new(bundle.Name, entry.Offset, entry.Length));
    }

    return result;
  }

  private static (int Width, int Height) _CheckTile(byte[] data)
    => TilePicture.NameOf(data) is "PNG" or "JPEG" && TilePicture.SizeOf(data) is { } size ? size
      : throw new InvalidDataException(
        data.AsSpan().StartsWith("Lerc2 "u8) || data.AsSpan().StartsWith("CntZImage "u8) ? "The tiles of the cache are elevations in LERC, which are no pictures."
        : data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]) ? "The tiles of the cache are packed data, as vector tiles are, and no pictures."
        : "The tiles of the cache are no pictures in PNG or JPEG.");

  /// <summary>Parts of a bundle that is too large for one picture.</summary>
  private static IEnumerable<TileLevel> _Blocks(TileLevel whole) {
    var side = _SIDE;
    while (side > 1 && (long)side * side * whole.TileWidth * whole.TileHeight > TileLevel.MaximumPixels)
      side /= 2;
    return whole.Tiles.GroupBy(t => (Row: t.Row / side, Column: t.Column / side)).OrderBy(static g => g.Key)
      .Select(block => new TileLevel(whole.Zoom, whole.TileWidth, whole.TileHeight, block, null)).Where(static l => l.IsPicture);
  }

  #endregion

  #region reading

  /// <summary>Whether bytes are a bundle, its index, or the start of a package that has bundles.</summary>
  public static bool MatchesSignature(ReadOnlySpan<byte> header) {
    const int LOCAL_HEADER = 30;
    if (CompactCacheBundle.VersionOf(header) != 0 || CompactCacheBundle.IsIndexFile(header))
      return true;

    for (var i = 0; i < 64 && header.Length >= LOCAL_HEADER && header.StartsWith("PK\u0003\u0004"u8); ++i) {
      var length = header[26] | header[27] << 8;
      if (length > header.Length - LOCAL_HEADER)
        return false;
      if (length is > 8 and < 1024 && _IsBundleOfPackage(Encoding.UTF8.GetString(header.Slice(LOCAL_HEADER, length))))
        return true;

      header = header[(LOCAL_HEADER + length)..];
      var next = header.IndexOf("PK\u0003\u0004"u8);
      if (next < 0)
        return false;
      header = header[next..];
    }

    return false;
  }

  /// <summary>Whether a part of a package is a bundle of pictures; those of vector tiles lie elsewhere.</summary>
  private static bool _IsBundleOfPackage(string name) {
    name = name.Replace('\\', '/');
    var at = name.IndexOf("_alllayers/", StringComparison.OrdinalIgnoreCase);
    var rest = at >= 0 ? name[(at + "_alllayers/".Length)..] : name.StartsWith("tile/", StringComparison.OrdinalIgnoreCase) ? name["tile/".Length..] : "";
    return _BundleName().IsMatch(rest) || at >= 0 && _TileName().IsMatch(rest);
  }

  /// <summary>Whether a file is a cache by its name and its structure. Names of the kind are common for other files.</summary>
  internal static bool IsNamed(FileInfo file) {
    try {
      switch (file.Extension.ToLowerInvariant()) {
        case ".tpkx" or ".tpk":
          return new CompactCacheStorage.Package(file.OpenRead) is var package && _LayoutOf(package) != null;
        case ".bundle" or ".bundlx":
          return MatchesSignature(_Start(64));
        case ".xml" when file.Name.Equals(_CONFIGURATION, StringComparison.OrdinalIgnoreCase):
          return _Start(4096).AsSpan().IndexOf("<CacheInfo"u8) >= 0;
        default:
          return false;
      }
    } catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException) {
      return false;
    }

    byte[] _Start(int length) {
      using var stream = file.OpenRead();
      var start = new byte[length];
      return start[..stream.ReadAtLeast(start, length, false)];
    }
  }

  /// <summary>Finds the scheme of a package or folder: the one least deep that has tiles beside it.</summary>
  private static (string Scheme, string Folder, bool IsJson)? _LayoutOf(CompactCacheStorage storage) {
    foreach (var name in storage.Names.OrderBy(static n => n.Count(static c => c == '/')).ThenBy(static n => n, StringComparer.Ordinal)) {
      var at = name.LastIndexOf('/') + 1;
      var (folder, last) = (name[..at], name[at..]);
      if (last.Equals("root.json", StringComparison.OrdinalIgnoreCase) && storage.Names.Any(n => n.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && n.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)))
        return (name, folder, true);
      if (last.Equals(_CONFIGURATION, StringComparison.OrdinalIgnoreCase) && storage.Names.Any(n => n.StartsWith(folder + "_alllayers/", StringComparison.OrdinalIgnoreCase)))
        return (name, folder, false);
    }

    return null;
  }

  private static EsriCompactCacheFile _Read(CompactCacheStorage storage, Func<byte[]>? original) {
    if (_LayoutOf(storage) is not var (name, folder, isJson))
      throw new InvalidDataException("There is no Esri cache: neither a root.json nor a conf.xml with bundles beside it.");

    CompactCacheScheme scheme;
    if (isJson) {
      scheme = CompactCacheScheme.FromJson(storage.ReadAll(name));
      var path = scheme.BundlePath.Replace('\\', '/').Trim('/');
      folder += path is "." or "" ? "" : (path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path) + "/";
    } else {
      var envelope = storage.Names.FirstOrDefault(n => n.Equals(folder + "conf.cdi", StringComparison.OrdinalIgnoreCase));
      scheme = CompactCacheScheme.FromXml(storage.ReadAll(name), envelope == null ? null : storage.ReadAll(envelope));
      folder += "_alllayers/";
    }

    return new(storage, scheme, _SourcesBelow(storage, folder), original);
  }

  /// <summary>Reads a package or a bundle of version 2 from bytes.</summary>
  public static EsriCompactCacheFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a package or a bundle of version 2 from bytes.</summary>
  public static EsriCompactCacheFile FromSpan(ReadOnlySpan<byte> data) => _Read(data.ToArray(), 0, 0, 0);

  private static EsriCompactCacheFile _Read(byte[] data, int level, long column, long row) {
    if (data.AsSpan().StartsWith("PK"u8))
      return _Read(new CompactCacheStorage.Package(() => new MemoryStream(data, false)), () => data[..]);

    return CompactCacheBundle.VersionOf(data) switch {
      2 => new(new CompactCacheStorage.Memory(("bundle", data)), null, [new(level, column, row, "bundle", null, false)], () => data[..]),
      1 => throw new InvalidDataException("This bundle has its index in a .bundlx beside it, and has to be opened by name."),
      _ => throw new InvalidDataException(CompactCacheBundle.IsIndexFile(data) ? "This is only the index of a bundle. The tiles are in the .bundle beside it." : "This is no Esri cache.")
    };
  }

  /// <summary>Reads a bundle of version 1 from its two files.</summary>
  /// <param name="bundle">The <c>.bundle</c>.</param>
  /// <param name="index">The <c>.bundlx</c>.</param>
  public static EsriCompactCacheFile FromParts(byte[] bundle, byte[] index) {
    ArgumentNullException.ThrowIfNull(bundle);
    ArgumentNullException.ThrowIfNull(index);
    return _Read(bundle, index, 0, 0, 0);
  }

  private static EsriCompactCacheFile _Read(byte[] bundle, byte[] index, int level, long column, long row)
    => new(new CompactCacheStorage.Memory(("bundle", bundle), ("index", index)), null, [new(level, column, row, "bundle", "index", false)], null);

  /// <summary>Reads a package, a whole cache by its <c>conf.xml</c>, or a bundle together with the index beside it.</summary>
  public static EsriCompactCacheFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Cache not found.", file.FullName);
    if (file.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
      return _Read(new CompactCacheStorage.Folder(file.Directory!), null);
    if (file.Length > _LARGEST_IN_MEMORY && !file.Extension.StartsWith(".bundl", StringComparison.OrdinalIgnoreCase))
      return _Read(new CompactCacheStorage.Package(file.OpenRead), () => File.ReadAllBytes(file.FullName));

    var data = File.ReadAllBytes(file.FullName);
    var isIndex = CompactCacheBundle.IsIndexFile(data);
    var (level, column, row) = (0, 0L, 0L);
    if (_BundleName().Match($"{file.Directory?.Name}/{file.Name}") is { Success: true } name && _Hex(name.Groups[3]) is var c && _Hex(name.Groups[2]) is var r && c % _SIDE == 0 && r % _SIDE == 0)
      (level, column, row) = (int.Parse(name.Groups[1].ValueSpan, CultureInfo.InvariantCulture), c, r);

    if (!isIndex && CompactCacheBundle.VersionOf(data) != 1)
      return _Read(data, level, column, row);

    var other = Path.ChangeExtension(file.Name, isIndex ? ".bundle" : ".bundlx");
    var beside = file.Directory!.EnumerateFiles().FirstOrDefault(f => f.Name.Equals(other, StringComparison.OrdinalIgnoreCase))
      ?? throw new FileNotFoundException($"A bundle of this kind is two files, and {other} is not beside this one.", Path.Combine(file.DirectoryName!, other));
    var rest = File.ReadAllBytes(beside.FullName);
    return isIndex ? _Read(rest, data, level, column, row) : _Read(data, rest, level, column, row);
  }

  /// <summary>Reads the size of the picture. This needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = FromSpan(header);
      return new((int)file.Levels[0].Width, (int)file.Levels[0].Height, 32, nameof(PixelFormat.Rgba32), file.TileFormat, file.Levels.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <inheritdoc/>
  public static int ImageCount(EsriCompactCacheFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Levels.Count;
  }

  /// <summary>Draws the finest level.</summary>
  public static RawImage ToRawImage(EsriCompactCacheFile file) => ToRawImage(file, 0);

  /// <summary>Draws one of the <see cref="Levels"/>.</summary>
  public static RawImage ToRawImage(EsriCompactCacheFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Levels.Count);

    var level = file.Levels[index];
    return file.Draw(level, level.Left, level.Top, (int)level.Width, (int)level.Height);
  }

  private List<Tile> _Load(int level, Func<(long Column, long Row), bool> isWanted) {
    var wanted = this._places[level].Where(p => isWanted(p.Key)).ToList();
    var data = this._storage.ReadTiles([.. wanted.Select(static p => (p.Value.Name, p.Value.Offset, p.Value.Length))]);
    return [.. wanted.Select((p, i) => new Tile(p.Key.Column, p.Key.Row, data[i])).Where(static t => t.Data.Length > 0)];
  }

  /// <summary>Draws a part of one of the <see cref="Levels"/>.</summary>
  public RawImage Draw(TileLevel level, long left, long top, int width, int height) {
    TileDatabase.CheckArea(level, left, top, width, height);
    if (!this._places.ContainsKey(level.Zoom))
      throw new ArgumentException("The level is none of this cache.", nameof(level));

    var (firstColumn, lastColumn) = (left / level.TileWidth, (left + width - 1) / level.TileWidth);
    var (firstRow, lastRow) = (top / level.TileHeight, (top + height - 1) / level.TileHeight);
    var tiles = this._Load(level.Zoom, p => p.Column >= firstColumn && p.Column <= lastColumn && p.Row >= firstRow && p.Row <= lastRow);
    return new() {
      Width = width, Height = height, Format = PixelFormat.Rgba32, Metadata = new() { TextEntries = this._EntriesOf(level, left, top) },
      PixelData = tiles.Count == 0 ? new byte[checked(width * height * 4)] : TilePicture.Draw(new(level.Zoom, level.TileWidth, level.TileHeight, tiles, null), left, top, width, height),
    };
  }

  #endregion

  #region where a picture is from

  private const string _LEVEL = "level";
  private const string _LEFT = "left";
  private const string _TOP = "top";
  private const string _SIZE = "tilesize";
  private const string _RESOLUTION = "resolution";
  private const string _SCALE = "scale";
  private const string _ORIGIN_X = "originx";
  private const string _ORIGIN_Y = "originy";
  private const string _WKID = "wkid";
  private const string _LATEST_WKID = "latestwkid";
  private const string _WKT = "wkt";
  private const string _DPI = "dpi";
  private const string _NAME = "name";
  private const string _DESCRIPTION = "description";

  private List<TextMetadataEntry> _EntriesOf(TileLevel level, long left, long top) {
    List<TextMetadataEntry> result = [];
    void Add(string name, string? text) {
      if (!string.IsNullOrEmpty(text))
        result.Add(new(_PREFIX + name, text));
    }

    void AddWhole(string name, long number) => Add(name, number.ToString(CultureInfo.InvariantCulture));

    AddWhole(_LEVEL, level.Zoom);
    AddWhole(_LEFT, left);
    AddWhole(_TOP, top);
    AddWhole(_SIZE, level.TileWidth);
    if (this.Scheme is not { } scheme)
      return result;

    if (scheme.LevelOf(level.Zoom) is { } one) {
      Add(_RESOLUTION, DatumShiftPicture.Text(one.Resolution));
      Add(_SCALE, DatumShiftPicture.Text(one.Scale));
    }

    Add(_ORIGIN_X, DatumShiftPicture.Text(scheme.OriginX));
    Add(_ORIGIN_Y, DatumShiftPicture.Text(scheme.OriginY));
    if (scheme.Wkid > 0)
      AddWhole(_WKID, scheme.Wkid);
    if (scheme.LatestWkid > 0)
      AddWhole(_LATEST_WKID, scheme.LatestWkid);
    Add(_WKT, scheme.WellKnownText);
    Add(_DPI, DatumShiftPicture.Text(scheme.Dpi));
    Add(_NAME, scheme.Name);
    Add(_DESCRIPTION, scheme.Description);
    return result;
  }

  /// <summary>Where a picture goes: to the place its text entries state, or to the middle of the smallest map of the world that has room for it.</summary>
  private static (CompactCacheScheme Scheme, int Level, long Left, long Top) _PlaceOf(RawImage image) {
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    double? Number(string name) => DatumShiftPicture.Number(entries, name);
    long? Whole(string name) => Number(name) is { } number && number == Math.Floor(number) && Math.Abs(number) < 1L << 52 ? (long)number : null;

    var (name, description) = (entries.GetValueOrDefault(_NAME), entries.GetValueOrDefault(_DESCRIPTION));
    if (Whole(_LEVEL) is >= 0 and <= _FINEST_LEVEL and var place && Whole(_SIZE) is >= 64 and <= 4096 and var size && Whole(_LEFT) is >= 0 and var left && Whole(_TOP) is >= 0 and var top
        && Number(_RESOLUTION) is > 0 and < 1e12 and var resolution && Number(_ORIGIN_X) is { } x && Number(_ORIGIN_Y) is { } y && Math.Abs(x) < 1e15 && Math.Abs(y) < 1e15
        && (left + image.Width) / size < int.MaxValue && (top + image.Height) / size < int.MaxValue) {
      int Id(string id) => Whole(id) is > 0 and <= int.MaxValue and var number ? (int)number : 0;
      var scheme = new CompactCacheScheme {
        TileWidth = (int)size, TileHeight = (int)size, OriginX = x, OriginY = y, Name = name, Description = description,
        Wkid = Id(_WKID), LatestWkid = Id(_LATEST_WKID), WellKnownText = entries.GetValueOrDefault(_WKT), Dpi = Number(_DPI) is > 0 and < 1e6 and var dpi ? dpi : 96,
        Levels = CompactCacheScheme.LevelsTo((int)place, resolution, Number(_SCALE) is > 0 and < 1e15 and var scale ? scale : CompactCacheScheme.ScaleOf(resolution)),
      };
      return (scheme, (int)place, left, top);
    }

    var level = _LevelFor(Math.Max(image.Width, image.Height), _TILE_SIZE);
    if (level > _FINEST_WRITTEN_LEVEL)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels is larger than the finest map of the world.", nameof(image));

    long Middle(int pixels) => ((1L << level) - (pixels + _TILE_SIZE - 1) / _TILE_SIZE) / 2 * _TILE_SIZE;
    return (CompactCacheScheme.WebMercator(level, _TILE_SIZE) with { Name = name, Description = description }, level, Middle(image.Width), Middle(image.Height));
  }

  private static int _LevelFor(long pixels, int tile) {
    var level = 0;
    while ((long)tile << level < pixels)
      ++level;
    return level;
  }

  #endregion

  #region writing

  /// <summary>Writes the package or bundle that was read, as it was. A cache of several files is put into a package, its tiles as they are.</summary>
  public static byte[] ToBytes(EsriCompactCacheFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file._original?.Invoke() ?? file._Pack();
  }

  private byte[] _Pack() {
    if (this._isIncomplete)
      throw new NotSupportedException("The cache has levels that are too large to be put into a package here.");

    var levels = this._places.Select(p => (Level: p.Key, Tiles: this._Load(p.Key, static _ => true))).OrderBy(static l => l.Level).ToList();
    if (this.Scheme is { } scheme)
      return _Pack(scheme, levels);

    // A bundle alone does not say of which map it is. Most are of the usual one.
    var (only, tiles) = levels.Single();
    var size = this.Levels[0].TileWidth;
    var level = Math.Max(only, _LevelFor(Math.Max(tiles.Max(static t => t.Column), tiles.Max(static t => t.Row)) + 1, 1));
    return size == this.Levels[0].TileHeight && level <= _FINEST_LEVEL
      ? _Pack(CompactCacheScheme.WebMercator(level, size), [(level, tiles)])
      : throw new NotSupportedException("The bundle does not fit into the usual map of the world.");
  }

  private static byte[] _Pack(CompactCacheScheme scheme, IReadOnlyList<(int Level, List<Tile> Tiles)> levels) {
    List<(string Name, byte[] Data)> parts = [];
    foreach (var (level, tiles) in levels)
      foreach (var bundle in tiles.GroupBy(static t => (Row: t.Row / _SIDE * _SIDE, Column: t.Column / _SIDE * _SIDE)).OrderBy(static g => g.Key)) {
        if (parts.Count == _MOST_WRITTEN_BUNDLES)
          throw new ArgumentException($"The picture is so long that it needs more than {_MOST_WRITTEN_BUNDLES} bundles.");

        var entries = bundle.Select(t => ((int)(t.Column - bundle.Key.Column), (int)(t.Row - bundle.Key.Row), t.Data)).OrderBy(static t => (t.Item2, t.Item1)).ToList();
        parts.Add((string.Create(CultureInfo.InvariantCulture, $"tile/L{level:00}/R{bundle.Key.Row:x4}C{bundle.Key.Column:x4}.bundle"), CompactCacheBundle.Write(entries)));
      }

    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var (_, data) in parts)
      hash.AppendData(data);

    parts.Insert(0, ("root.json", scheme.ToJson(levels[0].Level, levels[^1].Level)));
    parts.Insert(0, ("iteminfo.json", scheme.ToItemJson(new(hash.GetHashAndReset().AsSpan(0, 16)))));

    using var result = new MemoryStream();
    using (var archive = new ZipArchive(result, ZipArchiveMode.Create, true))
      foreach (var (name, data) in parts) {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(data);
      }

    return result.ToArray();
  }

  /// <summary>Makes a package of one level from a picture, with PNG tiles.</summary>
  public static EsriCompactCacheFile FromRawImage(RawImage image) => FromRawImage(image, TileSet.TileFormat.Png);

  /// <summary>Makes a package of one level from a picture, with tiles in PNG or JPEG.</summary>
  public static EsriCompactCacheFile FromRawImage(RawImage image, TileFormat format) {
    TileDatabase.CheckPicture(image);
    if (format is not (TileSet.TileFormat.Png or TileSet.TileFormat.Jpeg))
      throw new ArgumentOutOfRangeException(nameof(format), format, "Caches have tiles in PNG or JPEG.");

    var (scheme, level, left, top) = _PlaceOf(image);
    var resolution = scheme.LevelOf(level)!.Value.Resolution;
    var tiles = TilePicture.Cut(image, left, top, scheme.TileWidth, format).ToList();
    return FromBytes(_Pack(scheme with {
      // A reader takes JPEG as the promise that nothing is transparent.
      TileFormat = tiles.All(static t => TilePicture.NameOf(t.Data) == "JPEG") ? "JPEG" : format == TileSet.TileFormat.Jpeg ? "MIXED" : "PNG32",
      Extent = new(scheme.OriginX + left * resolution, scheme.OriginY - (top + image.Height) * resolution, scheme.OriginX + (left + image.Width) * resolution, scheme.OriginY - top * resolution),
    }, [(level, tiles)]));
  }

  #endregion
}
