using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Dv;

namespace FileFormat.Codecs.Aic;

/// <summary>The Apple Intermediate Codec's fixed tables, copied value for value from FFmpeg's <c>libavcodec/aic.c</c>.</summary>
internal static class AicTables {

  internal const int HeaderSize = 24;

  internal static readonly int[] BandCoefficients = [64, 32, 192, 96];

  internal static readonly byte[] QuantMatrix = [
    8, 16, 19, 22, 22, 26, 26, 27,
    16, 16, 22, 22, 26, 27, 27, 29,
    19, 22, 26, 26, 27, 29, 29, 35,
    22, 24, 27, 27, 29, 32, 34, 38,
    26, 27, 29, 29, 32, 35, 38, 46,
    27, 29, 34, 34, 35, 40, 46, 56,
    29, 34, 34, 37, 40, 48, 56, 69,
    34, 37, 38, 40, 48, 58, 69, 83,
  ];

  internal static readonly byte[] LumaScan = [
    0, 4, 1, 2, 5, 8, 12, 9,
    6, 3, 7, 10, 13, 14, 11, 15,
    47, 43, 46, 45, 42, 39, 35, 38,
    41, 44, 40, 37, 34, 33, 36, 32,
    16, 20, 17, 18, 21, 24, 28, 25,
    22, 19, 23, 26, 29, 30, 27, 31,
    63, 59, 62, 61, 58, 55, 51, 54,
    57, 60, 56, 53, 50, 49, 52, 48,
  ];

  internal static readonly byte[] LumaExtScan = [
    64, 72, 65, 66, 73, 80, 88, 81,
    74, 67, 75, 82, 89, 90, 83, 91,
    0, 4, 1, 2, 5, 8, 12, 9,
    6, 3, 7, 10, 13, 14, 11, 15,
    16, 20, 17, 18, 21, 24, 28, 25,
    22, 19, 23, 26, 29, 30, 27, 31,
    155, 147, 154, 153, 146, 139, 131, 138,
    145, 152, 144, 137, 130, 129, 136, 128,
    47, 43, 46, 45, 42, 39, 35, 38,
    41, 44, 40, 37, 34, 33, 36, 32,
    63, 59, 62, 61, 58, 55, 51, 54,
    57, 60, 56, 53, 50, 49, 52, 48,
    96, 104, 97, 98, 105, 112, 120, 113,
    106, 99, 107, 114, 121, 122, 115, 123,
    68, 76, 69, 70, 77, 84, 92, 85,
    78, 71, 79, 86, 93, 94, 87, 95,
    100, 108, 101, 102, 109, 116, 124, 117,
    110, 103, 111, 118, 125, 126, 119, 127,
    187, 179, 186, 185, 178, 171, 163, 170,
    177, 184, 176, 169, 162, 161, 168, 160,
    159, 151, 158, 157, 150, 143, 135, 142,
    149, 156, 148, 141, 134, 133, 140, 132,
    191, 183, 190, 189, 182, 175, 167, 174,
    181, 188, 180, 173, 166, 165, 172, 164,
  ];

  internal static readonly byte[] ChromaScan = [
    0, 4, 1, 2, 5, 8, 12, 9,
    6, 3, 7, 10, 13, 14, 11, 15,
    31, 27, 30, 29, 26, 23, 19, 22,
    25, 28, 24, 21, 18, 17, 20, 16,
    32, 36, 33, 34, 37, 40, 44, 41,
    38, 35, 39, 42, 45, 46, 43, 47,
    63, 59, 62, 61, 58, 55, 51, 54,
    57, 60, 56, 53, 50, 49, 52, 48,
  ];

