using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FileFormat.Core;

namespace FileFormat.MetaRaster;

/// <summary>A raster in NASA's and Esri's Meta Raster Format (.mrf): an XML header, an index and packed tiles.</summary>
/// <remarks>
/// Converted from GDAL's MRF driver; <c>SPEC.md</c> beside this file describes the format. Three files belong together,
/// and a ustar archive of them is the same raster in one. The Monochrome Recursive Format has the same extension.
/// <para/>
/// The pictures are those of every slice, and after them those of every overview. <see cref="ReadSamples"/> gives the
/// numbers themselves.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class MetaRasterFile
  : IImageFormatReader<MetaRasterFile>, IImageToRawImage<MetaRasterFile>, IImageFromRawImage<MetaRasterFile>,
    IImageFormatWriter<MetaRasterFile>, IMultiImageFileFormat<MetaRasterFile> {

  /// <summary>Samples of this size are only made room for where the raster has any tile with data.</summary>
  private const long _LARGEST_EMPTY = 1 << 26;

  static string IImageFormatMetadata<MetaRasterFile>.PrimaryExtension => MetaRasterReader.HeaderExtension;
  static string[] IImageFormatMetadata<MetaRasterFile>.FileExtensions => [MetaRasterReader.HeaderExtension];
  static FormatCapability IImageFormatMetadata<MetaRasterFile>.Capabilities => FormatCapability.MultiImage;
  static MetaRasterFile IImageFormatReader<MetaRasterFile>.FromSpan(ReadOnlySpan<byte> data) => MetaRasterReader.FromSpan(data);
  static MetaRasterFile IImageFormatReader<MetaRasterFile>.FromFile(FileInfo file) => MetaRasterReader.FromFile(file);
  static byte[] IImageFormatWriter<MetaRasterFile>.ToBytes(MetaRasterFile file) => MetaRasterWriter.ToBytes(file);
  static void IImageFormatWriter<MetaRasterFile>.WriteCompanions(MetaRasterFile file, FileInfo target) => MetaRasterWriter.WriteCompanions(file, target);

  /// <summary>Whether the bytes are the start of a header, or of an archive that starts with one.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => MetaRasterReader.IsStart(header) ? true : null;

  /// <summary>One size of the raster.</summary>
  private readonly record struct _Level(int Width, int Height, int PagesAcross, int PagesDown, long FirstEntry);

  private readonly MetaRasterStore _store;
  private readonly _Level[] _levels;

  internal MetaRasterFile(MetaRasterHeader header, MetaRasterStore store) {
    this.Header = header;
    this._store = store;
    var (levels, entries) = _LevelsOf(header);

    // Overviews are announced before they are made, so that the index may end before them.
    var known = store.IndexLength / MetaRasterStore.EntrySize ?? (store.Find(header, 1).Place > 0 ? long.MaxValue : 1);
    if (known < levels[0].PagesAcross * (long)levels[0].PagesDown * header.Slices * (header.Bands / header.PageBands))
      throw new InvalidDataException(store.IndexLength == null ? "The raster needs its index, the .idx file beside it." : $"The raster's index is cut off: it has {known} of {entries} entries.");

    this._levels = [.. levels.Where((_, i) => i == 0 || known >= (i + 1 < levels.Count ? levels[i + 1].FirstEntry : entries))];
  }

  private static (List<_Level> Levels, long Entries) _LevelsOf(MetaRasterHeader header) {
    static int Parts(int size, int part) => (int)((size + (long)part - 1) / part);

    var levels = new List<_Level>();
    var entries = 0L;
    for (var (width, height) = (header.Width, header.Height);; (width, height) = (Parts(width, header.OverviewScale), Parts(height, header.OverviewScale))) {
      var level = new _Level(width, height, Parts(width, header.PageWidth), Parts(height, header.PageHeight), entries);
      var count = (Int128)level.PagesAcross * level.PagesDown * header.Slices * (header.Bands / header.PageBands) + entries;
      if (count > Array.MaxLength / MetaRasterStore.EntrySize)
        throw new InvalidDataException($"The raster's header states {header.Width}x{header.Height} pixels in {header.Slices} slice(s) of {header.Bands} band(s), more tiles than an index can have.");

      levels.Add(level);
      entries = (long)count;
      if (header.OverviewScale < 2 || level is { PagesAcross: 1, PagesDown: 1 })
        return (levels, entries);
    }
  }

  /// <summary>How many bytes the index of a raster takes.</summary>
  internal static long IndexSize(MetaRasterHeader header) => _LevelsOf(header).Entries * MetaRasterStore.EntrySize;

  /// <summary>What the header says.</summary>
  public MetaRasterHeader Header { get; }

  /// <summary>Whether index and tiles go into files beside the header.</summary>
  public bool HasCompanions { get; init; }

  /// <summary>How many sizes of the raster there are: the full one and its overviews.</summary>
  public int Levels => this._levels.Length;

  /// <summary>How many columns and rows a size has; 0 is the full one.</summary>
  public (int Width, int Height) SizeOf(int level) => (this._levels[level].Width, this._levels[level].Height);

  /// <summary>Reads samples as little-endian bytes, band by band within a pixel, top row first.</summary>
  /// <param name="level">The size, 0 for the full one.</param>
  /// <param name="slice">The slice, counted from 0.</param>
  /// <param name="firstBand">The first band, counted from 0.</param>
  /// <param name="bands">How many bands, or -1 for all from the first on.</param>
  /// <exception cref="InvalidDataException">A tile is damaged.</exception>
  public byte[] ReadSamples(int level = 0, int slice = 0, int firstBand = 0, int bands = -1) {
    var header = this.Header;
    ArgumentOutOfRangeException.ThrowIfNegative(level);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, this._levels.Length);
    ArgumentOutOfRangeException.ThrowIfNegative(slice);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slice, header.Slices);
    ArgumentOutOfRangeException.ThrowIfNegative(firstBand);
    if (bands < 0)
      bands = header.Bands - firstBand;
    if (bands < 1 || bands > header.Bands - firstBand)
      throw new ArgumentOutOfRangeException(nameof(bands), bands, $"The raster has {header.Bands} band(s).");

    var size = this._levels[level];
    var pixelSize = bands * (long)header.SampleSize;
    var total = (Int128)size.Width * size.Height * pixelSize;
    if (total > Array.MaxLength)
      throw new InvalidDataException($"{size.Width}x{size.Height} pixels of {pixelSize} bytes are more than a picture can have.");

    // Tiles of bands apart are read one after another, tiles of all bands at once.
    var bandPages = header.Bands / header.PageBands;
    var (firstPage, pageCount) = header.PageBands == 1 ? (firstBand, bands) : (0, 1);
    var pages = new List<(long Entry, int X, int Y, int Band)>();
    var hasData = false;
    for (var y = 0; y < size.PagesDown; ++y)
      for (var x = 0; x < size.PagesAcross; ++x)
        for (var band = firstPage; band < firstPage + pageCount; ++band) {
          var entry = size.FirstEntry + band + bandPages * (x + size.PagesAcross * (y + size.PagesDown * (long)slice));
          hasData |= this._store.Find(header, entry).Size != 0;
          pages.Add((entry, x, y, band));
        }

    if (!hasData && total > _LARGEST_EMPTY)
      throw new InvalidDataException($"The raster states {size.Width}x{size.Height} pixels and has no data for any.");

    var result = new byte[(int)total];
    void Draw((long Entry, int X, int Y, int Band) page) {
      var stored = this._store.Read(header, page.Entry);
      if (stored == null && header.NoData.Count == 0)
        return;

      var tile = stored == null ? null : this._Decode(stored, page.Entry, page.Band);
      var (left, top) = (page.X * header.PageWidth, page.Y * header.PageHeight);
      var (width, height) = (Math.Min(header.PageWidth, size.Width - left), Math.Min(header.PageHeight, size.Height - top));

      // Which of the tile's bands go to which of those asked for.
      var (from, to, count) = header.PageBands == 1 ? (0, page.Band - firstBand, 1) : (firstBand, 0, bands);
      var (fromStep, toStep, length) = (header.PageBands * header.SampleSize, (int)pixelSize, count * header.SampleSize);
      if (tile == null)
        tile = this._EmptyRow(page.Band, width);

      for (var y = 0; y < height; ++y) {
        var source = tile.AsSpan((stored == null ? 0 : y * header.PageWidth * fromStep) + from * header.SampleSize);
        var target = result.AsSpan((int)(((top + y) * (long)size.Width + left) * toStep) + to * header.SampleSize);
        if (fromStep == toStep && length == fromStep)
          source[..(width * length)].CopyTo(target);
        else
          for (var x = 0; x < width; ++x)
            source.Slice(x * fromStep, length).CopyTo(target[(x * toStep)..]);
      }
    }

    if (pages.Count < 4)
      pages.ForEach(Draw);
    else
      try {
        Parallel.ForEach(pages, Draw);
      } catch (AggregateException exception) {
        throw exception.InnerExceptions[0] is NotSupportedException refusal
          ? new NotSupportedException(refusal.Message, refusal)
          : new InvalidDataException(exception.InnerExceptions[0].Message, exception.InnerExceptions[0]);
      }

    return result;
  }

  private byte[] _Decode(byte[] stored, long entry, int band) {
    try {
      return MetaRasterTile.Decode(this.Header, stored, band);
    } catch (Exception exception) when (exception is ArgumentException or IndexOutOfRangeException or OverflowException or ArithmeticException or InvalidOperationException or EndOfStreamException) {
      throw new InvalidDataException($"Tile {entry} of the raster is damaged: {exception.Message}", exception);
    }
  }

  /// <summary>A row of a tile without data.</summary>
  private byte[] _EmptyRow(int firstBand, int width) {
    var (bands, size) = (this.Header.PageBands, this.Header.SampleSize);
    var row = new byte[width * bands * size];
    for (var i = 0; i < width * bands; ++i)
      MetaRasterSamples.Store(row.AsSpan(i * size), this.Header.SampleType, this.Header.NoDataOf(firstBand + i % bands) ?? 0);

    return row;
  }

  /// <summary>The raster as it is written: its header, index and tiles, which are copied as they are.</summary>
  internal (MetaRasterHeader Header, byte[] Index, byte[] Data) Pack() {
    var last = this._levels[^1];
    var entries = last.FirstEntry + last.PagesAcross * (long)last.PagesDown * this.Header.Slices * (this.Header.Bands / this.Header.PageBands);
    var index = new byte[entries * MetaRasterStore.EntrySize];
    using var data = new MemoryStream();
    for (var entry = 0L; entry < entries; ++entry)
      if (this._store.Read(this.Header, entry) is { } tile) {
        _SetEntry(index, entry, data.Position, tile.Length);
        data.Write(tile);
      }

    return (this.Header with {
      DataFile = null, DataOffset = 0, IndexFile = null, IndexOffset = 0, CachedSource = null, OverviewScale = this._levels.Length > 1 ? this.Header.OverviewScale : 0,
    }, index, data.ToArray());
  }

  private static void _SetEntry(byte[] index, long entry, long place, long size) {
    var at = index.AsSpan((int)(entry * MetaRasterStore.EntrySize));
    BinaryPrimitives.WriteInt64BigEndian(at, place);
    BinaryPrimitives.WriteInt64BigEndian(at[8..], size);
  }

  /// <summary>Makes a raster of samples.</summary>
  /// <param name="width">Columns.</param>
  /// <param name="height">Rows.</param>
  /// <param name="bands">Samples a pixel.</param>
  /// <param name="type">What the samples are.</param>
  /// <param name="samples">Little-endian samples, band by band within a pixel, top row first, slice after slice.</param>
  /// <param name="settings">How the raster is stored.</param>
  public static MetaRasterFile Create(int width, int height, int bands, MetaRasterSampleType type, byte[] samples, MetaRasterSettings? settings = null) {
    ArgumentNullException.ThrowIfNull(samples);
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(bands, 1);
    settings ??= new();
    if (settings.Slices < 1 || settings.PageWidth < 1 || settings.PageHeight < 1 || settings.Quality is < 1 or > 100)
      throw new ArgumentException("A raster needs at least one slice, tiles of at least one pixel and a quality from 1 to 100.", nameof(settings));
    if (settings.Palette is { } colors && (bands != 1 || type != MetaRasterSampleType.Byte || colors.Length is < 4 or > 1024 || colors.Length % 4 != 0))
      throw new ArgumentException("A palette has 1 to 256 colours of four bytes and needs one band of bytes.", nameof(settings));
    if (settings.BoundingBox is { Count: not 4 })
      throw new ArgumentException("A bounding box has four sides.", nameof(settings));

    var size = MetaRasterSamples.SizeOf(type);
    if (samples.Length != (Int128)width * height * bands * size * settings.Slices)
      throw new ArgumentException($"{samples.Length} bytes are not the samples of {settings.Slices} x {width}x{height} pixels with {bands} band(s) of type {type}.", nameof(samples));

    var header = new MetaRasterHeader {
      Width = width,
      Height = height,
      Slices = settings.Slices,
      Bands = bands,
      PageWidth = Math.Min(width, settings.PageWidth),
      PageHeight = Math.Min(height, settings.PageHeight),
      IsSeparate = settings.IsSeparate && bands > 1,
      SampleType = type,
      Compression = settings.Compression ?? (settings.Palette != null ? MetaRasterCompression.Ppng : MetaRasterCompression.Png),
      IsBigEndian = settings.IsBigEndian && size > 1 && (settings.Compression ?? MetaRasterCompression.Deflate) is MetaRasterCompression.None or MetaRasterCompression.Deflate,
      NoData = settings.NoData is { } gap ? [gap] : [],
      Palette = settings.Palette,
      Photometric = settings.IsMultispectral ? "MULTISPECTRAL" : null,
      Quality = settings.Quality,
      OverviewScale = settings.HasOverviews ? 2 : 0,
      BoundingBox = settings.BoundingBox,
      Projection = settings.Projection,
    };
    if (settings.Compression == null && !MetaRasterTile.CanEncode(header))
      header = header with { Compression = MetaRasterCompression.Deflate };
    else if (!MetaRasterTile.CanEncode(header))
      throw new ArgumentException($"Tiles of {header.Compression} cannot hold {header.PageBands} band(s) of type {type}.", nameof(settings));

    var (levels, entries) = _LevelsOf(header);
    var index = new byte[entries * MetaRasterStore.EntrySize];
    using var data = new MemoryStream();
    for (var i = 0; i < levels.Count; ++i) {
      if (i > 0)
        samples = _Halve(samples, levels[i - 1], levels[i], bands * size, header.Slices);

      _Store(header, levels[i], samples, index, data);
    }

    return new(header, new(data.ToArray(), index));
  }

  /// <summary>Takes the upper left of every four pixels.</summary>
  private static byte[] _Halve(byte[] samples, _Level from, _Level to, int pixelSize, int slices) {
    var result = new byte[to.Width * to.Height * pixelSize * slices];
    for (var slice = 0; slice < slices; ++slice)
      for (var y = 0; y < to.Height; ++y)
        for (var x = 0; x < to.Width; ++x)
          samples.AsSpan(((slice * from.Height + y * 2) * from.Width + x * 2) * pixelSize, pixelSize).CopyTo(result.AsSpan(((slice * to.Height + y) * to.Width + x) * pixelSize));

    return result;
  }

  private static void _Store(MetaRasterHeader header, _Level level, byte[] samples, byte[] index, MemoryStream data) {
    var (pageBands, size) = (header.PageBands, header.SampleSize);
    var bandPages = header.Bands / pageBands;
    var pixelSize = header.Bands * size;
    var entry = level.FirstEntry;
    var empty = new byte[pageBands * size];
    for (var i = 0; i < pageBands; ++i)
      MetaRasterSamples.Store(empty.AsSpan(i * size), header.SampleType, header.NoDataOf(0) ?? 0);

    for (var slice = 0; slice < header.Slices; ++slice)
      for (var pageY = 0; pageY < level.PagesDown; ++pageY)
        for (var pageX = 0; pageX < level.PagesAcross; ++pageX)
          for (var band = 0; band < bandPages; ++band, ++entry) {
            var page = new byte[header.PageBytes];
            var isEmpty = true;
            for (int y = 0, to = 0; y < header.PageHeight; ++y)
              for (var x = 0; x < header.PageWidth; ++x, to += empty.Length) {
                var (column, row) = (pageX * header.PageWidth + x, pageY * header.PageHeight + y);
                var source = column < level.Width && row < level.Height
                  ? samples.AsSpan(((slice * level.Height + row) * level.Width + column) * pixelSize + band * size, empty.Length)
                  : empty;
                source.CopyTo(page.AsSpan(to));
                isEmpty = isEmpty && source.SequenceEqual(empty);
              }

            if (isEmpty)
              continue;

            var tile = MetaRasterTile.Encode(header, page);
            _SetEntry(index, entry, data.Position, tile.Length);
            data.Write(tile);
          }
  }

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>How many pictures the bands of one slice make.</summary>
  private int _PicturesPerSlice => this.Header.Bands switch {
    1 or 3 => 1,
    _ when this.Header.HasAlpha => 1,
    2 => 2,
    var bands => bands + 1,
  };

  /// <summary>How many pictures the raster makes.</summary>
  public static int ImageCount(MetaRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return (int)Math.Min(int.MaxValue, (long)file._PicturesPerSlice * file.Header.Slices * file._levels.Length);
  }

  /// <summary>Draws the first picture of the raster.</summary>
  public static RawImage ToRawImage(MetaRasterFile file) => ToRawImage(file, 0);

  /// <summary>Draws one picture of the raster.</summary>
  public static RawImage ToRawImage(MetaRasterFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index < 0 || index >= ImageCount(file))
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The raster makes {ImageCount(file)} picture(s).");

    var header = file.Header;
    var (rest, picture) = Math.DivRem(index, file._PicturesPerSlice);
    var (level, slice) = Math.DivRem(rest, header.Slices);
    var (first, count) = (file._PicturesPerSlice, header.Bands) switch {
      (1, var bands) => (0, bands),
      (2, _) => (picture, 1),
      _ => picture == 0 ? (0, 3) : (picture - 1, 1),
    };
    var (width, height) = file.SizeOf(level);
    return MetaRasterPicture.Draw(header, file.ReadSamples(level, slice, first, count), width, height, first, count);
  }

  /// <summary>Makes a raster of a picture, as an archive of header, index and tiles.</summary>
  /// <remarks>
  /// The tiles are PNG, and zlib for samples PNG cannot hold. Opacity becomes a band of its own. A picture that came from
  /// a raster gets its place, its sample type and, where they were spread to be shown, its values back.
  /// </remarks>
  public static MetaRasterFile FromRawImage(RawImage image) => MetaRasterPicture.Take(image);

  /// <summary>Makes a raster of a picture, with index and tiles in files beside the header unless it is called <c>.tar</c>.</summary>
  public static MetaRasterFile FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    var file = MetaRasterPicture.Take(image);
    return new(file.Header, file._store) { HasCompanions = !target.Extension.Equals(".tar", StringComparison.OrdinalIgnoreCase) };
  }
}
