using System;
using System.IO;
using static FileFormat.Basis.BasisUastcTables;

namespace FileFormat.Basis;

/// <summary>Decodes UASTC LDR 4x4 blocks — Basis Universal's 128-bit universal block format — to RGBA8.</summary>
/// <remarks>
/// A port of <c>unpack_uastc</c> from basis_universal's <c>transcoder/basisu_transcoder.cpp</c>
/// (v2.50.0, Apache-2.0): first the block's bits are taken apart into an ASTC-shaped description
/// (mode, partition, BISE-coded endpoints and weights), then the endpoints are unquantised and
/// interpolated exactly as ASTC does. The transcoding hints a block carries for BC1 and ETC1 are
/// skipped here: they change what a transcode to those formats produces, not the picture the block
/// itself holds. basisu decodes to RGBA32 in linear mode (<c>srgb = false</c>), which is the default.
/// </remarks>
internal static class BasisUastcDecoder {

  /// <summary>The decoded shape of one UASTC block, before its endpoints are unquantised.</summary>
  internal struct Unpacked {
    public int Mode;
    public int CommonPattern;
    public byte SolidR, SolidG, SolidB, SolidA;
    public int Subsets;
    public int PartitionSeed;
    public int Cem;
    public int Ccs;
    public bool DualPlane;
    public int WeightRange;
  }

  /// <summary>Decodes one 16-byte block into 16 RGBA pixels (64 bytes, raster order).</summary>
  /// <returns><c>false</c> when the block names a mode or pattern UASTC does not define.</returns>
  public static bool DecodeBlock(ReadOnlySpan<byte> block16, Span<byte> rgba64, bool srgb = false) {
    if (block16.Length < 16)
      throw new ArgumentException("A UASTC block is 16 bytes.", nameof(block16));
    if (rgba64.Length < 64)
      throw new ArgumentException("Room for 16 RGBA pixels is needed.", nameof(rgba64));

    Span<byte> endpoints = stackalloc byte[18];
    Span<byte> weights = stackalloc byte[64];
    if (!TryUnpack(block16, out var unpacked, endpoints, weights))
      return false;

    Expand(unpacked, endpoints, weights, rgba64, srgb);
    return true;
  }

  /// <summary>Decodes a slice of blocks, row-major, into a <paramref name="width"/> x <paramref name="height"/> RGBA picture.</summary>
  /// <exception cref="InvalidDataException">The data is short or a block is not valid UASTC.</exception>
  public static void DecodeImage(ReadOnlySpan<byte> blocks, int width, int height, Span<byte> rgba, bool srgb = false) {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;
    var needed = (long)blocksX * blocksY * 16;
    if (blocks.Length < needed)
      throw new InvalidDataException($"UASTC slice holds {blocks.Length} bytes where {needed} are needed for {width}x{height}.");
    if (rgba.Length < (long)width * height * 4)
      throw new ArgumentException("The output is too small for the picture.", nameof(rgba));

    Span<byte> pixels = stackalloc byte[64];
    for (var by = 0; by < blocksY; ++by)
    for (var bx = 0; bx < blocksX; ++bx) {
      var index = by * blocksX + bx;
      if (!DecodeBlock(blocks.Slice(index * 16, 16), pixels, srgb))
        throw new InvalidDataException($"UASTC block {index} ({bx},{by}) is not a valid block.");

      var rows = Math.Min(4, height - by * 4);
      var columns = Math.Min(4, width - bx * 4);
      for (var y = 0; y < rows; ++y)
        pixels.Slice(y * 16, columns * 4).CopyTo(rgba[((((by * 4 + y) * width) + bx * 4) * 4)..]);
    }
  }

