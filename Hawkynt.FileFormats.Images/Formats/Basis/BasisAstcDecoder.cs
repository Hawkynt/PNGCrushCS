using System;
using System.IO;

namespace FileFormat.Basis;

/// <summary>A complete ASTC block decoder — LDR and HDR, every 2D footprint from 4x4 to 12x12.</summary>
/// <remarks>
/// A port of <c>astc_helpers::unpack_block</c> and <c>astc_helpers::decode_block</c> from
/// basis_universal's <c>transcoder/basisu_astc_helpers.h</c> (v2.50.0, Apache-2.0), which follows the
/// Khronos Data Format specification's ASTC chapter: block-mode decode, integer sequences in trits and
/// quints, the partition hash, bilinear weight-grid infill, every colour endpoint mode including the
/// HDR ones, and void-extent blocks. It is what basisu itself decodes UASTC HDR 4x4, ASTC HDR 6x6
/// and plain ASTC LDR slices with, so it decodes them to the same bits. The trit and quint tables
/// are copied from upstream.
/// <para/>
/// Like upstream, an HDR void-extent block whose colour is a NaN or an infinity is rejected, and so is
/// an LDR decode of a block using an HDR endpoint mode.
/// </remarks>
internal static class BasisAstcDecoder {

  private const int _MAX_GRID_WEIGHTS = 64;
  private const int _MAX_ENDPOINT_VALS = 18;
  private const int _FIRST_VALID_ENDPOINT_RANGE = 4;
  private const int _LAST_VALID_WEIGHT_RANGE = 11;
  private const int _CEM_HDR_RGB_LDR_ALPHA = 14;

  private enum DecodeMode { Ldr8, Srgb8, Hdr16 }

  /// <summary>The logical content of one physical block (<c>log_astc_block</c>).</summary>
  private sealed class LogicalBlock {
    public bool SolidLdr, SolidHdr;
    public readonly ushort[] Solid = new ushort[4];
    public int GridWidth, GridHeight;
    public int WeightRange, EndpointRange;
    public bool DualPlane;
    public int Ccs;
    public int Partitions;
    public int PartitionId;
    public readonly int[] Cems = new int[4];
    public readonly byte[] Endpoints = new byte[_MAX_ENDPOINT_VALS];
    public readonly byte[] Weights = new byte[_MAX_GRID_WEIGHTS];
  }

  public static bool DecodeBlockLdr(ReadOnlySpan<byte> block16, int blockWidth, int blockHeight, Span<byte> rgba, bool srgb = false) {
    var log = new LogicalBlock();
    if (!_Unpack(block16, log, blockWidth, blockHeight))
      return false;
    Span<ushort> unused = stackalloc ushort[1];
    return _Decode(log, rgba, unused, blockWidth, blockHeight, srgb ? DecodeMode.Srgb8 : DecodeMode.Ldr8);
  }

  public static bool DecodeBlockHdr(ReadOnlySpan<byte> block16, int blockWidth, int blockHeight, Span<Half> rgba) {
    var log = new LogicalBlock();
    if (!_Unpack(block16, log, blockWidth, blockHeight))
      return false;
    var bits = new ushort[blockWidth * blockHeight * 4];
    if (!_Decode(log, [], bits, blockWidth, blockHeight, DecodeMode.Hdr16))
      return false;
    for (var i = 0; i < bits.Length; ++i)
      rgba[i] = BitConverter.UInt16BitsToHalf(bits[i]);
    return true;
  }

  public static void DecodeImageLdr(ReadOnlySpan<byte> blocks, int width, int height, int blockWidth, int blockHeight, Span<byte> rgba, bool srgb = false) {
    _CheckImage(blocks, width, height, blockWidth, blockHeight, out var blocksX, out var blocksY);
    Span<byte> pixels = stackalloc byte[blockWidth * blockHeight * 4];
    for (var by = 0; by < blocksY; ++by)
    for (var bx = 0; bx < blocksX; ++bx) {
      var index = by * blocksX + bx;
      if (!DecodeBlockLdr(blocks.Slice(index * 16, 16), blockWidth, blockHeight, pixels, srgb))
        throw new InvalidDataException($"ASTC block {index} ({bx},{by}) is not a valid LDR block.");
      var rows = Math.Min(blockHeight, height - by * blockHeight);
      var columns = Math.Min(blockWidth, width - bx * blockWidth);
      for (var y = 0; y < rows; ++y)
        pixels.Slice(y * blockWidth * 4, columns * 4).CopyTo(rgba[((((by * blockHeight + y) * width) + bx * blockWidth) * 4)..]);
    }
  }

  public static void DecodeImageHdr(ReadOnlySpan<byte> blocks, int width, int height, int blockWidth, int blockHeight, Span<Half> rgba) {
    _CheckImage(blocks, width, height, blockWidth, blockHeight, out var blocksX, out var blocksY);
    var pixels = new Half[blockWidth * blockHeight * 4];
    for (var by = 0; by < blocksY; ++by)
    for (var bx = 0; bx < blocksX; ++bx) {
      var index = by * blocksX + bx;
      if (!DecodeBlockHdr(blocks.Slice(index * 16, 16), blockWidth, blockHeight, pixels))
        throw new InvalidDataException($"ASTC block {index} ({bx},{by}) is not a valid HDR block.");
      var rows = Math.Min(blockHeight, height - by * blockHeight);
      var columns = Math.Min(blockWidth, width - bx * blockWidth);
      for (var y = 0; y < rows; ++y)
        pixels.AsSpan(y * blockWidth * 4, columns * 4).CopyTo(rgba[((((by * blockHeight + y) * width) + bx * blockWidth) * 4)..]);
    }
  }

  private static void _CheckImage(ReadOnlySpan<byte> blocks, int width, int height, int blockWidth, int blockHeight, out int blocksX, out int blocksY) {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
    if (blockWidth is < 4 or > 12 || blockHeight is < 4 or > 12)
      throw new ArgumentOutOfRangeException(nameof(blockWidth), "ASTC 2D footprints run from 4x4 to 12x12.");
    blocksX = (width + blockWidth - 1) / blockWidth;
    blocksY = (height + blockHeight - 1) / blockHeight;
    var needed = (long)blocksX * blocksY * 16;
    if (blocks.Length < needed)
      throw new InvalidDataException($"ASTC data holds {blocks.Length} bytes where {needed} are needed for {width}x{height} in {blockWidth}x{blockHeight} blocks.");
  }

  // ---------------------------------------------------------------------------------------------
  // Physical to logical block (unpack_block, decode_config, decode_void_extent, decode_bise)
  // ---------------------------------------------------------------------------------------------

  private static uint _Bits(UInt128 bits, int offset, int length) => (uint)((bits >> offset) & ((UInt128.One << length) - 1));

  private static uint _Next(UInt128 bits, ref int offset, int length) {
    var value = _Bits(bits, offset, length);
    offset += length;
    return value;
  }

  private static UInt128 _Reverse(UInt128 v) {
    UInt128 r = 0;
    for (var i = 0; i < 128; ++i) {
      r = (r << 1) | (v & 1);
      v >>= 1;
    }
    return r;
  }

  private static bool _IsHalfInfOrNan(ushort v) => ((v >> 10) & 31) == 31;

