using System;
using System.IO;

namespace FileFormat.Basis;

/// <summary>
/// Decodes Basis Universal ETC1S ("BasisLZ") data: the shared endpoint and selector codebooks, the
/// Huffman tables of the slice streams, and the slices themselves into RGBA pixels. Converted from
/// basis_universal's <c>basisu_lowlevel_etc1s_transcoder</c> (transcoder/basisu_transcoder.cpp:
/// <c>decode_palettes</c>, <c>decode_tables</c>, <c>transcode_slice</c> with its <c>cRGBA32</c> and
/// <c>cA32</c> outputs).
/// </summary>
/// <remarks>
/// The three byte blocks are laid out the same way in a <c>.basis</c> file and in a KTX2 file's BasisLZ
/// supercompression global data, so nothing here knows either container: the caller slices them out.
/// <para/>
/// An ETC1S block is an ETC1 block with both halves sharing one 5:5:5 base colour and one intensity
/// table. A slice stores, per block, an endpoint index (predicted from the left, upper or upper-left
/// block, or delta coded) and a selector index (literal, or a reference into a small move-to-front
/// history with run-length coding of repeats). Video P-frames add conditional replenishment: the
/// upper-left predictor then means "keep this block's indices from the previous frame".
/// <para/>
/// The old global selector codebook and the hybrid mode built on it are refused, as upstream does.
/// </remarks>
internal sealed class BasisEtc1sCodec {

  // basist::COLOR5_PAL0_PREV_HI / COLOR5_PAL1_PREV_HI: which of the three colour delta models codes a channel.
  private const int _COLOR5_PAL0_PREV_HI = 9;
  private const int _COLOR5_PAL1_PREV_HI = 21;

  /// <summary>basist::ENDPOINT_PRED_TOTAL_SYMBOLS: 4^4 predictor quadruples plus the repeat symbol.</summary>
  internal const int EndpointPredTotalSymbols = 4 * 4 * 4 * 4 + 1;

  /// <summary>basist::ENDPOINT_PRED_REPEAT_LAST_SYMBOL.</summary>
  internal const int EndpointPredRepeatLastSymbol = EndpointPredTotalSymbols - 1;

  /// <summary>basist::ENDPOINT_PRED_MIN_REPEAT_COUNT.</summary>
  internal const int EndpointPredMinRepeatCount = 3;

  /// <summary>basist::ENDPOINT_PRED_COUNT_VLC_BITS.</summary>
  internal const int EndpointPredCountVlcBits = 4;

  /// <summary>basist::CR_ENDPOINT_PRED_INDEX: upper-left in still images, conditional replenishment in video.</summary>
  internal const int CrEndpointPredIndex = 2;

  /// <summary>basist::NO_ENDPOINT_PRED_INDEX: the endpoint index is delta coded.</summary>
  internal const int NoEndpointPredIndex = 3;

  /// <summary>basist::MAX_SELECTOR_HISTORY_BUF_SIZE, the history size basisu's encoder writes.</summary>
  internal const int MaxSelectorHistoryBufSize = 64;

  /// <summary>basist::SELECTOR_HISTORY_BUF_RLE_COUNT_THRESH.</summary>
  internal const int SelectorHistoryBufRleCountThresh = 3;

  /// <summary>basist::SELECTOR_HISTORY_BUF_RLE_COUNT_BITS.</summary>
  internal const int SelectorHistoryBufRleCountBits = 6;

  /// <summary>basist::SELECTOR_HISTORY_BUF_RLE_COUNT_TOTAL.</summary>
  internal const int SelectorHistoryBufRleCountTotal = 1 << SelectorHistoryBufRleCountBits;

  /// <summary>The VLC chunk size of long selector runs (a literal 7 in <c>transcode_slice</c>).</summary>
  internal const int SelectorRleVlcBits = 7;

