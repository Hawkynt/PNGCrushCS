using System;
using System.Collections.Generic;
using System.Numerics;

namespace FileFormat.Basis;

/// <summary>One picture to encode as an ETC1S slice.</summary>
/// <param name="Rgba">RGBA pixels, <c>Width*Height*4</c> bytes, row-major.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="AlphaSlice">Whether this is an alpha slice: its A channel is encoded as grey, which is what the decoder reads back as alpha.</param>
internal readonly record struct BasisEtc1sSliceSource(byte[] Rgba, int Width, int Height, bool AlphaSlice);

/// <summary>
/// The encoded ETC1S data, in the layout <see cref="BasisEtc1sCodec.Decode"/> and basisu read: the
/// endpoint and selector codebooks with their entry counts, the Huffman tables of the slice streams,
/// and one compressed stream per input slice, in input order.
/// </summary>
internal sealed record BasisEtc1sEncoded(byte[] EndpointCodebook, int EndpointCount, byte[] SelectorCodebook, int SelectorCount, byte[] Tables, byte[][] Slices);

/// <summary>
/// A deterministic, single-threaded ETC1S ("BasisLZ") encoder whose output basisu's transcoder reads.
/// </summary>
/// <remarks>
/// Each 4x4 block gets the ETC1S endpoint (one 5:5:5 base colour and one of the eight intensity tables)
/// with the least squared RGB error, found by brute force over the tables and the base colours around
/// the block mean followed by a least-squares refinement of the base; the selectors follow from it.
/// Identical endpoints and selectors are merged into the codebooks in order of first use. Should either
/// codebook exceed <see cref="MaxCodebookEntries"/> (basisu's <c>cMaxEndpointClusters</c> /
/// <c>cMaxSelectorClusters</c>), the most used entries are kept and every other block is refitted to the
/// best kept entry nearby, so the result stays deterministic.
/// <para/>
/// The bitstreams are laid out exactly as basisu's backend writes them (encoder/basisu_backend.cpp:
/// <c>encode_endpoint_palette</c>, <c>encode_selector_palette</c>, <c>encode_image</c>): endpoint indices
/// are predicted from the left, upper or upper-left block or delta coded, selectors go through the
/// 64-entry history buffer with run-length coded repeats. There is no rate-distortion trading: every
/// block keeps exactly the indices it was fitted with.
/// <para/>
/// For video, a slice whose (size, alpha) matches an earlier slice is treated as the next frame of that
/// stream: blocks whose indices did not change are coded as conditional replenishment, so the first frame
/// is the only I-frame (as with basisu). The container must flag it that way.
/// </remarks>
internal static class BasisEtc1sEncoder {

  /// <summary>basisu's <c>basisu_frontend::cMaxEndpointClusters</c> and <c>cMaxSelectorClusters</c>.</summary>
  internal const int MaxCodebookEntries = 16128;

  private const int _MAX_DIMENSION = ushort.MaxValue;

  /// <summary>Encodes the slices into shared codebooks, tables and one stream per slice.</summary>
  /// <param name="slices">The slices, in container order (per image: per level, colour slice then alpha slice).</param>
  /// <param name="isVideo">Whether the container is a video: changes what the upper-left predictor means and enables conditional replenishment.</param>
  /// <exception cref="ArgumentException">A slice is empty, too large, or its pixel buffer is too short.</exception>
  public static BasisEtc1sEncoded Encode(IReadOnlyList<BasisEtc1sSliceSource> slices, bool isVideo)
    => Encode(slices, isVideo, MaxCodebookEntries);