  private static bool _DecodeVoidExtent(UInt128 bits, LogicalBlock log) {
    // 18.23 Void-Extent Blocks: bits 10 and 11 are reserved and must be 1.
    if (_Bits(bits, 10, 2) != 3)
      return false;

    var offset = 12;
    var minS = _Next(bits, ref offset, 13);
    var maxS = _Next(bits, ref offset, 13);
    var minT = _Next(bits, ref offset, 13);
    var maxT = _Next(bits, ref offset, 13);
    var allOnes = minS == 0x1FFF && maxS == 0x1FFF && minT == 0x1FFF && maxT == 0x1FFF;
    if (!allOnes && (minS >= maxS || minT >= maxT))
      return false;

    var hdr = _Bits(bits, 9, 1) != 0;
    if (hdr)
      log.SolidHdr = true;
    else
      log.SolidLdr = true;

    for (var c = 0; c < 4; ++c)
      log.Solid[c] = (ushort)_Bits(bits, 64 + 16 * c, 16);

    if (log.SolidHdr)
      for (var c = 0; c < 4; ++c)
        if (_IsHalfInfOrNan(log.Solid[c]))
          return false;

    return true;
  }

  // s_dec_rows: Dp_ofs, P_ofs, W_ofs, W_size, H_ofs, H_size, W_bias, H_bias, p0_ofs, p1_ofs, p2_ofs
  private static ReadOnlySpan<sbyte> _DecRows => [
    10, 9, 7, 2, 5, 2, 4, 2, 4, 0, 1,
    10, 9, 7, 2, 5, 2, 8, 2, 4, 0, 1,
    10, 9, 5, 2, 7, 2, 2, 8, 4, 0, 1,
    10, 9, 5, 2, 7, 1, 2, 6, 4, 0, 1,
    10, 9, 7, 1, 5, 2, 2, 2, 4, 0, 1,
    10, 9, 0, 0, 5, 2, 12, 2, 4, 2, 3,
    10, 9, 5, 2, 0, 0, 2, 12, 4, 2, 3,
    10, 9, 0, 0, 0, 0, 6, 10, 4, 2, 3,
    10, 9, 0, 0, 0, 0, 10, 6, 4, 2, 3,
    -1, -1, 5, 2, 9, 2, 6, 6, 4, 2, 3,
  ];

  private static bool _DecodeConfig(UInt128 bits, LogicalBlock log) {
    if (_Bits(bits, 0, 4) == 0)
      return false;
    if (_Bits(bits, 0, 2) == 0 && _Bits(bits, 6, 3) == 7 && _Bits(bits, 2, 4) != 15)
      return false;
    if (_Bits(bits, 0, 9) == 0b111111100)
      return _DecodeVoidExtent(bits, log);

    var x0_2 = _Bits(bits, 0, 2);
    var x2_2 = _Bits(bits, 2, 2);
    var x5_4 = _Bits(bits, 5, 4);
    var x8_1 = _Bits(bits, 8, 1);
    var x7_2 = _Bits(bits, 7, 2);

    var row = -1;
    if (x0_2 == 0) {
      if (x7_2 == 0) row = 5;
      else if (x7_2 == 1) row = 6;
      else if (x5_4 == 0b1100) row = 7;
      else if (x5_4 == 0b1101) row = 8;
      else if (x7_2 == 2) row = 9;
    } else {
      if (x2_2 == 0) row = 0;
      else if (x2_2 == 1) row = 1;
      else if (x2_2 == 2) row = 2;
      else if (x8_1 == 0) row = 3;
      else row = 4;
    }

    if (row < 0)
      return false;

    var r = _DecRows.Slice(row * 11, 11);
    var p = r[1] >= 0 && _Bits(bits, r[1], 1) != 0;
    var dp = r[0] >= 0 && _Bits(bits, r[0], 1) != 0;
    var w = r[6] + (r[3] != 0 ? (int)_Bits(bits, r[2], r[3]) : 0);
    var h = r[7] + (r[5] != 0 ? (int)_Bits(bits, r[4], r[5]) : 0);
    var pv = (int)(_Bits(bits, r[8], 1) | (_Bits(bits, r[9], 1) << 1) | (_Bits(bits, r[10], 1) << 2));
    if (pv < 2)
      return false;

    log.GridWidth = w;
    log.GridHeight = h;
    log.WeightRange = (pv - 2) + (p ? 6 : 0);
    log.DualPlane = dp;
    return log.WeightRange <= _LAST_VALID_WEIGHT_RANGE;
  }

