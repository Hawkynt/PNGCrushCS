using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// Decoder for the lossless floating-point mode of LERC2 version 6: the values are split into byte
/// planes, each plane is delta-coded and Huffman or run-length compressed, and a row or row-and-column
/// predictor working on sign, exponent and mantissa separately is undone at the end.
/// </summary>
/// <remarks>
/// Converted from Esri's LERC library (fpl_Lerc2Ext.cpp, fpl_EsriHuffman.cpp, fpl_UnitTypes.cpp,
/// fpl_Predictor.cpp, fpl_Compression.cpp), Apache License 2.0. This mode ignores the validity mask
/// and restores every pixel.
/// </remarks>
internal static class Lerc2FloatLossless {
  /// <summary>Highest delta order a byte plane may use.</summary>
  private const int MaxDelta = 5;

  // Predictor code 0 means no predictor.
  private const int PredictorDelta1 = 1;
  private const int PredictorRowsCols = 2;

  private const byte HuffmanNormal = 0;
  private const byte HuffmanRle = 1;
  private const byte HuffmanNoEncoding = 2;
  private const byte HuffmanPackBits = 3;

  private const uint FloatMantissaMask = 0x007FFFFFu;
  private const uint FloatExponentSignMask = 0xFF800000u;
  private const ulong DoubleMantissaMask = 0x000FFFFFFFFFFFFFul;
  private const ulong DoubleExponentSignMask = 0xFFF0000000000000ul;

  /// <summary>Decodes one band.</summary>
  /// <param name="source">The blob bytes.</param>
  /// <param name="pos">Read position, advanced past the band data.</param>
  /// <param name="output">The band's element bytes, <c>[row][col][depth]</c>.</param>
  /// <param name="isDouble">Whether the elements are doubles rather than floats.</param>
  /// <param name="cols">Columns of the band.</param>
  /// <param name="rows">Rows of the band.</param>
  /// <param name="depth">Values per pixel.</param>
  public static void Decode(ReadOnlySpan<byte> source, ref int pos, Span<byte> output, bool isDouble, int cols, int rows, int depth) {
    // With several values per pixel the slice is one "row" per pixel, its depth values side by side.
    if (depth == 1)
      _DecodeSlice(source, ref pos, output, isDouble, cols, rows);
    else {
      if ((long)cols * rows >= int.MaxValue)
        throw new InvalidDataException("LERC2 band too large.");

      _DecodeSlice(source, ref pos, output, isDouble, depth, cols * rows);
    }
  }

  private static void _DecodeSlice(ReadOnlySpan<byte> source, ref int pos, Span<byte> output, bool isDouble, int width, int height) {
    if (source.Length - pos < 1)
      throw _Truncated();

    var predictorCode = source[pos++];
    if (predictorCode > 2)
      throw new InvalidDataException("Unknown LERC2 floating-point predictor.");

    var unitSize = isDouble ? 8 : 4;
    var expectedSize = width * height;
    if ((long)expectedSize * unitSize != output.Length)
      throw new InvalidDataException("LERC2 floating-point band size mismatch.");

    var planes = new byte[unitSize][];
    for (var plane = 0; plane < unitSize; ++plane) {
      if (source.Length - pos < 6)
        throw _Truncated();

      var byteIndex = source[pos++];
      if (byteIndex >= unitSize || planes[byteIndex] != null)
        throw new InvalidDataException("Invalid LERC2 floating-point byte plane index.");

      var bestLevel = source[pos++];
      if (bestLevel > MaxDelta)
        throw new InvalidDataException("Invalid LERC2 floating-point delta order.");

      var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(source[pos..]);
      pos += 4;
      if ((uint)(source.Length - pos) < compressedSize)
        throw _Truncated();

      var decoded = _DecodeHuffman(source.Slice(pos, (int)compressedSize), expectedSize);
      pos += (int)compressedSize;

      _RestoreSequence(decoded, bestLevel);
      planes[byteIndex] = decoded;
    }

    for (var b = 0; b < unitSize; ++b) {
      var plane = planes[b];
      for (int i = 0, offset = b; i < expectedSize; ++i, offset += unitSize)
        output[offset] = plane[i];
    }

    if (isDouble) {
      var values = MemoryMarshal.Cast<byte, ulong>(output);
      _ToHostOrder(values);
      if (predictorCode == PredictorRowsCols)
        _RestoreCrossDouble(values, width, height);
      else if (predictorCode == PredictorDelta1)
        _RestoreRowsDouble(values, width, height);

      _ToHostOrder(values);
    } else {
      var values = MemoryMarshal.Cast<byte, uint>(output);
      _ToHostOrder(values);
      if (predictorCode == PredictorRowsCols)
        _RestoreCrossFloat(values, width, height);
      else if (predictorCode == PredictorDelta1)
        _RestoreRowsFloat(values, width, height);

      // The encoder moved the sign bit below the exponent so that the exponent byte stays smooth.
      for (var i = 0; i < values.Length; ++i) {
        var a = values[i];
        values[i] = (a & FloatMantissaMask) | (((a & FloatExponentSignMask) >> 24 & 0xFF) << 23) | ((a >> 23 & 1) << 31);
      }

      _ToHostOrder(values);
    }

  }

