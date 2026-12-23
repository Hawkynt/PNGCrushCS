using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// Writes lossless LERC2 blobs in the simplest layout every LERC2 reader accepts: a constant image
/// when all valid values agree, and raw values in one sweep otherwise.
/// </summary>
/// <remarks>
/// <para>
/// Converted from Esri's LERC library (Lerc2.cpp, BitStuffer2.cpp, Huffman.cpp, BitMask.cpp, RLE.cpp),
/// Apache License 2.0.
/// </para>
/// <para>
/// The blob is version 3 for one value per pixel, the oldest version with a checksum, and version 4
/// when a pixel holds several values, because depth only entered the header there. Version 4 also
/// stores the range of every depth slice, which lets a decoder recognise constant slices.
/// </para>
/// <para>
/// No micro-block quantisation or Huffman coding is attempted, so the output is larger than Esri's
/// own encoder would make it, but it decodes to exactly the input.
/// </para>
/// </remarks>
internal static class Lerc2Encoder {
  /// <summary>Micro-block size recorded in the header; unused by the one-sweep layout but required.</summary>
  private const int MicroBlockSize = 8;

  /// <summary>Encodes one band.</summary>
  /// <param name="values">Little-endian element bytes laid out <c>[row][col][depth]</c>.</param>
  /// <param name="width">Columns.</param>
  /// <param name="height">Rows.</param>
  /// <param name="depth">Values per pixel.</param>
  /// <param name="dataType">A <see cref="Lerc2DataType"/> code.</param>
  /// <param name="mask">One byte per pixel, non-zero for valid, or <see langword="null"/> when all are valid.</param>
  /// <returns>The complete blob.</returns>
  public static byte[] Encode(ReadOnlySpan<byte> values, int width, int height, int depth, int dataType, byte[]? mask) {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
    if (dataType < (int)Lerc2DataType.Char || dataType > (int)Lerc2DataType.Double)
      throw new ArgumentOutOfRangeException(nameof(dataType));

    var type = (Lerc2DataType)dataType;
    var elementSize = Lerc2Header.GetDataTypeSize(type);
    var total = (long)width * height;
    if (total * depth * elementSize > int.MaxValue)
      throw new ArgumentException("Raster too large for one LERC2 blob.", nameof(values));

    if (values.Length != total * depth * elementSize)
      throw new ArgumentException("Value buffer does not match the raster size.", nameof(values));

    if (mask != null && mask.Length != total)
      throw new ArgumentException("Mask does not match the raster size.", nameof(mask));

    var pixels = (int)total;
    var maskBits = new byte[(pixels + 7) >> 3];
    var numValid = 0;
    for (var k = 0; k < pixels; ++k)
      if (mask == null || mask[k] != 0) {
        maskBits[k >> 3] |= (byte)(0x80 >> (k & 7));
        ++numValid;
      }

    // Per-slice ranges over the valid values. A NaN makes the maximum NaN, so that the range never
    // looks constant unless the slice is NaN throughout.
    var zMins = new double[depth];
    var zMaxs = new double[depth];
    var seen = new bool[depth];
    var hasNaN = new bool[depth];
    for (var k = 0; k < pixels; ++k) {
      if ((maskBits[k >> 3] & (0x80 >> (k & 7))) == 0)
        continue;

      for (var m = 0; m < depth; ++m) {
        var z = _Read(values[((k * depth + m) * elementSize)..], type);
        if (double.IsNaN(z)) {
          hasNaN[m] = true;
          continue;
        }

        if (!seen[m]) {
          zMins[m] = zMaxs[m] = z;
          seen[m] = true;
        } else if (z < zMins[m])
          zMins[m] = z;
        else if (z > zMaxs[m])
          zMaxs[m] = z;
      }
    }

    for (var m = 0; m < depth; ++m)
      if (hasNaN[m]) {
        if (!seen[m])
          zMins[m] = double.NaN;

        zMaxs[m] = double.NaN;
      }

    double zMin = 0, zMax = 0;
    if (numValid > 0) {
      zMin = zMins[0];
      zMax = zMaxs[0];
      for (var m = 1; m < depth; ++m) {
        zMin = double.IsNaN(zMin) || zMins[m] < zMin ? zMins[m] : zMin;
        zMax = double.IsNaN(zMaxs[m]) || zMaxs[m] > zMax ? zMaxs[m] : zMax;
      }
    }

    var version = depth > 1 ? 4 : 3;
    var maskRle = numValid > 0 && numValid < pixels ? Lerc2Rle.Compress(maskBits) : null;

    using var stream = new MemoryStream();
    stream.Write(Lerc2Header.FileKey);
    _WriteInt(stream, version);
    _WriteInt(stream, 0); // checksum, filled in at the end
    _WriteInt(stream, height);
    _WriteInt(stream, width);
    if (version >= 4)
      _WriteInt(stream, depth);

    _WriteInt(stream, numValid);
    _WriteInt(stream, MicroBlockSize);
    var blobSizePosition = (int)stream.Position;
    _WriteInt(stream, 0); // blob size, filled in at the end
    _WriteInt(stream, dataType);
    _WriteDouble(stream, type < Lerc2DataType.Float ? 0.5 : 0);
    _WriteDouble(stream, zMin);
    _WriteDouble(stream, zMax);

    _WriteInt(stream, maskRle?.Length ?? 0);
    if (maskRle != null)
      stream.Write(maskRle);

    if (numValid > 0 && zMin != zMax && !_WriteRangesAllConstant(stream, version, zMins, zMaxs, type)) {
      stream.WriteByte(1); // one sweep
      var pixelBytes = depth * elementSize;
      for (var k = 0; k < pixels; ++k)
        if ((maskBits[k >> 3] & (0x80 >> (k & 7))) != 0)
          stream.Write(values.Slice(k * pixelBytes, pixelBytes));
    }

    var blob = stream.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(blobSizePosition), blob.Length);
    var checksum = Lerc2Header.ComputeChecksumFletcher32(blob.AsSpan(Lerc2Header.ChecksumStart));
    BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(Lerc2Header.ChecksumStart - 4), checksum);
    return blob;
  }

  /// <summary>
  /// Writes the per-slice ranges of a version 4 blob and reports whether every slice is constant,
  /// in which case nothing else follows. The comparison is bitwise, as the decoder's is.
  /// </summary>
  private static bool _WriteRangesAllConstant(MemoryStream stream, int version, double[] zMins, double[] zMaxs, Lerc2DataType type) {
    if (version < 4)
      return false;

    var allConstant = true;
    for (var m = 0; m < zMins.Length; ++m) {
      _WriteValue(stream, zMins[m], type);
      allConstant &= BitConverter.DoubleToInt64Bits(zMins[m]) == BitConverter.DoubleToInt64Bits(zMaxs[m]);
    }

    foreach (var z in zMaxs)
      _WriteValue(stream, z, type);

    return allConstant;
  }

  private static double _Read(ReadOnlySpan<byte> source, Lerc2DataType type) => type switch {
    Lerc2DataType.Char => (sbyte)source[0],
    Lerc2DataType.Byte => source[0],
    Lerc2DataType.Short => BinaryPrimitives.ReadInt16LittleEndian(source),
    Lerc2DataType.UShort => BinaryPrimitives.ReadUInt16LittleEndian(source),
    Lerc2DataType.Int => BinaryPrimitives.ReadInt32LittleEndian(source),
    Lerc2DataType.UInt => BinaryPrimitives.ReadUInt32LittleEndian(source),
    Lerc2DataType.Float => BinaryPrimitives.ReadSingleLittleEndian(source),
    _ => BinaryPrimitives.ReadDoubleLittleEndian(source),
  };

  private static void _WriteValue(MemoryStream stream, double value, Lerc2DataType type) {
    Span<byte> buffer = stackalloc byte[8];
    var size = Lerc2Header.GetDataTypeSize(type);
    switch (type) {
      case Lerc2DataType.Char: buffer[0] = (byte)(sbyte)value; break;
      case Lerc2DataType.Byte: buffer[0] = (byte)value; break;
      case Lerc2DataType.Short: BinaryPrimitives.WriteInt16LittleEndian(buffer, (short)value); break;
      case Lerc2DataType.UShort: BinaryPrimitives.WriteUInt16LittleEndian(buffer, (ushort)value); break;
      case Lerc2DataType.Int: BinaryPrimitives.WriteInt32LittleEndian(buffer, (int)value); break;
      case Lerc2DataType.UInt: BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)value); break;
      case Lerc2DataType.Float: BinaryPrimitives.WriteSingleLittleEndian(buffer, (float)value); break;
      default: BinaryPrimitives.WriteDoubleLittleEndian(buffer, value); break;
    }

    stream.Write(buffer[..size]);
  }

  private static void _WriteInt(MemoryStream stream, int value) {
    Span<byte> buffer = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
    stream.Write(buffer);
  }

  private static void _WriteDouble(MemoryStream stream, double value) {
    Span<byte> buffer = stackalloc byte[8];
    BinaryPrimitives.WriteDoubleLittleEndian(buffer, value);
    stream.Write(buffer);
  }
}