  private static ReadOnlySpan<byte> _TritDecode => [
    0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 0, 2, 1, 0, 0, 0, 1, 0, 2, 0, 0,
    0, 2, 0, 0, 0, 1, 2, 0, 0, 0, 2, 2, 0, 0, 0, 2, 0, 2, 0, 0, 0, 2, 2, 0, 0, 1, 2, 2, 0, 0, 2, 2, 2, 0, 0, 2, 0, 2, 0, 0,
    0, 0, 1, 0, 0, 1, 0, 1, 0, 0, 2, 0, 1, 0, 0, 0, 1, 2, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 2, 1, 1, 0, 0, 1, 1, 2, 0, 0,
    0, 2, 1, 0, 0, 1, 2, 1, 0, 0, 2, 2, 1, 0, 0, 2, 1, 2, 0, 0, 0, 0, 0, 2, 2, 1, 0, 0, 2, 2, 2, 0, 0, 2, 2, 0, 0, 2, 2, 2,
    0, 0, 0, 1, 0, 1, 0, 0, 1, 0, 2, 0, 0, 1, 0, 0, 0, 2, 1, 0, 0, 1, 0, 1, 0, 1, 1, 0, 1, 0, 2, 1, 0, 1, 0, 1, 0, 2, 1, 0,
    0, 2, 0, 1, 0, 1, 2, 0, 1, 0, 2, 2, 0, 1, 0, 2, 0, 2, 1, 0, 0, 2, 2, 1, 0, 1, 2, 2, 1, 0, 2, 2, 2, 1, 0, 2, 0, 2, 1, 0,
    0, 0, 1, 1, 0, 1, 0, 1, 1, 0, 2, 0, 1, 1, 0, 0, 1, 2, 1, 0, 0, 1, 1, 1, 0, 1, 1, 1, 1, 0, 2, 1, 1, 1, 0, 1, 1, 2, 1, 0,
    0, 2, 1, 1, 0, 1, 2, 1, 1, 0, 2, 2, 1, 1, 0, 2, 1, 2, 1, 0, 0, 1, 0, 2, 2, 1, 1, 0, 2, 2, 2, 1, 0, 2, 2, 1, 0, 2, 2, 2,
    0, 0, 0, 2, 0, 1, 0, 0, 2, 0, 2, 0, 0, 2, 0, 0, 0, 2, 2, 0, 0, 1, 0, 2, 0, 1, 1, 0, 2, 0, 2, 1, 0, 2, 0, 1, 0, 2, 2, 0,
    0, 2, 0, 2, 0, 1, 2, 0, 2, 0, 2, 2, 0, 2, 0, 2, 0, 2, 2, 0, 0, 2, 2, 2, 0, 1, 2, 2, 2, 0, 2, 2, 2, 2, 0, 2, 0, 2, 2, 0,
    0, 0, 1, 2, 0, 1, 0, 1, 2, 0, 2, 0, 1, 2, 0, 0, 1, 2, 2, 0, 0, 1, 1, 2, 0, 1, 1, 1, 2, 0, 2, 1, 1, 2, 0, 1, 1, 2, 2, 0,
    0, 2, 1, 2, 0, 1, 2, 1, 2, 0, 2, 2, 1, 2, 0, 2, 1, 2, 2, 0, 0, 2, 0, 2, 2, 1, 2, 0, 2, 2, 2, 2, 0, 2, 2, 2, 0, 2, 2, 2,
    0, 0, 0, 0, 2, 1, 0, 0, 0, 2, 2, 0, 0, 0, 2, 0, 0, 2, 0, 2, 0, 1, 0, 0, 2, 1, 1, 0, 0, 2, 2, 1, 0, 0, 2, 1, 0, 2, 0, 2,
    0, 2, 0, 0, 2, 1, 2, 0, 0, 2, 2, 2, 0, 0, 2, 2, 0, 2, 0, 2, 0, 2, 2, 0, 2, 1, 2, 2, 0, 2, 2, 2, 2, 0, 2, 2, 0, 2, 0, 2,
    0, 0, 1, 0, 2, 1, 0, 1, 0, 2, 2, 0, 1, 0, 2, 0, 1, 2, 0, 2, 0, 1, 1, 0, 2, 1, 1, 1, 0, 2, 2, 1, 1, 0, 2, 1, 1, 2, 0, 2,
    0, 2, 1, 0, 2, 1, 2, 1, 0, 2, 2, 2, 1, 0, 2, 2, 1, 2, 0, 2, 0, 2, 2, 2, 2, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 0, 2, 2, 2,
    0, 0, 0, 0, 1, 1, 0, 0, 0, 1, 2, 0, 0, 0, 1, 0, 0, 2, 0, 1, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 2, 1, 0, 0, 1, 1, 0, 2, 0, 1,
    0, 2, 0, 0, 1, 1, 2, 0, 0, 1, 2, 2, 0, 0, 1, 2, 0, 2, 0, 1, 0, 2, 2, 0, 1, 1, 2, 2, 0, 1, 2, 2, 2, 0, 1, 2, 0, 2, 0, 1,
    0, 0, 1, 0, 1, 1, 0, 1, 0, 1, 2, 0, 1, 0, 1, 0, 1, 2, 0, 1, 0, 1, 1, 0, 1, 1, 1, 1, 0, 1, 2, 1, 1, 0, 1, 1, 1, 2, 0, 1,
    0, 2, 1, 0, 1, 1, 2, 1, 0, 1, 2, 2, 1, 0, 1, 2, 1, 2, 0, 1, 0, 0, 1, 2, 2, 1, 0, 1, 2, 2, 2, 0, 1, 2, 2, 0, 1, 2, 2, 2,
    0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 2, 0, 0, 1, 1, 0, 0, 2, 1, 1, 0, 1, 0, 1, 1, 1, 1, 0, 1, 1, 2, 1, 0, 1, 1, 1, 0, 2, 1, 1,
    0, 2, 0, 1, 1, 1, 2, 0, 1, 1, 2, 2, 0, 1, 1, 2, 0, 2, 1, 1, 0, 2, 2, 1, 1, 1, 2, 2, 1, 1, 2, 2, 2, 1, 1, 2, 0, 2, 1, 1,
    0, 0, 1, 1, 1, 1, 0, 1, 1, 1, 2, 0, 1, 1, 1, 0, 1, 2, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 1, 1, 1, 1, 1, 1, 2, 1, 1,
    0, 2, 1, 1, 1, 1, 2, 1, 1, 1, 2, 2, 1, 1, 1, 2, 1, 2, 1, 1, 0, 1, 1, 2, 2, 1, 1, 1, 2, 2, 2, 1, 1, 2, 2, 1, 1, 2, 2, 2,
    0, 0, 0, 2, 1, 1, 0, 0, 2, 1, 2, 0, 0, 2, 1, 0, 0, 2, 2, 1, 0, 1, 0, 2, 1, 1, 1, 0, 2, 1, 2, 1, 0, 2, 1, 1, 0, 2, 2, 1,
    0, 2, 0, 2, 1, 1, 2, 0, 2, 1, 2, 2, 0, 2, 1, 2, 0, 2, 2, 1, 0, 2, 2, 2, 1, 1, 2, 2, 2, 1, 2, 2, 2, 2, 1, 2, 0, 2, 2, 1,
    0, 0, 1, 2, 1, 1, 0, 1, 2, 1, 2, 0, 1, 2, 1, 0, 1, 2, 2, 1, 0, 1, 1, 2, 1, 1, 1, 1, 2, 1, 2, 1, 1, 2, 1, 1, 1, 2, 2, 1,
    0, 2, 1, 2, 1, 1, 2, 1, 2, 1, 2, 2, 1, 2, 1, 2, 1, 2, 2, 1, 0, 2, 1, 2, 2, 1, 2, 1, 2, 2, 2, 2, 1, 2, 2, 2, 1, 2, 2, 2,
    0, 0, 0, 1, 2, 1, 0, 0, 1, 2, 2, 0, 0, 1, 2, 0, 0, 2, 1, 2, 0, 1, 0, 1, 2, 1, 1, 0, 1, 2, 2, 1, 0, 1, 2, 1, 0, 2, 1, 2,
    0, 2, 0, 1, 2, 1, 2, 0, 1, 2, 2, 2, 0, 1, 2, 2, 0, 2, 1, 2, 0, 2, 2, 1, 2, 1, 2, 2, 1, 2, 2, 2, 2, 1, 2, 2, 0, 2, 1, 2,
    0, 0, 1, 1, 2, 1, 0, 1, 1, 2, 2, 0, 1, 1, 2, 0, 1, 2, 1, 2, 0, 1, 1, 1, 2, 1, 1, 1, 1, 2, 2, 1, 1, 1, 2, 1, 1, 2, 1, 2,
    0, 2, 1, 1, 2, 1, 2, 1, 1, 2, 2, 2, 1, 1, 2, 2, 1, 2, 1, 2, 0, 2, 2, 2, 2, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 2, 2, 2,
  ];
  private static ReadOnlySpan<byte> _QuintDecode => [
    0, 0, 0, 1, 0, 0, 2, 0, 0, 3, 0, 0, 4, 0, 0, 0, 4, 0, 4, 4, 0, 4, 4, 4,
    0, 1, 0, 1, 1, 0, 2, 1, 0, 3, 1, 0, 4, 1, 0, 1, 4, 0, 4, 4, 1, 4, 4, 4,
    0, 2, 0, 1, 2, 0, 2, 2, 0, 3, 2, 0, 4, 2, 0, 2, 4, 0, 4, 4, 2, 4, 4, 4,
    0, 3, 0, 1, 3, 0, 2, 3, 0, 3, 3, 0, 4, 3, 0, 3, 4, 0, 4, 4, 3, 4, 4, 4,
    0, 0, 1, 1, 0, 1, 2, 0, 1, 3, 0, 1, 4, 0, 1, 0, 4, 1, 4, 0, 4, 0, 4, 4,
    0, 1, 1, 1, 1, 1, 2, 1, 1, 3, 1, 1, 4, 1, 1, 1, 4, 1, 4, 1, 4, 1, 4, 4,
    0, 2, 1, 1, 2, 1, 2, 2, 1, 3, 2, 1, 4, 2, 1, 2, 4, 1, 4, 2, 4, 2, 4, 4,
    0, 3, 1, 1, 3, 1, 2, 3, 1, 3, 3, 1, 4, 3, 1, 3, 4, 1, 4, 3, 4, 3, 4, 4,
    0, 0, 2, 1, 0, 2, 2, 0, 2, 3, 0, 2, 4, 0, 2, 0, 4, 2, 2, 0, 4, 3, 0, 4,
    0, 1, 2, 1, 1, 2, 2, 1, 2, 3, 1, 2, 4, 1, 2, 1, 4, 2, 2, 1, 4, 3, 1, 4,
    0, 2, 2, 1, 2, 2, 2, 2, 2, 3, 2, 2, 4, 2, 2, 2, 4, 2, 2, 2, 4, 3, 2, 4,
    0, 3, 2, 1, 3, 2, 2, 3, 2, 3, 3, 2, 4, 3, 2, 3, 4, 2, 2, 3, 4, 3, 3, 4,
    0, 0, 3, 1, 0, 3, 2, 0, 3, 3, 0, 3, 4, 0, 3, 0, 4, 3, 0, 0, 4, 1, 0, 4,
    0, 1, 3, 1, 1, 3, 2, 1, 3, 3, 1, 3, 4, 1, 3, 1, 4, 3, 0, 1, 4, 1, 1, 4,
    0, 2, 3, 1, 2, 3, 2, 2, 3, 3, 2, 3, 4, 2, 3, 2, 4, 3, 0, 2, 4, 1, 2, 4,
    0, 3, 3, 1, 3, 3, 2, 3, 3, 3, 3, 3, 4, 3, 3, 3, 4, 3, 0, 3, 4, 1, 3, 4,
  ];

