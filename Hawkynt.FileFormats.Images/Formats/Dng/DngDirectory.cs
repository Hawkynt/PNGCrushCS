using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Dng;

/// <summary>One TIFF directory of a DNG, with typed access to its entries and the directories under it.</summary>
/// <remarks>
/// A DNG spreads one picture over several directories: the first is usually a thumbnail that carries
/// the colour calibration, and the raw image sits in a SubIFD beside the previews. Every directory is
/// read in full here, values are located once (inline or at the offset the entry names) and bounds
/// checked, and the walk refuses cycles and absurd depths, so a hostile file cannot make it loop.
/// </remarks>
internal sealed class DngDirectory {

  internal const ushort TagNewSubFileType = 254;
  internal const ushort TagImageWidth = 256;
  internal const ushort TagImageLength = 257;
  internal const ushort TagBitsPerSample = 258;
  internal const ushort TagCompression = 259;
  internal const ushort TagPhotometric = 262;
  internal const ushort TagMake = 271;
  internal const ushort TagModel = 272;
  internal const ushort TagStripOffsets = 273;
  internal const ushort TagSamplesPerPixel = 277;
  internal const ushort TagRowsPerStrip = 278;
  internal const ushort TagStripByteCounts = 279;
  internal const ushort TagPredictor = 317;
  internal const ushort TagTileWidth = 322;
  internal const ushort TagTileLength = 323;
  internal const ushort TagTileOffsets = 324;
  internal const ushort TagTileByteCounts = 325;
  internal const ushort TagSubIfds = 330;
  internal const ushort TagSampleFormat = 339;
  internal const ushort TagCfaRepeatPatternDim = 33421;
  internal const ushort TagCfaPattern = 33422;
  internal const ushort TagDngVersion = 50706;
  internal const ushort TagUniqueCameraModel = 50708;
  internal const ushort TagCfaPlaneColor = 50710;
  internal const ushort TagCfaLayout = 50711;
  internal const ushort TagLinearizationTable = 50712;
  internal const ushort TagBlackLevelRepeatDim = 50713;
  internal const ushort TagBlackLevel = 50714;
  internal const ushort TagBlackLevelDeltaH = 50715;
  internal const ushort TagBlackLevelDeltaV = 50716;
  internal const ushort TagWhiteLevel = 50717;
  internal const ushort TagDefaultCropOrigin = 50719;
  internal const ushort TagDefaultCropSize = 50720;
  internal const ushort TagColorMatrix1 = 50721;
  internal const ushort TagColorMatrix2 = 50722;
  internal const ushort TagAsShotNeutral = 50728;
  internal const ushort TagCalibrationIlluminant1 = 50778;
  internal const ushort TagCalibrationIlluminant2 = 50779;
  internal const ushort TagActiveArea = 50829;
  internal const ushort TagProfileName = 50936;
  internal const ushort TagOpcodeList1 = 51008;
  internal const ushort TagOpcodeList2 = 51009;
  internal const ushort TagOpcodeList3 = 51022;

  /// <summary>The deepest nesting of SubIFDs followed; real files use one level.</summary>
  private const int _MaxDepth = 4;

  /// <summary>More directories than any camera writes, so a crafted chain cannot run on.</summary>
  private const int _MaxDirectories = 256;

  private readonly byte[] _data;
  private readonly Dictionary<ushort, (ushort Type, uint Count, int At)> _entries = new();

  /// <summary>Whether multi-byte values are little-endian.</summary>
  public bool LittleEndian { get; }

  /// <summary>Where the directory starts in the file.</summary>
  public int Offset { get; }

  /// <summary>Directories its SubIFDs entry names.</summary>
  public List<DngDirectory> Children { get; } = [];

  private DngDirectory(byte[] data, int offset, bool littleEndian) {
    this._data = data;
    this.Offset = offset;
    this.LittleEndian = littleEndian;
  }

