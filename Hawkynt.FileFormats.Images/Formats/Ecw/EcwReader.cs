using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileFormat.Ecw;

/// <summary>Reads ECW files of versions 1, 2 and 3.</summary>
public static class EcwReader {

  // A picture of one value packs to almost nothing, so this only keeps a small file from claiming memory without end.
  private const long _SAMPLES_PER_BYTE = 1 << 14;
  private const long _SAMPLES_ALWAYS = 1 << 24;
  private const long _TILES_ALWAYS = 1 << 20;

  public static EcwFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ECW file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static EcwFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static EcwFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static EcwFile FromSpan(ReadOnlySpan<byte> data) {
    var file = ReadHeader(data, out var codestream);
    var samples = (long)file.Width * file.Height * file.BandCount;
    if (samples > _SAMPLES_ALWAYS && samples / _SAMPLES_PER_BYTE > data.Length)
      throw new InvalidDataException($"An ECW file of {data.Length} bytes cannot hold {file.Width} x {file.Height} pixels of {file.BandCount} bands.");

    // The pixels of a picture share one array.
    if ((long)file.Width * file.Height * EcwFile.PixelSizeOf(file) > Array.MaxLength)
      throw new NotSupportedException($"An ECW picture of {file.Width} x {file.Height} pixels is too large to be held in memory at once.");

    _ReadCodestream(file, data, codestream);
    return file;
  }

  /// <summary>Reads everything but the picture.</summary>
  /// <param name="data">The file, or enough of its start.</param>
  /// <param name="codestream">Where the sizes of the stages start and where the last of their tiles may end.</param>
  /// <param name="isStart">Whether what follows the header may be missing; of version 3, nothing behind it is read then.</param>
  internal static EcwFile ReadHeader(ReadOnlySpan<byte> data, out Range codestream, bool isStart = false) {
    var version = EcwFile.VersionOf(data) ?? throw new InvalidDataException("Not an ECW file.");
    var file = version == EcwFile.BoxVersion ? _ReadBoxes(data, out codestream, isStart) : _ReadHeader(data, version, out codestream);
    if (file.Width == 0 || file.Height == 0 || file.BandCount == 0 || file.Stages.Length == 0 || file.TileWidth == 0 || file.TileHeight == 0 || file.Divisor == 0)
      throw new InvalidDataException("An ECW file states a size of zero.");

    if (file.ColourModel > EcwColourModel.Rgb)
      throw new InvalidDataException($"An ECW file has the unknown colour model {(byte)file.ColourModel}.");

    if (file.ColourModel == EcwColourModel.YCbCr && file.BandCount < 3)
      throw new InvalidDataException("An ECW file states colour differences but has fewer than three bands.");

    return file;
  }

  private static EcwFile _ReadHeader(ReadOnlySpan<byte> data, int version, out Range codestream) {
    var length = version == 1 ? EcwHeader.ShortLength : EcwHeader.Length;
    if (data.Length < length)
      throw new InvalidDataException("An ECW file ends within its header.");

    if (data[EcwHeader.SubbandCount] != EcwStage.SubbandCount)
      throw new NotSupportedException($"ECW files with {data[EcwHeader.SubbandCount]} subbands in a stage are not supported.");

    codestream = length..data.Length;
    return new() {
      Version = version,
      ColourModel = (EcwColourModel)data[EcwHeader.ColourModel],
      Stages = new EcwStage[data[EcwHeader.StageCount]],
      Width = _Size(BinaryPrimitives.ReadUInt32BigEndian(data[EcwHeader.Width..])),
      Height = _Size(BinaryPrimitives.ReadUInt32BigEndian(data[EcwHeader.Height..])),
      BandCount = BinaryPrimitives.ReadUInt16BigEndian(data[EcwHeader.BandCount..]),
      Divisor = BinaryPrimitives.ReadUInt16BigEndian(data[EcwHeader.Divisor..]),
      TileWidth = BinaryPrimitives.ReadUInt16BigEndian(data[EcwHeader.TileWidth..]),
      TileHeight = BinaryPrimitives.ReadUInt16BigEndian(data[EcwHeader.TileHeight..]),
      TargetRatio = version == 1 ? 1 : BinaryPrimitives.ReadUInt16BigEndian(data[EcwHeader.TargetRatio..]),
      Place = version == 1 ? EcwPlace.None : EcwHeader.ReadPlace(data),
    };
  }