  internal static readonly byte[] ChromaExtScan = [
    16, 24, 17, 18, 25, 32, 40, 33,
    26, 19, 27, 34, 41, 42, 35, 43,
    0, 4, 1, 2, 5, 8, 12, 9,
    6, 3, 7, 10, 13, 14, 11, 15,
    20, 28, 21, 22, 29, 36, 44, 37,
    30, 23, 31, 38, 45, 46, 39, 47,
    95, 87, 94, 93, 86, 79, 71, 78,
    85, 92, 84, 77, 70, 69, 76, 68,
    63, 59, 62, 61, 58, 55, 51, 54,
    57, 60, 56, 53, 50, 49, 52, 48,
    91, 83, 90, 89, 82, 75, 67, 74,
    81, 88, 80, 73, 66, 65, 72, 64,
    112, 120, 113, 114, 121, 128, 136, 129,
    122, 115, 123, 130, 137, 138, 131, 139,
    96, 100, 97, 98, 101, 104, 108, 105,
    102, 99, 103, 106, 109, 110, 107, 111,
    116, 124, 117, 118, 125, 132, 140, 133,
    126, 119, 127, 134, 141, 142, 135, 143,
    191, 183, 190, 189, 182, 175, 167, 174,
    181, 188, 180, 173, 166, 165, 172, 164,
    159, 155, 158, 157, 154, 151, 147, 150,
    153, 156, 152, 149, 146, 145, 148, 144,
    187, 179, 186, 185, 178, 171, 163, 170,
    177, 184, 176, 169, 162, 161, 168, 160,
  ];

  /// <summary>The band scans by band index: luma, chroma, luma extension, chroma extension.</summary>
  internal static readonly byte[][] Scans = [LumaScan, ChromaScan, LumaExtScan, ChromaExtScan];

  /// <summary>
  /// The quantiser weight of a coefficient at a raster position: the matrix is stored transposed
  /// relative to the coefficient layout, as FFmpeg's decoder reads it.
  /// </summary>
  internal static int Weight(int position) => QuantMatrix[((position & 7) << 3) | (position >> 3)];

  /// <summary>The slicing FFmpeg derives from the width: the first divisor that leaves at most 32 macroblocks a slice.</summary>
  internal static (int SliceWidth, int SlicesAcross) Slicing(int macroblocksAcross) {
    var sliceWidth = 16;
    var slicesAcross = (macroblocksAcross + 15) >> 4;
    for (var i = 1; i < macroblocksAcross; ++i)
      if (macroblocksAcross % i == 0 && macroblocksAcross / i <= 32)
        return (macroblocksAcross / i, i);
    return (sliceWidth, slicesAcross);
  }
}

/// <summary>A most-significant-bit-first reader that reads zeros past the end of its slice.</summary>
internal struct AicBitReader(byte[] data, int start, int length) {
  private readonly byte[] _data = data;
  private readonly int _start = start;
  private readonly long _end = (long)length * 8;
  private long _position;

  public readonly long BitsLeft => this._end - this._position;

  public int ReadBit() {
    var at = this._position++;
    return at >= this._end ? 0 : (this._data[this._start + (int)(at >> 3)] >> (7 - (int)(at & 7))) & 1;
  }

  public int ReadBits(int count) {
    var value = 0;
    for (var i = 0; i < count; ++i)
      value = (value << 1) | this.ReadBit();
    return value;
  }

  /// <summary>FFmpeg's <c>get_unary(gb, 1, 31)</c>: zeros counted up to a one, at most 31 of them.</summary>
  public int ReadUnary() {
    var count = 0;
    while (count < 31 && this.ReadBit() == 0)
      ++count;
    return count;
  }

  /// <summary>FFmpeg's <c>get_ue_golomb</c>: a code longer than 32 bits is refused rather than read.</summary>
  public uint ReadGolomb() {
    var zeros = 0;
    while (zeros < 32 && this.ReadBit() == 0)
      ++zeros;
    // FFmpeg's get_ue_golomb refuses a code of more than twelve leading zeros.
    if (zeros > 12)
      return uint.MaxValue;
    return (uint)(((1 << zeros) | this.ReadBits(zeros)) - 1);
  }
}

/// <summary>A most-significant-bit-first writer.</summary>
internal sealed class AicBitWriter {
  private readonly MemoryStream _stream = new();
  private int _accumulator;
  private int _count;

  public void WriteBit(int bit) {
    this._accumulator = (this._accumulator << 1) | (bit & 1);
    if (++this._count == 8) {
      this._stream.WriteByte((byte)this._accumulator);
      this._accumulator = 0;
      this._count = 0;
    }
  }

