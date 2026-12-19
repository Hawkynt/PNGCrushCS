using System;
using System.Collections.Generic;

namespace FileFormat.Brunsli;

/// <summary>Symbol counts of one context, with the cost estimate clustering keeps alongside.</summary>
internal sealed class BrunsliHistogram {
  public readonly int[] Counts = new int[BrunsliContext.CoefficientAlphabetSize];
  public int Total;
  public double BitCost;

  public BrunsliHistogram Clone() {
    var copy = new BrunsliHistogram { Total = this.Total, BitCost = this.BitCost };
    this.Counts.CopyTo(copy.Counts, 0);
    return copy;
  }

  public void Add(int symbol) {
    ++this.Counts[symbol];
    ++this.Total;
  }

  public void AddHistogram(BrunsliHistogram other) {
    for (var i = 0; i < this.Counts.Length; ++i)
      this.Counts[i] += other.Counts[i];

    this.Total += other.Total;
  }

  /// <summary>Empties the counts; the cost estimate is deliberately left as it was.</summary>
  public void Clear() {
    Array.Clear(this.Counts);
    this.Total = 0;
  }
}

/// <summary>Turns symbol counts into ANS tables, and estimates and writes them.</summary>
/// <remarks>Converted from google/brunsli <c>histogram_encode.cc</c>, <c>ans_encode.cc</c> and <c>fast_log.h</c> (MIT).</remarks>
internal static class BrunsliHistogramCoder {
  private const int _TABLE_BITS = BrunsliAnsDecoder.LogTableSize;
  private const int _TABLE_SIZE = BrunsliAnsDecoder.TableSize;
  private const int _ALPHABET = BrunsliContext.CoefficientAlphabetSize;
  private const int _SMALL_CODE_SYMBOLS = 4;

  private static readonly byte[] _LengthBitLengths = [8, 8, 6, 6, 6, 5, 4, 3, 3, 3, 3, 3, 3, 4, 5, 7];
  private static readonly ushort[] _LengthSymbols = [127, 255, 15, 47, 31, 7, 3, 0, 4, 2, 6, 1, 5, 11, 23, 63];
  private static readonly byte[] _LogCountBitLengths = [5, 4, 4, 4, 3, 3, 2, 3, 3, 6, 6];
  private static readonly ushort[] _LogCountSymbols = [15, 3, 11, 7, 2, 6, 0, 1, 5, 31, 63];

  /// <summary>log2 from a table of single-precision values below 256, as the cost model was tuned with.</summary>
  public static double FastLog2(int value) => value < BrunsliTables.Log2.Length ? BrunsliTables.Log2[value] : Math.Log2(value);

  private static int _PopulationCountPrecision(int logCount) => (logCount + 1) >> 1;

  private static int _SmallestIncrement(int count) {
    var bits = BrunsliContext.Log2Floor((uint)count);
    return 1 << (bits - _PopulationCountPrecision(bits));
  }

  private static bool _Rebalance(float[] targets, int maxSymbol, bool minimizeErrorOfSum, out int omitPosition, int[] counts) {
    var sum = 0;
    var sumNonRounded = 0f;
    var remainderPosition = -1;
    var remainderLog = -1;
    for (var n = 0; n < maxSymbol; ++n) {
      if (!(targets[n] > 0))
        continue;

      sumNonRounded += targets[n];
      counts[n] = (int)(uint)(targets[n] + .5);
      if (counts[n] == 0)
        counts[n] = 1;
      if (counts[n] == _TABLE_SIZE)
        counts[n] = _TABLE_SIZE - 1;

      var increment = _SmallestIncrement(counts[n]);
      counts[n] -= counts[n] & (increment - 1);
      var target = minimizeErrorOfSum ? sumNonRounded - sum : targets[n];
      if (counts[n] == 0 || (target > counts[n] + increment / 2 && counts[n] + increment < _TABLE_SIZE))
        counts[n] += increment;

      sum += counts[n];
      var countLog = BrunsliContext.Log2Floor((uint)counts[n]);
      if (countLog > remainderLog) {
        remainderPosition = n;
        remainderLog = countLog;
      }
    }

    counts[remainderPosition] -= sum - _TABLE_SIZE;
    omitPosition = remainderPosition;
    return counts[remainderPosition] > 0;
  }