  private static ReadOnlySpan<byte> _TritBits => [2, 2, 1, 2, 1];
  private static ReadOnlySpan<byte> _QuintBits => [3, 2, 2];

  private static int _RangeBits(int range) => BasisUastcTables.BiseRanges[range * 3];
  private static bool _RangeTrits(int range) => BasisUastcTables.BiseRanges[range * 3 + 1] != 0;
  private static bool _RangeQuints(int range) => BasisUastcTables.BiseRanges[range * 3 + 2] != 0;

  /// <summary><c>get_ise_sequence_bits</c> (18.22 Data Size Determination).</summary>
  private static int _SequenceBits(int count, int range) {
    var b = BasisUastcTables.BiseRanges;
    return b[range * 3] * count + (b[range * 3 + 1] * 8 * count + 4) / 5 + (b[range * 3 + 2] * 7 * count + 2) / 3;
  }

  private static void _DecodeBise(int range, Span<byte> values, int count, UInt128 bits, int offset) {
    var bitsPerValue = _RangeBits(range);
    Span<int> m = stackalloc int[5];
    if (_RangeTrits(range)) {
      for (var b = 0; b < (count + 4) / 5; ++b) {
        var n = Math.Min(count - 5 * b, 5);
        uint t = 0;
        var tOffset = 0;
        for (var c = 0; c < n; ++c) {
          m[c] = bitsPerValue != 0 ? (int)_Next(bits, ref offset, bitsPerValue) : 0;
          t |= _Next(bits, ref offset, _TritBits[c]) << tOffset;
          tOffset += _TritBits[c];
        }
        for (var i = 0; i < n; ++i)
          values[5 * b + i] = (byte)((_TritDecode[(int)t * 5 + i] << bitsPerValue) | m[i]);
      }
    } else if (_RangeQuints(range)) {
      for (var b = 0; b < (count + 2) / 3; ++b) {
        var n = Math.Min(count - 3 * b, 3);
        uint t = 0;
        var tOffset = 0;
        for (var c = 0; c < n; ++c) {
          m[c] = bitsPerValue != 0 ? (int)_Next(bits, ref offset, bitsPerValue) : 0;
          t |= _Next(bits, ref offset, _QuintBits[c]) << tOffset;
          tOffset += _QuintBits[c];
        }
        for (var i = 0; i < n; ++i)
          values[3 * b + i] = (byte)((_QuintDecode[(int)t * 3 + i] << bitsPerValue) | m[i]);
      }
    } else
      for (var i = 0; i < count; ++i)
        values[i] = (byte)_Next(bits, ref offset, bitsPerValue);
  }

  private static int _CemValues(int cem) => 2 + 2 * (cem >> 2);

  private static bool _Unpack(ReadOnlySpan<byte> block, LogicalBlock log, int blockWidth, int blockHeight) {
    if (block.Length < 16)
      throw new ArgumentException("An ASTC block is 16 bytes.", nameof(block));

    var bits = new UInt128(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(block[8..]), System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(block));
    if (!_DecodeConfig(bits, log))
      return false;
    if (log.SolidHdr || log.SolidLdr)
      return true;
    if (log.GridWidth > blockWidth || log.GridHeight > blockHeight)
      return false;

    var totalGridWeights = (log.DualPlane ? 2 : 1) * log.GridWidth * log.GridHeight;
    var totalWeightBits = _SequenceBits(totalGridWeights, log.WeightRange);
    // 18.24 Illegal Encodings
    if (totalGridWeights == 0 || totalGridWeights > _MAX_GRID_WEIGHTS || totalWeightBits < 24 || totalWeightBits > 96)
      return false;

    var endOfWeights = 128 - totalWeightBits;
    var extraBits = 0;
    log.Partitions = (int)_Bits(bits, 11, 2) + 1;
    if (log.Partitions == 1)
      log.Cems[0] = (int)_Bits(bits, 13, 4);
    else {
      if (log.DualPlane && log.Partitions == 4)
        return false;

      log.PartitionId = (int)_Bits(bits, 13, 10);
      var cemBits = _Bits(bits, 23, 6);
      if ((cemBits & 3) == 0)
        for (var i = 0; i < log.Partitions; ++i)
          log.Cems[i] = (int)(cemBits >> 2);
      else {
        var firstCem = (int)((cemBits & 3) - 1) * 4;
        extraBits = 3 * log.Partitions - 4;
        if (totalWeightBits + extraBits > 128)
          return false;

        var position = endOfWeights - extraBits;
        Span<int> c = stackalloc int[4];
        Span<int> m = stackalloc int[4];
        cemBits >>= 2;
        for (var i = 0; i < log.Partitions; ++i, cemBits >>= 1)
          c[i] = (int)(cemBits & 1);

        switch (log.Partitions) {
          case 2:
            m[0] = (int)(cemBits & 3);
            m[1] = (int)_Next(bits, ref position, 2);
            break;
          case 3:
            m[0] = (int)(cemBits & 1);
            m[0] |= (int)_Next(bits, ref position, 1) << 1;
            m[1] = (int)_Next(bits, ref position, 2);
            m[2] = (int)_Next(bits, ref position, 2);
            break;
          default:
            for (var i = 0; i < 4; ++i)
              m[i] = (int)_Next(bits, ref position, 2);
            break;
        }

        for (var i = 0; i < log.Partitions; ++i)
          log.Cems[i] = firstCem + c[i] * 4 + m[i];
      }
    }

    if (log.DualPlane) {
      extraBits += 2;
      if (extraBits > endOfWeights)
        return false;
      log.Ccs = (int)_Bits(bits, endOfWeights - extraBits, 2);
    }

    var configBits = 13 + (log.Partitions == 1 ? 4 : 16);
    var remaining = 128 - (configBits + extraBits) - totalWeightBits;
    if (remaining < 0)
      return false;

    var totalCemValues = 0;
    for (var j = 0; j < log.Partitions; ++j)
      totalCemValues += _CemValues(log.Cems[j]);
    if (totalCemValues > _MAX_ENDPOINT_VALS)
      return false;

    var endpointRange = -1;
    for (var k = 20; k > 0; --k)
      if (_SequenceBits(totalCemValues, k) <= remaining) {
        endpointRange = k;
        break;
      }

    if (endpointRange < _FIRST_VALID_ENDPOINT_RANGE)
      return false;

    log.EndpointRange = endpointRange;
    _DecodeBise(endpointRange, log.Endpoints, totalCemValues, bits, configBits);
    _DecodeBise(log.WeightRange, log.Weights, totalGridWeights, _Reverse(bits), 0);
    return true;
  }

