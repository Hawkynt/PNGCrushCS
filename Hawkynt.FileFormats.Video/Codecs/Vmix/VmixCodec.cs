using System;
using System.IO;
using FileFormat.Codecs.Dv;

namespace FileFormat.Codecs.Vmix;

/// <summary>vMix Video's fixed tables, copied value for value from FFmpeg's <c>libavcodec/vmixdec.c</c>.</summary>
internal static class VmixTables {

  /// <summary>The multiplier a frame's quality byte selects; bytes past the end use the last entry.</summary>
  internal static readonly byte[] Quality = [
    1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 1, 1, 64, 63, 62, 61,
    60, 59, 58, 57, 56, 55, 54, 53, 52, 51,
    50, 49, 48, 47, 46, 45, 44, 43, 42, 41,
    40, 39, 38, 37, 36, 35, 34, 33, 32, 31,
    30, 29, 28, 27, 26, 25, 24, 23, 22, 21,
    20, 19, 18, 17, 16, 15, 14, 13, 12, 11,
    10, 9, 8, 7, 6, 5, 4, 3, 2, 1,
  ];

  /// <summary>The quantisation matrix as FFmpeg lists it; see <see cref="Factor"/> for its orientation.</summary>
  internal static readonly byte[] Quant = [
    16, 16, 19, 22, 22, 26, 26, 27,
    16, 16, 22, 22, 26, 27, 27, 29,
    19, 22, 26, 26, 27, 29, 29, 35,
    22, 24, 27, 27, 29, 32, 34, 38,
    26, 27, 29, 29, 32, 35, 38, 46,
    27, 29, 34, 34, 35, 40, 46, 56,
    29, 34, 34, 37, 40, 48, 56, 69,
    34, 37, 38, 40, 48, 58, 69, 83,
  ];

  /// <summary>FFmpeg's <c>ff_zigzag_direct</c>: coding order to raster position.</summary>
  internal static readonly byte[] Zigzag = [
    0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
    12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
    35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
    58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
  ];

  /// <summary>The highest quality byte, the one every sample seen so far carries: a multiplier of one.</summary>
  internal const int BestQuality = 99;

  /// <summary>
  /// The quantiser step, sixteen times over, of the coefficient at a raster position for a quality
  /// multiplier.
  /// </summary>
  /// <remarks>
  /// FFmpeg indexes <see cref="Quant"/> by the position its inverse transform permutes the coefficient
  /// to, not by the coefficient's own. Every x86-64 build of FFmpeg runs the SSE2 or AVX simple IDCT,
  /// whose permutation is a transpose, so the matrix lands on the coefficients transposed — which is
  /// MPEG's default intra matrix in its own orientation. A build without those routines (the plain C
  /// transform, <c>-cpuflags 0</c>) applies the table untransposed and decodes the same packet to
  /// different samples. This follows the x86-64 reading; SPEC.md records why.
  /// </remarks>
  internal static int Factor(int position, int quality) => Quant[((position & 7) << 3) | (position >> 3)] * quality;
}

/// <summary>A most-significant-bit-first reader that reads zeros past its end, as FFmpeg's padded packets do.</summary>
internal struct VmixBitReader(byte[] data, int start, int length) {
  private readonly byte[] _data = data;
  private readonly int _start = start;
  private readonly long _end = (long)length * 8;
  private long _position;

  public readonly long BitsLeft => this._end - this._position;

  public int ReadBit() {
    var at = this._position;
    ++this._position;
    if (at >= this._end)
      return 0;
    return (this._data[this._start + (int)(at >> 3)] >> (7 - (int)(at & 7))) & 1;
  }

  public uint ReadBits(int count) {
    uint value = 0;
    for (var i = 0; i < count; ++i)
      value = (value << 1) | (uint)this.ReadBit();
    return value;
  }

