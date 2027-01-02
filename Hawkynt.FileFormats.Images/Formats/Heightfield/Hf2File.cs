using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;
using FileFormat.ScientificVolume;

namespace FileFormat.Heightfield;

/// <summary>An HF2 heightfield of Bundysoft L3DT (.hf2), also under gzip (.hfz, .hf2.gz).</summary>
/// <remarks>
/// Built from the author's format description, his library LibHFZ (LGPL-2.1 or later) and GDAL's <c>hf2dataset.cpp</c> (MIT);
/// see <c>SPEC.md</c> beside this file. The heights lie in square tiles, each with a scale and an offset of its own.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class Hf2File :
    IImageFormatReader<Hf2File>, IImageToRawImage<Hf2File>,
    IImageFromRawImage<Hf2File>, IImageFormatWriter<Hf2File>,
    IImageInfoReader<Hf2File> {

  private const string _PREFIX = "HF2.";
  private const int _HEADER_SIZE = 28;
  private const int _BLOCK_HEADER_SIZE = 24;
  private const int _SMALLEST_TILE = 8;
  private const int _DEFAULT_TILE = 256;

  /// <summary>Tells samples of sixteen bits from those of eight where their values leave it open.</summary>
  private const string _SAMPLE_BITS = "sample-bits";

  /// <summary>How much of a gzip stream is unpacked to tell the depth of the picture.</summary>
  private const int _PEEKED = 1 << 20;

  private const string _EXTENTS = "georef-extents";
  private const string _PRECISION = "precis-rel";
  private static readonly string[] _CodeBlocks = ["georef-utm", "georef-datum", "georef-epsg-prj"];
  private static readonly string[] _TextTypes = ["txt", "xml"];

  /// <summary>"HF2", a null, and version 0.</summary>
  private static ReadOnlySpan<byte> _Magic => "HF2\0\0\0"u8;

  static string IImageFormatMetadata<Hf2File>.PrimaryExtension => ".hf2";
  static string[] IImageFormatMetadata<Hf2File>.FileExtensions => [".hf2", ".hfz", ".hf2.gz"];
  static Hf2File IImageFormatReader<Hf2File>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<Hf2File>.ToBytes(Hf2File file) => ToBytes(file);

  /// <summary>Points from west to east.</summary>
  public int Width { get; init; }

  /// <summary>Points from south to north.</summary>
  public int Height { get; init; }

  /// <summary>Points along each side of a tile, 8 to 65535; those at the eastern and northern edge can be smaller.</summary>
  public int TileSize { get; init; } = _DEFAULT_TILE;

  /// <summary>The precision of the heights in metres that the file was written for.</summary>
  public float VerticalPrecision { get; init; } = 0.01f;

  /// <summary>Metres between two points.</summary>
  public float HorizontalScale { get; init; } = 1;

  /// <summary>Whether the file lies under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The blocks of the extended header: georeferencing, the name of the program, texts.</summary>
  public IReadOnlyList<Hf2Block> Blocks { get; init; } = [];

  /// <summary>The steps of height, northern row first, from west to east, each counted in the scale of its tile.</summary>
  public int[] Steps { get; init; } = [];

  /// <summary>Metres in a step for each tile, from the south-western tile eastwards, then the next row of tiles to the north.</summary>
  public float[] TileScales { get; init; } = [];

  /// <summary>The height of step 0 for each tile, in the same order.</summary>
  public float[] TileOffsets { get; init; } = [];

  /// <summary>The heights in metres, northern row first.</summary>
  public double[] GetHeights() {
    var heights = new double[this.Steps.Length];
    for (var i = 0; i < heights.Length; ++i) {
      var tile = this._TileOf(i % this.Width, this.Height - 1 - i / this.Width);
      heights[i] = _HeightOf(this.Steps[i], this.TileScales[tile], this.TileOffsets[tile]);
    }

    return heights;
  }

  /// <summary>The boundaries in the extended header, or <c>null</c>.</summary>
  public Hf2Extents? GetExtents() => this.Blocks.FirstOrDefault(static b => b.Name == _EXTENTS) is { } block ? _Extents(block.Data) : null;

  private static Hf2Extents? _Extents(ReadOnlySpan<byte> data) {
    if (data.Length != 34)
      return null;

    return new(
      BinaryPrimitives.ReadInt16LittleEndian(data), BinaryPrimitives.ReadDoubleLittleEndian(data[2..]), BinaryPrimitives.ReadDoubleLittleEndian(data[10..]),
      BinaryPrimitives.ReadDoubleLittleEndian(data[18..]), BinaryPrimitives.ReadDoubleLittleEndian(data[26..])
    );
  }

  /// <summary>The tile a point lies in, with rows counted from the south.</summary>
  private int _TileOf(int x, int rowFromSouth) => rowFromSouth / this.TileSize * _Tiles(this.Width, this.TileSize) + x / this.TileSize;

  /// <summary>A height, which both libraries keep in single precision.</summary>
  private static double _HeightOf(int step, float scale, float offset) => (float)Math.Clamp(step * (double)scale + offset, float.MinValue, float.MaxValue);

  private static int _Tiles(int points, int tileSize) => (int)(((long)points + tileSize - 1) / tileSize);

  /// <summary>Whether a file, or what its gzip stream holds, opens with the identification.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var start = VolumeGzip.Peek(header, _Magic.Length);
    return start.Length >= _Magic.Length ? start.StartsWith(_Magic) : _Magic.StartsWith(start) ? null : false;
  }

  /// <summary>Reads a heightfield from bytes.</summary>
  public static Hf2File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a heightfield from bytes.</summary>
  public static Hf2File FromSpan(ReadOnlySpan<byte> data) {
    if (!VolumeGzip.IsGzip(data))
      return _Read(data, false, null);
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("The gzip stream holds no HF2 heightfield.");

    return _Read(VolumeGzip.Unpack(data), true, null);
  }

  /// <summary>Reads the size and depth; from the start of a file the depth is what the heights so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var isCompressed = VolumeGzip.IsGzip(header);
      var seen = new List<double>();
      var field = _Read(isCompressed ? VolumeGzip.Peek(header, _PEEKED) : header, isCompressed, seen);
      return DatumShiftPicture.Describe(field.Width, field.Height, CollectionsMarshal.AsSpan(seen), 1, DatumShiftPicture.WholeSteps, field._IsDeep)
        with { Compression = isCompressed ? "GZip" : "None" };
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Reads a heightfield, or as much as there is where <paramref name="seen"/> takes its heights.</summary>
  private static Hf2File _Read(ReadOnlySpan<byte> data, bool isCompressed, List<double>? seen) {
    if (!data.StartsWith(_Magic))
      throw new InvalidDataException("Not an HF2 heightfield of version 0.");
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("The HF2 heightfield ends within its header.");

    var width = BinaryPrimitives.ReadInt32LittleEndian(data[6..]);
    var height = BinaryPrimitives.ReadInt32LittleEndian(data[10..]);
    int tileSize = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
    if (width < 1 || height < 1 || tileSize < _SMALLEST_TILE)
      throw new InvalidDataException($"The HF2 header states {(uint)width}x{(uint)height} points in tiles of {tileSize}.");

    var extended = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);
    if (extended > data.Length - _HEADER_SIZE)
      throw new InvalidDataException($"The extended header takes {extended} bytes, more than the {data.Length - _HEADER_SIZE} that follow.");

    var blocks = _Blocks(data.Slice(_HEADER_SIZE, (int)extended));
    var rest = data[(_HEADER_SIZE + (int)extended)..];

    // Every point takes a byte at least, which bounds what is made room for.
    if (seen == null && (long)width * height > rest.Length)
      throw new InvalidDataException($"The HF2 header states {width}x{height} points, more than the {rest.Length} bytes after it hold.");

    var (across, up) = (_Tiles(width, tileSize), _Tiles(height, tileSize));
    var tiles = seen == null ? checked(across * up) : 0;
    var (scales, offsets, steps) = (new float[tiles], new float[tiles], new int[seen == null ? width * height : 0]);
    var isCut = false;
    for (var tile = 0L; tile < (long)across * up && !isCut; ++tile) {
      var (left, bottom) = ((int)(tile % across) * tileSize, (int)(tile / across) * tileSize);
      var (columns, rows) = (Math.Min(tileSize, width - left), Math.Min(tileSize, height - bottom));
      if (rest.Length < 8) {
        isCut = true;
        break;
      }

      var (scale, offset) = (BinaryPrimitives.ReadSingleLittleEndian(rest), BinaryPrimitives.ReadSingleLittleEndian(rest[4..]));
      rest = rest[8..];
      if (seen == null)
        (scales[tile], offsets[tile]) = (scale, offset);

      for (var row = 0; row < rows; ++row) {
        if (rest.Length < 5) {
          isCut = true;
          break;
        }

        int size = rest[0];
        if (size is not (1 or 2 or 4))
          throw new InvalidDataException($"A row of a tile has differences of {size} bytes.");

        long step = BinaryPrimitives.ReadInt32LittleEndian(rest[1..]);
        rest = rest[5..];
        var held = Math.Min(columns - 1, rest.Length / size);
        for (var x = 0; x <= held; ++x) {
          if (x > 0) {
            var cell = rest[((x - 1) * size)..];
            step += size switch { 1 => (sbyte)cell[0], 2 => BinaryPrimitives.ReadInt16LittleEndian(cell), _ => BinaryPrimitives.ReadInt32LittleEndian(cell) };
            if (step is < int.MinValue or > int.MaxValue)
              throw new InvalidDataException("The differences of a row leave the range of 32 bits.");
          }

          if (seen == null)
            steps[(height - 1 - bottom - row) * width + left + x] = (int)step;
          else
            seen.Add(_HeightOf((int)step, scale, offset));
        }

        if (held < columns - 1) {
          isCut = true;
          break;
        }

        rest = rest[(held * size)..];
      }
    }

    if (isCut && seen == null)
      throw new InvalidDataException("The HF2 heightfield ends before its last height.");

    return new() {
      Width = width, Height = height, TileSize = tileSize, IsCompressed = isCompressed, Blocks = blocks,
      VerticalPrecision = BinaryPrimitives.ReadSingleLittleEndian(data[16..]), HorizontalScale = BinaryPrimitives.ReadSingleLittleEndian(data[20..]),
      Steps = steps, TileScales = scales, TileOffsets = offsets,
    };
  }

  private static List<Hf2Block> _Blocks(ReadOnlySpan<byte> data) {
    var blocks = new List<Hf2Block>();
    while (data.Length > 0) {
      if (data.Length < _BLOCK_HEADER_SIZE || BinaryPrimitives.ReadUInt32LittleEndian(data[20..]) is var length && length > data.Length - _BLOCK_HEADER_SIZE)
        throw new InvalidDataException("A block of the extended header reaches beyond it.");

      blocks.Add(new(_Text(data[..4]), _Text(data.Slice(4, 16)), data.Slice(_BLOCK_HEADER_SIZE, (int)length).ToArray()));
      data = data[(_BLOCK_HEADER_SIZE + (int)length)..];
    }

    return blocks;
  }

  /// <summary>A text up to its first null.</summary>
  private static string _Text(ReadOnlySpan<byte> data) => Encoding.Latin1.GetString(data.IndexOf((byte)0) is >= 0 and var end ? data[..end] : data);

  /// <summary>Writes a heightfield, each row of a tile in the smallest differences that hold it.</summary>
  public static byte[] ToBytes(Hf2File file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    using var stream = new MemoryStream();
    var header = new byte[_HEADER_SIZE];
    _Magic.CopyTo(header);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(6), file.Width);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(10), file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)file.TileSize);
    BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(16), file.VerticalPrecision);
    BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(20), file.HorizontalScale);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), checked(file.Blocks.Sum(static b => _BLOCK_HEADER_SIZE + b.Data.Length)));
    stream.Write(header);
    foreach (var block in file.Blocks) {
      if (block.Type.Length > 4 || block.Name.Length > 16 || (block.Type + block.Name).Any(static c => c is '\0' or > '\xFF'))
        throw new ArgumentException($"The block \"{block.Name}\" of type \"{block.Type}\" has a name of more than 16 or a type of more than 4 characters of Latin-1.", nameof(file));

      var head = new byte[_BLOCK_HEADER_SIZE];
      Encoding.Latin1.GetBytes(block.Type, head.AsSpan(0, 4));
      Encoding.Latin1.GetBytes(block.Name, head.AsSpan(4, 16));
      BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(20), block.Data.Length);
      stream.Write(head);
      stream.Write(block.Data);
    }

    var line = new byte[5 + Math.Min(file.TileSize, file.Width) * sizeof(int)];
    for (var tile = 0; tile < file.TileScales.Length; ++tile) {
      var across = _Tiles(file.Width, file.TileSize);
      var (left, bottom) = (tile % across * file.TileSize, tile / across * file.TileSize);
      var columns = Math.Min(file.TileSize, file.Width - left);
      BinaryPrimitives.WriteSingleLittleEndian(line, file.TileScales[tile]);
      BinaryPrimitives.WriteSingleLittleEndian(line.AsSpan(4), file.TileOffsets[tile]);
      stream.Write(line.AsSpan(0, 8));
      for (var row = bottom; row < Math.Min((long)bottom + file.TileSize, file.Height); ++row)
        stream.Write(line.AsSpan(0, _Pack(file.Steps.AsSpan((file.Height - 1 - row) * file.Width + left, columns), line)));
    }

    return file.IsCompressed ? VolumeGzip.Pack(stream.GetBuffer().AsSpan(0, (int)stream.Length)) : stream.ToArray();
  }

  /// <summary>Packs a row of a tile and returns how many bytes it takes.</summary>
  private static int _Pack(ReadOnlySpan<int> steps, Span<byte> target) {
    long low = 0, high = 0;
    for (var x = 1; x < steps.Length; ++x) {
      var difference = (long)steps[x] - steps[x - 1];
      low = Math.Min(low, difference);
      high = Math.Max(high, difference);
    }

    if (low < int.MinValue || high > int.MaxValue)
      throw new ArgumentException("Two heights beside each other lie more steps apart than 32 bits hold.");

    var size = low >= sbyte.MinValue && high <= sbyte.MaxValue ? 1 : low >= short.MinValue && high <= short.MaxValue ? 2 : 4;
    target[0] = (byte)size;
    BinaryPrimitives.WriteInt32LittleEndian(target[1..], steps[0]);
    for (var x = 1; x < steps.Length; ++x) {
      var cell = target[(5 + (x - 1) * size)..];
      var difference = steps[x] - steps[x - 1];
      if (size == 1)
        cell[0] = (byte)difference;
      else if (size == 2)
        BinaryPrimitives.WriteInt16LittleEndian(cell, (short)difference);
      else
        BinaryPrimitives.WriteInt32LittleEndian(cell, difference);
    }

    return 5 + (steps.Length - 1) * size;
  }

  private static void _CheckSize(Hf2File file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Steps.Length)
      throw new ArgumentException($"The heightfield holds {file.Steps.Length} heights for {file.Width}x{file.Height} points.", nameof(file));
    if (file.TileSize is < _SMALLEST_TILE or > ushort.MaxValue)
      throw new ArgumentException($"A tile has {_SMALLEST_TILE} to {ushort.MaxValue} points to a side, not {file.TileSize}.", nameof(file));

    var tiles = (long)_Tiles(file.Width, file.TileSize) * _Tiles(file.Height, file.TileSize);
    if (file.TileScales.Length != tiles || file.TileOffsets.Length != tiles)
      throw new ArgumentException($"The heightfield has {file.TileScales.Length} scales and {file.TileOffsets.Length} offsets for {tiles} tiles.", nameof(file));
  }

  /// <summary>Makes a heightfield from heights in metres.</summary>
  /// <param name="width">Points from west to east.</param>
  /// <param name="height">Points from south to north.</param>
  /// <param name="heights">The heights, northern row first.</param>
  /// <param name="precision">The size of a step in metres; a height is off by half of it at most, apart from what single precision costs.</param>
  /// <param name="tileSize">Points along each side of a tile.</param>
  public static Hf2File FromHeights(int width, int height, ReadOnlySpan<float> heights, float precision = 0.01f, int tileSize = _DEFAULT_TILE) {
    if (!(precision > 0) || !float.IsFinite(precision))
      throw new ArgumentOutOfRangeException(nameof(precision), precision, "The precision is a number above zero.");
    if (width < 1 || height < 1 || (long)width * height != heights.Length)
      throw new ArgumentException($"There are {heights.Length} heights for {width}x{height} points.", nameof(heights));
    if (tileSize is < _SMALLEST_TILE or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(tileSize), tileSize, $"A tile has {_SMALLEST_TILE} to {ushort.MaxValue} points to a side.");

    var tiles = checked(_Tiles(width, tileSize) * _Tiles(height, tileSize));
    var field = new Hf2File {
      Width = width, Height = height, TileSize = tileSize, VerticalPrecision = precision,
      Steps = new int[heights.Length], TileScales = Enumerable.Repeat(precision, tiles).ToArray(), TileOffsets = Enumerable.Repeat(float.PositiveInfinity, tiles).ToArray(),
    };

    // A tile counts its steps from its lowest height on.
    for (var i = 0; i < heights.Length; ++i) {
      if (!float.IsFinite(heights[i]))
        throw new ArgumentException($"{heights[i]} is no height.", nameof(heights));

      ref var offset = ref field.TileOffsets[field._TileOf(i % width, height - 1 - i / width)];
      offset = Math.Min(offset, heights[i]);
    }

    for (var i = 0; i < heights.Length; ++i) {
      var step = Math.Round(((double)heights[i] - field.TileOffsets[field._TileOf(i % width, height - 1 - i / width)]) / precision);
      if (step > int.MaxValue)
        throw new ArgumentException($"Steps of {precision} metres are too small for the range of heights.", nameof(precision));

      field.Steps[i] = (int)step;
    }

    return field;
  }

  private bool _IsDeep => this.Blocks.Any(static b => b.Name == _SAMPLE_BITS && b.Data.AsSpan().SequenceEqual("16\0"u8));

  /// <summary>Draws the heightfield in grey, north up.</summary>
  public static RawImage ToRawImage(Hf2File file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)>();
    if (float.IsFinite(file.HorizontalScale))
      entries.Add((_PREFIX + nameof(HorizontalScale), DatumShiftPicture.Text(file.HorizontalScale)));

    foreach (var block in file.Blocks.Where(static b => b.Name.Length > 0 && b.Name != _SAMPLE_BITS).DistinctBy(static b => b.Name))
      if (_Describe(block) is { } text)
        entries.Add((_PREFIX + block.Name, text));

    return DatumShiftPicture.Draw(file.Width, file.Height, file.GetHeights(), entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>What a block says as a text, or <c>null</c> for data of a kind that is not known.</summary>
  private static string? _Describe(Hf2Block block) {
    var data = block.Data;
    if (block.Name == _EXTENTS && _Extents(data) is { } extents)
      return string.Join(' ', extents.Unit.ToString(CultureInfo.InvariantCulture), DatumShiftPicture.Text(extents.Left), DatumShiftPicture.Text(extents.Right), DatumShiftPicture.Text(extents.Bottom), DatumShiftPicture.Text(extents.Top));
    if (_CodeBlocks.Contains(block.Name) && data.Length == sizeof(short))
      return BinaryPrimitives.ReadInt16LittleEndian(data).ToString(CultureInfo.InvariantCulture);
    if (block.Name == _PRECISION && data.Length == sizeof(float))
      return DatumShiftPicture.Text(BinaryPrimitives.ReadSingleLittleEndian(data));

    return _TextTypes.Contains(block.Type, StringComparer.OrdinalIgnoreCase) ? $"{block.Type}:{_Text(data)}" : null;
  }

  /// <summary>The block that a text describes, or <c>null</c>.</summary>
  private static Hf2Block? _Block(string name, string text) {
    if (name.Length is 0 or > 16 || name.Any(static c => c is '\0' or > '\xFF'))
      return null;

    if (name == _EXTENTS) {
      var fields = text.Split(' ');
      var data = new byte[34];
      if (fields.Length != 5 || !short.TryParse(fields[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var unit))
        return null;

      BinaryPrimitives.WriteInt16LittleEndian(data, unit);
      for (var i = 0; i < 4; ++i)
        if (double.TryParse(fields[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var extent))
          BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(2 + i * sizeof(double)), extent);
        else
          return null;

      return new("bin", name, data);
    }

    if (_CodeBlocks.Contains(name)) {
      var data = new byte[sizeof(short)];
      if (!short.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code))
        return null;

      BinaryPrimitives.WriteInt16LittleEndian(data, code);
      return new("bin", name, data);
    }

    if (name == _PRECISION) {
      var data = new byte[sizeof(float)];
      if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var precision))
        return null;

      BinaryPrimitives.WriteSingleLittleEndian(data, precision);
      return new("bin", name, data);
    }

    return _TextTypes.FirstOrDefault(t => text.StartsWith(t + ":", StringComparison.OrdinalIgnoreCase)) is { } type
      ? new(type, name, Encoding.Latin1.GetBytes(text[(type.Length + 1)..] + "\0"))
      : null;
  }

  /// <summary>Makes a heightfield from a picture's grey samples, each a step of one metre; transparent points become height 0.</summary>
  public static Hf2File FromRawImage(RawImage image) => _FromRawImage(image, false);

  static Hf2File IImageFromRawImage<Hf2File>.FromRawImage(RawImage image, string extension)
    => _FromRawImage(image, extension.EndsWith(".hfz", StringComparison.OrdinalIgnoreCase) || extension.EndsWith(".gz", StringComparison.OrdinalIgnoreCase));

  private static Hf2File _FromRawImage(RawImage image, bool isCompressed) {
    var samples = Array.ConvertAll(DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps), static s => double.IsNaN(s) ? 0 : (int)s);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var blocks = entries.Where(static e => e.Key != _SAMPLE_BITS).Select(static e => _Block(e.Key, e.Value)).OfType<Hf2Block>().ToList();
    if (DatumShiftPicture.IsDeep(image) && samples.All(static s => s <= byte.MaxValue))
      blocks.Add(new("txt", _SAMPLE_BITS, "16\0"u8.ToArray()));

    var tiles = _Tiles(image.Width, _DEFAULT_TILE) * _Tiles(image.Height, _DEFAULT_TILE);
    return new() {
      Width = image.Width, Height = image.Height, VerticalPrecision = 1, IsCompressed = isCompressed, Blocks = blocks,
      HorizontalScale = DatumShiftPicture.Number(entries, nameof(HorizontalScale)) is { } scale && float.IsFinite((float)scale) ? (float)scale : 1,
      Steps = samples, TileScales = Enumerable.Repeat(1f, tiles).ToArray(), TileOffsets = new float[tiles],
    };
  }
}
