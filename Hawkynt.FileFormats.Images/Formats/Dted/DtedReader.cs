using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Dted;

/// <summary>Reads DTED cells.</summary>
public static class DtedReader {

  /// <summary>The byte every column opens with.</summary>
  internal const byte ColumnSentinel = 0xAA;

  /// <summary>What a column has before its elevations: sentinel, block count, longitude count and latitude count.</summary>
  internal const int ColumnHeadSize = 8;

  /// <summary>What a column has around its elevations: its head and a checksum.</summary>
  internal const int ColumnOverhead = ColumnHeadSize + 4;

  /// <summary>The posts of a level 2 cell, the most a file is trusted to claim without holding them.</summary>
  private const long _LARGEST_PARTIAL_CELL = 3601L * 3601;

  /// <summary>Reads a cell from a file.</summary>
  public static DtedFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DTED cell not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads a cell from bytes.</summary>
  public static DtedFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a cell from bytes.</summary>
  public static DtedFile FromSpan(ReadOnlySpan<byte> data) {
    var header = ReadHeader(data, out var position);
    var end = _EndOfColumns(data, position);
    var columnSize = ColumnOverhead + header.Height * 2;
    var available = (end - position) / columnSize;
    if (available == 0)
      throw new InvalidDataException($"The DTED cell is cut off: not one of its {header.Width} columns is complete.");

    if (available < header.Width) {
      if ((end - position) % columnSize != 0)
        throw new InvalidDataException($"The DTED cell is cut off within column {available} of {header.Width}.");
      if ((long)header.Width * header.Height > _LARGEST_PARTIAL_CELL)
        throw new InvalidDataException($"The DTED header states {header.Width}x{header.Height} posts, and the file has {available} columns.");
    }

    // A few files hold only some columns, each naming its own place. One that holds them all has them in order,
    // whatever the counts between the first and the last say.
    var columns = data.Slice(position, Math.Min(available, header.Width) * columnSize);
    var isInOrder = available >= header.Width && _LongitudeCount(columns) == 0 && _LongitudeCount(columns[^columnSize..]) == header.Width - 1;

    var elevations = new short[header.Width * header.Height];
    elevations.AsSpan().Fill(DtedFile.Void);
    var isKnown = new bool[header.Width];
    var matching = 0;
    var damaged = -1;
    for (var i = 0; i * columnSize < columns.Length; ++i) {
      var column = columns.Slice(i * columnSize, columnSize);
      if (column[0] != ColumnSentinel)
        throw new InvalidDataException($"Column {i} of the DTED cell does not open with its sentinel.");
      if (BinaryPrimitives.ReadUInt16BigEndian(column[6..]) is var first and not 0)
        throw new InvalidDataException($"Column {i} of the DTED cell starts at post {first}; the shortened columns of magnetic tapes are not supported.");

      var x = isInOrder ? i : _LongitudeCount(column);
      if (x >= header.Width || isKnown[x])
        throw new InvalidDataException($"Column {i} of the DTED cell claims place {x}, which is taken or outside the {header.Width} there are.");

      isKnown[x] = true;
      if (Checksum(column[..^4]) == BinaryPrimitives.ReadUInt32BigEndian(column[^4..]))
        ++matching;
      else if (damaged < 0)
        damaged = i;

      _Unpack(column[ColumnHeadSize..^4], elevations, x, header.Width, header.Height);
    }

    // Some producers sum up something else, so that no column at all agrees. Where others do, one that does not is damaged.
    if (damaged >= 0 && matching > 0)
      throw new InvalidDataException($"Column {damaged} of the DTED cell does not add up to its checksum.");

    return new(header, elevations) {
      TapeLabels = data[..(position - DtedHeader.Size)].ToArray(),
      TapeTrailer = data[(position + columns.Length)..].ToArray(),
      HasMatchingChecksums = damaged < 0,
    };
  }

  /// <summary>Reads the header records.</summary>
  /// <param name="data">The file or its start.</param>
  /// <param name="position">Where the columns start.</param>
  internal static DtedHeader ReadHeader(ReadOnlySpan<byte> data, out int position) {
    position = 0;
    while (IsTapeLabel(data[position..]))
      position += DtedHeader.UhlSize;

    if (!DtedHeader.StartsWith(data[position..], "UHL"u8))
      throw new InvalidDataException("Not a DTED cell: there is no User Header Label (UHL).");
    if (data.Length - position < DtedHeader.Size)
      throw new InvalidDataException("The DTED cell is cut off within its header.");

    var records = data.Slice(position, DtedHeader.Size);
    position += DtedHeader.Size;
    return new(
      records[..DtedHeader.UhlSize].ToArray(),
      records.Slice(DtedHeader.UhlSize, DtedHeader.DsiSize).ToArray(),
      records[^DtedHeader.AccSize..].ToArray()
    );
  }

  /// <summary>Reads the elevations of whatever complete columns the start of a file has.</summary>
  internal static short[] ReadAvailable(ReadOnlySpan<byte> columns, DtedHeader header) {
    var columnSize = ColumnOverhead + header.Height * 2;
    var width = Math.Min(columns.Length / columnSize, header.Width);
    var elevations = new short[width * header.Height];
    for (var x = 0; x < width; ++x)
      _Unpack(columns.Slice(x * columnSize + ColumnHeadSize, header.Height * 2), elevations, x, width, header.Height);

    return elevations;
  }

  /// <summary>Whether a whole tape label, which may come before the header, is at the start.</summary>
  internal static bool IsTapeLabel(ReadOnlySpan<byte> data)
    => data.Length >= DtedHeader.UhlSize && (DtedHeader.StartsWith(data, "VOL"u8) || DtedHeader.StartsWith(data, "HDR"u8));

  /// <summary>The sum of a column's bytes up to its checksum.</summary>
  internal static uint Checksum(ReadOnlySpan<byte> column) {
    var sum = 0u;
    foreach (var value in column)
      sum += value;

    return sum;
  }

  /// <summary>Where the columns end: at the end of the file or at the trailer labels of a tape.</summary>
  private static int _EndOfColumns(ReadOnlySpan<byte> data, int position) {
    var end = data.Length;
    while (end - position >= DtedHeader.UhlSize
           && data.Slice(end - DtedHeader.UhlSize, 4) is var label
           && (label.SequenceEqual("EOF1"u8) || label.SequenceEqual("UTL1"u8)))
      end -= DtedHeader.UhlSize;

    return end;
  }

  private static int _LongitudeCount(ReadOnlySpan<byte> column) => BinaryPrimitives.ReadUInt16BigEndian(column[4..]);

  /// <summary>Turns a column, which runs from south to north, into one of a picture with north at the top.</summary>
  private static void _Unpack(ReadOnlySpan<byte> samples, short[] elevations, int x, int width, int height) {
    for (var i = 0; i < height; ++i) {
      var bits = BinaryPrimitives.ReadUInt16BigEndian(samples[(i * 2)..]);
      var value = (bits & 0x8000) == 0 ? bits : -(bits & 0x7FFF);

      // No place on earth is this low. Some producers store negatives in two's complement, which looks like it.
      if (value < DtedFile.LowestElevation && value != DtedFile.Void)
        value = (short)bits;

      elevations[(height - 1 - i) * width + x] = (short)value;
    }
  }
}
