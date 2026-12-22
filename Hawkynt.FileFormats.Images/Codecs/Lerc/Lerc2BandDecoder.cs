using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// Decodes the bands of one LERC2 raster, keeping the state the format carries from band to band.
/// </summary>
/// <remarks>
/// Converted from Esri's LERC library (Lerc2.cpp, BitStuffer2.cpp, Huffman.cpp, BitMask.cpp, RLE.cpp),
/// Apache License 2.0.
/// </remarks>
internal sealed class Lerc2BandDecoder {
  private const int ImageEncodeTiling = 0;
  private const int ImageEncodeDeltaHuffman = 1;
  private const int ImageEncodeHuffman = 2;
  private const int ImageEncodeDeltaDeltaHuffman = 3;

  private readonly int _cols;
  private readonly int _rows;
  private readonly int _depth;

  // The validity mask as packed bits, most significant bit first. It lives as long as the decoder
  // because a band without a stored mask inherits the one of the band before it.
  private readonly byte[] _maskBits;
  private readonly Lerc2BitStuffer _bitStuffer = new();
  private readonly List<uint> _bitStuffBuffer = [];
  private Lerc2Header _header;
  private double[] _zMinVec = [];
  private double[] _zMaxVec = [];

  /// <summary>Creates the state shared by all bands of one raster.</summary>
  public Lerc2BandDecoder(int cols, int rows, int depth) {
    this._cols = cols;
    this._rows = rows;
    this._depth = depth;
    this._maskBits = new byte[(int)(((long)cols * rows + 7) >> 3)];
  }

  /// <summary>Decodes one band and returns how many bytes it consumed.</summary>
  /// <param name="blob">Data from the band's header to the end of the input. Readers may look past
  /// the blob size into the following bands exactly as far as the reference does.</param>
  /// <param name="header">The band's parsed header.</param>
  /// <param name="output">The band's element bytes, zero on entry.</param>
  public int DecodeBand(ReadOnlySpan<byte> blob, Lerc2Header header, Span<byte> output) {
    this._header = header;
    if (blob.Length < header.BlobSize)
      throw new InvalidDataException("Truncated LERC2 blob.");

    if (header.Version >= 3) {
      if (header.BlobSize < Lerc2Header.ChecksumStart)
        throw new InvalidDataException("Invalid LERC2 blob size.");

      var checksum = Lerc2Header.ComputeChecksumFletcher32(blob[Lerc2Header.ChecksumStart..header.BlobSize]);
      if (checksum != header.Checksum)
        throw new InvalidDataException("LERC2 checksum mismatch.");
    }

    var pos = header.Length;
    this._ReadMask(blob, ref pos);

    if (header.NumValidPixel == 0)
      return pos;

    switch (header.DataType) {
      case Lerc2DataType.Char: this._DecodeValues(blob, ref pos, MemoryMarshal.Cast<byte, sbyte>(output)); break;
      case Lerc2DataType.Byte: this._DecodeValues(blob, ref pos, output); break;
      case Lerc2DataType.Short: this._DecodeValues(blob, ref pos, MemoryMarshal.Cast<byte, short>(output)); break;
      case Lerc2DataType.UShort: this._DecodeValues(blob, ref pos, MemoryMarshal.Cast<byte, ushort>(output)); break;
      case Lerc2DataType.Int: this._DecodeValues(blob, ref pos, MemoryMarshal.Cast<byte, int>(output)); break;
      case Lerc2DataType.UInt: this._DecodeValues(blob, ref pos, MemoryMarshal.Cast<byte, uint>(output)); break;
      case Lerc2DataType.Float: this._DecodeValues(blob, ref pos, MemoryMarshal.Cast<byte, float>(output)); break;
      case Lerc2DataType.Double: this._DecodeValues(blob, ref pos, MemoryMarshal.Cast<byte, double>(output)); break;
      default: throw new InvalidDataException("Unknown LERC2 data type.");
    }

    return pos;
  }

  private bool _IsValid(int k) => (this._maskBits[k >> 3] & (0x80 >> (k & 7))) != 0;