  private static EcwFile _ReadBoxes(ReadOnlySpan<byte> data, out Range codestream, bool isStart) {
    EcwFile? file = null;
    Range? found = null;
    var place = EcwPlace.None;
    ReadOnlySpan<byte> geoTags = default;
    ReadOnlySpan<byte> metadata = default;
    string? company = null;
    string? date = null;
    float? ratio = null;
    for (var position = 0; EcwBox.TryRead(data, ref position, out var type, out var content);)
      switch (type) {
        case EcwBox.Header when file == null:
          file = _ReadHeaderBox(data[content]);
          if (isStart) {
            codestream = default;
            return file;
          }

          break;
        case EcwBox.GeoTags when geoTags.IsEmpty:
          geoTags = data[content];
          place = EcwGeoTags.Read(geoTags);
          break;
        case EcwBox.Codestream when found == null:
          found = content;
          break;
        case EcwBox.Origin when date == null:
          (ratio, date, company) = _ReadOrigin(data[content]);
          break;
        case EcwBox.Metadata when metadata.IsEmpty:
          metadata = data[content];
          break;
      }

    codestream = found ?? throw new InvalidDataException("An ECW file has no picture.");
    return (file ?? throw new InvalidDataException("An ECW file has no header.")) with {
      Place = place,
      GeoTags = geoTags.ToArray(),
      ActualRatio = ratio,
      CompressionDate = date,
      Company = company,
      MetadataXml = metadata.Length > 4 ? Encoding.UTF8.GetString(metadata[4..]) : null,
    };
  }

  private static EcwFile _ReadHeaderBox(ReadOnlySpan<byte> box) {
    EcwFile? file = null;
    int[]? depths = null;
    int? alpha = null;
    for (var position = 0; EcwBox.TryRead(box, ref position, out var type, out var range);) {
      var content = box[range];
      switch (type) {
        case EcwBox.ImageHeader when file == null:
          if (content.Length < EcwBox.ImageHeaderLength)
            throw new InvalidDataException("An ECW file ends within its header.");

          if (content[EcwBox.SubbandCount] != EcwStage.SubbandCount)
            throw new NotSupportedException($"ECW files with {content[EcwBox.SubbandCount]} subbands in a stage are not supported.");

          file = new() {
            Version = EcwFile.BoxVersion,
            ColourModel = (EcwColourModel)content[EcwBox.ColourModel],
            Height = _Size(BinaryPrimitives.ReadUInt32BigEndian(content[EcwBox.Height..])),
            Width = _Size(BinaryPrimitives.ReadUInt32BigEndian(content[EcwBox.Width..])),
            BandCount = BinaryPrimitives.ReadUInt16BigEndian(content[EcwBox.BandCount..]),
            Stages = new EcwStage[content[EcwBox.StageCount]],
            TileWidth = BinaryPrimitives.ReadUInt16BigEndian(content[EcwBox.TileWidth..]),
            TileHeight = BinaryPrimitives.ReadUInt16BigEndian(content[EcwBox.TileHeight..]),
            TargetRatio = BinaryPrimitives.ReadUInt16BigEndian(content[EcwBox.TargetRatio..]),
            Depths = [_Depth(content[EcwBox.Depth])],
          };
          break;
        case EcwBox.Depths when depths == null:
          depths = new int[content.Length];
          for (var band = 0; band < depths.Length; ++band)
            depths[band] = _Depth(content[band]);

          break;
        case EcwBox.Channels when content.Length >= 2:
          // A number, then for every channel its band, what it is, and what it belongs to.
          for (var channel = content[2..]; channel.Length >= 6; channel = channel[6..])
            if (BinaryPrimitives.ReadUInt16BigEndian(channel[2..]) == EcwBox.OpacityChannel)
              alpha ??= BinaryPrimitives.ReadUInt16BigEndian(channel);
          break;
      }
    }

    if (file == null)
      throw new InvalidDataException("An ECW file has no header.");

    if (depths != null && depths.Length < file.BandCount)
      throw new InvalidDataException("An ECW file does not state the depth of every band.");

    return file with { Depths = depths ?? file.Depths, AlphaBand = alpha < file.BandCount && alpha >= file.ColourBandCount ? alpha : null };
  }

