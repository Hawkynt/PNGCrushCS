using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Crunch;

/// <summary>Where one palette's stream lies and how many entries it decodes to.</summary>
internal readonly record struct CrunchPalette(int Offset, int Size, int Count);

/// <summary>The big-endian, byte-packed <c>crn_header</c>.</summary>
internal sealed record CrunchHeader {

  /// <summary>The two signature bytes, <c>Hx</c>.</summary>
  public const ushort Signature = 0x4878;

  /// <summary>Header size with no level offsets.</summary>
  public const int FixedSize = 70;

  /// <summary>The largest side crunch accepts (<c>cCRNMaxLevelResolution</c>).</summary>
  public const int MaxSide = 4096;

  public int HeaderSize { get; init; }
  public ushort HeaderCrc { get; init; }
  public int DataSize { get; init; }
  public ushort DataCrc { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }
  public int Levels { get; init; }
  public int Faces { get; init; }
  public CrunchFormat Format { get; init; }
  public ushort Flags { get; init; }
  public uint Reserved { get; init; }
  public uint UserData0 { get; init; }
  public uint UserData1 { get; init; }
  public CrunchPalette ColorEndpoints { get; init; }
  public CrunchPalette ColorSelectors { get; init; }
  public CrunchPalette AlphaEndpoints { get; init; }
  public CrunchPalette AlphaSelectors { get; init; }
  public int TablesSize { get; init; }
  public int TablesOffset { get; init; }
  public int[] LevelOffsets { get; init; } = [];

  /// <summary>Whether the bytes start like a crunch header: signature, and a header size that can hold the fixed part.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> data)
    => data.Length >= 4
       && BinaryPrimitives.ReadUInt16BigEndian(data) == Signature
       && BinaryPrimitives.ReadUInt16BigEndian(data[2..]) >= FixedSize + 4;

  /// <summary>Parses and range-checks the header as <c>crnd_validate_file</c> does, without the checksums.</summary>
  public static CrunchHeader Parse(ReadOnlySpan<byte> data) {
    if (data.Length < FixedSize + 4)
      throw new InvalidDataException("Crunch data is shorter than its header.");
    if (BinaryPrimitives.ReadUInt16BigEndian(data) != Signature)
      throw new InvalidDataException("Not a crunch file: the signature is not 'Hx'.");

    var headerSize = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    var dataSize = BinaryPrimitives.ReadUInt32BigEndian(data[6..]);
    var levels = data[16];
    if (headerSize < FixedSize + 4 * Math.Max(1, (int)levels) || headerSize > data.Length)
      throw new InvalidDataException($"Crunch header size {headerSize} does not fit {levels} levels or the data.");
    if (dataSize < headerSize || dataSize > data.Length)
      throw new InvalidDataException($"Crunch data size {dataSize} lies outside the {data.Length} bytes given.");

    var width = BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
    var height = BinaryPrimitives.ReadUInt16BigEndian(data[14..]);
    if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
      throw new InvalidDataException($"Crunch size {width}x{height} is outside 1 to {MaxSide}.");
    if (levels < 1 || levels > MaxLevels(width, height))
      throw new InvalidDataException($"Crunch level count {levels} does not suit {width}x{height}.");
    var faces = data[17];
    if (faces is not (1 or 6))
      throw new InvalidDataException($"Crunch face count {faces} is neither 1 nor 6.");

    var offsets = new int[levels];
    for (var i = 0; i < levels; ++i) {
      var offset = BinaryPrimitives.ReadUInt32BigEndian(data[(FixedSize + 4 * i)..]);
      if (offset < headerSize || offset >= dataSize || (i > 0 && offset <= offsets[i - 1]))
        throw new InvalidDataException($"Crunch level {i} offset {offset} is out of order or outside the data.");
      offsets[i] = (int)offset;
    }

    return new() {
      HeaderSize = headerSize,
      HeaderCrc = BinaryPrimitives.ReadUInt16BigEndian(data[4..]),
      DataSize = (int)dataSize,
      DataCrc = BinaryPrimitives.ReadUInt16BigEndian(data[10..]),
      Width = width,
      Height = height,
      Levels = levels,
      Faces = faces,
      Format = (CrunchFormat)data[18],
      Flags = BinaryPrimitives.ReadUInt16BigEndian(data[19..]),
      Reserved = BinaryPrimitives.ReadUInt32BigEndian(data[21..]),
      UserData0 = BinaryPrimitives.ReadUInt32BigEndian(data[25..]),
      UserData1 = BinaryPrimitives.ReadUInt32BigEndian(data[29..]),
      ColorEndpoints = _Palette(data[33..]),
      ColorSelectors = _Palette(data[41..]),
      AlphaEndpoints = _Palette(data[49..]),
      AlphaSelectors = _Palette(data[57..]),
      TablesSize = BinaryPrimitives.ReadUInt16BigEndian(data[65..]),
      TablesOffset = _U24(data[67..]),
      LevelOffsets = offsets,
    };
  }