  /// <summary>
  /// basisu's <c>g_etc1_inten_tables</c> (<c>DECLARE_ETC1_INTEN_TABLE(g_etc1_inten_tables, 1)</c>): the
  /// ETC1 intensity modifiers, indexed [table][selector] with selector 0 the most negative.
  /// </summary>
  internal static ReadOnlySpan<short> IntenTables => [
    -8, -2, 2, 8,
    -17, -5, 5, 17,
    -29, -9, 9, 29,
    -42, -13, 13, 42,
    -60, -18, 18, 60,
    -80, -24, 24, 80,
    -106, -33, 33, 106,
    -183, -47, 47, 183
  ];

  // Endpoints: 5-bit R, G, B and the 3-bit intensity table index, four bytes per entry.
  private readonly byte[] _endpoints;

  // Selectors: four bytes per entry, byte y = row y with pixel x in bits 2x..2x+1 (upstream's m_selectors).
  private readonly byte[] _selectors;

  private readonly BasisEtc1sHuffmanTable _endpointPredModel;
  private readonly BasisEtc1sHuffmanTable _deltaEndpointModel;
  private readonly BasisEtc1sHuffmanTable _selectorModel;
  private readonly BasisEtc1sHuffmanTable _selectorHistoryBufRleModel;
  private readonly int _selectorHistoryBufSize;

  private BasisEtc1sCodec(byte[] endpoints, byte[] selectors, BasisEtc1sHuffmanTable endpointPredModel, BasisEtc1sHuffmanTable deltaEndpointModel,
    BasisEtc1sHuffmanTable selectorModel, BasisEtc1sHuffmanTable selectorHistoryBufRleModel, int selectorHistoryBufSize) {
    this._endpoints = endpoints;
    this._selectors = selectors;
    this._endpointPredModel = endpointPredModel;
    this._deltaEndpointModel = deltaEndpointModel;
    this._selectorModel = selectorModel;
    this._selectorHistoryBufRleModel = selectorHistoryBufRleModel;
    this._selectorHistoryBufSize = selectorHistoryBufSize;
  }

  /// <summary>The number of entries in the endpoint codebook.</summary>
  public int EndpointCount => this._endpoints.Length / 4;

  /// <summary>The number of entries in the selector codebook.</summary>
  public int SelectorCount => this._selectors.Length / 4;

  /// <summary>
  /// Decodes the shared codebooks and Huffman tables (from a <c>.basis</c> file or a KTX2 BasisLZ
  /// supercompression global data block).
  /// </summary>
  /// <param name="endpointCodebook">The compressed endpoint codebook.</param>
  /// <param name="endpointCount">The number of endpoints it holds (the container stores it).</param>
  /// <param name="selectorCodebook">The compressed selector codebook.</param>
  /// <param name="selectorCount">The number of selectors it holds.</param>
  /// <param name="tables">The compressed Huffman tables of the slice streams.</param>
  /// <exception cref="InvalidDataException">Any of the blocks is corrupt, truncated or uses an unsupported mode.</exception>
  public static BasisEtc1sCodec Decode(ReadOnlySpan<byte> endpointCodebook, int endpointCount, ReadOnlySpan<byte> selectorCodebook, int selectorCount, ReadOnlySpan<byte> tables) {
    // Both counts are 16-bit fields in either container, and a slice needs at least one of each.
    if (endpointCount < 1 || endpointCount > ushort.MaxValue)
      throw new InvalidDataException($"Basis ETC1S endpoint count {endpointCount} is out of range.");
    if (selectorCount < 1 || selectorCount > ushort.MaxValue)
      throw new InvalidDataException($"Basis ETC1S selector count {selectorCount} is out of range.");

    var endpoints = _DecodeEndpoints(endpointCodebook, endpointCount);
    var selectors = _DecodeSelectors(selectorCodebook, selectorCount);

    // decode_tables
    var reader = new BasisEtc1sBitReader(tables);
    var endpointPredModel = reader.ReadHuffmanTable();
    if (endpointPredModel.SymbolCount == 0)
      throw new InvalidDataException("Basis ETC1S tables lack the endpoint predictor model.");
    var deltaEndpointModel = reader.ReadHuffmanTable();
    if (deltaEndpointModel.SymbolCount == 0)
      throw new InvalidDataException("Basis ETC1S tables lack the endpoint delta model.");
    var selectorModel = reader.ReadHuffmanTable();
    if (selectorModel.SymbolCount == 0)
      throw new InvalidDataException("Basis ETC1S tables lack the selector model.");
    var selectorHistoryBufRleModel = reader.ReadHuffmanTable();
    if (selectorHistoryBufRleModel.SymbolCount == 0)
      throw new InvalidDataException("Basis ETC1S tables lack the selector run-length model.");

    var selectorHistoryBufSize = (int)reader.GetBits(13);
    if (selectorHistoryBufSize == 0)
      throw new InvalidDataException("Basis ETC1S tables declare an empty selector history buffer.");

    return new(endpoints, selectors, endpointPredModel, deltaEndpointModel, selectorModel, selectorHistoryBufRleModel, selectorHistoryBufSize);
  }