  /// <summary>FFmpeg's <c>get_ue_golomb_long</c>: at most 31 leading zeros are honoured.</summary>
  public uint ReadUnsignedGolomb() {
    var zeros = 0;
    var probe = this._position;
    while (zeros < 31) {
      var bit = probe < this._end ? (this._data[this._start + (int)(probe >> 3)] >> (7 - (int)(probe & 7))) & 1 : 0;
      if (bit != 0)
        break;
      ++zeros;
      ++probe;
    }
    this._position += zeros;
    return unchecked(this.ReadBits(zeros + 1) - 1);
  }

  /// <summary>vMix's signed mapping: 0, -1, 1, -2, 2, ...</summary>
  public int ReadSignedGolomb() {
    var code = this.ReadUnsignedGolomb();
    return (code & 1) != 0 ? -(int)(code >> 1) - 1 : (int)(code >> 1);
  }

  public void Align() => this._position = (this._position + 7) & ~7L;
}

/// <summary>A most-significant-bit-first writer with the golomb codes vMix reads.</summary>
internal sealed class VmixBitWriter {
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

  public void WriteBits(uint value, int count) {
    for (var i = count - 1; i >= 0; --i)
      this.WriteBit((int)(value >> i) & 1);
  }

  public void WriteUnsignedGolomb(uint value) {
    var coded = (ulong)value + 1;
    var length = 64 - System.Numerics.BitOperations.LeadingZeroCount(coded);
    for (var i = 1; i < length; ++i)
      this.WriteBit(0);
    for (var i = length - 1; i >= 0; --i)
      this.WriteBit((int)(coded >> i) & 1);
  }

  public void WriteSignedGolomb(int value) => this.WriteUnsignedGolomb(value >= 0 ? (uint)value * 2 : (uint)(-(long)value * 2 - 1));

  public void Align() {
    while (this._count != 0)
      this.WriteBit(0);
  }

  public byte[] ToArray() {
    this.Align();
    return this._stream.ToArray();
  }
}

/// <summary>A decoded vMix picture: 4:2:2 planes padded to whole slices and blocks.</summary>
internal sealed record VmixPicture(byte[] Y, byte[] U, byte[] V, int Stride, int ChromaStride, int Rows);

/// <summary>
/// vMix Video (<c>VMX1</c>): intra-only 8x8 DCT pictures in sixteen-row slices, each slice's DC terms and
/// AC terms in two separate exp-Golomb streams.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/vmixdec.c</c> (Paul B Mahol), LGPL-2.1-or-later; see
/// <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. The inverse transform is FFmpeg's <c>simple_idct</c>, which
/// <see cref="DvInverseDct"/> carries bit for bit.
/// </remarks>
internal sealed class VmixDecoder(int width, int height) {

  internal int Width { get; } = width;
  internal int Height { get; } = height;
  internal int Slices { get; } = (height + 15) / 16;

  /// <summary>Luma stride: sixteen-aligned, which covers every eight-wide block a row writes.</summary>
  internal int Stride { get; } = (width + 15) & ~15;

  internal VmixPicture Decode(byte[] packet) {
    ArgumentNullException.ThrowIfNull(packet);
    if (packet.Length <= 7)
      throw new InvalidDataException($"A vMix packet has a header of at least eight bytes; this one has {packet.Length}.");

    var shift = 0;
    var offset = 2 + packet[0];
    if (offset == 5)
      shift = packet[1];
    else if (offset != 3)
      throw new InvalidDataException($"vMix header form {packet[0]} is neither 1 nor 3.");
    if (shift > 31)
      throw new InvalidDataException($"vMix DC shift {shift} is out of range.");

    var quality = VmixTables.Quality[Math.Min(packet[offset - 2], VmixTables.Quality.Length - 1)];
    var dc = new (int Start, int Length)[this.Slices];
    var ac = new (int Start, int Length)[this.Slices];
    offset = _ReadSliceTable(packet, offset, dc);
    _ReadSliceTable(packet, offset, ac);

    var chromaStride = this.Stride / 2;
    var rows = this.Slices * 16;
    var y = new byte[this.Stride * rows];
    var u = new byte[chromaStride * rows];
    var v = new byte[chromaStride * rows];
    var factors = new int[64];
    for (var i = 0; i < 64; ++i)
      factors[i] = VmixTables.Factor(i, quality);

    // FFmpeg runs every slice and ignores what a damaged one returns: a slice that runs out of bits is
    // left as far as it got, and the picture is still handed out.
    for (var slice = 0; slice < this.Slices; ++slice)
      _DecodeSlice(packet, dc[slice], ac[slice], slice * 16, shift, factors, [y, u, v], [this.Stride, chromaStride, chromaStride], this.Width);

    return new(y, u, v, this.Stride, chromaStride, rows);
  }