  // ---------------------------------------------------------------------------------------------
  // Logical block to texels (decode_block, decode_endpoint, upsample_weight_grid, partitions)
  // ---------------------------------------------------------------------------------------------

  private static bool _IsCemLdr(int cem) => cem is 0 or 1 or 4 or 5 or 6 or 8 or 9 or 10 or 12 or 13;

  /// <summary><c>bit_replication_scale</c>.</summary>
  private static int _BitReplicate(int src, int srcBits, int dstBits) {
    var dst = 0;
    for (var shift = dstBits - srcBits; shift > -srcBits; shift -= srcBits)
      dst |= shift >= 0 ? src << shift : src >> -shift;
    return dst;
  }

  /// <summary><c>dequant_bise_weight</c>: a BISE weight to 0..64.</summary>
  private static int _DequantWeight(int value, int range) {
    int u;
    switch (range) {
      case 0: u = value != 0 ? 63 : 0; break;
      case 1: u = value switch { 0 => 0, 1 => 32, _ => 63 }; break;
      case 2: u = _BitReplicate(value, 2, 6); break;
      case 3: u = value switch { 0 => 0, 1 => 16, 2 => 32, 3 => 47, _ => 63 }; break;
      case 5: u = _BitReplicate(value, 3, 6); break;
      case 8: u = _BitReplicate(value, 4, 6); break;
      case 11: u = _BitReplicate(value, 5, 6); break;
      default: {
        // 4, 6, 7, 9, 10: Table 103, ASTC weight unquantisation.
        var numBits = _RangeBits(range);
        var rangeIndex = numBits * 2 + (_RangeQuints(range) ? 1 : 0);
        var bitsValue = value & ((1 << numBits) - 1);
        var d = value >> numBits;
        ReadOnlySpan<int> cTable = [50, 28, 23, 13, 11];
        int a = bitsValue & 1, b = (bitsValue >> 1) & 1, c = (bitsValue >> 2) & 1;
        var aa = a == 0 ? 0 : 0x7F;
        var bb = rangeIndex switch {
          4 => (b << 6) | (b << 2) | b,
          5 => (b << 6) | (b << 1),
          6 => (c << 6) | (b << 5) | (c << 1) | b,
          _ => 0,
        };
        u = d * cTable[rangeIndex - 2] + bb;
        u ^= aa;
        u = (aa & 0x20) | (u >> 2);
        break;
      }
    }

    return u > 32 ? u + 1 : u;
  }

  private static uint _Hash52(uint p) {
    p ^= p >> 15; p -= p << 17; p += p << 7; p += p << 4;
    p ^= p >> 5; p += p << 16; p ^= p >> 7; p ^= p >> 3;
    p ^= p << 6; p ^= p >> 17;
    return p;
  }

  /// <summary><c>compute_texel_partition</c>, the ASTC partition hash (2D, z = 0).</summary>
  internal static int TexelPartition(int seedIn, int xIn, int yIn, int partitions, bool smallBlock) {
    var x = smallBlock ? xIn << 1 : xIn;
    var y = smallBlock ? yIn << 1 : yIn;
    const int z = 0;
    var seed = (uint)(seedIn + 1024 * (partitions - 1));
    var rnum = _Hash52(seed);

    Span<byte> s = stackalloc byte[13];
    s[1] = (byte)(rnum & 0xF);
    s[2] = (byte)((rnum >> 4) & 0xF);
    s[3] = (byte)((rnum >> 8) & 0xF);
    s[4] = (byte)((rnum >> 12) & 0xF);
    s[5] = (byte)((rnum >> 16) & 0xF);
    s[6] = (byte)((rnum >> 20) & 0xF);
    s[7] = (byte)((rnum >> 24) & 0xF);
    s[8] = (byte)((rnum >> 28) & 0xF);
    s[9] = (byte)((rnum >> 18) & 0xF);
    s[10] = (byte)((rnum >> 22) & 0xF);
    s[11] = (byte)((rnum >> 26) & 0xF);
    s[12] = (byte)(((rnum >> 30) | (rnum << 2)) & 0xF);
    for (var i = 1; i <= 12; ++i)
      s[i] = (byte)(s[i] * s[i]);

    var shA = (seed & 2) != 0 ? 4 : 5;
    var shB = partitions == 3 ? 6 : 5;
    var sh1 = (seed & 1) != 0 ? shA : shB;
    var sh2 = (seed & 1) != 0 ? shB : shA;
    var sh3 = (seed & 0x10) != 0 ? sh1 : sh2;

    for (var i = 1; i <= 8; ++i)
      s[i] = (byte)(s[i] >> ((i & 1) != 0 ? sh1 : sh2));
    for (var i = 9; i <= 12; ++i)
      s[i] = (byte)(s[i] >> sh3);

    var a = (int)(0x3F & (s[1] * x + s[2] * y + s[11] * z + (rnum >> 14)));
    var b = (int)(0x3F & (s[3] * x + s[4] * y + s[12] * z + (rnum >> 10)));
    var c = partitions >= 3 ? (int)(0x3F & (s[5] * x + s[6] * y + s[9] * z + (rnum >> 6))) : 0;
    var d = partitions >= 4 ? (int)(0x3F & (s[7] * x + s[8] * y + s[10] * z + (rnum >> 2))) : 0;

    return a >= b && a >= c && a >= d ? 0
      : b >= c && b >= d ? 1
      : c >= d ? 2
      : 3;
  }

  /// <summary><c>upsample_weight_grid</c>: bilinear infill of the weight grid to the block's texels.</summary>
  private static void _Upsample(int bx, int by, int wx, int wy, ReadOnlySpan<byte> src, Span<byte> dst) {
    if (wx * wy == bx * by) {
      src[..(wx * wy)].CopyTo(dst);
      return;
    }

    var scaleX = (1024 + bx / 2) / (bx - 1);
    var scaleY = (1024 + by / 2) / (by - 1);
    for (var y = 0; y < by; ++y)
    for (var x = 0; x < bx; ++x) {
      var gX = (scaleX * x * (wx - 1) + 32) >> 6;
      var gY = (scaleY * y * (wy - 1) + 32) >> 6;
      var jX = gX >> 4;
      var jY = gY >> 4;
      var fX = gX & 0xF;
      var fY = gY & 0xF;
      var w11 = (fX * fY + 8) >> 4;
      var w10 = fY - w11;
      var w01 = fX - w11;
      var w00 = 16 - fX - fY + w11;

      var total = 8;
      if (w00 != 0) total += src[jX + jY * wx] * w00;
      if (w01 != 0) total += src[jX + 1 + jY * wx] * w01;
      if (w10 != 0) total += src[jX + (jY + 1) * wx] * w10;
      if (w11 != 0) total += src[jX + 1 + (jY + 1) * wx] * w11;
      dst[x + y * bx] = (byte)(total >> 4);
    }
  }

