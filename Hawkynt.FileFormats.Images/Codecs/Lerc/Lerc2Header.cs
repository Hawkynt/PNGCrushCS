using System;
using System.Buffers.Binary;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// The fixed header at the start of every LERC2 blob (one blob per band).
/// </summary>
/// <remarks>
/// Converted from Esri's LERC library (Lerc2.cpp, BitStuffer2.cpp, Huffman.cpp, BitMask.cpp, RLE.cpp),
/// Apache License 2.0. The header grew with the format: version 3 added the checksum, version 4 the
/// depth, version 6 the band count and the no-data values, so its length depends on the version.
/// </remarks>
internal readonly record struct Lerc2Header(
  int Version,
  uint Checksum,
  int Rows,
  int Cols,
  int Depth,
  int NumValidPixel,
  int MicroBlockSize,
  int BlobSize,
  Lerc2DataType DataType,
  int BlobsMore,
  bool PassNoDataValues,
  bool IsInt,
  double MaxZError,
  double ZMin,
  double ZMax,
  double NoDataValue,
  double NoDataValueOriginal,
  int Length) {

  /// <summary>The newest blob version this reader understands.</summary>
  public const int CurrentVersion = 6;

  /// <summary>
  /// Offset of the first byte covered by the checksum: right after the file key, the version and the
  /// checksum itself.
  /// </summary>
  public const int ChecksumStart = 6 + 4 + 4;

  /// <summary>The six ASCII bytes every LERC2 blob starts with.</summary>
  public static ReadOnlySpan<byte> FileKey => "Lerc2 "u8;

  /// <summary>
  /// Whether the 8-bit lossless Huffman modes may follow, as decided by the encoder from the same
  /// header fields.
  /// </summary>
  public bool TryHuffmanInt => this.Version >= 2 && this.DataType is Lerc2DataType.Byte or Lerc2DataType.Char && this.MaxZError == 0.5;

  /// <summary>Whether the lossless floating-point mode (version 6) may follow.</summary>
  public bool TryHuffmanFloat => this.Version >= 6 && this.DataType is Lerc2DataType.Float or Lerc2DataType.Double && this.MaxZError == 0;

  /// <summary>Size in bytes of one element of <see cref="DataType"/>.</summary>
  public int ElementSize => GetDataTypeSize(this.DataType);

  /// <summary>
  /// Parses and sanity-checks a header. Returns <see langword="false"/> instead of throwing because
  /// a failed parse is also how the band scan learns that no further blob follows.
  /// </summary>
  /// <param name="source">Bytes starting at the file key.</param>
  /// <param name="header">The parsed header when the method returns <see langword="true"/>.</param>
  public static bool TryRead(ReadOnlySpan<byte> source, out Lerc2Header header) {
    header = default;
    if (source.Length < FileKey.Length + 4 || !source[..FileKey.Length].SequenceEqual(FileKey))
      return false;

    var pos = FileKey.Length;
    var version = BinaryPrimitives.ReadInt32LittleEndian(source[pos..]);
    pos += 4;
    if (version < 0 || version > CurrentVersion)
      return false;

    var checksum = 0u;
    if (version >= 3) {
      if (source.Length - pos < 4)
        return false;

      checksum = BinaryPrimitives.ReadUInt32LittleEndian(source[pos..]);
      pos += 4;
    }

    var intCount = 6 + (version >= 4 ? 1 : 0) + (version >= 6 ? 1 : 0);
    var byteCount = version >= 6 ? 4 : 0;
    var doubleCount = version >= 6 ? 5 : 3;
    if (source.Length - pos < intCount * 4 + byteCount + doubleCount * 8)
      return false;

    var rows = _ReadInt(source, ref pos);
    var cols = _ReadInt(source, ref pos);
    var depth = version >= 4 ? _ReadInt(source, ref pos) : 1;
    var numValidPixel = _ReadInt(source, ref pos);
    var microBlockSize = _ReadInt(source, ref pos);
    var blobSize = _ReadInt(source, ref pos);
    var dataType = _ReadInt(source, ref pos);

    if (rows <= 0 || cols <= 0 || depth <= 0 || numValidPixel < 0 || microBlockSize <= 0 || blobSize <= 0
        || dataType < (int)Lerc2DataType.Char || dataType > (int)Lerc2DataType.Double)
      return false;

    var blobsMore = version >= 6 ? _ReadInt(source, ref pos) : 0;

    var passNoData = false;
    var isInt = false;
    if (version >= 6) {
      passNoData = source[pos] != 0;
      isInt = source[pos + 1] != 0;
      pos += 4;
    }

    var maxZError = _ReadDouble(source, ref pos);
    var zMin = _ReadDouble(source, ref pos);
    var zMax = _ReadDouble(source, ref pos);
    var noData = version >= 6 ? _ReadDouble(source, ref pos) : 0;
    var noDataOriginal = version >= 6 ? _ReadDouble(source, ref pos) : 0;

    // The reference limits a band to 2 GB of raw data; anything larger is a corrupt header.
    var numPixel = (ulong)rows * (ulong)cols;
    var elementSize = (ulong)GetDataTypeSize((Lerc2DataType)dataType);
    if (numPixel > int.MaxValue || (ulong)numValidPixel > numPixel)
      return false;

    if (microBlockSize > 32 || elementSize * (ulong)depth > int.MaxValue || elementSize * (ulong)depth * numPixel > int.MaxValue)
      return false;

    header = new(version, checksum, rows, cols, depth, numValidPixel, microBlockSize, blobSize, (Lerc2DataType)dataType,
      blobsMore, passNoData, isInt, maxZError, zMin, zMax, noData, noDataOriginal, pos);
    return true;
  }

  /// <summary>Size in bytes of one element of the given type.</summary>
  public static int GetDataTypeSize(Lerc2DataType dataType) => dataType switch {
    Lerc2DataType.Char or Lerc2DataType.Byte => 1,
    Lerc2DataType.Short or Lerc2DataType.UShort => 2,
    Lerc2DataType.Int or Lerc2DataType.UInt or Lerc2DataType.Float => 4,
    Lerc2DataType.Double => 8,
    _ => 0,
  };

  /// <summary>
  /// Fletcher-32 over bytes rather than 16-bit words, as LERC2 computes it from version 3 on. The
  /// 359-word inner loop is the largest run that cannot overflow the 32-bit sums before reduction.
  /// </summary>
  public static uint ComputeChecksumFletcher32(ReadOnlySpan<byte> data) {
    var sum1 = 0xffffu;
    var sum2 = 0xffffu;
    var words = data.Length / 2;
    var pos = 0;

    while (words > 0) {
      var blockLength = words >= 359 ? 359 : words;
      words -= blockLength;
      do {
        sum1 += (uint)data[pos++] << 8;
        sum1 += data[pos++];
        sum2 += sum1;
      } while (--blockLength > 0);

      sum1 = (sum1 & 0xffff) + (sum1 >> 16);
      sum2 = (sum2 & 0xffff) + (sum2 >> 16);
    }

    // The odd straggler byte counts as the high half of a final word.
    if ((data.Length & 1) != 0) {
      sum1 += (uint)data[pos] << 8;
      sum2 += sum1;
    }

    sum1 = (sum1 & 0xffff) + (sum1 >> 16);
    sum2 = (sum2 & 0xffff) + (sum2 >> 16);

    return sum2 << 16 | sum1;
  }

  private static int _ReadInt(ReadOnlySpan<byte> source, ref int pos) {
    var value = BinaryPrimitives.ReadInt32LittleEndian(source[pos..]);
    pos += 4;
    return value;
  }

  private static double _ReadDouble(ReadOnlySpan<byte> source, ref int pos) {
    var value = BinaryPrimitives.ReadDoubleLittleEndian(source[pos..]);
    pos += 8;
    return value;
  }
}