  private static int _Depth(byte value)
    => value < 16 ? value + 1 : throw new NotSupportedException("ECW files with signed samples or with more than 16 bits are not supported.");

  private static (float? Ratio, string? Date, string? Company) _ReadOrigin(ReadOnlySpan<byte> content) {
    if (content.Length < 5 || content.Length < 5 + content[4])
      return default;

    var ratio = BinaryPrimitives.ReadSingleBigEndian(content);
    var date = Encoding.Latin1.GetString(content.Slice(5, content[4]));
    content = content[(5 + content[4])..];
    if (content.Length < 4)
      return (ratio, date, null);

    var length = BinaryPrimitives.ReadUInt32BigEndian(content);
    return (ratio, date, length <= content.Length - 4 ? Encoding.UTF8.GetString(content.Slice(4, (int)length)) : null);
  }

  private static int _Size(uint value)
    => value <= int.MaxValue ? (int)value : throw new InvalidDataException($"An ECW file states a size of {value}.");

  private static void _ReadCodestream(EcwFile file, ReadOnlySpan<byte> data, Range codestream) {
    var (position, length) = codestream.GetOffsetAndLength(data.Length);
    var limit = position + length;
    var recordLength = 9 + 4 * file.BandCount;
    if ((long)recordLength * file.Stages.Length > length)
      throw new InvalidDataException("An ECW file ends within the sizes of its stages.");

    // Every stage is half as large as the next finer one, which the picture itself ends.
    var (finerWidth, finerHeight) = (file.Width, file.Height);
    for (var i = file.Stages.Length - 1; i >= 0; --i) {
      var record = data[(position + i * recordLength)..];
      var width = BinaryPrimitives.ReadUInt32BigEndian(record[1..]);
      var height = BinaryPrimitives.ReadUInt32BigEndian(record[5..]);
      if (record[0] != i || width != (finerWidth + 1L) / 2 || height != (finerHeight + 1L) / 2 || width == finerWidth || height == finerHeight)
        throw new InvalidDataException($"Stage {i} of an ECW file has a wrong number or size.");

      var steps = new uint[file.BandCount];
      for (var band = 0; band < steps.Length; ++band)
        steps[band] = BinaryPrimitives.ReadUInt32BigEndian(record[(9 + 4 * band)..]);

      file.Stages[i] = new(finerWidth = (int)width, finerHeight = (int)height, steps);
    }

    position += recordLength * file.Stages.Length;
    var tileCount = 0L;
    foreach (var stage in file.Stages)
      tileCount += (long)stage.TilesAcross(file.TileWidth) * stage.TilesDown(file.TileHeight);

    if (tileCount > data.Length + _TILES_ALWAYS)
      throw new InvalidDataException($"An ECW file of {data.Length} bytes cannot hold {tileCount} tiles.");

    var tiles = file.Version == EcwFile.BoxVersion
      ? _ReadTileTable(data, position, limit, tileCount)
      : _ReadTileDirectory(data, position, tileCount);
    var next = 0;
    for (var i = 0; i < file.Stages.Length; ++i) {
      var stage = file.Stages[i];
      for (var y = 0; y < stage.Height; y += file.TileHeight)
      for (var x = 0; x < stage.Width; x += file.TileWidth) {
        var (start, size) = tiles[next++];
        if (size != 0)
          _ReadTile(file, i, data.Slice((int)start, (int)size), x, y);
      }
    }
  }