  private static void _BitTransferSigned(ref int a, ref int b) {
    b >>= 1;
    b |= a & 0x80;
    a >>= 1;
    a &= 0x3F;
    if ((a & 0x20) != 0)
      a -= 0x40;
  }

  private static int _SignExtend(int src, int bits)
    => (src & (1 << (bits - 1))) != 0 ? src | ~((1 << bits) - 1) : src & ((1 << bits) - 1);

  /// <summary><c>decode_endpoint</c>: one partition's endpoint values to [component][low/high].</summary>
  private static void _DecodeEndpoint(int cem, Span<int> e, ReadOnlySpan<byte> pe) {
    // e[c * 2 + 0] = low, e[c * 2 + 1] = high, c = r, g, b, a
    int v0 = pe[0], v1 = pe[1];
    void Set(Span<int> t, int c, int lo, int hi) { t[c * 2] = lo; t[c * 2 + 1] = hi; }
    void ClampAll(Span<int> t) { for (var i = 0; i < 8; ++i) t[i] = Math.Clamp(t[i], 0, 255); }
    void BlueContract(Span<int> t, int side, int r, int g, int b, int a) {
      t[0 + side] = (r + b) >> 1;
      t[2 + side] = (g + b) >> 1;
      t[4 + side] = b;
      t[6 + side] = a;
    }

    switch (cem) {
      case 0:
        Set(e, 0, v0, v1); Set(e, 1, v0, v1); Set(e, 2, v0, v1); Set(e, 3, 0xFF, 0xFF);
        break;
      case 1: {
        var l0 = (v0 >> 2) | (v1 & 0xC0);
        var l1 = Math.Min(l0 + (v1 & 0x3F), 0xFF);
        Set(e, 0, l0, l1); Set(e, 1, l0, l1); Set(e, 2, l0, l1); Set(e, 3, 0xFF, 0xFF);
        break;
      }
      case 4:
        Set(e, 0, v0, v1); Set(e, 1, v0, v1); Set(e, 2, v0, v1); Set(e, 3, pe[2], pe[3]);
        break;
      case 5: {
        int v2 = pe[2], v3 = pe[3];
        _BitTransferSigned(ref v1, ref v0);
        _BitTransferSigned(ref v3, ref v2);
        Set(e, 0, v0, v0 + v1); Set(e, 1, v0, v0 + v1); Set(e, 2, v0, v0 + v1); Set(e, 3, v2, v2 + v3);
        ClampAll(e);
        break;
      }
      case 6: {
        int v2 = pe[2], v3 = pe[3];
        Set(e, 0, (v0 * v3) >> 8, v0); Set(e, 1, (v1 * v3) >> 8, v1); Set(e, 2, (v2 * v3) >> 8, v2); Set(e, 3, 0xFF, 0xFF);
        break;
      }
      case 8: {
        int v2 = pe[2], v3 = pe[3], v4 = pe[4], v5 = pe[5];
        if (v1 + v3 + v5 >= v0 + v2 + v4) {
          Set(e, 0, v0, v1); Set(e, 1, v2, v3); Set(e, 2, v4, v5); Set(e, 3, 0xFF, 0xFF);
        } else {
          BlueContract(e, 0, v1, v3, v5, 0xFF);
          BlueContract(e, 1, v0, v2, v4, 0xFF);
        }
        break;
      }
      case 9: {
        int v2 = pe[2], v3 = pe[3], v4 = pe[4], v5 = pe[5];
        _BitTransferSigned(ref v1, ref v0);
        _BitTransferSigned(ref v3, ref v2);
        _BitTransferSigned(ref v5, ref v4);
        if (v1 + v3 + v5 >= 0) {
          Set(e, 0, v0, v0 + v1); Set(e, 1, v2, v2 + v3); Set(e, 2, v4, v4 + v5); Set(e, 3, 0xFF, 0xFF);
        } else {
          BlueContract(e, 0, v0 + v1, v2 + v3, v4 + v5, 0xFF);
          BlueContract(e, 1, v0, v2, v4, 0xFF);
        }
        ClampAll(e);
        break;
      }
      case 10: {
        int v2 = pe[2], v3 = pe[3];
        Set(e, 0, (v0 * v3) >> 8, v0); Set(e, 1, (v1 * v3) >> 8, v1); Set(e, 2, (v2 * v3) >> 8, v2); Set(e, 3, pe[4], pe[5]);
        break;
      }
      case 12: {
        int v2 = pe[2], v3 = pe[3], v4 = pe[4], v5 = pe[5], v6 = pe[6], v7 = pe[7];
        if (v1 + v3 + v5 >= v0 + v2 + v4) {
          Set(e, 0, v0, v1); Set(e, 1, v2, v3); Set(e, 2, v4, v5); Set(e, 3, v6, v7);
        } else {
          BlueContract(e, 0, v1, v3, v5, v7);
          BlueContract(e, 1, v0, v2, v4, v6);
        }
        break;
      }
      case 13: {
        int v2 = pe[2], v3 = pe[3], v4 = pe[4], v5 = pe[5], v6 = pe[6], v7 = pe[7];
        _BitTransferSigned(ref v1, ref v0);
        _BitTransferSigned(ref v3, ref v2);
        _BitTransferSigned(ref v5, ref v4);
        _BitTransferSigned(ref v7, ref v6);
        if (v1 + v3 + v5 >= 0) {
          Set(e, 0, v0, v0 + v1); Set(e, 1, v2, v2 + v3); Set(e, 2, v4, v4 + v5); Set(e, 3, v6, v6 + v7);
        } else {
          BlueContract(e, 0, v0 + v1, v2 + v3, v4 + v5, v6 + v7);
          BlueContract(e, 1, v0, v2, v4, v6);
        }
        ClampAll(e);
        break;
      }
      case 2: {
        int y0, y1;
        if (v1 >= v0) {
          y0 = v0 << 4;
          y1 = v1 << 4;
        } else {
          y0 = (v1 << 4) + 8;
          y1 = (v0 << 4) - 8;
        }
        Set(e, 0, y0, y1); Set(e, 1, y0, y1); Set(e, 2, y0, y1); Set(e, 3, 0x780, 0x780);
        break;
      }
      case 3: {
        int y0, d;
        if ((v0 & 0x80) != 0) {
          y0 = ((v1 & 0xE0) << 4) | ((v0 & 0x7F) << 2);
          d = (v1 & 0x1F) << 2;
        } else {
          y0 = ((v1 & 0xF0) << 4) | ((v0 & 0x7F) << 1);
          d = (v1 & 0x0F) << 1;
        }
        var y1 = Math.Min(y0 + d, 0xFFF);
        Set(e, 0, y0, y1); Set(e, 1, y0, y1); Set(e, 2, y0, y1); Set(e, 3, 0x780, 0x780);
        break;
      }
      case 7: {
        int v2 = pe[2], v3 = pe[3];
        var modeValue = ((v0 & 0xC0) >> 6) | ((v1 & 0x80) >> 5) | ((v2 & 0x80) >> 4);
        int majorComponent, mode;
        if ((modeValue & 0xC) != 0xC) {
          majorComponent = modeValue >> 2;
          mode = modeValue & 3;
        } else if (modeValue != 0xF) {
          majorComponent = modeValue & 3;
          mode = 4;
        } else {
          majorComponent = 0;
          mode = 5;
        }

        var red = v0 & 0x3F;
        var green = v1 & 0x1F;
        var blue = v2 & 0x1F;
        var scale = v3 & 0x1F;
        int x0 = (v1 >> 6) & 1, x1 = (v1 >> 5) & 1, x2 = (v2 >> 6) & 1, x3 = (v2 >> 5) & 1;
        int x4 = (v3 >> 7) & 1, x5 = (v3 >> 6) & 1, x6 = (v3 >> 5) & 1;
        var ohm = 1 << mode;
        if ((ohm & 0x30) != 0) green |= x0 << 6;
        if ((ohm & 0x3A) != 0) green |= x1 << 5;
        if ((ohm & 0x30) != 0) blue |= x2 << 6;
        if ((ohm & 0x3A) != 0) blue |= x3 << 5;
        if ((ohm & 0x3D) != 0) scale |= x6 << 5;
        if ((ohm & 0x2D) != 0) scale |= x5 << 6;
        if ((ohm & 0x04) != 0) scale |= x4 << 7;
        if ((ohm & 0x3B) != 0) red |= x4 << 6;
        if ((ohm & 0x04) != 0) red |= x3 << 6;
        if ((ohm & 0x10) != 0) red |= x5 << 7;
        if ((ohm & 0x0F) != 0) red |= x2 << 7;
        if ((ohm & 0x05) != 0) red |= x1 << 8;
        if ((ohm & 0x0A) != 0) red |= x0 << 8;
        if ((ohm & 0x05) != 0) red |= x0 << 9;
        if ((ohm & 0x02) != 0) red |= x6 << 9;
        if ((ohm & 0x01) != 0) red |= x3 << 10;
        if ((ohm & 0x02) != 0) red |= x5 << 10;

        ReadOnlySpan<int> shifts = [1, 1, 2, 3, 4, 5];
        var shamt = shifts[mode];
        red <<= shamt;
        green <<= shamt;
        blue <<= shamt;
        scale <<= shamt;
        if (mode != 5) {
          green = red - green;
          blue = red - blue;
        }
        if (majorComponent == 1)
          (red, green) = (green, red);
        if (majorComponent == 2)
          (red, blue) = (blue, red);

        Set(e, 0, Math.Clamp(red - scale, 0, 0xFFF), Math.Clamp(red, 0, 0xFFF));
        Set(e, 1, Math.Clamp(green - scale, 0, 0xFFF), Math.Clamp(green, 0, 0xFFF));
        Set(e, 2, Math.Clamp(blue - scale, 0, 0xFFF), Math.Clamp(blue, 0, 0xFFF));
        Set(e, 3, 0x780, 0x780);
        break;
      }
      case 11 or 14 or 15: {
        int v2 = pe[2], v3 = pe[3], v4 = pe[4], v5 = pe[5];
        var majorComponent = ((v4 & 0x80) >> 7) | ((v5 & 0x80) >> 6);
        Set(e, 3, 0x780, 0x780);
        if (majorComponent == 3) {
          Set(e, 0, v0 << 4, v1 << 4);
          Set(e, 1, v2 << 4, v3 << 4);
          Set(e, 2, (v4 & 0x7F) << 5, (v5 & 0x7F) << 5);
        } else {
          var mode = ((v1 & 0x80) >> 7) | ((v2 & 0x80) >> 6) | ((v3 & 0x80) >> 5);
          var va = v0 | ((v1 & 0x40) << 2);
          var vb0 = v2 & 0x3F;
          var vb1 = v3 & 0x3F;
          var vc = v1 & 0x3F;
          ReadOnlySpan<int> dBits = [7, 6, 7, 6, 5, 6, 5, 6];
          var vd0 = _SignExtend(v4 & 0x7F, dBits[mode]);
          var vd1 = _SignExtend(v5 & 0x7F, dBits[mode]);
          int x0 = (v2 >> 6) & 1, x1 = (v3 >> 6) & 1, x2 = (v4 >> 6) & 1, x3 = (v5 >> 6) & 1, x4 = (v4 >> 5) & 1, x5 = (v5 >> 5) & 1;
          var ohm = 1 << mode;
          if ((ohm & 0xA4) != 0) va |= x0 << 9;
          if ((ohm & 0x08) != 0) va |= x2 << 9;
          if ((ohm & 0x50) != 0) va |= x4 << 9;
          if ((ohm & 0x50) != 0) va |= x5 << 10;
          if ((ohm & 0xA0) != 0) va |= x1 << 10;
          if ((ohm & 0xC0) != 0) va |= x2 << 11;
          if ((ohm & 0x04) != 0) vc |= x1 << 6;
          if ((ohm & 0xE8) != 0) vc |= x3 << 6;
          if ((ohm & 0x20) != 0) vc |= x2 << 7;
          if ((ohm & 0x5B) != 0) vb0 |= x0 << 6;
          if ((ohm & 0x5B) != 0) vb1 |= x1 << 6;
          if ((ohm & 0x12) != 0) vb0 |= x2 << 7;
          if ((ohm & 0x12) != 0) vb1 |= x3 << 7;
          var shamt = (mode >> 1) ^ 3;
          va = (int)((uint)va << shamt);
          vb0 = (int)((uint)vb0 << shamt);
          vb1 = (int)((uint)vb1 << shamt);
          vc = (int)((uint)vc << shamt);
          vd0 = (int)((uint)vd0 << shamt);
          vd1 = (int)((uint)vd1 << shamt);

          int e1r = Math.Clamp(va, 0, 0xFFF), e1g = Math.Clamp(va - vb0, 0, 0xFFF), e1b = Math.Clamp(va - vb1, 0, 0xFFF);
          int e0r = Math.Clamp(va - vc, 0, 0xFFF), e0g = Math.Clamp(va - vb0 - vc - vd0, 0, 0xFFF), e0b = Math.Clamp(va - vb1 - vc - vd1, 0, 0xFFF);
          if (majorComponent == 1) {
            (e0r, e0g) = (e0g, e0r);
            (e1r, e1g) = (e1g, e1r);
          } else if (majorComponent == 2) {
            (e0r, e0b) = (e0b, e0r);
            (e1r, e1b) = (e1b, e1r);
          }
          Set(e, 0, e0r, e1r); Set(e, 1, e0g, e1g); Set(e, 2, e0b, e1b);
        }

        if (cem == 14)
          Set(e, 3, pe[6], pe[7]);
        else if (cem == 15) {
          int v6 = pe[6], v7 = pe[7];
          var mode = ((v6 >> 7) & 1) | ((v7 >> 6) & 2);
          v6 &= 0x7F;
          v7 &= 0x7F;
          if (mode == 3)
            Set(e, 3, v6 << 5, v7 << 5);
          else {
            v6 |= (v7 << (mode + 1)) & 0x780;
            v7 &= 0x3F >> mode;
            v7 ^= 0x20 >> mode;
            v7 -= 0x20 >> mode;
            v6 = (int)((uint)v6 << (4 - mode));
            v7 = (int)((uint)v7 << (4 - mode));
            v7 += v6;
            Set(e, 3, v6, Math.Clamp(v7, 0, 0xFFF));
          }
        }
        break;
      }
    }
  }