  /// <summary>Scales <paramref name="counts"/> to sum to the table size, keeping every used symbol representable.</summary>
  public static void NormalizeCounts(int[] counts, out int omitPosition, out int symbolCount, int[] symbols) {
    omitPosition = 0;
    ulong total = 0;
    var maxSymbol = 0;
    symbolCount = 0;
    for (var n = 0; n < counts.Length; ++n) {
      total += (ulong)counts[n];
      if (counts[n] <= 0)
        continue;

      if (symbolCount < _SMALL_CODE_SYMBOLS)
        symbols[symbolCount] = n;

      ++symbolCount;
      maxSymbol = n + 1;
    }

    if (symbolCount == 0)
      return;

    if (symbolCount == 1) {
      counts[symbols[0]] = _TABLE_SIZE;
      return;
    }

    var norm = 1f * _TABLE_SIZE / total;
    var targets = new float[_ALPHABET];
    for (var n = 0; n < maxSymbol; ++n)
      targets[n] = norm * counts[n];

    if (!_Rebalance(targets, maxSymbol, false, out omitPosition, counts) && !_Rebalance(targets, maxSymbol, true, out omitPosition, counts))
      throw new InvalidOperationException("Histogram cannot be normalized.");
  }

  public static void WriteCounts(int[] counts, int omitPosition, int symbolCount, int[] symbols, BrunsliBitWriter writer) {
    const int maxBits = 5;
    if (symbolCount <= 2) {
      writer.Write(1, 1);
      if (symbolCount == 0)
        writer.Write(maxBits + 1, 0);
      else {
        writer.Write(1, symbolCount - 1);
        for (var i = 0; i < symbolCount; ++i)
          writer.Write(maxBits, symbols[i]);
      }

      if (symbolCount == 2)
        writer.Write(_TABLE_BITS, counts[symbols[0]]);

      return;
    }

    writer.Write(1, 0);
    var length = 0;
    Span<int> logCounts = stackalloc int[_ALPHABET];
    logCounts.Clear();
    var omitLog = 0;
    for (var i = 0; i < _ALPHABET; ++i) {
      if (i == omitPosition)
        length = i + 1;
      else if (counts[i] > 0) {
        logCounts[i] = BrunsliContext.Log2Floor((uint)counts[i]) + 1;
        length = i + 1;
        // The omitted count must come out as the first strictly largest.
        omitLog = Math.Max(omitLog, i < omitPosition ? logCounts[i] + 1 : logCounts[i]);
      }
    }

    logCounts[omitPosition] = omitLog;
    writer.Write(_LengthBitLengths[length - 3], _LengthSymbols[length - 3]);
    for (var i = 0; i < length; ++i)
      writer.Write(_LogCountBitLengths[logCounts[i]], _LogCountSymbols[logCounts[i]]);

    for (var i = 0; i < length; ++i) {
      if (logCounts[i] <= 1 || i == omitPosition)
        continue;

      var bitCount = _PopulationCountPrecision(logCounts[i] - 1);
      var dropBits = logCounts[i] - 1 - bitCount;
      writer.Write(bitCount, (counts[i] >> dropBits) - (1 << bitCount));
    }
  }

  /// <summary>Normalizes a histogram, writes it, and returns the (frequency, start) pairs to code with.</summary>
  public static (int Frequency, int Start)[] BuildAndWrite(int[] histogram, BrunsliBitWriter writer) {
    var counts = (int[])histogram.Clone();
    var symbols = new int[_SMALL_CODE_SYMBOLS];
    NormalizeCounts(counts, out var omitPosition, out var symbolCount, symbols);
    var info = new (int, int)[_ALPHABET];
    var total = 0;
    for (var s = 0; s < _ALPHABET; ++s) {
      info[s] = (counts[s], total);
      total += counts[s];
    }

    WriteCounts(counts, omitPosition, symbolCount, symbols, writer);
    return info;
  }

