using System;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// <c>frame_header()</c> of RFC 9924, 5.3.5 to 5.3.8, with the variables the tile layout derives from it.
/// </summary>
/// <remarks>
/// Every frame restates all of this, which is what lets an APV access unit be cut out of a stream and
/// decoded alone. The checks here are the ones FFmpeg's <c>cbs_apv_syntax_template.c</c> applies and
/// the RFC's own value ranges: a reserved <c>chroma_format_idc</c>, a bit depth outside 10 to 16, a
/// zero width, height or quantisation weight, and a reserved byte that is not zero.
/// </remarks>
internal sealed class ApvFrameHeader {

  /// <summary>MbWidth and MbHeight, RFC 9924, 4.2.</summary>
  internal const int MB_SIZE = 16;

  /// <summary>The size in bytes of <c>frame_info()</c>.</summary>
  internal const int FRAME_INFO_SIZE = 12;

  internal int ProfileIdc { get; init; }
  internal int LevelIdc { get; init; }
  internal int BandIdc { get; init; }
  internal int Width { get; init; }
  internal int Height { get; init; }
  internal int ChromaFormatIdc { get; init; }
  internal int BitDepth { get; init; }
  internal int CaptureTimeDistance { get; init; }

  internal bool ColorDescriptionPresent { get; init; }
  internal int ColorPrimaries { get; init; } = 2;
  internal int TransferCharacteristics { get; init; } = 2;
  internal int MatrixCoefficients { get; init; } = 2;
  internal bool FullRange { get; init; }

  internal bool UseQuantizationMatrix { get; init; }

  /// <summary>
  /// <c>QMatrix[c]</c> for each component, sixty-four weights in the order the bitstream carries them,
  /// which is raster order: row by row, left to right. Sixteen everywhere when none is coded.
  /// </summary>
  internal required byte[][] QuantizationMatrix { get; init; }

  internal int TileWidthInMbs { get; init; }
  internal int TileHeightInMbs { get; init; }
  internal bool TileSizePresentInFrameHeader { get; init; }

  /// <summary><c>tile_size_in_fh[i]</c>, or <c>null</c> when the header does not carry them.</summary>
  internal uint[]? TileSizesInFrameHeader { get; init; }

  /// <summary>NumComps, RFC 9924, Table 2.</summary>
  internal int ComponentCount => ComponentsOf(this.ChromaFormatIdc);

  /// <summary>log2(SubWidthC): one for 4:2:2, zero otherwise.</summary>
  internal int ChromaShift => this.ChromaFormatIdc == 2 ? 1 : 0;

  internal int WidthInMbs => (this.Width + MB_SIZE - 1) / MB_SIZE;
  internal int HeightInMbs => (this.Height + MB_SIZE - 1) / MB_SIZE;

  /// <summary>TileCols, RFC 9924, 5.3.8.</summary>
  internal int TileColumns => (this.WidthInMbs + this.TileWidthInMbs - 1) / this.TileWidthInMbs;

  /// <summary>TileRows, RFC 9924, 5.3.8.</summary>
  internal int TileRows => (this.HeightInMbs + this.TileHeightInMbs - 1) / this.TileHeightInMbs;

  internal int TileCount => this.TileColumns * this.TileRows;

  /// <summary>QpBdOffset, RFC 9924, 5.3.6.</summary>
  internal int QpBitDepthOffset => (this.BitDepth - 8) * 6;

  internal static int ComponentsOf(int chromaFormatIdc) => chromaFormatIdc switch {
    0 => 1,
    2 or 3 => 3,
    4 => 4,
    _ => throw new NotSupportedException(
      $"APV chroma_format_idc {chromaFormatIdc} is reserved by RFC 9924, Table 2; only 0 (4:0:0), 2 (4:2:2), 3 (4:4:4) and 4 (4:4:4:4) are defined."),
  };

  /// <summary>The luma column a tile column starts at, ColStarts[i] of RFC 9924, 5.3.8.</summary>
  internal int ColumnStart(int column) => Math.Min(column * this.TileWidthInMbs, this.WidthInMbs) * MB_SIZE;

