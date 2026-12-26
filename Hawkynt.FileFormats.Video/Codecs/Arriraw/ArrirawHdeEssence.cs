using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Codecs.Arriraw;

/// <summary>Decodes the Bayer subset of the HDE elementary stream disclosed in SMPTE RDD 51:2020.</summary>
/// <remarks>The published Table 8 omits indicators 16 through 28. They continue its triangular pattern
/// (large size 5 for 16–21, large size 6 for 22–28): with that reading, the first frames of ALEXA 35,
/// ALEXA Mini and ALEXA Mini LF HDE recordings decode bit-exactly to the packed ARRIRAW of the same takes,
/// which use these indicators hundreds of thousands of times. No error concealment or wrapper detection
/// is performed. Output retains the original approximately logarithmic codes.</remarks>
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
    if (indicator >= 172)
      throw new NotSupportedException($"HDE sample size indicator {indicator} is reserved in RDD 51.");
    // Each large size n covers indicators 1 + n(n+1)/2 to 1 + n(n+1)/2 + n, small size rising from zero.
    for (var large = 0; large <= 17; ++large) {
      var start = 1 + large * (large + 1) / 2;
      if (indicator >= start && indicator <= start + large)
        return (large, indicator - start);
    }
    throw new InvalidDataException($"Invalid HDE sample size indicator {indicator}.");
  }

  /// <summary>Encodes a Bayer mosaic as an RDD 51 version-1 HDE elementary stream.</summary>
  /// <remarks>
  /// Rows are written plane-interleaved (interleave type 1), as ALEXA 35, Mini and Mini LF recordings do.
  /// Each group of sixteen takes the smallest of the three Table 7 encodings: raw samples, equal-width
  /// zigzag differences, or the eight largest differences at the large width behind a selection mask.
  /// Right-edge filler repeats the last sample, so its differences are zero. Of the two parity bytes Table 6
  /// admits, the one with bit 7 set is written, as in camera files. The encoder ID is written
  /// verbatim; RDD 51 section 6.1 says Codex assigns IDs to compliant encoders.
  /// </remarks>
  internal static byte[] Encode(RawImage frame, int precision, RawCfaPattern phase, ReadOnlySpan<byte> encoderId) {
    ArgumentNullException.ThrowIfNull(frame);
    if (precision is not (12 or 13))
      throw new NotSupportedException($"ARRIRAW HDE does not support {precision}-bit photosite codes.");
    if (encoderId.Length != 4)
      throw new ArgumentException("An HDE encoder ID is four bytes.", nameof(encoderId));
    if (frame.Format != PixelFormat.Cfa16 || frame.CfaInfo != new RawCfaInfo(phase, precision))
      throw new InvalidDataException("ARRIRAW HDE requires a CFA16 mosaic with the requested phase and sample precision.");
    var width = frame.Width;
    var height = frame.Height;
    var pixelCount = (long)width * height;
    if (width < 2 || height < 2 || pixelCount > Array.MaxLength / 2 || frame.PixelData.Length != pixelCount * 2)
      throw new InvalidDataException("ARRIRAW HDE requires a complete sensor mosaic of valid dimensions.");

    ReadOnlySpan<byte> ids = phase switch {
      RawCfaPattern.Grbg => "GRBg"u8,
      RawCfaPattern.Gbrg => "gBRG"u8,
      RawCfaPattern.Bggr => "BgGR"u8,
      RawCfaPattern.Rggb => "RGgB"u8,
      _ => throw new ArgumentOutOfRangeException(nameof(phase)),
    };

    var output = new MemoryStream();
    output.Write("HDE0"u8);
    output.WriteByte(1);
    output.Write(encoderId);
    output.Write([0, 4, 1, 1]);
    Span<Plane> planes = stackalloc Plane[4];
    Span<byte> descriptor = stackalloc byte[_PLANE_SIZE];
    for (var p = 0; p < planes.Length; ++p) {
      planes[p] = new((width >> 1) + ((p & 1) == 0 ? width & 1 : 0), (height >> 1) + (p < 2 ? height & 1 : 0));
      descriptor[0] = ids[p];
      BinaryPrimitives.WriteUInt32BigEndian(descriptor[1..], (uint)planes[p].Width);
      BinaryPrimitives.WriteUInt32BigEndian(descriptor[5..], (uint)planes[p].Height);
      descriptor[9] = (byte)precision;
      output.Write(descriptor);
    }

    var maximum = (1 << precision) - 1;
    var samples = frame.PixelData;
    var row = new MemoryStream();
    var rowIndex = 0;
    for (var y = 0; y < planes[0].Height; ++y)
      for (var p = 0; p < planes.Length; ++p) {
        if (y >= planes[p].Height)
          continue;
        row.SetLength(0);
        _EncodeRow(row, samples, width, planes[p].Width, y * 2 + (p >> 1), p & 1, precision, maximum);
        if (row.Length > 0xFFFFFF)
          throw new InvalidDataException("An HDE row cannot exceed 16 MiB.");
        _WriteRowHeader(output, rowIndex++, (int)row.Length);
        row.WriteTo(output);
      }

    return output.ToArray();
  }

  private static void _EncodeRow(MemoryStream row, byte[] samples, int width, int planeWidth, int y, int xPhase,
    int precision, int maximum) {
    Span<int> values = stackalloc int[16];
    Span<int> zigzag = stackalloc int[16];
    Span<int> sorted = stackalloc int[16];
    var writer = new _BitWriter(row);
    var predictor = 0;
    for (var column = 0; column < planeWidth; column += 16) {
      for (var j = 0; j < 16; ++j) {
        var c = Math.Min(column + j, planeWidth - 1);
        var value = BinaryPrimitives.ReadUInt16LittleEndian(samples.AsSpan(((y * width) + c * 2 + xPhase) * 2));
        if (value > maximum)
          throw new InvalidDataException($"ARRIRAW HDE sample exceeds {precision}-bit precision.");
        values[j] = value;
      }

      var previous = predictor;
      var largest = 0;
      for (var j = 0; j < 16; ++j) {
        var difference = values[j] - previous;
        previous = values[j];
        zigzag[j] = (difference << 1) ^ (difference >> 31);
        largest = Math.Max(largest, zigzag[j]);
      }
      predictor = previous;

      var large = 32 - BitOperations.LeadingZeroCount((uint)largest);
      zigzag.CopyTo(sorted);
      sorted.Sort();
      var small = 32 - BitOperations.LeadingZeroCount((uint)sorted[7]);
      var rawCost = 16 * precision;
      var equalCost = large <= 17 ? 16 * large : int.MaxValue;
      var reorderedCost = large <= 17 && small < large ? 16 + 8 * (large + small) : int.MaxValue;

      if (rawCost <= equalCost && rawCost <= reorderedCost) {
        writer.Write(0, 8);
        foreach (var value in values)
          writer.Write(value, precision);
      } else if (equalCost <= reorderedCost) {
        writer.Write(1 + large * (large + 1) / 2 + large, 8);
        foreach (var value in zigzag)
          writer.Write(value, large);
      } else {
        writer.Write(1 + large * (large + 1) / 2 + small, 8);
        // Eight values exceed the small width at most; they and the largest of the rest take the large width.
        var mask = 0;
        var marked = 0;
        for (var j = 0; j < 16; ++j)
          if (zigzag[j] >> small != 0) {
            mask |= 0x8000 >> j;
            ++marked;
          }
        for (var j = 0; j < 16 && marked < 8; ++j)
          if ((mask & (0x8000 >> j)) == 0) {
            mask |= 0x8000 >> j;
            ++marked;
          }
        writer.Write(mask, 16);
        for (var j = 0; j < 16; ++j)
          if ((mask & (0x8000 >> j)) != 0)
            writer.Write(zigzag[j], large);
        for (var j = 0; j < 16; ++j)
          if ((mask & (0x8000 >> j)) == 0)
            writer.Write(zigzag[j], small);
      }
    }
  }

  private static void _WriteRowHeader(MemoryStream output, int index, int length) {
    Span<byte> header = [(byte)'R', (byte)'O', (byte)(index >> 8), (byte)index, (byte)(length >> 16), (byte)(length >> 8), (byte)length, 0];
    // Table 6 leaves two parity bytes valid, differing in 0x87; ARRI cameras write the one with bit 7 set.
    for (var parity = 255; parity >= 0; --parity) {
      header[7] = (byte)parity;
      var word = BinaryPrimitives.ReadUInt64BigEndian(header);
      var valid = true;
      foreach (var mask in _ParityMasks)
        valid &= (BitOperations.PopCount(word & mask) & 1) == 0;
      if (valid) {
        output.Write(header);
        return;
      }
    }
    throw new InvalidOperationException("No HDE row parity byte satisfies RDD 51 Table 6.");
  }

  /// <summary>Most-significant-bit-first writer; every group ends on a byte boundary.</summary>
  private ref struct _BitWriter(MemoryStream output) {
    private ulong _reservoir;
    private int _count;

    public void Write(int value, int bits) {
      if (bits == 0)
        return;
      this._reservoir = (this._reservoir << bits) | ((uint)value & ((1UL << bits) - 1));
      this._count += bits;
      while (this._count >= 8) {
        this._count -= 8;
        output.WriteByte((byte)(this._reservoir >> this._count));
      }
    }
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