  /// <summary>Undoes <paramref name="level"/> rounds of byte-wise differencing.</summary>
  private static void _RestoreSequence(Span<byte> data, int level) {
    for (var l = level; l > 0; --l)
      for (var i = l; i < data.Length; ++i)
        data[i] += data[i - 1];
  }

  /// <summary>Adds the mantissas with wrap-around and the 9-bit sign-and-exponent fields separately.</summary>
  private static uint _AddFloat(uint a, uint b) {
    var mantissa = (a + b) & FloatMantissaMask;
    var ae = ((a & FloatExponentSignMask) >> 23) & 0x1FF;
    var be = ((b & FloatExponentSignMask) >> 23) & 0x1FF;
    return mantissa | (((ae + be) & 0x1FF) << 23);
  }

  /// <summary>Adds the mantissas with wrap-around and the 12-bit sign-and-exponent fields separately.</summary>
  private static ulong _AddDouble(ulong a, ulong b) {
    var mantissa = ((a & DoubleMantissaMask) + (b & DoubleMantissaMask)) & DoubleMantissaMask;
    var ae = ((a & DoubleExponentSignMask) >> 52) & 0xFFF;
    var be = ((b & DoubleExponentSignMask) >> 52) & 0xFFF;
    return mantissa | (((ae + be) & 0xFFF) << 52);
  }

  private static void _RestoreRowsFloat(Span<uint> data, int cols, int rows) {
    for (var row = 0; row < rows; ++row) {
      var line = data.Slice(row * cols, cols);
      for (var i = 1; i < cols; ++i)
        line[i] = _AddFloat(line[i], line[i - 1]);
    }
  }

  private static void _RestoreCrossFloat(Span<uint> data, int cols, int rows) {
    for (var col = 0; col < cols; ++col)
      for (int i = 1, index = cols + col; i < rows; ++i, index += cols)
        data[index] = _AddFloat(data[index], data[index - cols]);

    _RestoreRowsFloat(data, cols, rows);
  }

  private static void _RestoreRowsDouble(Span<ulong> data, int cols, int rows) {
    for (var row = 0; row < rows; ++row) {
      var line = data.Slice(row * cols, cols);
      for (var i = 1; i < cols; ++i)
        line[i] = _AddDouble(line[i], line[i - 1]);
    }
  }

  private static void _RestoreCrossDouble(Span<ulong> data, int cols, int rows) {
    for (var col = 0; col < cols; ++col)
      for (int i = 1, index = cols + col; i < rows; ++i, index += cols)
        data[index] = _AddDouble(data[index], data[index - cols]);

    _RestoreRowsDouble(data, cols, rows);
  }

  private static void _ToHostOrder(Span<uint> values) {
    if (!BitConverter.IsLittleEndian)
      BinaryPrimitives.ReverseEndianness(values, values);
  }

  private static void _ToHostOrder(Span<ulong> values) {
    if (!BitConverter.IsLittleEndian)
      BinaryPrimitives.ReverseEndianness(values, values);
  }

  /// <summary>Expands one compressed byte plane, whose first byte names the method used.</summary>
  private static byte[] _DecodeHuffman(ReadOnlySpan<byte> source, int expectedSize) {
    if (source.Length < 1)
      throw _Truncated();

    switch (source[0]) {
      case HuffmanRle: {
        if (source.Length < 6)
          throw _Truncated();

        if (BinaryPrimitives.ReadUInt32LittleEndian(source[2..]) != (uint)expectedSize)
          throw new InvalidDataException("LERC2 byte plane size mismatch.");

        var filled = new byte[expectedSize];
        filled.AsSpan().Fill(source[1]);
        return filled;
      }
      case HuffmanNoEncoding:
        if (source.Length - 1 < expectedSize)
          throw _Truncated();

        return source.Slice(1, expectedSize).ToArray();
      case HuffmanPackBits:
        return _DecodePackBits(source[1..], expectedSize);
    }

    // Any other first byte is taken as plain Huffman, as the reference decoder does.
    var pos = 1;
    var huffman = new Lerc2Huffman();
    huffman.ReadCodeTable(source, ref pos, 5);
    var numBitsLut = huffman.BuildTreeFromCodes();

    var data = new byte[expectedSize];
    var bitPos = 0;
    for (var m = 0; m < expectedSize; ++m)
      data[m] = (byte)huffman.DecodeOneValue(source, ref pos, ref bitPos, numBitsLut);

    return data;
  }

  private static byte[] _DecodePackBits(ReadOnlySpan<byte> source, int expected) {
    var output = new byte[expected];
    var current = 0;
    var i = 0;
    while (i < source.Length) {
      int header = source[i++];
      if (header <= 127) {
        var length = header + 1;
        if (current + header >= expected || source.Length - i < length)
          throw new InvalidDataException("Invalid LERC2 PackBits data.");

        source.Slice(i, length).CopyTo(output.AsSpan(current));
        current += length;
        i += length;
      } else {
        var length = header - 126;
        if (current + header - 127 >= expected || i >= source.Length)
          throw new InvalidDataException("Invalid LERC2 PackBits data.");

        output.AsSpan(current, length).Fill(source[i++]);
        current += length;
      }
    }

    if (current != expected)
      throw new InvalidDataException("LERC2 PackBits size mismatch.");

    return output;
  }

  private static InvalidDataException _Truncated() => new("Truncated LERC2 floating-point data.");
}