  // decode_palettes, endpoint half.
  private static byte[] _DecodeEndpoints(ReadOnlySpan<byte> data, int count) {
    var reader = new BasisEtc1sBitReader(data);
    var color5DeltaModel0 = reader.ReadHuffmanTable();
    var color5DeltaModel1 = reader.ReadHuffmanTable();
    var color5DeltaModel2 = reader.ReadHuffmanTable();
    var intenDeltaModel = reader.ReadHuffmanTable();
    if (!color5DeltaModel0.IsValid || !color5DeltaModel1.IsValid || !color5DeltaModel2.IsValid || !intenDeltaModel.IsValid)
      throw new InvalidDataException("Basis ETC1S endpoint codebook lacks one of its delta models.");

    var endpointsAreGrayscale = reader.GetBits(1) != 0;

    var endpoints = new byte[count * 4];
    Span<int> prevColor5 = [16, 16, 16];
    var prevInten = 0;

    for (var i = 0; i < count; ++i) {
      var intenDelta = reader.DecodeHuffman(intenDeltaModel);
      var inten = (intenDelta + prevInten) & 7;
      endpoints[i * 4 + 3] = (byte)inten;
      prevInten = inten;

      var channels = endpointsAreGrayscale ? 1 : 3;
      for (var c = 0; c < channels; ++c) {
        int delta;
        if (prevColor5[c] <= _COLOR5_PAL0_PREV_HI)
          delta = reader.DecodeHuffman(color5DeltaModel0);
        else if (prevColor5[c] <= _COLOR5_PAL1_PREV_HI)
          delta = reader.DecodeHuffman(color5DeltaModel1);
        else
          delta = reader.DecodeHuffman(color5DeltaModel2);

        var v = (prevColor5[c] + delta) & 31;
        endpoints[i * 4 + c] = (byte)v;
        prevColor5[c] = v;
      }

      if (endpointsAreGrayscale) {
        endpoints[i * 4 + 1] = endpoints[i * 4];
        endpoints[i * 4 + 2] = endpoints[i * 4];
      }
    }

    return endpoints;
  }