  /// <summary>Writes the current mask as one byte per pixel.</summary>
  public void ExpandMask(Span<byte> destination) {
    for (var k = 0; k < destination.Length; ++k)
      destination[k] = this._IsValid(k) ? (byte)1 : (byte)0;
  }

  private void _ReadMask(ReadOnlySpan<byte> blob, ref int pos) {
    var numValid = this._header.NumValidPixel;
    var total = this._cols * this._rows;

    if (blob.Length - pos < 4)
      throw new InvalidDataException("Truncated LERC2 mask.");

    var numBytesMask = BinaryPrimitives.ReadInt32LittleEndian(blob[pos..]);
    pos += 4;
    if (numBytesMask < 0 || ((numValid == 0 || numValid == total) && numBytesMask != 0))
      throw new InvalidDataException("Invalid LERC2 mask size.");

    if (numValid == 0)
      this._maskBits.AsSpan().Clear();
    else if (numValid == total)
      this._maskBits.AsSpan().Fill(0xFF);
    else if (numBytesMask > 0) {
      if (blob.Length - pos < numBytesMask)
        throw new InvalidDataException("Truncated LERC2 mask.");

      Lerc2Rle.Decompress(blob[pos..], this._maskBits);
      pos += numBytesMask;
    }

    // Otherwise the mask of the previous band stays in force.
  }

  private int _CountValidBits() {
    var count = 0;
    var total = this._cols * this._rows;
    var fullBytes = total >> 3;
    for (var i = 0; i < fullBytes; ++i)
      count += BitOperations.PopCount(this._maskBits[i]);

    for (var k = fullBytes << 3; k < total; ++k)
      if (this._IsValid(k))
        ++count;

    return count;
  }

  private void _DecodeValues<T>(ReadOnlySpan<byte> blob, ref int pos, Span<T> data) where T : unmanaged, INumber<T> {
    var header = this._header;
    if (header.ZMin == header.ZMax) {
      this._FillConstImage(data);
      return;
    }

    if (header.Version >= 4) {
      this._ReadMinMaxRanges<T>(blob, ref pos);
      if (MemoryMarshal.AsBytes(this._zMinVec.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(this._zMaxVec.AsSpan()))) {
        this._FillConstImage(data);
        return;
      }
    }

    if (blob.Length - pos < 1)
      throw new InvalidDataException("Truncated LERC2 blob.");

    var readDataOneSweep = blob[pos++] != 0;
    if (readDataOneSweep) {
      this._ReadDataOneSweep(blob, ref pos, data);
      return;
    }

    if (header.TryHuffmanInt || header.TryHuffmanFloat) {
      if (blob.Length - pos < 1)
        throw new InvalidDataException("Truncated LERC2 blob.");

      int mode = blob[pos++];
      if (mode > 3 || (mode > 2 && header.Version < 6) || (mode > 1 && header.Version < 4))
        throw new InvalidDataException("Unknown LERC2 encode mode.");

      if (mode != ImageEncodeTiling) {
        if (header.TryHuffmanInt) {
          if (mode == ImageEncodeDeltaHuffman || (header.Version >= 4 && mode == ImageEncodeHuffman)) {
            this._DecodeHuffman(blob, ref pos, MemoryMarshal.AsBytes(data), mode);
            return;
          }
        } else if (header.TryHuffmanFloat && mode == ImageEncodeDeltaDeltaHuffman) {
          Lerc2FloatLossless.Decode(blob, ref pos, MemoryMarshal.AsBytes(data), header.DataType == Lerc2DataType.Double,
            this._cols, this._rows, this._depth);
          return;
        }

        throw new InvalidDataException("Invalid LERC2 encode mode for this data type.");
      }
    }

    this._ReadTiles(blob, ref pos, data);
  }

  private void _FillConstImage<T>(Span<T> data) where T : unmanaged, INumber<T> {
    var header = this._header;
    var depth = this._depth;
    var total = this._cols * this._rows;
    var z0 = T.CreateTruncating(header.ZMin);

    if (depth == 1) {
      for (var k = 0; k < total; ++k)
        if (this._IsValid(k))
          data[k] = z0;

      return;
    }

    Span<T> pixel = depth <= 64 ? stackalloc T[depth] : new T[depth];
    pixel.Fill(z0);
    if (header.ZMin != header.ZMax) {
      if (this._zMinVec.Length != depth)
        throw new InvalidDataException("Missing LERC2 depth ranges.");

      for (var m = 0; m < depth; ++m)
        pixel[m] = T.CreateTruncating(this._zMinVec[m]);
    }

    for (int k = 0, m = 0; k < total; ++k, m += depth)
      if (this._IsValid(k))
        pixel.CopyTo(data.Slice(m, depth));
  }