  public void WriteBits(int value, int count) {
    for (var i = count - 1; i >= 0; --i)
      this.WriteBit((value >> i) & 1);
  }

  public byte[] ToArray() {
    while (this._count != 0)
      this.WriteBit(0);
    return this._stream.ToArray();
  }
}

/// <summary>A decoded AIC picture: 4:2:0 planes padded to whole macroblocks.</summary>
internal sealed record AicPicture(byte[] Y, byte[] U, byte[] V, int Stride, int ChromaStride);

/// <summary>
/// The Apple Intermediate Codec (<c>icod</c>): intra-only 8-bit 4:2:0 in 16x16 macroblocks, each
/// macroblock's coefficients split into a low-frequency and an extension band per plane, every band of
/// a slice coded with its own choice of unary or exp-Golomb codes.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/aic.c</c> (Kostya Shishkov), LGPL-2.1-or-later; see
/// <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. The inverse transform is FFmpeg's <c>simple_idct</c>, which
/// <see cref="DvInverseDct"/> carries bit for bit. Every transform is followed by a signed put — the
/// samples come out centred on zero and 128 is added — so the DC term carries no offset.
/// </remarks>
internal sealed class AicDecoder {

  private readonly int _width;
  private readonly int _height;
  private readonly int _macroblocksAcross;
  private readonly int _macroblocksDown;
  private readonly int _sliceWidth;
  private readonly int _slicesAcross;