  private static (long Start, long Length)[] _ReadTileTable(ReadOnlySpan<byte> data, int position, int limit, long count) {
    // A length nobody needs, how the table is packed, and for every tile its place in the file and its length.
    const int ENTRY = 12;
    if (limit - position < 5 || (limit - position - 5) / ENTRY < count)
      throw new InvalidDataException("An ECW file ends within its table of tiles.");

    if (data[position + 4] != (byte)EcwEncoding.Raw)
      throw new NotSupportedException($"ECW files of version 3 with a table of tiles packed in the way {data[position + 4]} are not supported.");

    var result = new (long, long)[count];
    var table = data[(position + 5)..];
    for (var i = 0; i < result.Length; ++i, table = table[ENTRY..]) {
      var start = BinaryPrimitives.ReadUInt64LittleEndian(table);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(table[8..]);
      if (length != 0 && (start > (ulong)data.Length || length > (ulong)data.Length - start))
        throw new InvalidDataException("A tile of an ECW file lies outside the file.");

      result[i] = ((long)start, length);
    }

    return result;
  }

  private static (long Start, long Length)[] _ReadTileDirectory(ReadOnlySpan<byte> data, int position, long count) {
    if (data.Length - position < 5)
      throw new InvalidDataException("An ECW file has no directory of tiles.");

    var length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
    position += 4;
    if (length == 0 || length > data.Length - position)
      throw new InvalidDataException("An ECW file ends within its directory of tiles.");

    var decoder = new EcwStreamDecoder(data.Slice(position, (int)length));
    var start = position + length;
    var result = new (long, long)[count];
    Span<short> words = stackalloc short[4];
    var previous = -1L;
    for (var i = 0; i <= count; ++i) {
      decoder.Read(words);
      if (!BitConverter.IsLittleEndian)
        foreach (ref var word in words)
          word = BinaryPrimitives.ReverseEndianness(word);

      var offset = BinaryPrimitives.ReadInt64LittleEndian(MemoryMarshal.AsBytes(words));
      if (offset < Math.Max(previous, 0) || offset > data.Length - start)
        throw new InvalidDataException("A tile of an ECW file lies outside the file.");

      if (i > 0)
        result[i - 1] = (start + previous, offset - previous);

      previous = offset;
    }

    return result;
  }

  private static void _ReadTile(EcwFile file, int stageIndex, ReadOnlySpan<byte> tile, int left, int top) {
    var stage = file.Stages[stageIndex];
    var firstSubband = stageIndex == 0 ? 0 : 1;
    var streamCount = file.BandCount * (EcwStage.SubbandCount - firstSubband);
    var table = 4 * (streamCount - 1);
    if (tile.Length <= table)
      throw new InvalidDataException("A tile of an ECW file is too short.");

    var width = Math.Min(file.TileWidth, stage.Width - left);
    var bottom = Math.Min(top + file.TileHeight, stage.Height);
    for (var i = 0; i < streamCount; ++i) {
      var start = i == 0 ? 0 : BinaryPrimitives.ReadUInt32BigEndian(tile[(4 * (i - 1))..]);
      if (start >= tile.Length - table)
        throw new InvalidDataException("A subband of an ECW tile lies outside the tile.");

      var stream = tile[(table + (int)start)..];
      if (stream[0] == (byte)EcwEncoding.Empty)
        continue;

      var (band, subband) = Math.DivRem(i, EcwStage.SubbandCount - firstSubband);
      var target = stage.Claim(band * EcwStage.SubbandCount + subband + firstSubband);
      var decoder = new EcwStreamDecoder(stream);
      for (var y = top; y < bottom; ++y)
        decoder.Read(target.AsSpan(y * stage.Width + left, width));
    }
  }
}