  private static int _WeightInterpolate(int l, int h, int w) => (l * (64 - w) + h * w + 32) >> 6;

  /// <summary><c>qlog16_to_half</c>: ASTC's logarithmic HDR interpolant to an FP16 bit pattern.</summary>
  private static ushort _QLog16ToHalf(int k) {
    var e = (k & 0xF800) >> 11;
    var m = k & 0x7FF;
    var mt = m < 512 ? 3 * m : m >= 1536 ? 5 * m - 2048 : 4 * m - 512;
    return (ushort)((e << 10) + (mt >> 3));
  }

  /// <summary><c>float_to_half</c> with round-toward-zero, as ASTC's weight application requires (18.19).</summary>
  private static ushort _FloatToHalfTowardZero(float value) {
    var i = BitConverter.SingleToInt32Bits(value);
    int flM = i & 0x7FFFFF, flE = (i >> 23) & 0xFF, s = (i >> 31) & 1;
    int e = 0, m = 0;
    if (flE == 0xFF) {
      e = 31;
      if (flM != 0)
        m = 1;
    } else if (flE != 0) {
      var newExp = flE - 127;
      if (newExp > 15)
        e = 31;
      else if (newExp < -14)
        m = (int)MathF.Truncate((1 << 24) * MathF.Abs(value));
      else {
        e = newExp + 15;
        m = (int)MathF.Truncate(flM * (1.0f / (1 << 13)));
      }
    }

    if (m == 1024) {
      ++e;
      m = 0;
    }

    return (ushort)((s << 15) | (e << 10) | m);
  }