  internal AicDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._macroblocksAcross = (width + 15) >> 4;
    this._macroblocksDown = (height + 15) >> 4;
    (this._sliceWidth, this._slicesAcross) = AicTables.Slicing(this._macroblocksAcross);
  }

  /// <summary>Whether the last picture decoded was coded as two interleaved fields.</summary>
  internal bool Interlaced { get; private set; }

  internal AicPicture Decode(byte[] packet) {
    ArgumentNullException.ThrowIfNull(packet);
    var tableSize = this._slicesAcross * this._macroblocksDown * 2;
    var offset = (AicTables.HeaderSize + tableSize + 3) & ~3;
    if (packet.Length < offset)
      throw new InvalidDataException($"An AIC packet of this size needs at least {offset} bytes; this one has {packet.Length}.");
    if (packet[0] != 1)
      throw new InvalidDataException($"AIC version {packet[0]} is not 1.");
    if (packet[1] != AicTables.HeaderSize - 2)
      throw new InvalidDataException($"AIC header size {packet[1]} is not {AicTables.HeaderSize - 2}.");
    var frameSize = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(2));
    var width = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6));
    var height = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8));
    if (frameSize > (uint)packet.Length)
      throw new InvalidDataException($"AIC frame claims {frameSize} bytes; the packet has {packet.Length}.");
    if (width != this._width || height != this._height)
      throw new InvalidDataException($"AIC picture is {width}x{height}; the stream states {this._width}x{this._height}.");
    // Every slice holds at least four bytes; a packet too short for that is refused before the planes are allocated.
    if (packet.Length - offset < (long)tableSize * 2)
      throw new InvalidDataException("AIC packet is too short for the slices its picture size needs.");
    var quant = packet[15];
    this.Interlaced = packet[16] >> 4 == 3;

    var stride = this._macroblocksAcross * 16;
    var chromaStride = this._macroblocksAcross * 8;
    var y = new byte[stride * this._macroblocksDown * 16];
    var u = new byte[chromaStride * this._macroblocksDown * 8];
    var v = new byte[chromaStride * this._macroblocksDown * 8];
    var coefficients = new short[this._sliceWidth * (64 + 32 + 192 + 96)];

    var table = AicTables.HeaderSize;
    for (var row = 0; row < this._macroblocksDown; ++row)
    for (var x = 0; x < this._macroblocksAcross; x += this._sliceWidth) {
      var sliceSize = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(table)) * 4;
      table += 2;
      if (sliceSize == 0 || sliceSize + (long)offset > packet.Length)
        throw new InvalidDataException($"AIC slice at {x},{row} has an incorrect size {sliceSize}.");
      this._DecodeSlice(packet, offset, sliceSize, x, row, quant, coefficients, y, u, v, stride, chromaStride);
      offset += sliceSize;
    }

    return new(y, u, v, stride, chromaStride);
  }

  private void _DecodeSlice(byte[] packet, int start, int size, int macroblockX, int macroblockY, int quant, short[] coefficients,
    byte[] y, byte[] u, byte[] v, int stride, int chromaStride) {
    var sliceWidth = Math.Min(this._sliceWidth, this._macroblocksAcross - macroblockX);
    var lastRow = macroblockY != 0 && macroblockY == this._macroblocksDown - 1;
    var lumaTop = lastRow ? this._height - 16 : macroblockY * 16;
    var chromaTop = lastRow ? (this._height + 1) / 2 - 8 : macroblockY * 8;

    var bits = new AicBitReader(packet, start, size);
    Array.Clear(coefficients);
    int[] bandStart = [0, this._sliceWidth * 64, this._sliceWidth * 96, this._sliceWidth * 288];
    for (var band = 0; band < 4; ++band)
      _DecodeBand(ref bits, coefficients, bandStart[band], band, sliceWidth, this.Interlaced ? 0 : 1);

    var baseY = bandStart[0];
    var baseC = bandStart[1];
    var extY = bandStart[2];
    var extC = bandStart[3];
    Span<short> block = stackalloc short[64];
    Span<int> transform = stackalloc int[64];

    for (var mb = 0; mb < sliceWidth; ++mb) {
      var lumaX = (macroblockX + mb) * 16;
      for (var index = 0; index < 4; ++index) {
        if (this.Interlaced)
          _RecombineInterlaced(block, coefficients, ref baseY, ref extY, index);
        else
          _Recombine(block, coefficients, ref baseY, ref extY);
        _Transform(block, quant, transform);
        if (this.Interlaced)
          _PutSigned(transform, y, (lumaTop + (index >> 1)) * stride + lumaX + (index & 1) * 8, stride * 2);
        else
          _PutSigned(transform, y, (lumaTop + (index >> 1) * 8) * stride + lumaX + (index & 1) * 8, stride);
      }

      var chromaX = (macroblockX + mb) * 8;
      for (var index = 0; index < 2; ++index) {
        _Recombine(block, coefficients, ref baseC, ref extC);
        _Transform(block, quant, transform);
        _PutSigned(transform, index == 0 ? u : v, chromaTop * chromaStride + chromaX, chromaStride);
      }
    }
  }

  private static void _DecodeBand(ref AicBitReader bits, short[] destination, int start, int band, int sliceWidth, int forceChroma) {
    var count = AicTables.BandCoefficients[band];
    var scan = AicTables.Scans[band | forceChroma];
    if (bits.BitsLeft < 5)
      throw new InvalidDataException("AIC slice ends before a band header.");

    var hasSkips = bits.ReadBit() != 0;
    var coefficientGolomb = bits.ReadBit() != 0;
    var coefficientBits = bits.ReadBits(3);
    if (hasSkips) {
      var skipGolomb = bits.ReadBit() != 0;
      var skipBits = bits.ReadBits(3);
      for (var mb = 0; mb < sliceWidth; ++mb, start += count) {
        var index = -1;
        do {
          var skip = _ReadCode(ref bits, skipGolomb, skipBits);
          if (skip >= 0x10000)
            throw new InvalidDataException("AIC skip code is out of range.");
          index += (int)skip + 1;
          if (index >= count)
            break;
          var value = _ReadCode(ref bits, coefficientGolomb, coefficientBits) + 1;
          if (value >= 0x10000 || value == 0)
            throw new InvalidDataException("AIC coefficient code is out of range.");
          destination[start + scan[index]] = unchecked((short)value);
        } while (index < count - 1);
      }
    } else {
      for (var mb = 0; mb < sliceWidth; ++mb, start += count)
        for (var index = 0; index < count; ++index) {
          var value = _ReadCode(ref bits, coefficientGolomb, coefficientBits);
          if (value >= 0x10000)
            throw new InvalidDataException("AIC coefficient code is out of range.");
          destination[start + scan[index]] = unchecked((short)value);
        }
    }
  }

  private static uint _ReadCode(ref AicBitReader bits, bool golomb, int extraBits) {
    var value = golomb ? bits.ReadGolomb() : (uint)bits.ReadUnary();
    if (value == uint.MaxValue)
      return value;
    return extraBits == 0 ? value : (value << extraBits) + (uint)bits.ReadBits(extraBits);
  }

  private static void _Recombine(Span<short> block, short[] data, ref int baseAt, ref int extAt) {
    int row;
    for (row = 0; row < 4; ++row) {
      for (var j = 0; j < 4; ++j)
        block[row * 8 + j] = data[baseAt + j];
      for (var j = 0; j < 4; ++j)
        block[row * 8 + j + 4] = data[extAt + j];
      baseAt += 4;
      extAt += 4;
    }
    for (; row < 8; ++row) {
      for (var j = 0; j < 8; ++j)
        block[row * 8 + j] = data[extAt + j];
      extAt += 8;
    }
  }

  private static void _RecombineInterlaced(Span<short> block, short[] data, ref int baseAt, ref int extAt, int index) {
    if (index < 2) {
      for (var row = 0; row < 8; ++row) {
        for (var j = 0; j < 4; ++j)
          block[row * 8 + j] = data[baseAt + j];
        for (var j = 0; j < 4; ++j)
          block[row * 8 + j + 4] = data[extAt + j];
        baseAt += 4;
        extAt += 4;
      }
    } else {
      for (var i = 0; i < 64; ++i)
        block[i] = data[extAt + i];
      extAt += 64;
    }
  }

  /// <summary>Dequantises a block of sign-in-the-low-bit codes and transforms it.</summary>
  private static void _Transform(Span<short> block, int quant, Span<int> transform) {
    for (var i = 0; i < 64; ++i) {
      var value = (ushort)block[i];
      var sign = value & 1;
      var magnitude = (((value + 1) >> 1) * quant * AicTables.Weight(i)) >> 4;
      transform[i] = unchecked((short)((magnitude ^ -sign) + sign));
    }
    DvInverseDct.Transform(transform);
  }

  private static void _PutSigned(Span<int> block, byte[] plane, int offset, int stride) {
    for (var row = 0; row < 8; ++row)
      for (var column = 0; column < 8; ++column)
        plane[offset + row * stride + column] = (byte)Math.Clamp(block[row * 8 + column] + 128, 0, 255);
  }
}