  /// <summary>The luma row a tile row starts at, RowStarts[i] of RFC 9924, 5.3.8.</summary>
  internal int RowStart(int row) => Math.Min(row * this.TileHeightInMbs, this.HeightInMbs) * MB_SIZE;

  /// <summary>Reads <c>frame_header()</c> from the start of a frame PBU's payload.</summary>
  internal static ApvFrameHeader Parse(ref ApvBitReader bits) {
    var profile = (int)bits.Bits(8);
    var level = (int)bits.Bits(8);
    var band = (int)bits.Bits(3);
    var reserved5 = bits.Bits(5);
    var width = (int)bits.Bits(24);
    var height = (int)bits.Bits(24);
    var chroma = (int)bits.Bits(4);
    var bitDepth = (int)bits.Bits(4) + 8;
    var captureTimeDistance = (int)bits.Bits(8);
    var reservedInfo = bits.Bits(8);

    // 5.3.6 has a decoder ignore a PBU whose reserved bits are set, because they announce a syntax
    // this version does not describe. OpenAPV's 16C12 profiles use exactly that freedom: the top bit
    // of this byte switches on a companding curve RFC 9924 does not define.
    if (reserved5 != 0 || reservedInfo != 0)
      throw new NotSupportedException(
        $"This APV frame sets reserved_zero bits in frame_info() (0x{reserved5:X2}, 0x{reservedInfo:X2}), which RFC 9924, 5.3.6 reserves for a later "
        + "version and has decoders ignore. OpenAPV's 444-16C12 and 4444-16C12 profiles signal their companding this way; it is not part of RFC 9924 and is not decoded.");

    if (width == 0 || height == 0)
      throw new InvalidDataException($"An APV frame states a size of {width}x{height}; RFC 9924, 5.3.6 reserves zero.");

    var components = ComponentsOf(chroma);

    if (bitDepth is < 10 or > 16)
      throw new NotSupportedException(
        $"An APV frame states bit_depth_minus8 {bitDepth - 8}; RFC 9924, 5.3.6 allows 2 to 8 and reserves the rest.");

    if (chroma == 2 && (width & 1) != 0)
      throw new InvalidDataException($"An APV 4:2:2 frame states the odd width {width}; RFC 9924, 5.3.6 requires a multiple of 2.");

    if (bits.Bits(8) != 0)
      throw new NotSupportedException("This APV frame sets the reserved_zero_8bits after frame_info(), which RFC 9924, 5.3.5 reserves for a later version.");

    var colorDescription = bits.Bit() != 0;
    int primaries = 2, transfer = 2, matrix = 2;
    var fullRange = false;
    if (colorDescription) {
      primaries = (int)bits.Bits(8);
      transfer = (int)bits.Bits(8);
      matrix = (int)bits.Bits(8);
      fullRange = bits.Bit() != 0;
    }

    var useQuantizationMatrix = bits.Bit() != 0;
    var matrices = new byte[components][];
    for (var c = 0; c < components; ++c) {
      matrices[c] = new byte[64];
      for (var i = 0; i < 64; ++i) {
        var weight = useQuantizationMatrix ? (byte)bits.Bits(8) : (byte)16;
        if (weight == 0)
          throw new InvalidDataException($"APV q_matrix[{c}] entry {i} is zero, which RFC 9924, 5.3.7 reserves.");

        matrices[c][i] = weight;
      }
    }

    var tileWidth = (int)bits.Bits(20);
    var tileHeight = (int)bits.Bits(20);
    if (tileWidth == 0 || tileHeight == 0)
      throw new InvalidDataException($"An APV frame states a tile of {tileWidth}x{tileHeight} macroblocks; a tile cannot be empty.");

    var sizesPresent = bits.Bit() != 0;
    uint[]? sizes = null;
    if (sizesPresent) {
      // Bounded by the header's own bytes before anything is allocated: four bytes a tile.
      var columns = ((width + MB_SIZE - 1) / MB_SIZE + tileWidth - 1) / tileWidth;
      var rows = ((height + MB_SIZE - 1) / MB_SIZE + tileHeight - 1) / tileHeight;
      var tiles = (long)columns * rows;
      if (tiles * 32 > bits.Remaining)
        throw new InvalidDataException(
          $"An APV frame header promises {tiles} tile sizes and has {bits.Remaining / 8} bytes left to state them in.");

      sizes = new uint[(int)tiles];
      for (var i = 0; i < sizes.Length; ++i) {
        sizes[i] = bits.Bits(32);
        if (sizes[i] == 0)
          throw new InvalidDataException($"APV tile_size_in_fh[{i}] is zero, which RFC 9924, 5.3.8 reserves.");
      }
    }

    if (bits.Bits(8) != 0)
      throw new NotSupportedException("This APV frame sets the reserved_zero_8bits closing frame_header(), which RFC 9924, 5.3.5 reserves for a later version.");

    bits.AlignToByte();

    return new() {
      ProfileIdc = profile, LevelIdc = level, BandIdc = band,
      Width = width, Height = height, ChromaFormatIdc = chroma, BitDepth = bitDepth,
      CaptureTimeDistance = captureTimeDistance,
      ColorDescriptionPresent = colorDescription,
      ColorPrimaries = primaries, TransferCharacteristics = transfer, MatrixCoefficients = matrix, FullRange = fullRange,
      UseQuantizationMatrix = useQuantizationMatrix, QuantizationMatrix = matrices,
      TileWidthInMbs = tileWidth, TileHeightInMbs = tileHeight,
      TileSizePresentInFrameHeader = sizesPresent, TileSizesInFrameHeader = sizes,
    };
  }