  /// <summary>As <see cref="Encode(IReadOnlyList{BasisEtc1sSliceSource}, bool)"/> with a smaller codebook limit, for exercising the clustering.</summary>
  internal static BasisEtc1sEncoded Encode(IReadOnlyList<BasisEtc1sSliceSource> slices, bool isVideo, int maxCodebookEntries) {
    ArgumentNullException.ThrowIfNull(slices);
    if (slices.Count == 0)
      throw new ArgumentException("At least one slice is required.", nameof(slices));
    ArgumentOutOfRangeException.ThrowIfLessThan(maxCodebookEntries, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(maxCodebookEntries, MaxCodebookEntries);

    var blocks = new SliceBlocks[slices.Count];
    for (var i = 0; i < slices.Count; ++i)
      blocks[i] = _FitSlice(slices[i]);

    var endpointCodebook = _BuildEndpointCodebook(blocks, maxCodebookEntries);
    var selectorCodebook = _BuildSelectorCodebook(blocks, maxCodebookEntries);

    var (tables, sliceStreams) = _EncodeSlices(blocks, endpointCodebook.Count, selectorCodebook.Count, isVideo);

    return new(
      _EncodeEndpointPalette(endpointCodebook), endpointCodebook.Count,
      _EncodeSelectorPalette(selectorCodebook), selectorCodebook.Count,
      tables, sliceStreams);
  }

  #region block fitting

  // Endpoint key: r5 | g5 << 5 | b5 << 10 | inten << 15. Selector key: the four row bytes, row 0 lowest.
  private sealed class SliceBlocks(int blocksX, int blocksY, bool alpha, int width, int height) {
    public readonly int BlocksX = blocksX;
    public readonly int BlocksY = blocksY;
    public readonly bool Alpha = alpha;
    public readonly int Width = width;
    public readonly int Height = height;
    public readonly int[] Pixels = new int[blocksX * blocksY * 48];
    public readonly int[] Endpoint = new int[blocksX * blocksY];
    public readonly uint[] Selector = new uint[blocksX * blocksY];
    public readonly int[] EndpointIndex = new int[blocksX * blocksY];
    public readonly int[] SelectorIndex = new int[blocksX * blocksY];
  }

  private static SliceBlocks _FitSlice(BasisEtc1sSliceSource source) {
    ArgumentNullException.ThrowIfNull(source.Rgba);
    if (source.Width < 1 || source.Height < 1 || source.Width > _MAX_DIMENSION || source.Height > _MAX_DIMENSION)
      throw new ArgumentException($"Slice size {source.Width}x{source.Height} is out of range.", nameof(source));
    if (source.Rgba.Length < (long)source.Width * source.Height * 4)
      throw new ArgumentException("Slice pixel buffer is shorter than width*height*4.", nameof(source));

    var blocksX = (source.Width + 3) / 4;
    var blocksY = (source.Height + 3) / 4;
    var result = new SliceBlocks(blocksX, blocksY, source.AlphaSlice, source.Width, source.Height);

    Span<int> pixels = stackalloc int[48];
    for (var by = 0; by < blocksY; ++by)
      for (var bx = 0; bx < blocksX; ++bx) {
        // The padding beyond the picture repeats its last row and column.
        for (var y = 0; y < 4; ++y) {
          var sy = Math.Min(by * 4 + y, source.Height - 1);
          for (var x = 0; x < 4; ++x) {
            var sx = Math.Min(bx * 4 + x, source.Width - 1);
            var o = (sy * source.Width + sx) * 4;
            var p = (y * 4 + x) * 3;
            if (source.AlphaSlice) {
              var a = source.Rgba[o + 3];
              pixels[p] = pixels[p + 1] = pixels[p + 2] = a;
            } else {
              pixels[p] = source.Rgba[o];
              pixels[p + 1] = source.Rgba[o + 1];
              pixels[p + 2] = source.Rgba[o + 2];
            }
          }
        }

        var blockIndex = by * blocksX + bx;
        pixels.CopyTo(result.Pixels.AsSpan(blockIndex * 48, 48));
        result.Endpoint[blockIndex] = _FitEndpoint(pixels);
        result.Selector[blockIndex] = _FitSelectors(pixels, result.Endpoint[blockIndex], out _);
      }

    return result;
  }

  private static int _EndpointKey(int r5, int g5, int b5, int inten) => r5 | (g5 << 5) | (b5 << 10) | (inten << 15);

  private static int _Expand5(int v) => (v << 3) | (v >> 2);

  /// <summary>The block's squared error with the given endpoint and the best selector per pixel; stops early past <paramref name="limit"/>.</summary>
  private static long _EndpointError(ReadOnlySpan<int> pixels, int key, long limit) {
    Span<byte> colors = stackalloc byte[16];
    BasisEtc1sCodec.GetBlockColors5(key & 31, (key >> 5) & 31, (key >> 10) & 31, (key >> 15) & 7, colors);

    long total = 0;
    for (var p = 0; p < 16; ++p) {
      var best = int.MaxValue;
      for (var s = 0; s < 4; ++s) {
        int dr = pixels[p * 3] - colors[s * 4], dg = pixels[p * 3 + 1] - colors[s * 4 + 1], db = pixels[p * 3 + 2] - colors[s * 4 + 2];
        var e = dr * dr + dg * dg + db * db;
        if (e < best)
          best = e;
      }

      total += best;
      if (total > limit)
        return total;
    }

    return total;
  }

  /// <summary>The selectors that minimise the error for the endpoint, packed as four row bytes.</summary>
  private static uint _FitSelectors(ReadOnlySpan<int> pixels, int key, out long error) {
    Span<byte> colors = stackalloc byte[16];
    BasisEtc1sCodec.GetBlockColors5(key & 31, (key >> 5) & 31, (key >> 10) & 31, (key >> 15) & 7, colors);

    uint selectors = 0;
    error = 0;
    for (var p = 0; p < 16; ++p) {
      int best = int.MaxValue, bestS = 0;
      for (var s = 0; s < 4; ++s) {
        int dr = pixels[p * 3] - colors[s * 4], dg = pixels[p * 3 + 1] - colors[s * 4 + 1], db = pixels[p * 3 + 2] - colors[s * 4 + 2];
        var e = dr * dr + dg * dg + db * db;
        if (e < best) {
          best = e;
          bestS = s;
        }
      }

      error += best;
      // Row y lives in byte y, pixel x in bits 2x..2x+1 of it.
      selectors |= (uint)bestS << ((p >> 2) * 8 + (p & 3) * 2);
    }

    return selectors;
  }

  /// <summary>The block error of an endpoint applied with a fixed set of selectors.</summary>
  private static long _ErrorWithSelectors(ReadOnlySpan<int> pixels, int key, uint selectors, long limit) {
    Span<byte> colors = stackalloc byte[16];
    BasisEtc1sCodec.GetBlockColors5(key & 31, (key >> 5) & 31, (key >> 10) & 31, (key >> 15) & 7, colors);

    long total = 0;
    for (var p = 0; p < 16; ++p) {
      var s = (int)(selectors >> ((p >> 2) * 8 + (p & 3) * 2)) & 3;
      int dr = pixels[p * 3] - colors[s * 4], dg = pixels[p * 3 + 1] - colors[s * 4 + 1], db = pixels[p * 3 + 2] - colors[s * 4 + 2];
      total += dr * dr + dg * dg + db * db;
      if (total > limit)
        return total;
    }

    return total;
  }

  private static int _FitEndpoint(ReadOnlySpan<int> pixels) {
    int sumR = 0, sumG = 0, sumB = 0;
    var grey = true;
    for (var p = 0; p < 16; ++p) {
      sumR += pixels[p * 3];
      sumG += pixels[p * 3 + 1];
      sumB += pixels[p * 3 + 2];
      grey &= pixels[p * 3] == pixels[p * 3 + 1] && pixels[p * 3] == pixels[p * 3 + 2];
    }

    var bestKey = 0;
    var bestError = long.MaxValue;

    void Try(int key, ReadOnlySpan<int> px) {
      var e = _EndpointError(px, key, bestError);
      if (e < bestError) {
        bestError = e;
        bestKey = key;
      }
    }

    if (grey) {
      // Grey blocks (all of an alpha slice) keep grey endpoints, which also lets the codebook store one channel.
      for (var inten = 0; inten < 8; ++inten)
        for (var v = 0; v < 32; ++v)
          Try(_EndpointKey(v, v, v, inten), pixels);
      return bestKey;
    }

    var qr = _Quantize5((sumR + 8) / 16);
    var qg = _Quantize5((sumG + 8) / 16);
    var qb = _Quantize5((sumB + 8) / 16);

    // Per intensity table: start at the block mean and follow the least-squares refinement of the base.
    for (var inten = 0; inten < 8; ++inten) {
      var key = _EndpointKey(qr, qg, qb, inten);
      Try(key, pixels);
      for (var iteration = 0; iteration < 3; ++iteration) {
        var refined = _RefineBase(pixels, key);
        if (refined == key)
          break;
        Try(refined, pixels);
        key = refined;
      }
    }

    // Then a local search over the neighbouring base colours of the winner, while it keeps improving.
    for (var round = 0; round < 4; ++round) {
      var center = bestKey;
      int cr = center & 31, cg = (center >> 5) & 31, cb = (center >> 10) & 31, inten = (center >> 15) & 7;
      for (var dr = -1; dr <= 1; ++dr)
        for (var dg = -1; dg <= 1; ++dg)
          for (var db = -1; db <= 1; ++db) {
            int r = cr + dr, g = cg + dg, b = cb + db;
            if ((dr | dg | db) == 0 || (uint)r > 31 || (uint)g > 31 || (uint)b > 31)
              continue;
            Try(_EndpointKey(r, g, b, inten), pixels);
          }

      if (bestKey == center)
        break;
    }

    return bestKey;
  }

  /// <summary>
  /// With the selectors that suit <paramref name="key"/> fixed, the base colour minimising the squared
  /// error is the mean of pixel minus modifier per channel (ignoring clamping); returns it quantised.
  /// </summary>
  private static int _RefineBase(ReadOnlySpan<int> pixels, int key) {
    var selectors = _FitSelectors(pixels, key, out _);
    var inten = (key >> 15) & 7;
    var table = BasisEtc1sCodec.IntenTables.Slice(inten * 4, 4);
    int tr = 0, tg = 0, tb = 0;
    for (var p = 0; p < 16; ++p) {
      int m = table[(int)(selectors >> ((p >> 2) * 8 + (p & 3) * 2)) & 3];
      tr += pixels[p * 3] - m;
      tg += pixels[p * 3 + 1] - m;
      tb += pixels[p * 3 + 2] - m;
    }

    return _EndpointKey(_Quantize5(_RoundDiv16(tr)), _Quantize5(_RoundDiv16(tg)), _Quantize5(_RoundDiv16(tb)), inten);
  }

  private static int _RoundDiv16(int v) => (int)Math.Floor((v + 8) / 16.0);

  /// <summary>The 5-bit value whose bit-replicated expansion is closest to <paramref name="v"/>.</summary>
  private static int _Quantize5(int v) {
    v = Math.Clamp(v, 0, 255);
    var q = (v * 31 + 127) / 255;
    var best = q;
    var bestDistance = Math.Abs(_Expand5(q) - v);
    for (var c = Math.Max(0, q - 1); c <= Math.Min(31, q + 1); ++c) {
      var d = Math.Abs(_Expand5(c) - v);
      if (d < bestDistance) {
        bestDistance = d;
        best = c;
      }
    }

    return best;
  }

  #endregion

  #region codebooks

  /// <summary>
  /// Collects the unique keys in order of first use, counting their blocks; if there are more than
  /// <paramref name="limit"/>, returns the most used ones (ties: first used first) as the kept set.
  /// </summary>
  private static (List<T> Kept, bool Overflow) _RankKeys<T>(IEnumerable<T> keysInBlockOrder, int limit) where T : notnull {
    var firstUse = new Dictionary<T, int>();
    var counts = new List<int>();
    var order = new List<T>();
    foreach (var key in keysInBlockOrder) {
      if (firstUse.TryGetValue(key, out var index)) {
        ++counts[index];
        continue;
      }

      firstUse[key] = order.Count;
      order.Add(key);
      counts.Add(1);
    }

    if (order.Count <= limit)
      return (order, false);

    var ranked = new int[order.Count];
    for (var i = 0; i < ranked.Length; ++i)
      ranked[i] = i;
    Array.Sort(ranked, (a, b) => counts[a] != counts[b] ? counts[b].CompareTo(counts[a]) : a.CompareTo(b));

    var keepIndices = ranked.AsSpan(0, limit).ToArray();
    Array.Sort(keepIndices);
    var kept = new List<T>(limit);
    foreach (var i in keepIndices)
      kept.Add(order[i]);
    return (kept, true);
  }

  private static IEnumerable<int> _AllEndpoints(SliceBlocks[] slices) {
    foreach (var s in slices)
      foreach (var e in s.Endpoint)
        yield return e;
  }

  private static IEnumerable<uint> _AllSelectors(SliceBlocks[] slices) {
    foreach (var s in slices)
      foreach (var e in s.Selector)
        yield return e;
  }

  private static List<int> _BuildEndpointCodebook(SliceBlocks[] slices, int limit) {
    var (kept, overflow) = _RankKeys(_AllEndpoints(slices), limit);
    var index = new Dictionary<int, int>(kept.Count);
    for (var i = 0; i < kept.Count; ++i)
      index[kept[i]] = i;

    // Kept endpoints by 5:5:5 base colour, so a dropped one finds its neighbours without a full scan.
    Dictionary<int, List<int>>? byColor = null;
    if (overflow) {
      byColor = [];
      foreach (var key in kept) {
        var color = key & 0x7FFF;
        if (!byColor.TryGetValue(color, out var list))
          byColor[color] = list = [];
        list.Add(key);
      }
    }

    foreach (var slice in slices)
      for (var b = 0; b < slice.Endpoint.Length; ++b) {
        if (!index.TryGetValue(slice.Endpoint[b], out var i)) {
          var pixels = slice.Pixels.AsSpan(b * 48, 48);
          var key = _NearestKeptEndpoint(pixels, slice.Endpoint[b], byColor!);
          slice.Endpoint[b] = key;
          slice.Selector[b] = _FitSelectors(pixels, key, out _);
          i = index[key];
        }

        slice.EndpointIndex[b] = i;
      }

    return kept;
  }

  /// <summary>
  /// The kept endpoint with the least block error among those whose base colour lies in the smallest
  /// cube around the block's own that holds any, widened by one step so a near miss is still considered.
  /// </summary>
  private static int _NearestKeptEndpoint(ReadOnlySpan<int> pixels, int key, Dictionary<int, List<int>> byColor) {
    int r = key & 31, g = (key >> 5) & 31, b = (key >> 10) & 31;
    var found = -1;
    for (var radius = 0; radius <= 31 && found < 0; ++radius)
      if (_AnyKeptInShell(r, g, b, radius, byColor))
        found = radius;

    var searchRadius = found + 1;
    var bestKey = -1;
    var bestError = long.MaxValue;
    for (var cr = Math.Max(0, r - searchRadius); cr <= Math.Min(31, r + searchRadius); ++cr)
      for (var cg = Math.Max(0, g - searchRadius); cg <= Math.Min(31, g + searchRadius); ++cg)
        for (var cb = Math.Max(0, b - searchRadius); cb <= Math.Min(31, b + searchRadius); ++cb) {
          if (!byColor.TryGetValue(cr | (cg << 5) | (cb << 10), out var list))
            continue;
          foreach (var candidate in list) {
            var e = _EndpointError(pixels, candidate, bestError);
            if (e < bestError) {
              bestError = e;
              bestKey = candidate;
            }
          }
        }

    return bestKey;
  }

  private static bool _AnyKeptInShell(int r, int g, int b, int radius, Dictionary<int, List<int>> byColor) {
    for (var cr = Math.Max(0, r - radius); cr <= Math.Min(31, r + radius); ++cr)
      for (var cg = Math.Max(0, g - radius); cg <= Math.Min(31, g + radius); ++cg)
        for (var cb = Math.Max(0, b - radius); cb <= Math.Min(31, b + radius); ++cb) {
          if (Math.Max(Math.Abs(cr - r), Math.Max(Math.Abs(cg - g), Math.Abs(cb - b))) != radius)
            continue;
          if (byColor.ContainsKey(cr | (cg << 5) | (cb << 10)))
            return true;
        }

    return false;
  }

  // The sign of each ETC1 modifier (selectors 0 and 1 subtract, 2 and 3 add) as 16 bits: the coarse shape of a selector set.
  private static int _SelectorSignature(uint selectors) {
    var signature = 0;
    for (var p = 0; p < 16; ++p)
      signature |= (int)((selectors >> ((p >> 2) * 8 + (p & 3) * 2 + 1)) & 1) << p;
    return signature;
  }

  private const int _MAX_SELECTOR_CANDIDATES = 512;

  // All 16-bit masks ordered by the number of set bits, then by value: the Hamming-distance search order.
  private static readonly Lazy<uint[]> _MasksByPopCount = new(() => {
    var masks = new uint[1 << 16];
    for (var i = 0; i < masks.Length; ++i)
      masks[i] = (uint)i;
    Array.Sort(masks, (a, b) => {
      var d = BitOperations.PopCount(a).CompareTo(BitOperations.PopCount(b));
      return d != 0 ? d : a.CompareTo(b);
    });
    return masks;
  });

  private static List<uint> _BuildSelectorCodebook(SliceBlocks[] slices, int limit) {
    var (kept, overflow) = _RankKeys(_AllSelectors(slices), limit);
    var index = new Dictionary<uint, int>(kept.Count);
    for (var i = 0; i < kept.Count; ++i)
      index[kept[i]] = i;

    List<uint>?[]? bySignature = null;
    if (overflow) {
      bySignature = new List<uint>?[1 << 16];
      foreach (var key in kept)
        (bySignature[_SelectorSignature(key)] ??= []).Add(key);
    }

    foreach (var slice in slices)
      for (var b = 0; b < slice.Selector.Length; ++b) {
        if (!index.TryGetValue(slice.Selector[b], out var i)) {
          var selectors = _NearestKeptSelectors(slice.Pixels.AsSpan(b * 48, 48), slice.Endpoint[b], slice.Selector[b], bySignature!);
          slice.Selector[b] = selectors;
          i = index[selectors];
        }

        slice.SelectorIndex[b] = i;
      }

    return kept;
  }

  /// <summary>
  /// The kept selector set with the least block error among those whose modifier signs differ from the
  /// block's own in the fewest positions (searched outwards by Hamming distance, at most
  /// <see cref="_MAX_SELECTOR_CANDIDATES"/> candidates evaluated).
  /// </summary>
  private static uint _NearestKeptSelectors(ReadOnlySpan<int> pixels, int endpointKey, uint selectors, List<uint>?[] bySignature) {
    var signature = _SelectorSignature(selectors);
    uint bestKey = 0;
    var bestError = long.MaxValue;
    var evaluated = 0;

    var foundDistance = int.MaxValue;
    foreach (var flips in _MasksByPopCount.Value) {
      var distance = BitOperations.PopCount(flips);
      if (distance > foundDistance)
        break;

      var list = bySignature[signature ^ (int)flips];
      if (list == null)
        continue;

      foundDistance = distance;
      foreach (var candidate in list) {
        var e = _ErrorWithSelectors(pixels, endpointKey, candidate, bestError);
        if (e < bestError) {
          bestError = e;
          bestKey = candidate;
        }

        if (++evaluated >= _MAX_SELECTOR_CANDIDATES)
          return bestKey;
      }
    }

    return bestKey;
  }

  #endregion

  #region slice streams

  // encode_image: endpoint predictors, endpoint deltas and selector symbols of every slice, then the shared
  // Huffman tables, then each slice's bits.
  private static (byte[] Tables, byte[][] Slices) _EncodeSlices(SliceBlocks[] slices, int endpointCount, int selectorCount, bool isVideo) {
    var selectorHistoryBufFirstSymbolIndex = selectorCount;
    var selectorHistoryBufRleSymbolIndex = selectorCount + BasisEtc1sCodec.MaxSelectorHistoryBufSize;

    var selectorHistogram = new uint[selectorCount + BasisEtc1sCodec.MaxSelectorHistoryBufSize + 1];
    var selectorHistoryBufRleHistogram = new uint[BasisEtc1sCodec.SelectorHistoryBufRleCountTotal];
    var deltaEndpointHistogram = new uint[endpointCount];
    var endpointPredHistogram = new uint[BasisEtc1sCodec.EndpointPredTotalSymbols];

    var endpointPredSyms = new List<int>[slices.Length];
    var selectorSyms = new List<int>[slices.Length];
    var predictors = new byte[slices.Length][];
    var previousFrames = new Dictionary<(int, int, bool), uint[]>();

    for (var sliceIndex = 0; sliceIndex < slices.Length; ++sliceIndex) {
      var slice = slices[sliceIndex];
      int blocksX = slice.BlocksX, blocksY = slice.BlocksY;
      var packed = new uint[blocksX * blocksY];
      for (var b = 0; b < packed.Length; ++b)
        packed[b] = (uint)slice.EndpointIndex[b] | ((uint)slice.SelectorIndex[b] << 16);

      var streamKey = (slice.Width, slice.Height, slice.Alpha);
      var previous = isVideo && previousFrames.TryGetValue(streamKey, out var p) ? p : null;
      if (isVideo)
        previousFrames[streamKey] = packed;

      predictors[sliceIndex] = _ChoosePredictors(slice, packed, previous, isVideo);
      var pred = predictors[sliceIndex];

      var endpointSyms = endpointPredSyms[sliceIndex] = [];
      var selSyms = selectorSyms[sliceIndex] = [];

      var selectorHistoryBuf = new BasisEtc1sSelectorHistory(BasisEtc1sCodec.MaxSelectorHistoryBufSize);
      var selectorHistoryBufRleCount = 0;
      int prevEndpointPredSymBits = -1, endpointPredRepeatCount = 0;
      var prevEndpointIndex = 0;

      for (var blockY = 0; blockY < blocksY; ++blockY)
        for (var blockX = 0; blockX < blocksX; ++blockX) {
          var b = blockY * blocksX + blockX;

          if ((blockX & 1) == 0 && (blockY & 1) == 0) {
            var curSymBits = 0;
            for (var y = 0; y < 2; ++y)
              for (var x = 0; x < 2; ++x) {
                int bx = blockX + x, by = blockY + y;
                var value = bx < blocksX && by < blocksY ? pred[by * blocksX + bx] : BasisEtc1sCodec.NoEndpointPredIndex;
                curSymBits |= value << (x * 2 + y * 4);
              }

            if (curSymBits == prevEndpointPredSymBits)
              ++endpointPredRepeatCount;
            else {
              _FlushEndpointPredRun(endpointSyms, endpointPredHistogram, ref endpointPredRepeatCount, prevEndpointPredSymBits);
              ++endpointPredHistogram[curSymBits];
              endpointSyms.Add(curSymBits);
              prevEndpointPredSymBits = curSymBits;
            }
          }

          var endpointIndex = slice.EndpointIndex[b];
          if (pred[b] == BasisEtc1sCodec.NoEndpointPredIndex) {
            var delta = endpointIndex - prevEndpointIndex;
            if (delta < 0)
              delta += endpointCount;
            ++deltaEndpointHistogram[delta];
          }

          prevEndpointIndex = endpointIndex;

          if (isVideo && pred[b] == BasisEtc1sCodec.CrEndpointPredIndex)
            continue;

          var selectorIndex = slice.SelectorIndex[b];
          var historyIndex = selectorHistoryBuf.Find(selectorIndex);

          if (selectorHistoryBufRleCount != 0 && historyIndex != 0)
            _FlushSelectorRun(selSyms, selectorHistogram, selectorHistoryBufRleHistogram, ref selectorHistoryBufRleCount, selectorHistoryBufFirstSymbolIndex, selectorHistoryBufRleSymbolIndex);

          if (historyIndex >= 0) {
            if (historyIndex == 0)
              ++selectorHistoryBufRleCount;
            else {
              var sym = selectorHistoryBufFirstSymbolIndex + historyIndex;
              selSyms.Add(sym);
              ++selectorHistogram[sym];
            }

            selectorHistoryBuf.Use(historyIndex);
          } else {
            selSyms.Add(selectorIndex);
            ++selectorHistogram[selectorIndex];
            selectorHistoryBuf.Add(selectorIndex);
          }
        }

      _FlushEndpointPredRun(endpointSyms, endpointPredHistogram, ref endpointPredRepeatCount, prevEndpointPredSymBits);
      if (selectorHistoryBufRleCount != 0)
        _FlushSelectorRun(selSyms, selectorHistogram, selectorHistoryBufRleHistogram, ref selectorHistoryBufRleCount, selectorHistoryBufFirstSymbolIndex, selectorHistoryBufRleSymbolIndex);
    }

    var endpointPredModel = _ModelOf(endpointPredHistogram);
    var deltaEndpointModel = _ModelOf(deltaEndpointHistogram);
    var selectorModel = _ModelOf(selectorHistogram);
    var selectorHistoryBufRleModel = _ModelOf(selectorHistoryBufRleHistogram);

    var tableWriter = new BasisEtc1sBitWriter();
    tableWriter.EmitHuffmanTable(endpointPredModel);
    tableWriter.EmitHuffmanTable(deltaEndpointModel);
    tableWriter.EmitHuffmanTable(selectorModel);
    tableWriter.EmitHuffmanTable(selectorHistoryBufRleModel);
    tableWriter.PutBits(BasisEtc1sCodec.MaxSelectorHistoryBufSize, 13);
    var tables = tableWriter.Finish();

    var streams = new byte[slices.Length][];
    for (var sliceIndex = 0; sliceIndex < slices.Length; ++sliceIndex) {
      var slice = slices[sliceIndex];
      var pred = predictors[sliceIndex];
      var endpointSyms = endpointPredSyms[sliceIndex];
      var selSyms = selectorSyms[sliceIndex];
      var writer = new BasisEtc1sBitWriter();

      int curSelectorSymOfs = 0, selectorRleCount = 0, endpointPredRepeatCount = 0, curEndpointPredSymOfs = 0, prevEndpointIndex = 0;

      for (var blockY = 0; blockY < slice.BlocksY; ++blockY)
        for (var blockX = 0; blockX < slice.BlocksX; ++blockX) {
          var b = blockY * slice.BlocksX + blockX;

          if ((blockX & 1) == 0 && (blockY & 1) == 0) {
            if (endpointPredRepeatCount > 0)
              --endpointPredRepeatCount;
            else {
              var sym = endpointSyms[curEndpointPredSymOfs++];
              writer.PutCode(sym, endpointPredModel);
              if (sym == BasisEtc1sCodec.EndpointPredRepeatLastSymbol) {
                endpointPredRepeatCount = endpointSyms[curEndpointPredSymOfs++];
                writer.PutVlc((uint)(endpointPredRepeatCount - BasisEtc1sCodec.EndpointPredMinRepeatCount), BasisEtc1sCodec.EndpointPredCountVlcBits);
                --endpointPredRepeatCount;
              }
            }
          }

          var endpointIndex = slice.EndpointIndex[b];
          if (pred[b] == BasisEtc1sCodec.NoEndpointPredIndex) {
            var delta = endpointIndex - prevEndpointIndex;
            if (delta < 0)
              delta += endpointCount;
            writer.PutCode(delta, deltaEndpointModel);
          }

          prevEndpointIndex = endpointIndex;

          if (isVideo && pred[b] == BasisEtc1sCodec.CrEndpointPredIndex)
            continue;

          if (selectorRleCount == 0) {
            var selectorSymIndex = selSyms[curSelectorSymOfs++];
            if (selectorSymIndex == selectorHistoryBufRleSymbolIndex)
              selectorRleCount = selSyms[curSelectorSymOfs++];
            writer.PutCode(selectorSymIndex, selectorModel);

            if (selectorSymIndex == selectorHistoryBufRleSymbolIndex) {
              var runSym = selectorRleCount - BasisEtc1sCodec.SelectorHistoryBufRleCountThresh;
              if (runSym >= BasisEtc1sCodec.SelectorHistoryBufRleCountTotal - 1) {
                writer.PutCode(BasisEtc1sCodec.SelectorHistoryBufRleCountTotal - 1, selectorHistoryBufRleModel);
                writer.PutVlc((uint)runSym, BasisEtc1sCodec.SelectorRleVlcBits);
              } else
                writer.PutCode(runSym, selectorHistoryBufRleModel);
            }
          }

          if (selectorRleCount != 0)
            --selectorRleCount;
        }

      if (curEndpointPredSymOfs != endpointSyms.Count || curSelectorSymOfs != selSyms.Count)
        throw new InvalidOperationException("ETC1S slice symbol streams were not consumed completely.");

      streams[sliceIndex] = writer.Finish();
    }

    return (tables, streams);
  }

  /// <summary>
  /// Picks each block's endpoint predictor: conditional replenishment when a video block kept both indices
  /// of the previous frame, else the left, upper or (still images only) upper-left neighbour with the same
  /// endpoint, else delta coding.
  /// </summary>
  private static byte[] _ChoosePredictors(SliceBlocks slice, uint[] packed, uint[]? previous, bool isVideo) {
    int blocksX = slice.BlocksX, blocksY = slice.BlocksY;
    var pred = new byte[blocksX * blocksY];
    for (var by = 0; by < blocksY; ++by)
      for (var bx = 0; bx < blocksX; ++bx) {
        var b = by * blocksX + bx;
        var e = slice.EndpointIndex[b];
        if (previous != null && previous[b] == packed[b])
          pred[b] = BasisEtc1sCodec.CrEndpointPredIndex;
        else if (bx > 0 && slice.EndpointIndex[b - 1] == e)
          pred[b] = 0;
        else if (by > 0 && slice.EndpointIndex[b - blocksX] == e)
          pred[b] = 1;
        else if (!isVideo && bx > 0 && by > 0 && slice.EndpointIndex[b - blocksX - 1] == e)
          pred[b] = BasisEtc1sCodec.CrEndpointPredIndex;
        else
          pred[b] = BasisEtc1sCodec.NoEndpointPredIndex;
      }

    return pred;
  }

  private static void _FlushEndpointPredRun(List<int> syms, uint[] histogram, ref int repeatCount, int prevSymBits) {
    if (repeatCount <= 0)
      return;

    if (repeatCount > BasisEtc1sCodec.EndpointPredMinRepeatCount) {
      ++histogram[BasisEtc1sCodec.EndpointPredRepeatLastSymbol];
      syms.Add(BasisEtc1sCodec.EndpointPredRepeatLastSymbol);
      syms.Add(repeatCount);
    } else
      for (var j = 0; j < repeatCount; ++j) {
        ++histogram[prevSymBits];
        syms.Add(prevSymBits);
      }

    repeatCount = 0;
  }

  private static void _FlushSelectorRun(List<int> syms, uint[] selectorHistogram, uint[] rleHistogram, ref int runCount, int firstSymbolIndex, int rleSymbolIndex) {
    if (runCount >= BasisEtc1sCodec.SelectorHistoryBufRleCountThresh) {
      syms.Add(rleSymbolIndex);
      syms.Add(runCount);
      var runSym = runCount - BasisEtc1sCodec.SelectorHistoryBufRleCountThresh;
      ++rleHistogram[Math.Min(runSym, BasisEtc1sCodec.SelectorHistoryBufRleCountTotal - 1)];
      ++selectorHistogram[rleSymbolIndex];
    } else
      for (var k = 0; k < runCount; ++k) {
        syms.Add(firstSymbolIndex);
        ++selectorHistogram[firstSymbolIndex];
      }

    runCount = 0;
  }

  private static BasisEtc1sHuffmanEncodingTable _ModelOf(uint[] histogram) {
    var any = false;
    foreach (var f in histogram)
      any |= f != 0;
    if (!any)
      histogram[0] = 1;
    return BasisEtc1sHuffmanEncodingTable.Create(histogram, BasisEtc1sHuffmanTable.MaxSupportedCodeSize);
  }

  #endregion

  #region codebook streams

  // encode_endpoint_palette, with the codebook in first-use order.
  private static byte[] _EncodeEndpointPalette(List<int> endpoints) {
    var isGrayscale = true;
    foreach (var key in endpoints) {
      int r = key & 31, g = (key >> 5) & 31, b = (key >> 10) & 31;
      if (r != g || r != b) {
        isGrayscale = false;
        break;
      }
    }

    var channels = isGrayscale ? 1 : 3;
    var hist0 = new uint[32];
    var hist1 = new uint[32];
    var hist2 = new uint[32];
    var intenHist = new uint[8];

    void Walk(Action<int> intenDelta, Action<int, int> colorDelta) {
      Span<int> prevColor5 = [16, 16, 16];
      var prevInten = 0;
      foreach (var key in endpoints) {
        var inten = (key >> 15) & 7;
        intenDelta((inten - prevInten) & 7);
        prevInten = inten;

        for (var c = 0; c < channels; ++c) {
          var v = (key >> (c * 5)) & 31;
          var model = prevColor5[c] <= _COLOR5_PAL0_PREV_HI ? 0 : prevColor5[c] <= _COLOR5_PAL1_PREV_HI ? 1 : 2;
          colorDelta(model, (v - prevColor5[c]) & 31);
          prevColor5[c] = v;
        }
      }
    }

    uint[][] colorHists = [hist0, hist1, hist2];
    Walk(d => ++intenHist[d], (m, d) => ++colorHists[m][d]);

    foreach (var h in colorHists)
      if (Array.TrueForAll(h, f => f == 0))
        h[0] = 1;

    var colorModels = new[] {
      BasisEtc1sHuffmanEncodingTable.Create(hist0, 16),
      BasisEtc1sHuffmanEncodingTable.Create(hist1, 16),
      BasisEtc1sHuffmanEncodingTable.Create(hist2, 16)
    };
    var intenModel = BasisEtc1sHuffmanEncodingTable.Create(intenHist, 16);

    var writer = new BasisEtc1sBitWriter();
    foreach (var m in colorModels)
      writer.EmitHuffmanTable(m);
    writer.EmitHuffmanTable(intenModel);
    writer.PutBits(isGrayscale ? 1u : 0u, 1);

    Walk(d => writer.PutCode(d, intenModel), (m, d) => writer.PutCode(d, colorModels[m]));
    return writer.Finish();
  }

  // basist::COLOR5_PAL0_PREV_HI / COLOR5_PAL1_PREV_HI, mirrored from the decoder.
  private const int _COLOR5_PAL0_PREV_HI = 9;
  private const int _COLOR5_PAL1_PREV_HI = 21;

  // encode_selector_palette, with the codebook in first-use order and upstream's fallback to raw bytes.
  private static byte[] _EncodeSelectorPalette(List<uint> selectors) {
    var histogram = new uint[256];
    for (var q = 1; q < selectors.Count; ++q)
      for (var j = 0; j < 4; ++j)
        ++histogram[(byte)((selectors[q] ^ selectors[q - 1]) >> (j * 8))];

    if (Array.TrueForAll(histogram, f => f == 0))
      histogram[0] = 1;

    var model = BasisEtc1sHuffmanEncodingTable.Create(histogram, 16);

    var writer = new BasisEtc1sBitWriter();
    writer.PutBits(0, 1); // global codebook
    writer.PutBits(0, 1); // hybrid codebook
    writer.PutBits(0, 1); // raw bytes
    writer.EmitHuffmanTable(model);

    for (var q = 0; q < selectors.Count; ++q)
      for (var j = 0; j < 4; ++j)
        if (q == 0)
          writer.PutBits((byte)(selectors[q] >> (j * 8)), 8);
        else
          writer.PutCode((byte)((selectors[q] ^ selectors[q - 1]) >> (j * 8)), model);

    var coded = writer.Finish();
    if (coded.Length < selectors.Count * 4)
      return coded;

    var raw = new BasisEtc1sBitWriter();
    raw.PutBits(0, 1);
    raw.PutBits(0, 1);
    raw.PutBits(1, 1);
    foreach (var s in selectors)
      for (var j = 0; j < 4; ++j)
        raw.PutBits((byte)(s >> (j * 8)), 8);
    return raw.Finish();
  }

  #endregion
}