  /// <summary>Estimated bits to store a histogram and code its symbols.</summary>
  public static double PopulationCost(int[] data, int totalCount) {
    if (totalCount == 0)
      return 7;

    double entropyBits = totalCount * _TABLE_BITS;
    var histogramBits = 0;
    var count = 0;
    var length = 0;
    if (totalCount > _TABLE_SIZE) {
      ulong total = (ulong)totalCount;
      for (var i = 0; i < _ALPHABET; ++i)
        if (data[i] > 0) {
          ++count;
          length = i;
        }

      if (count == 1)
        return 7;

      ++length;
      var max0 = (total * (ulong)length) >> _TABLE_BITS;
      var max1 = (max0 * (ulong)length) >> _TABLE_BITS;
      var minBase = (total + max0 + max1) >> _TABLE_BITS;
      total += minBase * (ulong)count;
      const int fixBits = 32;
      const long fixOne = 1L << fixBits;
      const int descaleBits = fixBits - _TABLE_BITS;
      const long descaleOne = 1L << descaleBits;
      const long descaleMask = descaleOne - 1;
      var multiplier = (uint)(fixOne / (long)total);
      var error = (uint)(fixOne % (long)total);
      var cumulative = error;
      if (error < descaleOne)
        cumulative += (uint)((descaleOne - error) >> 1);

      if (data[0] > 0) {
        var c = (ulong)(data[0] + (long)minBase) * multiplier + cumulative;
        entropyBits -= data[0] * FastLog2((int)(c >> descaleBits));
        cumulative = (uint)(c & descaleMask);
      }

      for (var i = 1; i < length; ++i) {
        if (data[i] > 0) {
          var c = (ulong)(data[i] + (long)minBase) * multiplier + cumulative;
          var log2Count = FastLog2((int)(c >> descaleBits));
          var log2Floor = (int)log2Count;
          entropyBits -= data[i] * log2Count;
          histogramBits += log2Floor + _LogCountBitLengths[log2Floor + 1];
          cumulative = (uint)(c & descaleMask);
        } else
          histogramBits += _LogCountBitLengths[0];
      }
    } else {
      var log2Norm = _TABLE_BITS - FastLog2(totalCount);
      if (data[0] > 0) {
        entropyBits -= data[0] * (FastLog2(data[0]) + log2Norm);
        length = 0;
        ++count;
      }

      for (var i = 1; i < _ALPHABET; ++i) {
        if (data[i] > 0) {
          var log2Count = FastLog2(data[i]) + log2Norm;
          var log2Floor = (int)log2Count;
          entropyBits -= data[i] * log2Count;
          if (log2Floor >= _TABLE_BITS)
            log2Floor = _TABLE_BITS - 1;

          histogramBits += _PopulationCountPrecision(log2Floor) + _LogCountBitLengths[log2Floor + 1];
          length = i;
          ++count;
        } else
          histogramBits += _LogCountBitLengths[0];
      }

      ++length;
    }

    if (count == 1)
      return 7;
    if (count == 2)
      return (int)entropyBits + 1 + 12 + _TABLE_BITS;

    histogramBits += _LengthBitLengths[length - 3];
    return histogramBits + (int)entropyBits + 1;
  }

  public static double PopulationCost(BrunsliHistogram histogram) => PopulationCost(histogram.Counts, histogram.Total);
}

/// <summary>Merges similar context histograms so fewer tables need storing.</summary>
/// <remarks>Converted from google/brunsli <c>cluster.h</c> (MIT); the greedy order is kept so output matches.</remarks>
internal static class BrunsliClustering {
  private const int _MIN_CLUSTERS_FOR_REMAP = 24;

  private struct _Pair {
    public int First;
    public int Second;
    public double CostCombined;
    public double CostDifference;