  private void _ReadMinMaxRanges<T>(ReadOnlySpan<byte> blob, ref int pos) where T : unmanaged, INumber<T> {
    var depth = this._depth;
    var length = (long)depth * this._header.ElementSize;
    if (blob.Length - pos < 2 * length)
      throw new InvalidDataException("Truncated LERC2 depth ranges.");

    this._zMinVec = new double[depth];
    this._zMaxVec = new double[depth];
    var mins = MemoryMarshal.Cast<byte, T>(blob.Slice(pos, (int)length));
    var maxs = MemoryMarshal.Cast<byte, T>(blob.Slice(pos + (int)length, (int)length));
    for (var i = 0; i < depth; ++i) {
      this._zMinVec[i] = double.CreateTruncating(mins[i]);
      this._zMaxVec[i] = double.CreateTruncating(maxs[i]);
    }

    pos += 2 * (int)length;
  }

  private void _ReadDataOneSweep<T>(ReadOnlySpan<byte> blob, ref int pos, Span<T> data) where T : unmanaged, INumber<T> {
    var depth = this._depth;
    var pixelBytes = depth * this._header.ElementSize;
    var numValid = this._CountValidBits();
    if (blob.Length - pos < (long)numValid * pixelBytes)
      throw new InvalidDataException("Truncated LERC2 raw values.");

    var total = this._cols * this._rows;
    var output = MemoryMarshal.AsBytes(data);
    for (var k = 0; k < total; ++k)
      if (this._IsValid(k)) {
        blob.Slice(pos, pixelBytes).CopyTo(output.Slice(k * pixelBytes, pixelBytes));
        pos += pixelBytes;
      }
  }

  private void _ReadTiles<T>(ReadOnlySpan<byte> blob, ref int pos, Span<T> data) where T : unmanaged, INumber<T> {
    // The reference starts every band with an empty buffer; it matters because a block with zero
    // bits per element leaves the buffer of the previous block in place.
    this._bitStuffBuffer.Clear();
    var microBlockSize = this._header.MicroBlockSize;
    var numTilesVert = (this._rows + microBlockSize - 1) / microBlockSize;
    var numTilesHori = (this._cols + microBlockSize - 1) / microBlockSize;

    for (var iTile = 0; iTile < numTilesVert; ++iTile) {
      var i0 = iTile * microBlockSize;
      var tileH = iTile == numTilesVert - 1 ? this._rows - i0 : microBlockSize;

      for (var jTile = 0; jTile < numTilesHori; ++jTile) {
        var j0 = jTile * microBlockSize;
        var tileW = jTile == numTilesHori - 1 ? this._cols - j0 : microBlockSize;

        for (var iDepth = 0; iDepth < this._depth; ++iDepth)
          this._ReadTile(blob, ref pos, data, i0, i0 + tileH, j0, j0 + tileW, iDepth);
      }
    }
  }