  /// <summary>Takes one block apart (the first overload of upstream's <c>unpack_uastc</c>, without hints).</summary>
  /// <param name="block">The 16 bytes.</param>
  /// <param name="unpacked">Mode, partition and plane layout.</param>
  /// <param name="endpoints">18 BISE-coded endpoint values, in RR GG BB AA order per subset.</param>
  /// <param name="weights">64 weight values, plane-interleaved for dual-plane modes.</param>
  internal static bool TryUnpack(ReadOnlySpan<byte> block, out Unpacked unpacked, Span<byte> endpoints, Span<byte> weights) {
    unpacked = default;
    var mode = HuffModes[block[0] & 127];
    if (mode >= TotalModes)
      return false;

    unpacked.Mode = mode;
    var bitOffset = (int)ModeHuffCodes[mode * 2 + 1];

    if (mode == SolidColorMode) {
      unpacked.SolidR = (byte)_ReadBits(block, ref bitOffset, 8);
      unpacked.SolidG = (byte)_ReadBits(block, ref bitOffset, 8);
      unpacked.SolidB = (byte)_ReadBits(block, ref bitOffset, 8);
      unpacked.SolidA = (byte)_ReadBits(block, ref bitOffset, 8);
      return true;
    }

    bitOffset += ModeTotalHintBits[mode];

    var subsets = 1;
    switch (mode) {
      case 2 or 4 or 7 or 9 or 16:
        unpacked.CommonPattern = _ReadBits(block, ref bitOffset, 5);
        subsets = 2;
        break;
      case 3:
        unpacked.CommonPattern = _ReadBits(block, ref bitOffset, 4);
        subsets = 3;
        break;
    }

    var partitionSeed = 0;
    switch (mode) {
      case 2 or 4 or 9 or 16:
        if (unpacked.CommonPattern >= TotalCommonPartitions2)
          return false;
        partitionSeed = CommonPartitions2AstcSeed[unpacked.CommonPattern];
        break;
      case 3:
        if (unpacked.CommonPattern >= TotalCommonPartitions3)
          return false;
        partitionSeed = CommonPartitions3AstcSeed[unpacked.CommonPattern];
        break;
      case 7:
        if (unpacked.CommonPattern >= TotalBc73Astc2CommonPartitions)
          return false;
        partitionSeed = Bc73Astc2AstcSeed[unpacked.CommonPattern];
        break;
    }

    var totalPlanes = 1;
    switch (mode) {
      case 6 or 11 or 13:
        unpacked.Ccs = _ReadBits(block, ref bitOffset, 2);
        totalPlanes = 2;
        break;
      case 17:
        unpacked.Ccs = 3;
        totalPlanes = 2;
        break;
    }

    unpacked.DualPlane = totalPlanes == 2;
    unpacked.Subsets = subsets;
    unpacked.PartitionSeed = partitionSeed;
    unpacked.WeightRange = ModeWeightRanges[mode];
    unpacked.Cem = ModeCem[mode];

    var totalComps = ModeComps[mode];
    var weightBits = ModeWeightBits[mode];
    var totalValues = totalComps * 2 * subsets;
    var endpointRange = ModeEndpointRanges[mode];

    var epBits = BiseRanges[endpointRange * 3];
    var epTrits = BiseRanges[endpointRange * 3 + 1];
    var epQuints = BiseRanges[endpointRange * 3 + 2];

    // The trits or quints of the endpoints come first, bundled five trits to 8 bits or three quints
    // to 7 bits, the last bundle cut to what it holds; then each value's plain low bits.
    var totalTqs = 0;
    var bundleSize = 0;
    var multiplier = 0;
    if (epTrits != 0) {
      totalTqs = (totalValues + 4) / 5;
      bundleSize = 5;
      multiplier = 3;
    } else if (epQuints != 0) {
      totalTqs = (totalValues + 2) / 3;
      bundleSize = 3;
      multiplier = 5;
    }

    Span<int> tqValues = stackalloc int[8];
    for (var i = 0; i < totalTqs; ++i) {
      var numBits = epTrits != 0 ? 8 : 7;
      if (i == totalTqs - 1) {
        var remaining = totalValues - (totalTqs - 1) * bundleSize;
        if (epTrits != 0)
          numBits = remaining switch { 1 => 2, 2 => 4, 3 => 5, 4 => 7, _ => numBits };
        else if (epQuints != 0)
          numBits = remaining switch { 1 => 3, 2 => 5, _ => numBits };
      }

      tqValues[i] = _ReadBits(block, ref bitOffset, numBits);
    }

    var accumulator = 0;
    var accumulatorRemaining = 0;
    var nextTq = 0;
    for (var i = 0; i < totalValues; ++i) {
      var value = _ReadBits(block, ref bitOffset, epBits);
      if (totalTqs != 0) {
        if (accumulatorRemaining == 0) {
          accumulator = tqValues[nextTq++];
          accumulatorRemaining = bundleSize;
        }

        var v = accumulator % multiplier;
        accumulator /= multiplier;
        --accumulatorRemaining;
        value |= v << epBits;
      }

      endpoints[i] = (byte)value;
    }

    var anchors = AnchorIndices(subsets, mode, unpacked.CommonPattern, out _);
    var anchorMask = (1 << (weightBits - 1)) - 1;
    var mask = (1 << weightBits) - 1;

    if (mode == 18) {
      // The only mode with more than 64 weight bits.
      for (var i = 0; i < 16; ++i)
        weights[i] = (byte)_ReadBits(block, ref bitOffset, i != 0 ? weightBits : weightBits - 1);
    } else if (totalPlanes == 2) {
      // Dual-plane modes have one subset, and the first texel's two weights are its anchors.
      weights[0] = (byte)(_ReadBits(block, ref bitOffset, weightBits - 1) & anchorMask);
      weights[1] = (byte)(_ReadBits(block, ref bitOffset, weightBits - 1) & anchorMask);
      for (var i = 2; i < 32; ++i)
        weights[i] = (byte)(_ReadBits(block, ref bitOffset, weightBits) & mask);
    } else {
      int a0 = anchors[0], a1 = anchors[1], a2 = anchors[2];
      for (var i = 0; i < 16; ++i)
        weights[i] = i == a0 || i == a1 || i == a2
          ? (byte)_ReadBits(block, ref bitOffset, weightBits - 1)
          : (byte)_ReadBits(block, ref bitOffset, weightBits);
    }

    return bitOffset <= 128;
  }