  private static bool _Decode(LogicalBlock log, Span<byte> rgba8, Span<ushort> halves, int bw, int bh, DecodeMode mode) {
    var pixels = bw * bh;
    if (log.SolidLdr) {
      if (mode == DecodeMode.Hdr16) {
        Span<ushort> h = stackalloc ushort[4];
        for (var c = 0; c < 4; ++c)
          h[c] = log.Solid[c] == 0xFFFF ? (ushort)0x3C00 : _FloatToHalfTowardZero(log.Solid[c] * (1.0f / 65536.0f));
        for (var i = 0; i < pixels; ++i)
          h.CopyTo(halves[(i * 4)..]);
      } else
        for (var i = 0; i < pixels; ++i)
          for (var c = 0; c < 4; ++c)
            rgba8[i * 4 + c] = (byte)(log.Solid[c] >> 8);
      return true;
    }

    if (log.SolidHdr) {
      if (mode != DecodeMode.Hdr16)
        return false;
      for (var i = 0; i < pixels; ++i)
        for (var c = 0; c < 4; ++c)
          halves[i * 4 + c] = log.Solid[c];
      return true;
    }

    if (log.GridWidth < 2 || log.GridHeight < 2 || log.GridWidth > bw || log.GridHeight > bh)
      return false;
    if (log.Partitions is < 1 or > 4 || (log.DualPlane && log.Partitions > 3) || (log.Partitions == 1 && log.PartitionId > 0))
      return false;

    var endpointLevels = BasisUastcTables.Levels(log.EndpointRange);
    var weightLevels = BasisUastcTables.Levels(log.WeightRange);

    Span<bool> isLdr = stackalloc bool[4];
    var totalCemValues = 0;
    for (var i = 0; i < log.Partitions; ++i) {
      totalCemValues += _CemValues(log.Cems[i]);
      isLdr[i] = _IsCemLdr(log.Cems[i]);
    }

    Span<byte> endpoints = stackalloc byte[_MAX_ENDPOINT_VALS];
    var unquant = BasisUastcTables.Unquant[log.EndpointRange];
    for (var i = 0; i < totalCemValues; ++i) {
      if (log.Endpoints[i] >= endpointLevels)
        return false;
      endpoints[i] = unquant[log.Endpoints[i]];
    }

    Span<byte> grid = stackalloc byte[2 * 144];
    var totalWeights = (log.DualPlane ? 2 : 1) * log.GridWidth * log.GridHeight;
    for (var i = 0; i < totalWeights; ++i) {
      if (log.Weights[i] >= weightLevels)
        return false;
      var plane = log.DualPlane ? i & 1 : 0;
      var index = log.DualPlane ? i >> 1 : i;
      grid[plane * 144 + index] = (byte)_DequantWeight(log.Weights[i], log.WeightRange);
    }

    Span<byte> upsampled = stackalloc byte[2 * 144];
    _Upsample(bw, bh, log.GridWidth, log.GridHeight, grid[..144], upsampled[..144]);
    if (log.DualPlane)
      _Upsample(bw, bh, log.GridWidth, log.GridHeight, grid[144..], upsampled[144..]);

    Span<int> ends = stackalloc int[4 * 8];
    var valueIndex = 0;
    for (var s = 0; s < log.Partitions; ++s) {
      _DecodeEndpoint(log.Cems[s], ends.Slice(s * 8, 8), endpoints[valueIndex..]);
      valueIndex += _CemValues(log.Cems[s]);
    }

    var smallBlock = pixels < 31;
    var ccs = log.DualPlane ? log.Ccs : -1;
    var success = true;

    for (var y = 0; y < bh; ++y)
    for (var x = 0; x < bw; ++x) {
      var p = x + y * bw;
      var subset = log.Partitions > 1 ? TexelPartition(log.PartitionId, x, y, log.Partitions, smallBlock) : 0;
      var e = ends.Slice(subset * 8, 8);

      if (mode == DecodeMode.Hdr16) {
        for (var c = 0; c < 4; ++c) {
          var w = upsampled[(c == ccs ? 144 : 0) + p];
          ushort o;
          if (isLdr[subset] || (log.Cems[subset] == _CEM_HDR_RGB_LDR_ALPHA && c == 3)) {
            int le = e[c * 2], he = e[c * 2 + 1];
            le = (le << 8) | le;
            he = (he << 8) | he;
            var k = _WeightInterpolate(le, he, w);
            o = k == 0xFFFF ? (ushort)0x3C00 : _FloatToHalfTowardZero(k * (1.0f / 65536.0f));
          } else {
            var k = _WeightInterpolate(e[c * 2] << 4, e[c * 2 + 1] << 4, w);
            o = _QLog16ToHalf(k);
            if (_IsHalfInfOrNan(o))
              o = 0x7BFF;
          }
          halves[p * 4 + c] = o;
        }
        continue;
      }

      if (!isLdr[subset]) {
        rgba8[p * 4] = 0xFF;
        rgba8[p * 4 + 1] = 0x00;
        rgba8[p * 4 + 2] = 0xFF;
        rgba8[p * 4 + 3] = 0xFF;
        success = false;
        continue;
      }

      for (var c = 0; c < 4; ++c) {
        var w = upsampled[(c == ccs ? 144 : 0) + p];
        int le = e[c * 2], he = e[c * 2 + 1];
        if (mode == DecodeMode.Srgb8) {
          le = (le << 8) | 0x80;
          he = (he << 8) | 0x80;
        } else {
          le = (le << 8) | le;
          he = (he << 8) | he;
        }
        rgba8[p * 4 + c] = (byte)(_WeightInterpolate(le, he, w) >> 8);
      }
    }

    return success;
  }
}