  /// <summary>
  /// Reads one micro block of one depth slice. A block is all zero, raw, a constant offset, or
  /// quantized offsets from a minimum; from version 5 a slice may instead be coded as the difference
  /// to the previous depth slice of the same pixel.
  /// </summary>
  private void _ReadTile<T>(ReadOnlySpan<byte> blob, ref int pos, Span<T> data, int i0, int i1, int j0, int j1, int iDepth)
    where T : unmanaged, INumber<T> {
    var header = this._header;
    var cols = this._cols;
    var depth = this._depth;

    if (blob.Length - pos < 1)
      throw new InvalidDataException("Truncated LERC2 block.");

    int compressionFlag = blob[pos++];
    var diffEncoded = header.Version >= 5 && (compressionFlag & 4) != 0;
    var pattern = header.Version >= 5 ? 14 : 15;

    // Bits 2 to 5 repeat part of the block column as an integrity check.
    if (((compressionFlag >> 2) & pattern) != ((j0 >> 3) & pattern))
      throw new InvalidDataException("Corrupt LERC2 block header.");

    if (diffEncoded && iDepth == 0)
      throw new InvalidDataException("Corrupt LERC2 block header.");

    var bits67 = compressionFlag >> 6;
    compressionFlag &= 3;

    if (compressionFlag == 2) {
      // Every valid pixel is zero, or equal to the previous slice.
      for (var i = i0; i < i1; ++i)
        for (int j = j0, k = i * cols + j0, m = k * depth + iDepth; j < j1; ++j, ++k, m += depth)
          if (this._IsValid(k))
            data[m] = diffEncoded ? data[m - 1] : T.Zero;

      return;
    }

    if (compressionFlag == 0) {
      if (diffEncoded)
        throw new InvalidDataException("Corrupt LERC2 block header.");

      var size = header.ElementSize;
      for (var i = i0; i < i1; ++i)
        for (int j = j0, k = i * cols + j0, m = k * depth + iDepth; j < j1; ++j, ++k, m += depth)
          if (this._IsValid(k)) {
            if (blob.Length - pos < size)
              throw new InvalidDataException("Truncated LERC2 block.");

            data[m] = MemoryMarshal.Read<T>(blob[pos..]);
            pos += size;
          }

      return;
    }

    var typeUsed = _GetDataTypeUsed(diffEncoded && header.DataType < Lerc2DataType.Float ? Lerc2DataType.Int : header.DataType, bits67);
    var offset = _ReadVariableDataType(blob, ref pos, typeUsed);
    var zMax = header.Version >= 4 && depth > 1 ? this._zMaxVec[iDepth] : header.ZMax;

    if (compressionFlag == 3) {
      // Every valid pixel equals the block minimum (or the previous slice plus it).
      var constant = T.CreateTruncating(offset);
      for (var i = i0; i < i1; ++i)
        for (int j = j0, k = i * cols + j0, m = k * depth + iDepth; j < j1; ++j, ++k, m += depth)
          if (this._IsValid(k))
            data[m] = diffEncoded ? T.CreateTruncating(_Min(offset + double.CreateTruncating(data[m - 1]), zMax)) : constant;

      return;
    }

    var maxElementCount = (i1 - i0) * (j1 - j0);
    this._bitStuffer.Decode(blob, ref pos, this._bitStuffBuffer, maxElementCount, header.Version);

    var invScale = 2 * header.MaxZError;
    var quantized = CollectionsMarshal.AsSpan(this._bitStuffBuffer);
    var index = 0;

    if (quantized.Length == maxElementCount) {
      // The block was coded as if all of its pixels were valid.
      for (var i = i0; i < i1; ++i)
        for (int j = j0, m = (i * cols + j0) * depth + iDepth; j < j1; ++j, m += depth) {
          var z = offset + quantized[index++] * invScale;
          if (diffEncoded)
            z += double.CreateTruncating(data[m - 1]);

          data[m] = T.CreateTruncating(_Min(z, zMax));
        }

      return;
    }

    for (var i = i0; i < i1; ++i)
      for (int j = j0, k = i * cols + j0, m = k * depth + iDepth; j < j1; ++j, ++k, m += depth)
        if (this._IsValid(k)) {
          if (index == quantized.Length)
            throw new InvalidDataException("Too few values in LERC2 block.");

          var z = offset + quantized[index++] * invScale;
          if (diffEncoded)
            z += double.CreateTruncating(data[m - 1]);

          data[m] = T.CreateTruncating(_Min(z, zMax));
        }
  }

  /// <summary>Same operand order as <c>std::min</c>, which matters only when a NaN is involved.</summary>
  private static double _Min(double z, double zMax) => zMax < z ? zMax : z;