    /// <summary>Whether <paramref name="other"/> is the better merge: cheaper, then the closer pair.</summary>
    public readonly bool IsWorseThan(in _Pair other)
      => this.CostDifference != other.CostDifference
        ? this.CostDifference > other.CostDifference
        : this.Second - this.First > other.Second - other.First;
  }

  private static double _ClusterCostDifference(int sizeA, int sizeB) {
    var sizeC = sizeA + sizeB;
    return sizeA * BrunsliHistogramCoder.FastLog2(sizeA) + sizeB * BrunsliHistogramCoder.FastLog2(sizeB) - sizeC * BrunsliHistogramCoder.FastLog2(sizeC);
  }

  private static void _CompareAndPush(BrunsliHistogram[] histograms, int[] clusterSize, int first, int second, List<_Pair> pairs) {
    if (first == second)
      return;

    if (second < first)
      (first, second) = (second, first);

    var pair = new _Pair { First = first, Second = second };
    pair.CostDifference = 0.5 * _ClusterCostDifference(clusterSize[first], clusterSize[second]);
    pair.CostDifference -= histograms[first].BitCost;
    pair.CostDifference -= histograms[second].BitCost;
    var store = false;
    if (histograms[first].Total == 0) {
      pair.CostCombined = histograms[second].BitCost;
      store = true;
    } else if (histograms[second].Total == 0) {
      pair.CostCombined = histograms[first].BitCost;
      store = true;
    } else {
      var threshold = pairs.Count == 0 ? 1e99 : Math.Max(0.0, pairs[0].CostDifference);
      var combined = histograms[first].Clone();
      combined.AddHistogram(histograms[second]);
      var cost = BrunsliHistogramCoder.PopulationCost(combined);
      if (cost < threshold - pair.CostDifference) {
        pair.CostCombined = cost;
        store = true;
      }
    }

    if (!store)
      return;

    pair.CostDifference += pair.CostCombined;
    if (pairs.Count > 0 && pairs[0].IsWorseThan(pair)) {
      pairs.Add(pairs[0]);
      pairs[0] = pair;
    } else
      pairs.Add(pair);
  }

  private static int _Combine(BrunsliHistogram[] histograms, int[] clusterSize, int[] symbols, int offset, int count, int maxClusters) {
    var costThreshold = 0.0;
    var minClusterCount = 1;
    var clusters = new SortedSet<int>();
    for (var i = 0; i < count; ++i)
      clusters.Add(symbols[offset + i]);

    var list = new List<int>(clusters);
    var pairs = new List<_Pair>();
    for (var i = 0; i < list.Count; ++i)
      for (var j = i + 1; j < list.Count; ++j)
        _CompareAndPush(histograms, clusterSize, list[i], list[j], pairs);

    while (list.Count > minClusterCount) {
      if (pairs[0].CostDifference >= costThreshold) {
        costThreshold = 1e99;
        minClusterCount = maxClusters;
        continue;
      }

      var best1 = pairs[0].First;
      var best2 = pairs[0].Second;
      histograms[best1].AddHistogram(histograms[best2]);
      histograms[best1].BitCost = pairs[0].CostCombined;
      clusterSize[best1] += clusterSize[best2];
      for (var i = 0; i < count; ++i)
        if (symbols[offset + i] == best2)
          symbols[offset + i] = best1;

      for (var i = 0; i < list.Count; ++i)
        if (list[i] >= best2) {
          list.RemoveAt(i);
          break;
        }

      var kept = 0;
      for (var i = 0; i < pairs.Count; ++i) {
        var p = pairs[i];
        if (p.First == best1 || p.Second == best1 || p.First == best2 || p.Second == best2)
          continue;

        if (pairs[0].IsWorseThan(p)) {
          var front = pairs[0];
          pairs[0] = p;
          pairs[kept] = front;
        } else
          pairs[kept] = p;

        ++kept;
      }

      pairs.RemoveRange(kept, pairs.Count - kept);
      foreach (var cluster in list)
        _CompareAndPush(histograms, clusterSize, best1, cluster, pairs);
    }

    return list.Count;
  }