  private static int _ReadSliceTable(byte[] packet, int offset, (int Start, int Length)[] slices) {
    for (var n = 0; n < slices.Length; ++n) {
      if ((long)offset + 4 > packet.Length)
        throw new InvalidDataException($"vMix slice table is cut short at slice {n}.");
      var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(offset));
      if (size > (uint)packet.Length || packet.Length - (long)size - 4 < offset)
        throw new InvalidDataException($"vMix slice {n} claims {size} bytes, more than the packet holds.");
      slices[n] = (offset + 4, (int)size);
      offset += (int)size + 4;
    }
    return offset;
  }

  private static void _DecodeSlice(byte[] packet, (int Start, int Length) dcSlice, (int Start, int Length) acSlice, int top,
    int shift, int[] factors, byte[][] planes, int[] strides, int width) {
    var dcBits = new VmixBitReader(packet, dcSlice.Start, dcSlice.Length);
    var acBits = new VmixBitReader(packet, acSlice.Start, acSlice.Length);
    uint dcRun = 0, acRun = 0;
    Span<short> block = stackalloc short[64];

    for (var plane = 0; plane < 3; ++plane) {
      var planeWidth = plane == 0 ? width : width >> 1;
      var add = plane == 0 ? 1024 : 0;
      var dc = 0;
      for (var row = 0; row < 2; ++row)
      for (var x = 0; x < planeWidth; x += 8) {
        block.Clear();
        if (dcRun > 0) {
          --dcRun;
        } else {
          if (dcBits.BitsLeft < 1)
            return;
          var delta = dcBits.ReadSignedGolomb();
          dc = unchecked(dc + delta);
          if (delta == 0)
            dcRun = dcBits.ReadUnsignedGolomb();
        }

        for (var n = 0; n < 64; ++n) {
          if (acRun > 0) {
            --acRun;
            continue;
          }
          if (acBits.BitsLeft < 1)
            return;
          var value = acBits.ReadSignedGolomb();
          var position = VmixTables.Zigzag[n];
          block[position] = unchecked((short)((value * factors[position]) >> 4));
          if (value == 0)
            acRun = acBits.ReadUnsignedGolomb();
        }

        block[0] = unchecked((short)((dc << shift) + add));
        DvInverseDct.Put(block, planes[plane], (top + row * 8) * strides[plane] + x, strides[plane]);
      }

      if (dcBits.BitsLeft < 0 || acBits.BitsLeft < 0)
        return;
      dcBits.Align();
      acBits.Align();
    }
  }
}

/// <summary>
/// Writes vMix Video in the newer of its two header forms, the one with a DC shift, at the best quality
/// byte: every DC term and every AC coefficient quantised to the nearest step the decoder can rebuild.
/// </summary>
/// <remarks>
/// This package's own encoder: FFmpeg has none. The bitstream is the decoder's, inverted — DC deltas
/// with a zero followed by a run of repeats, AC coefficients in zigzag order with a zero followed by a
/// run of zeros, each plane of each slice padded to a byte. A run never crosses into the next plane, so
/// a slice's planes stand on their own. The header bytes FFmpeg does not read are written as the newer
/// vMix samples carry them; see SPEC.md.
/// </remarks>
internal sealed class VmixEncoder(int width, int height) {