  // decode_palettes, selector half.
  private static byte[] _DecodeSelectors(ReadOnlySpan<byte> data, int count) {
    var reader = new BasisEtc1sBitReader(data);
    var selectors = new byte[count * 4];

    if (reader.GetBits(1) == 1)
      throw new InvalidDataException("Basis ETC1S global selector codebooks are not supported.");
    if (reader.GetBits(1) == 1)
      throw new InvalidDataException("Basis ETC1S hybrid global selector codebooks are not supported.");

    var usedRawEncoding = reader.GetBits(1) == 1;
    if (usedRawEncoding) {
      for (var i = 0; i < selectors.Length; ++i)
        selectors[i] = (byte)reader.GetBits(8);
      return selectors;
    }

    var deltaSelectorPalModel = reader.ReadHuffmanTable();
    if (count > 1 && !deltaSelectorPalModel.IsValid)
      throw new InvalidDataException("Basis ETC1S selector codebook lacks its delta model.");

    for (var j = 0; j < 4; ++j)
      selectors[j] = (byte)reader.GetBits(8);

    for (var i = 1; i < count; ++i)
      for (var j = 0; j < 4; ++j) {
        var deltaByte = reader.DecodeHuffman(deltaSelectorPalModel);
        selectors[i * 4 + j] = (byte)(deltaByte ^ selectors[(i - 1) * 4 + j]);
      }

    return selectors;
  }