  /// <summary>
  /// The type a block's offset is stored in: the encoder narrows it to the smallest type that holds
  /// the value, recording how many steps down it went in the top two bits of the block flag.
  /// </summary>
  private static Lerc2DataType _GetDataTypeUsed(Lerc2DataType dataType, int reduction) {
    var code = dataType switch {
      Lerc2DataType.Short or Lerc2DataType.Int => (int)dataType - reduction,
      Lerc2DataType.UShort or Lerc2DataType.UInt => (int)dataType - 2 * reduction,
      Lerc2DataType.Float => reduction == 0 ? (int)dataType : reduction == 1 ? (int)Lerc2DataType.Short : (int)Lerc2DataType.Byte,
      Lerc2DataType.Double => reduction == 0 ? (int)dataType : (int)dataType - 2 * reduction + 1,
      _ => (int)dataType,
    };

    if (code < (int)Lerc2DataType.Char || code > (int)Lerc2DataType.Double)
      throw new InvalidDataException("Invalid LERC2 block offset type.");

    return (Lerc2DataType)code;
  }

  private static double _ReadVariableDataType(ReadOnlySpan<byte> blob, ref int pos, Lerc2DataType dataType) {
    var size = Lerc2Header.GetDataTypeSize(dataType);
    if (blob.Length - pos < size)
      throw new InvalidDataException("Truncated LERC2 block.");

    var source = blob[pos..];
    pos += size;
    return dataType switch {
      Lerc2DataType.Char => (sbyte)source[0],
      Lerc2DataType.Byte => source[0],
      Lerc2DataType.Short => BinaryPrimitives.ReadInt16LittleEndian(source),
      Lerc2DataType.UShort => BinaryPrimitives.ReadUInt16LittleEndian(source),
      Lerc2DataType.Int => BinaryPrimitives.ReadInt32LittleEndian(source),
      Lerc2DataType.UInt => BinaryPrimitives.ReadUInt32LittleEndian(source),
      Lerc2DataType.Float => BinaryPrimitives.ReadSingleLittleEndian(source),
      _ => BinaryPrimitives.ReadDoubleLittleEndian(source),
    };
  }

  /// <summary>
  /// The 8-bit lossless modes: each value (or its difference to the left neighbour, or to the pixel
  /// above at the start of a row) is one Huffman symbol. Signed bytes are offset by 128 so the same
  /// table layout serves both types, and the wrap-around of 8-bit arithmetic is intended.
  /// </summary>
  private void _DecodeHuffman(ReadOnlySpan<byte> blob, ref int pos, Span<byte> data, int mode) {
    var huffman = new Lerc2Huffman();
    huffman.ReadCodeTable(blob, ref pos, this._header.Version);
    var numBitsLut = huffman.BuildTreeFromCodes();

    var offset = this._header.DataType == Lerc2DataType.Char ? 128 : 0;
    var height = this._rows;
    var width = this._cols;
    var depth = this._depth;
    var allValid = this._header.NumValidPixel == width * height;
    var bitPos = 0;

    if (mode == ImageEncodeDeltaHuffman) {
      for (var iDepth = 0; iDepth < depth; ++iDepth) {
        byte previous = 0;
        for (int i = 0, k = 0, m = iDepth; i < height; ++i)
          for (var j = 0; j < width; ++j, ++k, m += depth) {
            if (!allValid && !this._IsValid(k))
              continue;

            var delta = (byte)(huffman.DecodeOneValue(blob, ref pos, ref bitPos, numBitsLut) - offset);
            if (j > 0 && (allValid || this._IsValid(k - 1)))
              delta += previous;
            else if (i > 0 && (allValid || this._IsValid(k - width)))
              delta += data[m - width * depth];
            else
              delta += previous;

            data[m] = delta;
            previous = delta;
          }
      }
    } else {
      for (int k = 0, m0 = 0; k < width * height; ++k, m0 += depth) {
        if (!allValid && !this._IsValid(k))
          continue;

        for (var m = 0; m < depth; ++m)
          data[m0 + m] = (byte)(huffman.DecodeOneValue(blob, ref pos, ref bitPos, numBitsLut) - offset);
      }
    }

    // The encoder pads one extra word because the table lookup may read ahead.
    var numUInts = (bitPos > 0 ? 1 : 0) + 1;
    var end = (long)pos + numUInts * 4;
    if (end > blob.Length)
      throw new InvalidDataException("Truncated LERC2 Huffman data.");

    pos = (int)end;
  }
}