  /// <summary>The DC shift the newer samples use: a DC term counts whole sample levels.</summary>
  private const int _SHIFT = 3;

  private readonly int _slices = (height + 15) / 16;

  internal byte[] Encode(byte[] y, byte[] u, byte[] v, int chromaWidth, int chromaHeight) {
    var factors = new int[64];
    for (var i = 0; i < 64; ++i)
      factors[i] = VmixTables.Factor(i, VmixTables.Quality[VmixTables.BestQuality]);

    var dcSlices = new byte[this._slices][];
    var acSlices = new byte[this._slices][];
    for (var slice = 0; slice < this._slices; ++slice) {
      var dcBits = new VmixBitWriter();
      var acBits = new VmixBitWriter();
      _Plane(dcBits, acBits, y, width, height, width, slice * 16, 1024, factors);
      _Plane(dcBits, acBits, u, chromaWidth, chromaHeight, width >> 1, slice * 16, 0, factors);
      _Plane(dcBits, acBits, v, chromaWidth, chromaHeight, width >> 1, slice * 16, 0, factors);
      dcSlices[slice] = dcBits.ToArray();
      acSlices[slice] = acBits.ToArray();
    }

    using var output = new MemoryStream();
    output.Write([3, _SHIFT, 1, VmixTables.BestQuality, (byte)Math.Min(this._slices, 255)]);
    Span<byte> size = stackalloc byte[4];
    foreach (var data in dcSlices) {
      System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(size, data.Length);
      output.Write(size);
      output.Write(data);
    }
    foreach (var data in acSlices) {
      System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(size, data.Length);
      output.Write(size);
      output.Write(data);
    }
    return output.ToArray();
  }

  private static void _Plane(VmixBitWriter dcBits, VmixBitWriter acBits, byte[] plane, int planeWidth, int planeHeight,
    int codedWidth, int top, int add, int[] factors) {
    var blocksAcross = (codedWidth + 7) / 8;
    var count = blocksAcross * 2;
    var dcs = new int[count];
    var acs = new int[count * 64];
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];

    for (var index = 0; index < count; ++index) {
      var x0 = (index % blocksAcross) * 8;
      var y0 = top + (index / blocksAcross) * 8;
      for (var r = 0; r < 8; ++r)
      for (var c = 0; c < 8; ++c)
        samples[r * 8 + c] = plane[Math.Min(y0 + r, planeHeight - 1) * planeWidth + Math.Min(x0 + c, planeWidth - 1)];
      Mpeg.MpegForwardDct.Transform(samples, coefficients);
      dcs[index] = Math.Clamp((int)Math.Round((coefficients[0] - add) / (1 << _SHIFT)), -4096, 4095);
      for (var n = 1; n < 64; ++n) {
        var position = VmixTables.Zigzag[n];
        acs[index * 64 + n] = Math.Clamp((int)Math.Round(coefficients[position] * 16 / factors[position]), -2047, 2047);
      }
    }

    // DC: a delta from the block before; a zero delta is followed by how many blocks after it repeat it.
    var previous = 0;
    for (var index = 0; index < count;) {
      var delta = dcs[index] - previous;
      dcBits.WriteSignedGolomb(delta);
      previous = dcs[index];
      ++index;
      if (delta != 0)
        continue;
      var run = 0;
      while (index + run < count && dcs[index + run] == previous)
        ++run;
      dcBits.WriteUnsignedGolomb((uint)run);
      index += run;
    }

    // AC: every block's sixty-four terms in zigzag order, the first one (where DC sits) always zero.
    for (var at = 0; at < acs.Length;) {
      var value = acs[at];
      acBits.WriteSignedGolomb(value);
      ++at;
      if (value != 0)
        continue;
      var run = 0;
      while (at + run < acs.Length && acs[at + run] == 0)
        ++run;
      acBits.WriteUnsignedGolomb((uint)run);
      at += run;
    }

    dcBits.Align();
    acBits.Align();
  }
}