  /// <summary><c>get_anchor_indices</c>: the texel of each subset whose weight drops its top bit, and the partition pattern.</summary>
  internal static ReadOnlySpan<byte> AnchorIndices(int subsets, int mode, int commonPattern, out ReadOnlySpan<byte> pattern) {
    if (subsets < 2) {
      pattern = _ZeroPattern;
      return _ZeroPattern;
    }

    if (subsets == 3) {
      pattern = Patterns3.Slice(commonPattern * 16, 16);
      return Pattern3Anchors.Slice(commonPattern * 3, 3);
    }

    if (mode == 7) {
      pattern = Bc73Astc2Patterns2.Slice(commonPattern * 16, 16);
      return Bc73Astc2Patterns2Anchors.Slice(commonPattern * 3, 3);
    }

    pattern = Patterns2.Slice(commonPattern * 16, 16);
    return Pattern2Anchors.Slice(commonPattern * 3, 3);
  }

  private static ReadOnlySpan<byte> _ZeroPattern => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

  /// <summary>The second overload of upstream's <c>unpack_uastc</c>: endpoints and weights to pixels.</summary>
  internal static void Expand(in Unpacked unpacked, ReadOnlySpan<byte> endpoints, ReadOnlySpan<byte> weights, Span<byte> pixels, bool srgb) {
    var mode = unpacked.Mode;
    if (mode == SolidColorMode) {
      for (var i = 0; i < 16; ++i) {
        pixels[i * 4] = unpacked.SolidR;
        pixels[i * 4 + 1] = unpacked.SolidG;
        pixels[i * 4 + 2] = unpacked.SolidB;
        pixels[i * 4 + 3] = unpacked.SolidA;
      }

      return;
    }

    var totalSubsets = ModeSubsets[mode];
    var totalComps = Math.Min(4, (int)ModeComps[mode]);
    var endpointRange = ModeEndpointRanges[mode];
    var totalPlanes = ModePlanes[mode];
    var weightBits = ModeWeightBits[mode];
    var weightLevels = 1 << weightBits;
    var unquant = Unquant[endpointRange];

    // endpoints[subset][low/high][component]
    Span<byte> ends = stackalloc byte[3 * 2 * 4];
    for (var s = 0; s < totalSubsets; ++s) {
      var baseIndex = s * totalComps * 2;
      if (totalComps == 2) {
        var ll = unquant[endpoints[baseIndex]];
        var lh = unquant[endpoints[baseIndex + 1]];
        var al = unquant[endpoints[baseIndex + 2]];
        var ah = unquant[endpoints[baseIndex + 3]];
        _Set(ends, s, 0, ll, ll, ll, al);
        _Set(ends, s, 1, lh, lh, lh, ah);
      } else {
        for (var c = 0; c < totalComps; ++c) {
          ends[(s * 2) * 4 + c] = unquant[endpoints[baseIndex + c * 2]];
          ends[(s * 2 + 1) * 4 + c] = unquant[endpoints[baseIndex + c * 2 + 1]];
        }

        for (var c = totalComps; c < 4; ++c) {
          ends[(s * 2) * 4 + c] = 255;
          ends[(s * 2 + 1) * 4 + c] = 255;
        }
      }
    }

    // block_colors[subset][level][component]
    Span<byte> colors = stackalloc byte[3 * 32 * 4];
    var table = WeightTable(weightBits);
    for (var s = 0; s < totalSubsets; ++s)
    for (var level = 0; level < weightLevels; ++level) {
      var o = (s * 32 + level) * 4;
      if (totalComps == 2) {
        var lc = (byte)Interpolate(ends[(s * 2) * 4], ends[(s * 2 + 1) * 4], table[level], srgb);
        var ac = (byte)Interpolate(ends[(s * 2) * 4 + 3], ends[(s * 2 + 1) * 4 + 3], table[level], srgb);
        colors[o] = lc;
        colors[o + 1] = lc;
        colors[o + 2] = lc;
        colors[o + 3] = ac;
      } else {
        int c;
        for (c = 0; c < totalComps; ++c)
          colors[o + c] = (byte)Interpolate(ends[(s * 2) * 4 + c], ends[(s * 2 + 1) * 4 + c], table[level], srgb);
        for (; c < 4; ++c)
          colors[o + c] = 255;
      }
    }

    AnchorIndices(totalSubsets, mode, unpacked.CommonPattern, out var pattern);

    if (totalPlanes == 1) {
      for (var i = 0; i < 16; ++i) {
        var weight = weights[i] & (weightLevels - 1);
        colors.Slice((pattern[i] * 32 + weight) * 4, 4).CopyTo(pixels[(i * 4)..]);
      }

      return;
    }

    for (var i = 0; i < 16; ++i) {
      var w0 = weights[i * 2] & (weightLevels - 1);
      var w1 = weights[i * 2 + 1] & (weightLevels - 1);
      for (var c = 0; c < 4; ++c)
        pixels[i * 4 + c] = c == unpacked.Ccs ? colors[w1 * 4 + c] : colors[w0 * 4 + c];
    }
  }

  private static void _Set(Span<byte> ends, int subset, int side, byte r, byte g, byte b, byte a) {
    var o = (subset * 2 + side) * 4;
    ends[o] = r;
    ends[o + 1] = g;
    ends[o + 2] = b;
    ends[o + 3] = a;
  }

  /// <summary>Reads <paramref name="count"/> (0..9) bits LSB-first, as <c>read_bits1_to_9</c> does.</summary>
  private static int _ReadBits(ReadOnlySpan<byte> block, ref int bitOffset, int count) {
    if (count == 0)
      return 0;

    var value = 0;
    for (var i = 0; i < count; ++i) {
      var position = bitOffset + i;
      if (position < 128)
        value |= ((block[position >> 3] >> (position & 7)) & 1) << i;
    }

    bitOffset += count;
    return value;
  }
}