  /// <summary>Writes the header, checksums included, in front of <paramref name="file"/>'s data, which must already hold the body.</summary>
  public void WriteTo(Span<byte> file) {
    BinaryPrimitives.WriteUInt16BigEndian(file, Signature);
    BinaryPrimitives.WriteUInt16BigEndian(file[2..], (ushort)this.HeaderSize);
    BinaryPrimitives.WriteUInt32BigEndian(file[6..], (uint)this.DataSize);
    BinaryPrimitives.WriteUInt16BigEndian(file[12..], (ushort)this.Width);
    BinaryPrimitives.WriteUInt16BigEndian(file[14..], (ushort)this.Height);
    file[16] = (byte)this.Levels;
    file[17] = (byte)this.Faces;
    file[18] = (byte)this.Format;
    BinaryPrimitives.WriteUInt16BigEndian(file[19..], this.Flags);
    BinaryPrimitives.WriteUInt32BigEndian(file[21..], this.Reserved);
    BinaryPrimitives.WriteUInt32BigEndian(file[25..], this.UserData0);
    BinaryPrimitives.WriteUInt32BigEndian(file[29..], this.UserData1);
    _WritePalette(file[33..], this.ColorEndpoints);
    _WritePalette(file[41..], this.ColorSelectors);
    _WritePalette(file[49..], this.AlphaEndpoints);
    _WritePalette(file[57..], this.AlphaSelectors);
    BinaryPrimitives.WriteUInt16BigEndian(file[65..], (ushort)this.TablesSize);
    _WriteU24(file[67..], this.TablesOffset);
    for (var i = 0; i < this.LevelOffsets.Length; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(file[(FixedSize + 4 * i)..], (uint)this.LevelOffsets[i]);

    BinaryPrimitives.WriteUInt16BigEndian(file[10..], Crc16(file[this.HeaderSize..this.DataSize]));
    BinaryPrimitives.WriteUInt16BigEndian(file[4..], Crc16(file[6..this.HeaderSize]));
  }

  /// <summary>Number of mipmap levels down to 1x1 (<c>compute_max_mips</c>).</summary>
  public static int MaxLevels(int width, int height) {
    var levels = 1;
    for (; width > 1 || height > 1; ++levels) {
      width >>= 1;
      height >>= 1;
    }

    return levels;
  }

  /// <summary>Crunch's CRC-16 (<c>crnd::crc16</c>): a CCITT polynomial computed nibble-wise, with inverted start and end.</summary>
  public static ushort Crc16(ReadOnlySpan<byte> data) {
    var crc = unchecked((ushort)~0);
    foreach (var b in data) {
      var q = (ushort)(b ^ (crc >> 8));
      crc <<= 8;
      var r = (ushort)((q >> 4) ^ q);
      crc ^= r;
      r <<= 5;
      crc ^= r;
      r <<= 7;
      crc ^= r;
    }

    return (ushort)~crc;
  }

  private static CrunchPalette _Palette(ReadOnlySpan<byte> data)
    => new(_U24(data), _U24(data[3..]), BinaryPrimitives.ReadUInt16BigEndian(data[6..]));

  private static int _U24(ReadOnlySpan<byte> data) => data[0] << 16 | data[1] << 8 | data[2];

  private static void _WritePalette(Span<byte> data, CrunchPalette palette) {
    _WriteU24(data, palette.Offset);
    _WriteU24(data[3..], palette.Size);
    BinaryPrimitives.WriteUInt16BigEndian(data[6..], (ushort)palette.Count);
  }

  private static void _WriteU24(Span<byte> data, int value) {
    data[0] = (byte)(value >> 16);
    data[1] = (byte)(value >> 8);
    data[2] = (byte)value;
  }
}