  /// <summary>
  /// Refuses a header whose tile count could not possibly be backed by the bytes that follow it.
  /// </summary>
  /// <remarks>
  /// Every tile costs at least its four-byte <c>tile_size</c> and its tile header, so a frame stating
  /// more tiles than its payload has room for is refused before any per-tile state is allocated.
  /// </remarks>
  internal void RequireTilesFit(long payloadBytes) {
    var tiles = (long)this.TileColumns * this.TileRows;
    var minimumTileBytes = 4L + TileHeaderSize(this.ComponentCount) + this.ComponentCount;
    if (tiles * minimumTileBytes > payloadBytes)
      throw new InvalidDataException(
        $"An APV frame lays out {tiles} tiles, which need at least {tiles * minimumTileBytes} bytes; the frame holds {payloadBytes}.");
  }

  /// <summary>The size of <c>tile_header()</c>, RFC 9924, 5.3.13: fixed by the number of components.</summary>
  internal static int TileHeaderSize(int components) => 4 + components * 5 + 1;

  /// <summary>Writes <c>frame_header()</c>.</summary>
  internal void Write(ApvBitWriter bits) {
    bits.Bits((uint)this.ProfileIdc, 8);
    bits.Bits((uint)this.LevelIdc, 8);
    bits.Bits((uint)this.BandIdc, 3);
    bits.Bits(0, 5);
    bits.Bits((uint)this.Width, 24);
    bits.Bits((uint)this.Height, 24);
    bits.Bits((uint)this.ChromaFormatIdc, 4);
    bits.Bits((uint)(this.BitDepth - 8), 4);
    bits.Bits((uint)this.CaptureTimeDistance, 8);
    bits.Bits(0, 8);
    bits.Bits(0, 8);

    bits.Bit(this.ColorDescriptionPresent ? 1 : 0);
    if (this.ColorDescriptionPresent) {
      bits.Bits((uint)this.ColorPrimaries, 8);
      bits.Bits((uint)this.TransferCharacteristics, 8);
      bits.Bits((uint)this.MatrixCoefficients, 8);
      bits.Bit(this.FullRange ? 1 : 0);
    }

    bits.Bit(this.UseQuantizationMatrix ? 1 : 0);
    if (this.UseQuantizationMatrix)
      for (var c = 0; c < this.ComponentCount; ++c)
        for (var i = 0; i < 64; ++i)
          bits.Bits(this.QuantizationMatrix[c][i], 8);

    bits.Bits((uint)this.TileWidthInMbs, 20);
    bits.Bits((uint)this.TileHeightInMbs, 20);
    bits.Bit(this.TileSizePresentInFrameHeader ? 1 : 0);
    if (this.TileSizePresentInFrameHeader)
      foreach (var size in this.TileSizesInFrameHeader!)
        bits.Bits(size, 32);

    bits.Bits(0, 8);
    bits.AlignToByte();
  }
}