/// <summary>
/// Writes progressive AIC pictures: every macroblock's coefficients quantised to the nearest step the
/// decoder can rebuild, every band of every slice coded with whichever of the format's sixteen code
/// shapes is shortest for it.
/// </summary>
/// <remarks>
/// This package's own encoder: FFmpeg has none and the only other writers are Apple's. Interlaced field
/// coding is decoded but not written. The header bytes FFmpeg does not read are copied from a
/// progressive Apple-written sample; see SPEC.md.
/// </remarks>
internal sealed class AicEncoder {

  /// <summary>The quantiser every Apple-written sample examined carries.</summary>
  internal const int DefaultQuant = 4;

  private readonly int _width;
  private readonly int _height;
  private readonly int _macroblocksAcross;
  private readonly int _macroblocksDown;
  private readonly int _sliceWidth;
  private readonly int _slicesAcross;

  internal AicEncoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._macroblocksAcross = (width + 15) >> 4;
    this._macroblocksDown = (height + 15) >> 4;
    (this._sliceWidth, this._slicesAcross) = AicTables.Slicing(this._macroblocksAcross);
  }

  internal byte[] Encode(byte[] y, byte[] u, byte[] v, int chromaWidth, int chromaHeight) {
    // A slice's size is counted in four-byte words in sixteen bits; a coarser quantiser is the only way
    // to make an implausibly busy slice fit, and is tried rather than writing a size that wraps.
    for (var quant = DefaultQuant; quant < 256; quant *= 2)
      if (this._TryEncode(y, u, v, chromaWidth, chromaHeight, quant) is { } packet)
        return packet;
    throw new InvalidDataException("AIC could not fit a slice into the 262140 bytes its size field can state.");
  }

  private byte[]? _TryEncode(byte[] y, byte[] u, byte[] v, int chromaWidth, int chromaHeight, int quant) {
    var slices = new System.Collections.Generic.List<byte[]>();
    for (var row = 0; row < this._macroblocksDown; ++row)
    for (var x = 0; x < this._macroblocksAcross; x += this._sliceWidth) {
      var slice = this._Slice(y, u, v, chromaWidth, chromaHeight, x, row, quant);
      if (slice.Length > 0xFFFF * 4)
        return null;
      slices.Add(slice);
    }

    var tableSize = slices.Count * 2;
    var offset = (AicTables.HeaderSize + tableSize + 3) & ~3;
    var total = offset;
    foreach (var slice in slices)
      total += slice.Length;
    var packet = new byte[total];
    packet[0] = 1;
    packet[1] = AicTables.HeaderSize - 2;
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(2), (uint)total);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6), (ushort)this._width);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8), (ushort)this._height);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), (ushort)this._width);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(12), (ushort)this._height);
    packet[15] = (byte)quant;
    // Bytes 17 to 20 as a progressive Apple-written sample carries them; nothing that reads AIC
    // openly interprets them.
    packet[17] = 0x45;
    packet[18] = 2;
    packet[19] = 2;
    packet[20] = 2;
    var table = AicTables.HeaderSize;
    foreach (var slice in slices) {
      BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(table), (ushort)(slice.Length / 4));
      table += 2;
      slice.CopyTo(packet, offset);
      offset += slice.Length;
    }
    return packet;
  }

  private byte[] _Slice(byte[] y, byte[] u, byte[] v, int chromaWidth, int chromaHeight, int macroblockX, int macroblockY, int quant) {
    var sliceWidth = Math.Min(this._sliceWidth, this._macroblocksAcross - macroblockX);
    var lastRow = macroblockY != 0 && macroblockY == this._macroblocksDown - 1;
    var lumaTop = lastRow ? this._height - 16 : macroblockY * 16;
    var chromaTop = lastRow ? (this._height + 1) / 2 - 8 : macroblockY * 8;

    var bands = new int[4][];
    for (var band = 0; band < 4; ++band)
      bands[band] = new int[AicTables.BandCoefficients[band] * sliceWidth];

    Span<int> codes = stackalloc int[64];
    for (var mb = 0; mb < sliceWidth; ++mb) {
      var lumaX = (macroblockX + mb) * 16;
      for (var index = 0; index < 4; ++index) {
        _Block(y, this._width, this._height, lumaX + (index & 1) * 8, lumaTop + (index >> 1) * 8, quant, codes);
        _Split(codes, bands[0], mb * 64 + index * 16, bands[2], mb * 192 + index * 48);
      }
      var chromaX = (macroblockX + mb) * 8;
      for (var index = 0; index < 2; ++index) {
        _Block(index == 0 ? u : v, chromaWidth, chromaHeight, chromaX, chromaTop, quant, codes);
        _Split(codes, bands[1], mb * 32 + index * 16, bands[3], mb * 96 + index * 48);
      }
    }

    var bits = new AicBitWriter();
    for (var band = 0; band < 4; ++band)
      _WriteBand(bits, bands[band], AicTables.BandCoefficients[band], AicTables.Scans[band | 1], sliceWidth);
    var data = bits.ToArray();
    var padded = new byte[(data.Length + 3) & ~3];
    data.CopyTo(padded, 0);
    return padded;
  }

  /// <summary>Transforms and quantises one block into the decoder's sign-in-the-low-bit codes.</summary>
  private static void _Block(byte[] plane, int width, int height, int x0, int y0, int quant, Span<int> codes) {
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];
    for (var r = 0; r < 8; ++r)
    for (var c = 0; c < 8; ++c)
      samples[r * 8 + c] = plane[Math.Clamp(y0 + r, 0, height - 1) * width + Math.Clamp(x0 + c, 0, width - 1)] - 128;
    Mpeg.MpegForwardDct.Transform(samples, coefficients);
    for (var i = 0; i < 64; ++i) {
      var step = quant * AicTables.Weight(i);
      var magnitude = Math.Min((int)Math.Round(Math.Abs(coefficients[i]) * 16 / step), 0x7FFF);
      codes[i] = magnitude == 0 ? 0 : coefficients[i] > 0 ? magnitude * 2 : magnitude * 2 - 1;
    }
  }

  /// <summary>The inverse of the decoder's recombination: a block's top-left quarter to the base band, the rest to the extension.</summary>
  private static void _Split(Span<int> codes, int[] baseBand, int baseAt, int[] extBand, int extAt) {
    for (var row = 0; row < 4; ++row) {
      for (var j = 0; j < 4; ++j)
        baseBand[baseAt++] = codes[row * 8 + j];
      for (var j = 0; j < 4; ++j)
        extBand[extAt++] = codes[row * 8 + j + 4];
    }
    for (var row = 4; row < 8; ++row)
      for (var j = 0; j < 8; ++j)
        extBand[extAt++] = codes[row * 8 + j];
  }

  /// <summary>Writes one band of a slice with skips, picking the code shapes that make it shortest.</summary>
  private static void _WriteBand(AicBitWriter bits, int[] band, int count, byte[] scan, int sliceWidth) {
    var skips = new System.Collections.Generic.List<int>();
    var values = new System.Collections.Generic.List<int>();
    for (var mb = 0; mb < sliceWidth; ++mb) {
      var previous = -1;
      for (var index = 0; index < count; ++index) {
        var code = band[mb * count + scan[index]];
        if (code == 0)
          continue;
        skips.Add(index - previous - 1);
        values.Add(code - 1);
        previous = index;
      }
      if (previous < count - 1)
        skips.Add(count - 1 - previous);
    }

    var (valueGolomb, valueBits) = _Cheapest(values);
    var (skipGolomb, skipBits) = _Cheapest(skips);
    bits.WriteBit(1);
    bits.WriteBit(valueGolomb ? 1 : 0);
    bits.WriteBits(valueBits, 3);
    bits.WriteBit(skipGolomb ? 1 : 0);
    bits.WriteBits(skipBits, 3);

    var skipAt = 0;
    var valueAt = 0;
    for (var mb = 0; mb < sliceWidth; ++mb) {
      var index = -1;
      do {
        var skip = skips[skipAt++];
        _WriteCode(bits, skip, skipGolomb, skipBits);
        index += skip + 1;
        if (index >= count)
          break;
        _WriteCode(bits, values[valueAt++], valueGolomb, valueBits);
      } while (index < count - 1);
    }
  }

  private static (bool Golomb, int Bits) _Cheapest(System.Collections.Generic.List<int> values) {
    var best = (Golomb: true, Bits: 0);
    var bestCost = long.MaxValue;
    foreach (var golomb in new[] { true, false })
      for (var extra = 0; extra < 8; ++extra) {
        long cost = 0;
        foreach (var value in values) {
          var prefix = value >> extra;
          if (golomb ? prefix > 8190 : prefix > 31) {
            cost = long.MaxValue;
            break;
          }
          cost += extra + (golomb ? 2 * (31 - System.Numerics.BitOperations.LeadingZeroCount((uint)prefix + 1)) + 1 : Math.Min(prefix + 1, 31));
        }
        if (cost < bestCost) {
          bestCost = cost;
          best = (golomb, extra);
        }
      }
    return best;
  }

  private static void _WriteCode(AicBitWriter bits, int value, bool golomb, int extra) {
    var prefix = value >> extra;
    if (golomb) {
      var coded = prefix + 1;
      var length = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)coded);
      bits.WriteBits(0, length - 1);
      bits.WriteBits(coded, length);
    } else {
      bits.WriteBits(0, prefix);
      if (prefix < 31)
        bits.WriteBit(1);
    }
    bits.WriteBits(value & ((1 << extra) - 1), extra);
  }
}
