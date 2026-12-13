using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Codecs.Arriraw;

/// <summary>Decodes the Bayer subset of the HDE elementary stream disclosed in SMPTE RDD 51:2020.</summary>
/// <remarks>Table 8 omits indicators 16 through 28; those are not decoded. No error concealment or
/// wrapper detection is performed. Output retains the original approximately logarithmic codes.</remarks>
internal static class ArrirawHdeEssence {
  private const int _HEADER_SIZE = 13;
  private const int _PLANE_SIZE = 10;
  private const int _ROW_HEADER_SIZE = 8;

  // RDD 51 Table 6, interpreted in network byte order.
  private static ReadOnlySpan<ulong> _ParityMasks => [
    0xFFFFFFFE00000040UL, 0xFFFF0001FFFC0020UL, 0xFF00FF01FE03F810UL,
    0xF0F0F0F1E1E3C708UL, 0xCCCCCCCD999B3684UL, 0xAAAAAAAB5556AD82UL, ulong.MaxValue,
  ];

  private readonly record struct Plane(int Width, int Height);

  internal static RawCfaPattern InferPhase(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE + 4 * _PLANE_SIZE || !data[..4].SequenceEqual("HDE0"u8))
      throw new InvalidDataException("Missing or truncated HDE0 header or plane descriptors.");
    if (data[4] != 1 || data[9] != 0 || data[10] != 4 || data[11] > 1 || data[12] != 1)
      throw new NotSupportedException("HDE requires version 1, group type 0, four Bayer planes and interleave type 0 or 1.");