  /// <summary>Every directory in the file: the IFD chain and the SubIFDs below each, depth first.</summary>
  /// <exception cref="InvalidDataException">The header is not a TIFF one.</exception>
  public static List<DngDirectory> ReadAll(byte[] data) {
    if (data.Length < 14)
      throw new InvalidDataException("Data too small for a valid DNG/TIFF file.");

    bool little;
    if (data[0] == 'I' && data[1] == 'I')
      little = true;
    else if (data[0] == 'M' && data[1] == 'M')
      little = false;
    else
      throw new InvalidDataException($"Invalid TIFF byte order marker: 0x{data[0]:X2} 0x{data[1]:X2}.");

    var magic = little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2));
    if (magic != 42)
      throw new InvalidDataException($"Invalid TIFF magic number: expected 42, got {magic}.");

    var first = little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4));
    if (first < 8 || first + 2 > data.Length)
      throw new InvalidDataException($"Invalid first IFD offset: {first}.");

    var all = new List<DngDirectory>();
    var visited = new HashSet<int>();
    _ReadChain(data, (int)first, little, 0, all, visited);
    return all;
  }

  private static List<DngDirectory> _ReadChain(byte[] data, int offset, bool little, int depth, List<DngDirectory> all, HashSet<int> visited) {
    var chain = new List<DngDirectory>();
    while (offset >= 8 && offset + 2 <= data.Length && visited.Add(offset) && all.Count < _MaxDirectories) {
      var directory = new DngDirectory(data, offset, little);
      var count = directory._U16(offset);
      if (offset + 2 + count * 12 > data.Length)
        throw new InvalidDataException($"IFD at {offset} states {count} entries, more than the file holds.");

      for (var i = 0; i < count; ++i) {
        var entry = offset + 2 + i * 12;
        var tag = directory._U16(entry);
        var type = directory._U16(entry + 2);
        var n = directory._U32(entry + 4);
        var size = (long)_TypeSize(type) * n;
        var at = size <= 4 ? entry + 8 : (long)directory._U32(entry + 8);
        if (size == 0 || at < 0 || at + size > data.Length)
          continue; // an entry pointing outside the file is as good as absent

        directory._entries[tag] = (type, n, (int)at);
      }

      all.Add(directory);
      chain.Add(directory);

      if (depth < _MaxDepth && directory.Has(TagSubIfds))
        foreach (var child in directory.UInts(TagSubIfds))
          directory.Children.AddRange(_ReadChain(data, (int)Math.Min(child, int.MaxValue), little, depth + 1, all, visited));

      var next = offset + 2 + count * 12;
      offset = next + 4 <= data.Length ? (int)Math.Min(directory._U32(next), int.MaxValue) : 0;
    }

    return chain;
  }

  private static int _TypeSize(ushort type) => type switch {
    1 or 2 or 6 or 7 => 1,
    3 or 8 => 2,
    4 or 9 or 11 or 13 => 4,
    5 or 10 or 12 => 8,
    _ => 0,
  };

  public bool Has(ushort tag) => this._entries.ContainsKey(tag);

  public uint Count(ushort tag) => this._entries.TryGetValue(tag, out var e) ? e.Count : 0;

  /// <summary>The first value of an integer entry, or the fallback.</summary>
  public uint UInt(ushort tag, uint fallback = 0) {
    var values = this.UInts(tag);
    return values.Length > 0 ? values[0] : fallback;
  }

  /// <summary>All values of an integer entry (BYTE, SHORT, LONG, IFD), or empty.</summary>
  public uint[] UInts(ushort tag) {
    if (!this._entries.TryGetValue(tag, out var e))
      return [];

    var result = new uint[e.Count];
    for (var i = 0; i < result.Length; ++i)
      result[i] = e.Type switch {
        1 or 7 => this._data[e.At + i],
        3 => this._U16(e.At + i * 2),
        8 => (uint)(short)this._U16(e.At + i * 2),
        4 or 9 or 13 => this._U32(e.At + i * 4),
        5 or 10 => (uint)Math.Max(0, Math.Round(this._Rational(e.Type, e.At + i * 8))),
        _ => 0,
      };

    return result;
  }

  /// <summary>All values of a numeric entry as doubles (integers, rationals, floats), or empty.</summary>
  public double[] Doubles(ushort tag) {
    if (!this._entries.TryGetValue(tag, out var e))
      return [];

    var result = new double[e.Count];
    for (var i = 0; i < result.Length; ++i)
      result[i] = e.Type switch {
        1 or 7 => this._data[e.At + i],
        6 => (sbyte)this._data[e.At + i],
        3 => this._U16(e.At + i * 2),
        8 => (short)this._U16(e.At + i * 2),
        4 or 13 => this._U32(e.At + i * 4),
        9 => (int)this._U32(e.At + i * 4),
        5 or 10 => this._Rational(e.Type, e.At + i * 8),
        11 => BitConverter.Int32BitsToSingle((int)this._U32(e.At + i * 4)),
        12 => BitConverter.Int64BitsToDouble(this.LittleEndian
          ? BinaryPrimitives.ReadInt64LittleEndian(this._data.AsSpan(e.At + i * 8))
          : BinaryPrimitives.ReadInt64BigEndian(this._data.AsSpan(e.At + i * 8))),
        _ => 0,
      };

    return result;
  }

  /// <summary>The raw bytes of an entry, or empty.</summary>
  public byte[] Bytes(ushort tag) {
    if (!this._entries.TryGetValue(tag, out var e))
      return [];

    var size = _TypeSize(e.Type) * (int)e.Count;
    return this._data.AsSpan(e.At, size).ToArray();
  }

  /// <summary>An ASCII entry without its terminator, or empty.</summary>
  public string Ascii(ushort tag) {
    var bytes = this.Bytes(tag);
    var end = Array.IndexOf(bytes, (byte)0);
    return Encoding.ASCII.GetString(bytes, 0, end < 0 ? bytes.Length : end).Trim();
  }

  private double _Rational(ushort type, int at) {
    if (type == 10) {
      var n = (int)this._U32(at);
      var d = (int)this._U32(at + 4);
      return d == 0 ? 0 : (double)n / d;
    }

    var un = this._U32(at);
    var ud = this._U32(at + 4);
    return ud == 0 ? 0 : (double)un / ud;
  }

  private ushort _U16(int at) => this.LittleEndian
    ? BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(at))
    : BinaryPrimitives.ReadUInt16BigEndian(this._data.AsSpan(at));

  private uint _U32(int at) => this.LittleEndian
    ? BinaryPrimitives.ReadUInt32LittleEndian(this._data.AsSpan(at))
    : BinaryPrimitives.ReadUInt32BigEndian(this._data.AsSpan(at));
}