  /// <summary>
  /// Decodes one slice into an RGBA buffer of <c>blocksX*4</c> by <c>blocksY*4</c> pixels (row stride
  /// <c>blocksX*16</c> bytes) — upstream's <c>transcode_slice</c> to <c>cRGBA32</c>, or to <c>cA32</c> for
  /// an alpha slice.
  /// </summary>
  /// <param name="sliceData">The compressed slice.</param>
  /// <param name="blocksX">The slice width in 4x4 blocks.</param>
  /// <param name="blocksY">The slice height in 4x4 blocks.</param>
  /// <param name="rgba">The destination; pixels beyond the slice's original size are the block padding.</param>
  /// <param name="alphaSlice">
  /// <see langword="false"/> writes R, G, B and A = 255. <see langword="true"/> writes only A, taken from
  /// the decoded green channel as basisu does for alpha slices. basisu's <c>cTFRGBA32</c> path decodes the
  /// alpha slice first and then the colour slice without touching A; here the colour slice writes
  /// A = 255, so decode the colour slice first and the alpha slice over it.
  /// </param>
  /// <param name="previousFrameIndices">
  /// <see langword="null"/> for anything but video. For video, the state the caller keeps per (mip level,
  /// colour-or-alpha) across frames: read by conditional-replenishment blocks and replaced with this
  /// frame's indices once the slice decoded.
  /// </param>
  /// <exception cref="InvalidDataException">The slice is corrupt or truncated, or is a P-frame without a previous frame.</exception>
  /// <exception cref="ArgumentException">The block counts are not positive or <paramref name="rgba"/> is too small.</exception>
  public void DecodeSlice(ReadOnlySpan<byte> sliceData, int blocksX, int blocksY, Span<byte> rgba, bool alphaSlice, BasisEtc1sFrameState? previousFrameIndices) {
    ArgumentOutOfRangeException.ThrowIfLessThan(blocksX, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(blocksY, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(blocksX, ushort.MaxValue);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(blocksY, ushort.MaxValue);
    var totalBlocks = (long)blocksX * blocksY;
    var stride = blocksX * 16;
    if (rgba.Length < totalBlocks * 64)
      throw new ArgumentException($"Destination holds {rgba.Length} bytes, the slice needs {totalBlocks * 64}.", nameof(rgba));

    var isVideo = previousFrameIndices != null;
    var hasPreviousFrame = isVideo && previousFrameIndices!.Matches(blocksX, blocksY);
    var previous = hasPreviousFrame ? previousFrameIndices!.Indices : ReadOnlySpan<uint>.Empty;
    var frameIndices = isVideo ? new uint[totalBlocks] : null;

    var endpointCount = this.EndpointCount;
    var selectorCount = this.SelectorCount;

    var reader = new BasisEtc1sBitReader(sliceData);
    var selectorHistoryBuf = new BasisEtc1sSelectorHistory(this._selectorHistoryBufSize);
    var curSelectorRleCount = 0U;

    // m_block_endpoint_preds[2][num_blocks_x]: the current and the previous block row.
    var predEndpointIndex = new ushort[2, blocksX];
    var predBits = new byte[2, blocksX];

    var curPredBits = 0;
    var prevEndpointPredSym = 0;
    var endpointPredRepeatCount = 0U;
    var prevEndpointIndex = 0;

    var selectorHistoryBufRleSymbolIndex = this._selectorHistoryBufSize + selectorCount;

    Span<byte> colors = stackalloc byte[16];

    for (var blockY = 0; blockY < blocksY; ++blockY) {
      var curRow = blockY & 1;
      for (var blockX = 0; blockX < blocksX; ++blockX) {
        // Endpoint predictor symbols cover 2x2 blocks; the even row decodes them and parks the lower half for the odd row.
        if ((blockX & 1) == 0) {
          if ((blockY & 1) == 0) {
            if (endpointPredRepeatCount != 0) {
              --endpointPredRepeatCount;
              curPredBits = prevEndpointPredSym;
            } else {
              curPredBits = reader.DecodeHuffman(this._endpointPredModel);
              if (curPredBits == EndpointPredRepeatLastSymbol) {
                endpointPredRepeatCount = unchecked(reader.DecodeVlc(EndpointPredCountVlcBits) + EndpointPredMinRepeatCount - 1);
                curPredBits = prevEndpointPredSym;
              } else
                prevEndpointPredSym = curPredBits;
            }

            predBits[curRow ^ 1, blockX] = (byte)(curPredBits >> 4);
          } else
            curPredBits = predBits[curRow, blockX];
        }

        int endpointIndex;
        var selectorIndex = 0;
        var pred = curPredBits & 3;
        curPredBits >>= 2;

        switch (pred) {
          case 0:
            if (blockX == 0)
              throw new InvalidDataException("Basis ETC1S slice predicts the first block of a row from its left neighbour.");
            endpointIndex = prevEndpointIndex;
            break;
          case 1:
            if (blockY == 0)
              throw new InvalidDataException("Basis ETC1S slice predicts a block of the first row from above.");
            endpointIndex = predEndpointIndex[curRow ^ 1, blockX];
            break;
          case CrEndpointPredIndex when isVideo: {
            if (!hasPreviousFrame)
              throw new InvalidDataException("Basis ETC1S video slice replenishes from a previous frame that was not decoded.");
            var packed = previous[blockX + blockY * blocksX];
            endpointIndex = (int)(packed & 0xFFFF);
            selectorIndex = (int)(packed >> 16);
            break;
          }
          case CrEndpointPredIndex:
            if (blockX == 0 || blockY == 0)
              throw new InvalidDataException("Basis ETC1S slice predicts an edge block from its upper-left neighbour.");
            endpointIndex = predEndpointIndex[curRow ^ 1, blockX - 1];
            break;
          default: {
            var deltaSym = reader.DecodeHuffman(this._deltaEndpointModel);
            endpointIndex = deltaSym + prevEndpointIndex;
            if (endpointIndex >= endpointCount)
              endpointIndex -= endpointCount;
            break;
          }
        }

        // Out-of-range indices are refused below, before they are stored as 16-bit predictors.
        if ((uint)endpointIndex >= (uint)endpointCount)
          throw new InvalidDataException($"Basis ETC1S slice references endpoint {endpointIndex} of {endpointCount}.");

        predEndpointIndex[curRow, blockX] = (ushort)endpointIndex;
        prevEndpointIndex = endpointIndex;

        if (!isVideo || pred != CrEndpointPredIndex) {
          int selectorSym;
          if (curSelectorRleCount > 0) {
            --curSelectorRleCount;
            selectorSym = selectorCount;
          } else {
            selectorSym = reader.DecodeHuffman(this._selectorModel);
            if (selectorSym == selectorHistoryBufRleSymbolIndex) {
              var runSym = reader.DecodeHuffman(this._selectorHistoryBufRleModel);
              curSelectorRleCount = runSym == SelectorHistoryBufRleCountTotal - 1
                ? unchecked(reader.DecodeVlc(SelectorRleVlcBits) + SelectorHistoryBufRleCountThresh)
                : (uint)(runSym + SelectorHistoryBufRleCountThresh);

              if (curSelectorRleCount > totalBlocks)
                throw new InvalidDataException("Basis ETC1S slice has a selector run longer than the slice.");

              selectorSym = selectorCount;
              --curSelectorRleCount;
            }
          }

          if (selectorSym >= selectorCount) {
            var historyBufIndex = selectorSym - selectorCount;
            if (historyBufIndex >= selectorHistoryBuf.Size)
              throw new InvalidDataException("Basis ETC1S slice references beyond the selector history buffer.");

            selectorIndex = selectorHistoryBuf[historyBufIndex];
            if (historyBufIndex != 0)
              selectorHistoryBuf.Use(historyBufIndex);
          } else {
            selectorIndex = selectorSym;
            selectorHistoryBuf.Add(selectorIndex);
          }
        }

        if ((uint)selectorIndex >= (uint)selectorCount)
          throw new InvalidDataException($"Basis ETC1S slice references selector {selectorIndex} of {selectorCount}.");

        if (frameIndices != null)
          frameIndices[blockX + blockY * blocksX] = (uint)endpointIndex | ((uint)selectorIndex << 16);

        this._WriteBlock(endpointIndex, selectorIndex, rgba[(blockY * 4 * stride + blockX * 16)..], stride, alphaSlice, colors);
      }
    }

    if (endpointPredRepeatCount != 0)
      throw new InvalidDataException("Basis ETC1S slice ends inside an endpoint predictor run.");

    if (frameIndices != null)
      previousFrameIndices!.Commit(frameIndices, blocksX, blocksY);
  }

  // The cRGBA32 / cA32 cases of transcode_slice, without the cropping: the caller crops the padded slice.
  private void _WriteBlock(int endpointIndex, int selectorIndex, Span<byte> destination, int stride, bool alphaSlice, Span<byte> colors) {
    var endpoint = this._endpoints.AsSpan(endpointIndex * 4, 4);
    GetBlockColors5(endpoint[0], endpoint[1], endpoint[2], endpoint[3], colors);

    var selector = this._selectors.AsSpan(selectorIndex * 4, 4);
    for (var y = 0; y < 4; ++y) {
      int s = selector[y];
      var row = destination.Slice(y * stride, 16);
      for (var x = 0; x < 4; ++x) {
        var c = ((s >> (x * 2)) & 3) * 4;
        if (alphaSlice)
          row[x * 4 + 3] = colors[c + 1];
        else {
          row[x * 4] = colors[c];
          row[x * 4 + 1] = colors[c + 1];
          row[x * 4 + 2] = colors[c + 2];
          row[x * 4 + 3] = 255;
        }
      }
    }
  }

  /// <summary>
  /// The four colours of an ETC1S block — upstream's <c>decoder_etc_block::get_block_colors5</c>: the
  /// 5-bit base colour widened to 8 bits by bit replication, plus each modifier of the intensity
  /// table, clamped. <paramref name="colors"/> receives four RGBA quadruples, selector 0 first.
  /// </summary>
  internal static void GetBlockColors5(int r5, int g5, int b5, int inten, Span<byte> colors) {
    var r = (r5 << 3) | (r5 >> 2);
    var g = (g5 << 3) | (g5 >> 2);
    var b = (b5 << 3) | (b5 >> 2);
    var table = IntenTables.Slice(inten * 4, 4);
    for (var i = 0; i < 4; ++i) {
      colors[i * 4] = _Clamp255(r + table[i]);
      colors[i * 4 + 1] = _Clamp255(g + table[i]);
      colors[i * 4 + 2] = _Clamp255(b + table[i]);
      colors[i * 4 + 3] = 255;
    }
  }

  private static byte _Clamp255(int value) => (byte)Math.Clamp(value, 0, 255);
}