    Span<byte> ids = stackalloc byte[4];
    for (var p = 0; p < ids.Length; ++p)
      ids[p] = data[_HEADER_SIZE + p * _PLANE_SIZE];
    if (ids.SequenceEqual("GRBg"u8))
      return RawCfaPattern.Grbg;
    if (ids.SequenceEqual("gBRG"u8))
      return RawCfaPattern.Gbrg;
    if (ids.SequenceEqual("BgGR"u8))
      return RawCfaPattern.Bggr;
    if (ids.SequenceEqual("RGgB"u8))
      return RawCfaPattern.Rggb;
    throw new NotSupportedException("HDE Bayer plane IDs do not identify a supported CFA phase.");
  }

  internal static RawImage Decode(ReadOnlySpan<byte> data, int width, int height, int precision, RawCfaPattern phase) {
    if (precision is not (12 or 13))
      throw new NotSupportedException($"ARRIRAW HDE does not support {precision}-bit photosite codes.");
    var cfa = new RawCfaInfo(phase, precision);
    var pixelCount = (long)width * height;
    if (width < 2 || height < 2 || pixelCount > Array.MaxLength / 2)
      throw new InvalidDataException($"Invalid HDE Bayer dimensions {width}x{height}.");
    if (data.Length < _HEADER_SIZE || !data[..4].SequenceEqual("HDE0"u8))
      throw new InvalidDataException("Missing or truncated HDE0 header.");
    if (data[4] != 1 || data[9] != 0 || data[10] != 4 || data[11] > 1 || data[12] != 1)
      throw new NotSupportedException("HDE requires version 1, group type 0, four Bayer planes and interleave type 0 or 1.");

    var interleaved = data[11] == 1;
    data = data[_HEADER_SIZE..];
    if (data.Length < 4 * _PLANE_SIZE)
      throw new InvalidDataException("Truncated HDE plane parameters.");

    ReadOnlySpan<byte> ids = phase switch {
      RawCfaPattern.Grbg => "GRBg"u8,
      RawCfaPattern.Gbrg => "gBRG"u8,
      RawCfaPattern.Bggr => "BgGR"u8,
      RawCfaPattern.Rggb => "RGgB"u8,
      _ => throw new ArgumentOutOfRangeException(nameof(phase)),
    };

    Span<Plane> planes = stackalloc Plane[4];
    long minimumBytes = 0;
    for (var p = 0; p < planes.Length; ++p) {
      var planeWidth = (width >> 1) + ((p & 1) == 0 ? width & 1 : 0);
      var planeHeight = (height >> 1) + (p < 2 ? height & 1 : 0);
      var descriptor = data[.._PLANE_SIZE];
      data = data[_PLANE_SIZE..];
      if (descriptor[0] != ids[p] || BinaryPrimitives.ReadUInt32BigEndian(descriptor[1..]) != (uint)planeWidth
          || BinaryPrimitives.ReadUInt32BigEndian(descriptor[5..]) != (uint)planeHeight || descriptor[9] != precision)
        throw new InvalidDataException($"HDE plane {p} disagrees with the declared Bayer phase, dimensions or precision.");

      planes[p] = new(planeWidth, planeHeight);
      minimumBytes += (long)planeHeight * (_ROW_HEADER_SIZE + ((planeWidth - 1) / 16 + 1));
    }

    if (data.Length < minimumBytes)
      throw new InvalidDataException("HDE packet is too short to contain its declared rows.");

    var output = new byte[(int)pixelCount * 2];
    var rowIndex = 0;
    if (interleaved) {
      for (var y = 0; y < planes[0].Height; ++y)
        for (var p = 0; p < planes.Length; ++p)
          if (y < planes[p].Height)
            _DecodeRow(ref data, output, width, planes[p].Width, precision, p, y, rowIndex++);
    } else {
      for (var p = 0; p < planes.Length; ++p)
        for (var y = 0; y < planes[p].Height; ++y)
          _DecodeRow(ref data, output, width, planes[p].Width, precision, p, y, rowIndex++);
    }

    if (!data.IsEmpty)
      throw new InvalidDataException("Unexpected bytes after the final HDE row.");

    return new() {
      Width = width, Height = height, Format = PixelFormat.Cfa16, CfaInfo = cfa, PixelData = output,
    };
  }

  private static void _DecodeRow(ref ReadOnlySpan<byte> data, Span<byte> output, int width, int planeWidth,
    int precision, int plane, int y, int index) {
    if (data.Length < _ROW_HEADER_SIZE)
      throw new InvalidDataException("Truncated HDE row header.");
    var header = data[.._ROW_HEADER_SIZE];
    data = data[_ROW_HEADER_SIZE..];
    if (!header[..2].SequenceEqual("RO"u8) || BinaryPrimitives.ReadUInt16BigEndian(header[2..]) != (ushort)(index & 65535))
      throw new InvalidDataException($"HDE row {index} has an invalid marker or index.");

    var word = BinaryPrimitives.ReadUInt64BigEndian(header);
    foreach (var mask in _ParityMasks)
      if ((BitOperations.PopCount(word & mask) & 1) != 0)
        throw new InvalidDataException($"HDE row {index} has invalid header parity.");

    var length = (header[4] << 16) | (header[5] << 8) | header[6];
    if (length > data.Length)
      throw new InvalidDataException($"Truncated HDE row {index}.");

    var row = data[..length];
    data = data[length..];
    var predictor = 0;
    var column = 0;
    var maxSample = (1 << precision) - 1;
    var outputY = y * 2 + (plane >> 1);
    Span<int> values = stackalloc int[16];

    while (column < planeWidth) {
      if (row.IsEmpty)
        throw new InvalidDataException($"HDE row {index} has too few groups.");
      var indicator = row[0];
      row = row[1..];
      if (indicator == 0) {
        _ReadValues(ref row, values, precision);
      } else {
        var (large, small) = _Widths(indicator);
        if (large == small)
          _ReadValues(ref row, values, large);
        else {
          if (row.Length < 2)
            throw new InvalidDataException("Truncated HDE selection mask.");
          var mask = BinaryPrimitives.ReadUInt16BigEndian(row);
          row = row[2..];
          if (BitOperations.PopCount((uint)mask) != 8)
            throw new InvalidDataException("HDE selection mask must contain eight set bits.");
          _ReadReordered(ref row, values, mask, large, small);
        }
      }

      for (var j = 0; j < values.Length; ++j) {
        var value = values[j];
        predictor = indicator == 0 ? value : predictor + ((value >> 1) ^ -(value & 1));
        if (column >= planeWidth)
          continue; // RDD 51 leaves right-edge filler unspecified.
        if (predictor < 0 || predictor > maxSample)
          throw new InvalidDataException($"HDE row {index} reconstructs a sample outside its declared precision.");
        var x = column * 2 + (plane & 1);
        BinaryPrimitives.WriteUInt16LittleEndian(output[((outputY * width + x) * 2)..], (ushort)predictor);
        ++column;
      }
    }

    if (!row.IsEmpty)
      throw new InvalidDataException($"Unexpected bytes at the end of HDE row {index}.");
  }

  private static (int Large, int Small) _Widths(int indicator) {
    if (indicator is >= 16 and <= 28 or >= 172)
      throw new NotSupportedException($"HDE sample size indicator {indicator} is undisclosed or reserved in RDD 51.");
    // The start of each published range is 1 + n(n+1)/2.
    for (var large = 0; large <= 17; ++large) {
      var start = 1 + large * (large + 1) / 2;
      if (indicator >= start && indicator <= start + large)
        return (large, indicator - start);
    }
    throw new InvalidDataException($"Invalid HDE sample size indicator {indicator}.");
  }

  private static void _ReadValues(ref ReadOnlySpan<byte> row, scoped Span<int> values, int bits) {
    // All callers request eight or sixteen values, so the groups end at a byte boundary.
    var size = values.Length * bits / 8;
    if (size > row.Length)
      throw new InvalidDataException("Truncated HDE sample group.");
    var source = row[..size];
    row = row[size..];
    var reservoir = 0U;
    var available = 0;
    var offset = 0;
    var mask = (1U << bits) - 1;
    for (var i = 0; i < values.Length; ++i) {
      while (available < bits) {
        reservoir = (reservoir << 8) | source[offset++];
        available += 8;
      }
      available -= bits;
      values[i] = (int)((reservoir >> available) & mask);
    }
  }

  private static void _ReadReordered(ref ReadOnlySpan<byte> row, scoped Span<int> values, ushort mask, int large, int small) {
    Span<int> encoded = stackalloc int[16];
    _ReadValues(ref row, encoded[..8], large);
    _ReadValues(ref row, encoded[8..], small);
    var bigIndex = 0;
    var smallIndex = 8;
    for (var i = 0; i < values.Length; ++i)
      values[i] = (mask & (0x8000 >> i)) != 0 ? encoded[bigIndex++] : encoded[smallIndex++];
  }
}