  private static double _BitCostDistance(BrunsliHistogram histogram, BrunsliHistogram candidate) {
    if (histogram.Total == 0)
      return 0.0;

    var combined = histogram.Clone();
    combined.AddHistogram(candidate);
    return BrunsliHistogramCoder.PopulationCost(combined) - candidate.BitCost;
  }

  private static void _Remap(BrunsliHistogram[] input, BrunsliHistogram[] output, int[] symbols, int offset, int count) {
    var all = new SortedSet<int>();
    for (var i = 0; i < count; ++i)
      all.Add(symbols[offset + i]);

    for (var i = 0; i < count; ++i) {
      var bestOut = i == 0 ? symbols[offset] : symbols[offset + i - 1];
      var bestBits = _BitCostDistance(input[offset + i], output[bestOut]);
      foreach (var k in all) {
        var bits = _BitCostDistance(input[offset + i], output[k]);
        if (bits < bestBits) {
          bestBits = bits;
          bestOut = k;
        }
      }

      symbols[offset + i] = bestOut;
    }

    foreach (var k in all)
      output[k].Clear();
    for (var i = 0; i < count; ++i)
      output[symbols[offset + i]].AddHistogram(input[offset + i]);
  }

  /// <summary>Clusters the histograms of <paramref name="bandCount"/> bands of <paramref name="contextsPerBand"/> contexts each.</summary>
  /// <param name="groupOffsets">First band of each group clustered on its own before the global pass.</param>
  /// <returns>The merged histograms and, per input context, the histogram it uses.</returns>
  public static (BrunsliHistogram[] Histograms, int[] ContextMap) Cluster(BrunsliHistogram[] input, int contextsPerBand, int bandCount, int[] groupOffsets, int maxHistograms) {
    var size = contextsPerBand * bandCount;
    var clusterSize = new int[size];
    Array.Fill(clusterSize, 1);
    var output = new BrunsliHistogram[size];
    var symbols = new int[size];
    for (var i = 0; i < size; ++i) {
      output[i] = input[i].Clone();
      output[i].BitCost = BrunsliHistogramCoder.PopulationCost(input[i]);
      symbols[i] = i;
    }

    if (contextsPerBand > 1)
      for (var i = 0; i < bandCount; ++i)
        _Combine(output, clusterSize, symbols, i * contextsPerBand, contextsPerBand, maxHistograms);

    var clusterCount = 0;
    if (groupOffsets.Length > 1)
      for (var i = 0; i < groupOffsets.Length; ++i) {
        var offset = groupOffsets[i] * contextsPerBand;
        var next = i + 1 < groupOffsets.Length ? groupOffsets[i + 1] * contextsPerBand : size;
        var count = next - offset;
        var clusters = _Combine(output, clusterSize, symbols, offset, count, maxHistograms);
        if (clusters is >= 2 and < _MIN_CLUSTERS_FOR_REMAP)
          _Remap(input, output, symbols, offset, count);

        clusterCount += clusters;
      }

    if (groupOffsets.Length <= 1 || clusterCount > maxHistograms) {
      clusterCount = _Combine(output, clusterSize, symbols, 0, size, maxHistograms);
      if (clusterCount is >= 2 and < _MIN_CLUSTERS_FOR_REMAP)
        _Remap(input, output, symbols, 0, size);
    }

    // Number the surviving histograms in order of first use.
    var newIndex = new Dictionary<int, int>();
    var result = new List<BrunsliHistogram>();
    for (var i = 0; i < size; ++i) {
      if (!newIndex.TryGetValue(symbols[i], out var index)) {
        index = result.Count;
        newIndex[symbols[i]] = index;
        result.Add(output[symbols[i]].Clone());
      }

      symbols[i] = index;
    }

    return (result.ToArray(), symbols);
  }
}
