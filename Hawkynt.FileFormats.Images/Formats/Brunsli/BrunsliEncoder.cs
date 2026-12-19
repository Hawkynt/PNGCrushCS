using System;
using System.Collections.Generic;
using System.IO.Compression;

namespace FileFormat.Brunsli;

/// <summary>Packs a parsed JPEG into a Brunsli stream.</summary>
/// <remarks>
/// Converted from google/brunsli <c>brunsli_encode.cc</c> (MIT). Every choice the reference makes is
/// kept, down to the floating-point cost model and the size fields' byte counts, so that the output
/// matches <c>cbrunsli</c> byte for byte.
/// </remarks>
internal sealed class BrunsliEncoder {
  private const int _BROTLI_QUALITY = 6;
  private const int _BROTLI_WINDOW_BITS = 18;
  private const int _MAX_HISTOGRAMS = 256;
  private const int _QUANT_FACTOR_BITS = 6;
  private const int _MAX_COEFFICIENT = 2054;
  private const int _STOCK_QUANT_TABLES = 8;

  private static readonly byte[] _ContextBitsBySize = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 6, 6, 6, 6, 6, 6];

  private sealed class _Meta {
    public int ContextOffset;
    public long ApproximateNonzeros;
    public int HorizontalSampling;
    public int VerticalSampling;
    public int ContextBits;
    public int WidthInBlocks;
    public int HeightInBlocks;
    public short[] Coefficients = [];
    public short[] DcErrors = [];
    public byte[] BlockState = [];
    public readonly int[] ZeroCounts = new int[64];
    public readonly int[] Quant = new int[64];
  }

  private readonly BrunsliJpegData _jpeg;
  private readonly _Meta[] _meta;
  private readonly List<BrunsliHistogram> _histograms = [];
  private readonly BrunsliDataStream _dcStream = new();
  private readonly BrunsliDataStream _acStream = new();
  private readonly bool _useLegacyContextModel;
  private int _contextCount;
  private BrunsliHistogram[] _clustered = [];
  private int[] _contextMap = [];
  private (int Frequency, int Start)[][] _ansTables = [];

  private BrunsliEncoder(BrunsliJpegData jpeg) {
    this._jpeg = jpeg;
    this._meta = new _Meta[jpeg.Components.Count];
    this._useLegacyContextModel = (jpeg.Version & 2) == 0;
  }

  /// <summary>Packs <paramref name="jpeg"/>; null when the model holds something Brunsli cannot represent.</summary>
  public static byte[]? Encode(BrunsliJpegData jpeg) {
    var encoder = new BrunsliEncoder(jpeg);
    return encoder._Encode();
  }

  /// <summary>Wraps a file verbatim, as section 9 of a fallback stream.</summary>
  public static byte[] EncodeFallback(byte[] original) {
    var header = BrunsliJpegParser.ParseHeader(original) ?? new BrunsliJpegData { Components = { new BrunsliComponent() } };
    header.Version = BrunsliJpegData.FallbackVersion;
    var output = new List<byte>(original.Length + 64);
    output.AddRange(BrunsliDecoder.Signature.ToArray());
    var maxLength = (long)original.Length + BrunsliDecoder.Signature.Length + 30;
    _WriteSection(output, BrunsliDecoder.HeaderTag, _EncodeHeader(header) ?? throw new InvalidOperationException("Fallback header cannot be written."), 1, maxLength);
    _WriteSection(output, BrunsliDecoder.OriginalJpegTag, original, _Base128Size((ulong)original.Length), maxLength);
    return output.ToArray();
  }

  private byte[]? _Encode() {
    var jpeg = this._jpeg;
    if (jpeg.Components.Count is 0 or > 4 || jpeg.Version is not (0 or 2 or 4 or 6))
      return null;
    if (!this._CalculateMeta())
      return null;

    foreach (var meta in this._meta)
      meta.ApproximateNonzeros = _SampleNonzeros(meta);
    foreach (var meta in this._meta)
      meta.ContextBits = _ContextBitsBySize[BrunsliContext.Log2Floor((uint)(meta.ApproximateNonzeros + 1))];

    this._contextCount = this._meta.Length;
    foreach (var meta in this._meta) {
      meta.ContextOffset = this._contextCount;
      this._contextCount += BrunsliTables.NonzeroContextSkip[meta.ContextBits];
    }

    if (!this._PredictDc())
      return null;

    this._EncodeDc();
    this._EncodeAc();

    var offsets = new int[this._meta.Length + 1];
    for (var i = 0; i < this._meta.Length; ++i)
      offsets[i + 1] = this._meta[i].ContextOffset;

    (this._clustered, this._contextMap) = BrunsliClustering.Cluster(this._histograms.ToArray(), BrunsliContext.AverageContextCount, this._contextCount, offsets, _MAX_HISTOGRAMS);

    var maxLength = _MaximumEncodedSize(jpeg);
    var output = new List<byte>();
    output.AddRange(BrunsliDecoder.Signature.ToArray());
    var header = _EncodeHeader(jpeg);
    var internals = _EncodeInternals(jpeg);
    var metadata = _EncodeMetaData(jpeg);
    var quant = _EncodeQuantData(jpeg);
    if (header == null || internals == null || metadata == null || quant == null)
      return null;

    if (!_WriteSection(output, BrunsliDecoder.HeaderTag, header, 1, maxLength)
        || !_WriteSection(output, BrunsliDecoder.JpegInternalsTag, internals, _Base128Size((ulong)_EstimateAuxDataSize(jpeg)), maxLength)
        || !_WriteSection(output, BrunsliDecoder.MetaDataTag, metadata, _Base128Size((ulong)(maxLength - output.Count)), maxLength)
        || !_WriteSection(output, BrunsliDecoder.QuantDataTag, quant, 2, maxLength))
      return null;

    var histograms = this._EncodeHistogramData();
    if (!_WriteSection(output, BrunsliDecoder.HistogramDataTag, histograms, _Base128Size((ulong)(maxLength - output.Count)), maxLength))
      return null;

    var dc = this._dcStream.Finish(this._contextMap, this._ansTables);
    if (!_WriteSection(output, BrunsliDecoder.DcDataTag, dc, _Base128Size((ulong)(maxLength - output.Count)), maxLength))
      return null;

    var ac = this._acStream.Finish(this._contextMap, this._ansTables);
    if (!_WriteSection(output, BrunsliDecoder.AcDataTag, ac, _Base128Size((ulong)(maxLength - output.Count)), maxLength))
      return null;

    return output.ToArray();
  }

  #region Framing

  private static int _Base128Size(ulong value) {
    var size = 1;
    for (; value >= 128; value >>= 7)
      ++size;

    return size;
  }

  private static void _AppendBase128(List<byte> output, ulong value) {
    do {
      output.Add((byte)((value & 0x7F) | (value >= 128 ? 0x80UL : 0)));
      value >>= 7;
    } while (value > 0);
  }

  /// <summary>Appends a section whose length field has the fixed width the reference reserved for it.</summary>
  private static bool _WriteSection(List<byte> output, int tag, byte[] content, int sizeBytes, long maxLength) {
    if (maxLength - output.Count < sizeBytes + 1 || (ulong)content.LongLength >> (7 * sizeBytes) != 0)
      return false;

    output.Add((byte)(tag << 3 | 2));
    var value = (ulong)content.LongLength;
    for (var i = 0; i < sizeBytes; ++i) {
      output.Add((byte)((value & 0x7F) | (i + 1 < sizeBytes ? 0x80UL : 0)));
      value >>= 7;
    }

    output.AddRange(content);
    return true;
  }

  private static long _EstimateAuxDataSize(BrunsliJpegData jpeg) {
    long size = jpeg.MarkerOrder.Count + 272L * jpeg.HuffmanCodes.Count + 7L * jpeg.Scans.Count + 16;
    foreach (var scan in jpeg.Scans)
      size += 7L * scan.ResetPoints.Count + 7L * scan.ExtraZeroRuns.Count;

    long paddingCount = jpeg.HasZeroPaddingBit ? jpeg.PaddingBits.Count : 0;
    size += (paddingCount + 43) >> 3;
    foreach (var data in jpeg.InterMarkerData)
      size += 5 + data.Length;

    return size;
  }

  /// <summary>The output buffer size the reference allocates; the width of some length fields derives from it.</summary>
  private static long _MaximumEncodedSize(BrunsliJpegData jpeg) {
    var size = (1L << 20) + _EstimateAuxDataSize(jpeg);
    foreach (var data in jpeg.AppData)
      size += data.Length;
    foreach (var data in jpeg.ComData)
      size += data.Length;

    size += jpeg.TailData.Length;
    foreach (var component in jpeg.Components)
      size += 232L * component.BlockCount;

    return size;
  }

  private static byte[]? _EncodeHeader(BrunsliJpegData jpeg) {
    var version = jpeg.Version;
    var isFallback = (version & 1) == BrunsliJpegData.FallbackVersion;
    if (isFallback && version != BrunsliJpegData.FallbackVersion)
      return null;
    if ((!isFallback && (jpeg.Width == 0 || jpeg.Height == 0)) || jpeg.Components.Count is 0 or > 4 || (version & ~7) != 0)
      return null;

    ulong subsampling = 0;
    var shift = 0;
    foreach (var component in jpeg.Components) {
      subsampling |= (ulong)(component.HorizontalSampling - 1) << (shift + 4) | (ulong)(component.VerticalSampling - 1) << shift;
      shift += 8;
    }

    var output = new List<byte>();
    void Value(int tag, ulong value) {
      output.Add((byte)(tag << 3));
      _AppendBase128(output, value);
    }

    Value(BrunsliDecoder.HeaderWidthTag, (ulong)jpeg.Width);
    Value(BrunsliDecoder.HeaderHeightTag, (ulong)jpeg.Height);
    Value(BrunsliDecoder.HeaderVersionAndComponentsTag, (ulong)(uint)(jpeg.Components.Count - 1 + 4 * version));
    Value(BrunsliDecoder.HeaderSubsamplingTag, subsampling);
    return output.ToArray();
  }

  #endregion

  #region Metadata

  private static byte[]? _ShortenAppMarker(byte[] segment) {
    if (segment.Length == 17 && segment.AsSpan(0, 9).SequenceEqual(BrunsliTables.App0Template.AsSpan(0, 9))
        && segment[9] is 1 or 2 && segment[10] < 4 && segment[15] == 0 && segment[16] == 0) {
      var xDensity = segment[11] << 8 | segment[12];
      var yDensity = segment[13] << 8 | segment[14];
      var densityIndex = -1;
      for (var k = 0; k < BrunsliTables.App0Densities.Length; ++k)
        if (xDensity == BrunsliTables.App0Densities[k] && yDensity == xDensity)
          densityIndex = k;

      if (densityIndex >= 0)
        return [(byte)(segment[9] - 1 + 2 * segment[10] + 8 * densityIndex)];
    }

    if (_MatchesExceptAt(segment, BrunsliTables.App2Template, 84))
      return [0x80, segment[84]];
    if (_MatchesExceptAt(segment, BrunsliTables.App12Template, 15))
      return [0x81, segment[15]];
    if (_MatchesExceptAt(segment, BrunsliTables.App14Template, 10))
      return [0x82, segment[10]];

    return null;
  }

  private static bool _MatchesExceptAt(byte[] segment, byte[] template, int at)
    => segment.Length == template.Length
       && segment.AsSpan(0, at).SequenceEqual(template.AsSpan(0, at))
       && segment.AsSpan(at + 1).SequenceEqual(template.AsSpan(at + 1));

  private static byte[]? _EncodeMetaData(BrunsliJpegData jpeg) {
    var metadata = new List<byte>();
    var shortened = 0;
    foreach (var segment in jpeg.AppData) {
      var code = _ShortenAppMarker(segment);
      if (code != null)
        ++shortened;

      metadata.AddRange(code ?? segment);
    }

    if (shortened > BrunsliDecoder.ShortMarkerLimit || jpeg.AppData.Count - shortened > BrunsliDecoder.MultibyteMarkerLimit
        || jpeg.ComData.Count > BrunsliDecoder.MultibyteMarkerLimit)
      return null;

    foreach (var segment in jpeg.ComData)
      metadata.AddRange(segment);

    if (jpeg.TailData.Length > 0) {
      metadata.Add(0xD9);
      metadata.AddRange(jpeg.TailData);
    }

    if (metadata.Count <= 1)
      return metadata.ToArray();

    var source = metadata.ToArray();
    var output = new List<byte>();
    _AppendBase128(output, (ulong)source.Length);
    var compressed = new byte[BrotliEncoder.GetMaxCompressedLength(source.Length)];
    if (!BrotliEncoder.TryCompress(source, compressed, out var written, _BROTLI_QUALITY, _BROTLI_WINDOW_BITS))
      return null;

    output.AddRange(compressed[..written]);
    return output.ToArray();
  }

  #endregion

  #region JPEG internals

  private static void _WriteVarint(int value, int maxBits, BrunsliBitWriter writer) {
    int b;
    for (b = 0; value != 0 && b < maxBits; ++b) {
      if (b + 1 != maxBits)
        writer.Write(1, 1);

      writer.Write(1, value & 1);
      value >>= 1;
    }

    if (b < maxBits)
      writer.Write(1, 0);
  }

  private static void _WriteLimitedVarint(ulong value, int chunkBits, int maxChunks, BrunsliBitWriter writer) {
    var mask = (1UL << chunkBits) - 1;
    for (var b = 0; b < maxChunks; ++b) {
      writer.Write(1, value != 0 ? 1 : 0);
      if (value == 0)
        break;

      writer.Write(chunkBits, value & mask);
      value >>= chunkBits;
    }
  }

  private static bool _MatchesStock(BrunsliHuffmanCode code, byte[] counts, short[] values, int index) {
    for (var i = 0; i < 16; ++i)
      if (code.Counts[i + 1] != counts[index * 16 + i])
        return false;

    var valueCount = values.Length / 2;
    for (var i = 0; i < valueCount; ++i)
      if (code.Values[i] != values[index * valueCount + i])
        return false;

    return true;
  }

  private static bool _EncodeHuffmanCode(BrunsliHuffmanCode code, bool isKnownLast, BrunsliBitWriter writer) {
    writer.Write(2, code.SlotId & 0xF);
    writer.Write(1, code.SlotId >> 4);
    if (!isKnownLast)
      writer.Write(1, code.IsLast ? 1 : 0);
    else if (!code.IsLast)
      return false;

    var isDc = code.SlotId >> 4 == 0;
    var stockCounts = isDc ? BrunsliTables.StockDcCounts : BrunsliTables.StockAcCounts;
    var stockValues = isDc ? BrunsliTables.StockDcValues : BrunsliTables.StockAcValues;
    for (var i = 0; i < 2; ++i) {
      if (!_MatchesStock(code, stockCounts, stockValues, i))
        continue;

      writer.Write(1, 1);
      writer.Write(1, i);
      return true;
    }

    writer.Write(1, 0);
    var maxLength = 16;
    while (maxLength > 0 && code.Counts[maxLength] == 0)
      --maxLength;
    if (code.Counts[0] != 0 || maxLength == 0)
      return false;

    writer.Write(4, maxLength - 1);
    var maxCount = isDc ? 12 : 256;
    var space = (1 << 16) - (1 << (16 - maxLength));
    var totalCount = 0;
    for (var i = 1; i <= maxLength; ++i) {
      var count = code.Counts[i] - (i == maxLength ? 1 : 0);
      var limit = Math.Min(maxCount - totalCount, space >> (16 - i));
      if (count > limit)
        return false;
      if (limit <= 0)
        continue;

      writer.Write(BrunsliContext.Log2Floor((uint)limit) + 1, count);
      totalCount += count;
      space -= count * (1 << (16 - i));
    }

    if (code.Values[totalCount] != 256)
      return false;

    var remaining = new List<byte>(isDc ? BrunsliTables.DefaultDcValues : BrunsliTables.DefaultAcValues);
    for (var i = 0; i < totalCount; ++i) {
      var value = code.Values[i];
      var index = (uint)value <= 255 ? remaining.IndexOf((byte)value) : -1;
      if (index < 0)
        return false;

      var bits = remaining.Count <= 1 ? 0 : BrunsliContext.Log2Floor((uint)remaining.Count - 1) + 1;
      remaining.RemoveAt(index);
      _WriteLimitedVarint((ulong)index, 2, (bits + 1) >> 1, writer);
    }

    return true;
  }

  private static bool _EncodeScanInfo(BrunsliScan scan, BrunsliBitWriter writer) {
    writer.Write(6, scan.SpectralStart);
    writer.Write(6, scan.SpectralEnd);
    writer.Write(4, scan.SuccessiveHigh);
    writer.Write(4, scan.SuccessiveLow);
    writer.Write(2, scan.Components.Count - 1);
    foreach (var component in scan.Components) {
      writer.Write(2, component.ComponentIndex);
      writer.Write(2, component.DcTable);
      writer.Write(2, component.AcTable);
    }

    var last = -1;
    foreach (var block in scan.ResetPoints) {
      writer.Write(1, 1);
      var difference = block - last - 1;
      if (difference >> 28 != 0)
        return false;

      _WriteVarint(difference, 28, writer);
      last = block;
    }

    writer.Write(1, 0);
    last = 0;
    foreach (var run in scan.ExtraZeroRuns) {
      writer.Write(1, 1);
      var difference = run.BlockIndex - last;
      if (difference >> 28 != 0)
        return false;

      _WriteVarint(difference, 28, writer);
      last = run.BlockIndex;
      if (run.Count > 1) {
        // Each further run is "another, at the same block": a set bit and a zero distance.
        var bits = 2 * (run.Count - 1);
        writer.Write(bits, 0x5555 & ((1 << bits) - 1));
      }
    }

    writer.Write(1, 0);
    return true;
  }

  private static byte[]? _EncodeInternals(BrunsliJpegData jpeg) {
    if (jpeg.MarkerOrder.Count == 0 || jpeg.MarkerOrder[^1] != 0xD9)
      return null;

    var writer = new BrunsliBitWriter();
    var haveDri = false;
    var scanCount = 0;
    foreach (var marker in jpeg.MarkerOrder) {
      if (marker < 0xC0)
        return null;

      writer.Write(6, marker - 0xC0);
      haveDri |= marker == 0xDD;
      if (marker == 0xDA)
        ++scanCount;
    }

    if (haveDri)
      writer.Write(16, jpeg.RestartInterval);

    if (jpeg.HuffmanCodes.Count is 0 or >= BrunsliDecoder.MaxDhtTables)
      return null;

    for (var i = 0; i < jpeg.HuffmanCodes.Count; ++i) {
      var isKnownLast = i + 1 == jpeg.HuffmanCodes.Count;
      writer.Write(1, isKnownLast ? 1 : 0);
      if (!_EncodeHuffmanCode(jpeg.HuffmanCodes[i], isKnownLast, writer))
        return null;
    }

    if (scanCount != jpeg.Scans.Count)
      return null;

    foreach (var scan in jpeg.Scans)
      if (!_EncodeScanInfo(scan, writer))
        return null;

    if (jpeg.QuantTables.Count is 0 or > 4)
      return null;

    writer.Write(2, jpeg.QuantTables.Count - 1);
    for (var i = 0; i < jpeg.QuantTables.Count; ++i) {
      var table = jpeg.QuantTables[i];
      writer.Write(2, table.Index);
      if (i != jpeg.QuantTables.Count - 1)
        writer.Write(1, table.IsLast ? 1 : 0);
      else if (!table.IsLast)
        return null;

      writer.Write(4, table.Precision);
    }

    var components = jpeg.Components;
    var idScheme = components.Count == 1 && components[0].Id == 1 ? 1
      : components.Count == 3 && components[0].Id == 1 && components[1].Id == 2 && components[2].Id == 3 ? 0
      : components.Count == 3 && components[0].Id == 'R' && components[1].Id == 'G' && components[2].Id == 'B' ? 2
      : 3;
    writer.Write(2, idScheme);
    if (idScheme == 3)
      foreach (var component in components)
        writer.Write(8, component.Id);

    var paddingCount = jpeg.HasZeroPaddingBit ? jpeg.PaddingBits.Count : 0;
    if (paddingCount > jpeg.PaddingBitsLimit)
      return null;

    _WriteLimitedVarint((ulong)paddingCount, 8, 4, writer);
    for (var i = 0; i < paddingCount; ++i)
      writer.Write(1, jpeg.PaddingBits[i] & 1);

    writer.JumpToByteBoundary();
    foreach (var data in jpeg.InterMarkerData) {
      var length = new List<byte>();
      _AppendBase128(length, (ulong)data.Length);
      writer.AppendBytes(length.ToArray());
      writer.AppendBytes(data);
    }

    return writer.ToArray();
  }

  private static int _FindBestMatrix(int[] values, bool isChroma, byte[] approximation) {
    const int maxDifferenceCost = 33;
    const int worstLength = 65 * (maxDifferenceCost + 1);
    var bestQ = 0;
    var bestLength = worstLength;
    for (var q = 0; q < 1 << _QUANT_FACTOR_BITS; ++q) {
      BrunsliDecoder.FillQuantMatrix(isChroma, q, approximation);
      var lastDifference = 0;
      var length = 0;
      for (var k = 0; k < 64; ++k) {
        var j = BrunsliTables.NaturalOrder[k];
        var newDifference = values[j] - approximation[j];
        var difference = newDifference - lastDifference;
        lastDifference = newDifference;
        if (difference == 0)
          continue;

        ++length;
        difference = Math.Abs(difference) - 1;
        if (difference == 0)
          ++length;
        else if (difference > 65535) {
          length = worstLength;
          break;
        } else {
          var differenceLength = BrunsliContext.Log2Floor((uint)difference) + 1;
          if (differenceLength == 16)
            --differenceLength;

          length += 2 * differenceLength + 1;
        }
      }

      if (length < bestLength) {
        bestLength = length;
        bestQ = q;
      }
    }

    BrunsliDecoder.FillQuantMatrix(isChroma, bestQ, approximation);
    return bestQ;
  }

  private static byte[]? _EncodeQuantData(BrunsliJpegData jpeg) {
    var writer = new BrunsliBitWriter();
    writer.Write(2, jpeg.QuantTables.Count - 1);
    var approximation = new byte[64];
    for (var i = 0; i < jpeg.QuantTables.Count; ++i) {
      var values = jpeg.QuantTables[i].Values;
      foreach (var value in values)
        if (value == 0)
          return null;

      var isChroma = i > 0;
      var stock = -1;
      for (var j = 0; j < _STOCK_QUANT_TABLES && stock < 0; ++j) {
        var table = BrunsliTables.StockQuantTables.AsSpan(((isChroma ? 8 : 0) + j) * 64, 64);
        var match = true;
        for (var k = 0; match && k < 64; ++k)
          match = values[k] == table[k];

        if (match)
          stock = j;
      }

      writer.Write(1, stock < 0 ? 1 : 0);
      if (stock >= 0) {
        writer.Write(3, stock);
        continue;
      }

      writer.Write(_QUANT_FACTOR_BITS, _FindBestMatrix(values, isChroma, approximation));
      var lastDifference = 0;
      for (var k = 0; k < 64; ++k) {
        var j = BrunsliTables.NaturalOrder[k];
        var newDifference = values[j] - approximation[j];
        var difference = newDifference - lastDifference;
        lastDifference = newDifference;
        writer.Write(1, difference != 0 ? 1 : 0);
        if (difference == 0)
          continue;

        writer.Write(1, difference < 0 ? 1 : 0);
        difference = Math.Abs(difference) - 1;
        if (difference > 65535)
          return null;

        _WriteVarint(difference, 16, writer);
      }
    }

    foreach (var component in jpeg.Components)
      writer.Write(2, component.QuantIndex);

    return writer.ToArray();
  }

  #endregion

  #region Coefficient modelling

  private bool _CalculateMeta() {
    var jpeg = this._jpeg;
    for (var i = 0; i < this._meta.Length; ++i) {
      var component = jpeg.Components[i];
      if (component.QuantIndex >= jpeg.QuantTables.Count)
        return false;

      var meta = new _Meta {
        HorizontalSampling = component.HorizontalSampling,
        VerticalSampling = component.VerticalSampling,
        WidthInBlocks = jpeg.McuColumns * component.HorizontalSampling,
        HeightInBlocks = jpeg.McuRows * component.VerticalSampling,
        Coefficients = component.Coefficients,
      };
      if (meta.Coefficients.Length < meta.WidthInBlocks * meta.HeightInBlocks * 64)
        return false;

      jpeg.QuantTables[component.QuantIndex].Values.CopyTo(meta.Quant, 0);
      this._meta[i] = meta;
    }

    return true;
  }

  /// <summary>Estimates the non-zero count from every fifth block and counts zeros per position for the coding order.</summary>
  private static long _SampleNonzeros(_Meta meta) {
    long blocks = (long)meta.WidthInBlocks * meta.HeightInBlocks;
    if (blocks < 32 * 32)
      return 64 * blocks;

    const int stride = 5;
    long total = 0;
    for (long i = 0; i < blocks; i += stride) {
      var x = (int)(i % meta.WidthInBlocks);
      var y = (int)(i / meta.WidthInBlocks);
      var at = (y * meta.WidthInBlocks + x) * 64;
      for (var k = 0; k < 64; ++k)
        if (meta.Coefficients[at + k] == 0)
          ++meta.ZeroCounts[k];

      total += 64;
    }

    foreach (var zeros in meta.ZeroCounts)
      total -= zeros;

    meta.ZeroCounts[0] = 0;
    return total * stride;
  }

  private bool _PredictDc() {
    foreach (var meta in this._meta) {
      var stride = meta.WidthInBlocks * 64;
      meta.DcErrors = new short[meta.WidthInBlocks * meta.HeightInBlocks];
      meta.BlockState = new byte[meta.DcErrors.Length];
      for (var y = 0; y < meta.HeightInBlocks; ++y)
        for (var x = 0; x < meta.WidthInBlocks; ++x) {
          var at = y * stride + x * 64;
          var error = meta.Coefficients[at] - BrunsliContext.PredictDc(meta.Coefficients, at, x, y, stride);
          if (Math.Abs(error) > _MAX_COEFFICIENT)
            return false;

          meta.DcErrors[y * meta.WidthInBlocks + x] = (short)error;
        }
    }

    return true;
  }

  private void _ResizeHistograms(int bands) {
    while (this._histograms.Count < bands * BrunsliContext.AverageContextCount)
      this._histograms.Add(new());
  }

  private void _AddCode(BrunsliDataStream stream, int code, int band, int context) {
    var index = band * BrunsliContext.AverageContextCount + context;
    stream.AddCode(code, index);
    this._histograms[index].Add(code);
  }

  /// <summary>Codes a magnitude: 1..8 as a symbol of their own, larger as a size class plus extra bits.</summary>
  private void _AddMagnitude(BrunsliDataStream stream, int absolute, int band, int context, BrunsliProbability[] firstExtraBit, int firstExtraBitAt) {
    if (absolute <= BrunsliContext.DirectCodes) {
      this._AddCode(stream, absolute - 1, band, context);
      return;
    }

    var baseCode = absolute - BrunsliContext.DirectCodes + 1;
    var bits = BrunsliContext.Log2Floor((uint)baseCode) - 1;
    this._AddCode(stream, BrunsliContext.DirectCodes + bits, band, context);
    var extraBits = baseCode - (2 << bits);
    stream.AddBit(ref firstExtraBit[firstExtraBitAt + bits], (extraBits >> bits) & 1);
    if (bits > 0)
      stream.AddBits(bits, extraBits & ((1 << bits) - 1));
  }

  private void _EncodeDc() {
    var meta = this._meta;
    var stream = this._dcStream;
    var states = new BrunsliDcState[meta.Length];
    for (var i = 0; i < meta.Length; ++i)
      states[i] = new(meta[i].WidthInBlocks);

    this._ResizeHistograms(meta.Length);
    var mcuRows = meta[0].HeightInBlocks / meta[0].VerticalSampling;
    for (var mcuY = 0; mcuY < mcuRows; ++mcuY)
    for (var i = 0; i < meta.Length; ++i) {
      var c = states[i];
      var m = meta[i];
      var width = m.WidthInBlocks;
      var y = mcuY * m.VerticalSampling;
      for (var iy = 0; iy < m.VerticalSampling; ++iy, ++y)
        for (var x = 0; x < width; ++x) {
          var coefficient = m.DcErrors[y * width + x];
          var sign = coefficient > 0 ? 1 : coefficient < 0 ? 2 : 0;
          var absolute = Math.Abs((int)coefficient);
          var isEmpty = coefficient == 0 && _AcIsZero(m.Coefficients, (y * width + x) * 64);
          var emptyContext = BrunsliContext.IsEmptyBlockContext(c.PreviousIsNonEmpty, x);
          stream.AddBit(ref c.IsEmptyBlock[emptyContext], isEmpty ? 0 : 1);
          c.PreviousIsNonEmpty[x + 1] = isEmpty ? 0 : 1;
          m.BlockState[y * width + x] = (byte)(isEmpty ? 1 : 0);
          if (!isEmpty) {
            var isZero = coefficient == 0;
            stream.AddBit(ref c.IsZero, isZero ? 1 : 0);
            if (!isZero) {
              var averageContext = BrunsliContext.WeightedAverageContextDc(c.PreviousAbsolute, x);
              var signContext = c.PreviousSign[x + 1] * 3 + c.PreviousSign[x];
              stream.AddBit(ref c.Sign[signContext], sign - 1);
              this._AddMagnitude(stream, absolute, i, averageContext, c.FirstExtraBit, 0);
            }
          }

          c.PreviousSign[x + 1] = sign;
          c.PreviousAbsolute[x + 2] = absolute;
        }
    }
  }

  private static bool _AcIsZero(short[] coefficients, int at) {
    for (var k = 1; k < 64; ++k)
      if (coefficients[at + k] != 0)
        return false;

    return true;
  }

  private static void _ComputeCoefficientOrder(int[] zeroCounts, int[] order) {
    var positions = new int[64];
    for (var i = 0; i < 64; ++i)
      positions[i] = i;

    // Stable: equal counts keep zigzag order.
    Array.Sort(positions, (a, b) => {
      var byCount = zeroCounts[BrunsliTables.NaturalOrder[a]].CompareTo(zeroCounts[BrunsliTables.NaturalOrder[b]]);
      return byCount != 0 ? byCount : a.CompareTo(b);
    });
    for (var i = 0; i < 64; ++i)
      order[i] = BrunsliTables.NaturalOrder[positions[i]];
  }

  private static void _EncodeCoefficientOrder(int[] order, BrunsliDataStream stream) {
    var items = new List<int>(64);
    for (var i = 0; i < 64; ++i)
      items.Add(i);

    var lehmer = new int[64];
    for (var i = 0; i < 64; ++i) {
      var index = items.IndexOf(BrunsliTables.ZigZagOrder[order[i]]);
      lehmer[i] = index;
      items.RemoveAt(index);
    }

    var tail = 63;
    while (tail >= 1 && lehmer[tail] == 0)
      --tail;
    for (var i = 1; i <= tail; ++i)
      ++lehmer[i];

    const int span = 16;
    for (var i = 0; i < 64; i += span) {
      var start = i > 0 ? i : 1;
      var hasNonZero = false;
      for (var j = start; j < i + span; ++j)
        hasNonZero |= lehmer[j] != 0;

      stream.AddBits(1, hasNonZero ? 1 : 0);
      if (!hasNonZero)
        continue;

      for (var j = start; j < i + span; ++j) {
        int v;
        for (v = lehmer[j]; v >= 7; v -= 7)
          stream.AddBits(3, 7);

        stream.AddBits(3, v);
      }
    }
  }

  private void _EncodeAc() {
    var meta = this._meta;
    var stream = this._acStream;
    var states = new BrunsliAcState[meta.Length];
    for (var i = 0; i < meta.Length; ++i) {
      states[i] = new(meta[i].WidthInBlocks);
      _ComputeCoefficientOrder(meta[i].ZeroCounts, states[i].Order);
      BrunsliContext.ComputeAcPredictMultipliers(meta[i].Quant, states[i].MultiplierRow, states[i].MultiplierColumn);
    }

    this._ResizeHistograms(this._contextCount);
    foreach (var state in states)
      _EncodeCoefficientOrder(state.Order, stream);

    var contextModes = this._useLegacyContextModel ? 64 : 0;
    var block = new short[64];
    var encoded = new short[64];
    var mcuRows = meta[0].HeightInBlocks / meta[0].VerticalSampling;
    for (var mcuY = 0; mcuY < mcuRows; ++mcuY)
    for (var i = 0; i < meta.Length; ++i) {
      var c = states[i];
      var m = meta[i];
      var width = m.WidthInBlocks;
      var stride = width * 64;
      var coefficients = m.Coefficients;
      var y = mcuY * m.VerticalSampling;
      var previousRowDelta = (1 - 2 * (y & 1)) * (width + 3) * 64;
      for (var iy = 0; iy < m.VerticalSampling; ++iy, ++y) {
        var previousSign = 64;
        var previousAbsolute = ((y & 1) * (width + 3) + 2) * 64;
        for (var x = 0; x < width; ++x) {
          var at = y * stride + x * 64;
          Array.Clear(block);
          var lastNonzero = 0;
          if (m.BlockState[y * width + x] == 0) {
            for (var k = 1; k < 64; ++k) {
              block[k] = coefficients[at + c.Order[k]];
              if (block[k] != 0)
                lastNonzero = k;
            }

            var nonzeroContext = BrunsliContext.NumNonzerosContext(c.PreviousNumNonzeros, x, y);
            _EncodeNumNonzeros(lastNonzero, c.NumNonzeros, nonzeroContext * BrunsliContext.NonzeroTreeSize, stream);
          }

          for (var k = 63; k > lastNonzero; --k) {
            c.PreviousSign[previousSign + k] = 0;
            c.PreviousAbsolute[previousAbsolute + k] = 0;
          }

          var nonzeros = 0;
          Array.Clear(encoded);
          for (var k = lastNonzero; k >= 1; --k) {
            var coefficient = block[k];
            var isZero = coefficient == 0;
            if (k < lastNonzero) {
              var bucket = BrunsliTables.NonzeroBuckets[nonzeros - 1];
              stream.AddBit(ref c.IsZero[bucket * 64 + k], isZero ? 1 : 0);
            }

            if (isZero) {
              c.PreviousSign[previousSign + k] = 0;
              c.PreviousAbsolute[previousAbsolute + k] = 0;
              continue;
            }

            var sign = coefficient > 0 ? 0 : 1;
            var absolute = Math.Abs((int)coefficient);
            var natural = c.Order[k];
            var contextType = BrunsliTables.ContextAlgorithm[contextModes + natural];
            var averageContext = 0;
            var signContext = BrunsliContext.MaxAverageContext;
            if ((contextType & 1) != 0 && y > 0) {
              var offset = natural & 7;
              (averageContext, signContext) = BrunsliContext.AcPredictContextRow(coefficients, at - stride + offset, encoded, offset, c.MultiplierColumn, offset * 8);
            } else if ((contextType & 2) != 0 && x > 0) {
              var offset = natural & ~7;
              (averageContext, signContext) = BrunsliContext.AcPredictContextColumn(coefficients, at - 64 + offset, encoded, offset, c.MultiplierRow, offset);
            } else if (contextType == 0) {
              averageContext = BrunsliContext.WeightedAverageContext(c.PreviousAbsolute, previousAbsolute + k, previousRowDelta);
              signContext = c.PreviousSign[previousSign + k] * 3 + c.PreviousSign[previousSign + k - 64];
            }

            stream.AddBit(ref c.Sign[signContext * 64 + k], sign);
            c.PreviousSign[previousSign + k] = sign + 1;
            var band = m.ContextOffset + BrunsliContext.ZeroDensityContext(nonzeros, k, m.ContextBits);
            this._AddMagnitude(stream, absolute, band, averageContext, c.FirstExtraBit, k * 10);
            ++nonzeros;
            encoded[natural] = coefficient;
            c.PreviousAbsolute[previousAbsolute + k] = absolute;
          }

          c.PreviousNumNonzeros[x] = (byte)nonzeros;
          previousSign += 64;
          previousAbsolute += 64;
        }

        previousRowDelta = -previousRowDelta;
      }
    }
  }

  private static void _EncodeNumNonzeros(int value, BrunsliProbability[] probabilities, int offset, BrunsliDataStream stream) {
    var node = 1;
    for (var mask = 1 << (BrunsliContext.NonzeroBits - 1); mask != 0; mask >>= 1) {
      var bit = (value & mask) != 0 ? 1 : 0;
      stream.AddBit(ref probabilities[offset + node - 1], bit);
      node = 2 * node + bit;
    }
  }

  private byte[] _EncodeHistogramData() {
    var writer = new BrunsliBitWriter();
    foreach (var meta in this._meta)
      writer.Write(3, meta.ContextBits);

    BrunsliContextMapEncoder.Write(this._contextMap, this._clustered.Length, writer);
    this._ansTables = new (int, int)[this._clustered.Length][];
    for (var i = 0; i < this._clustered.Length; ++i)
      this._ansTables[i] = BrunsliHistogramCoder.BuildAndWrite(this._clustered[i].Counts, writer);

    return writer.ToArray();
  }

  #endregion
}

/// <summary>
/// Interleaves an ANS stream, a raw bit stream and a binary arithmetic coder into one stream of
/// 16-bit words, in the order the decoder will want them.
/// </summary>
/// <remarks>
/// Each coder reserves the word it will fill next, so the decoder finds it where it needs it. ANS
/// codes last-in-first-out, so its symbols are only turned into words at the end, walking backwards.
/// </remarks>
internal sealed class BrunsliDataStream {
  private struct _Word {
    public int Context;
    public ushort Value;
    public byte Code;
    public byte Bits;
  }

  private _Word[] _words = new _Word[1024];
  private int _position = 3;
  private int _bitWriterPosition;
  private int _arithmeticPosition0 = 1;
  private int _arithmeticPosition1 = 2;
  private uint _low;
  private uint _high = uint.MaxValue;
  private uint _bitValue;
  private int _bitCount;

  private int _Reserve() {
    if (this._position == this._words.Length)
      Array.Resize(ref this._words, this._words.Length * 2);

    return this._position++;
  }

  public void AddCode(int code, int context) {
    var at = this._Reserve();
    this._words[at] = new() { Context = context, Code = (byte)code };
  }

  public void AddBits(int count, int bits) {
    this._bitValue |= (uint)bits << this._bitCount;
    this._bitCount += count;
    if (this._bitCount <= 16)
      return;

    this._words[this._bitWriterPosition] = new() { Bits = 16, Value = (ushort)this._bitValue };
    this._bitWriterPosition = this._Reserve();
    this._bitValue >>= 16;
    this._bitCount -= 16;
  }

  public void AddBit(ref BrunsliProbability probability, int bit) {
    var p = (uint)probability.Value;
    probability.Add(bit);
    var split = this._low + (uint)(((ulong)(this._high - this._low) * p) >> 8);
    if (bit != 0)
      this._low = split + 1;
    else
      this._high = split;

    if (((this._low ^ this._high) >> 16) != 0)
      return;

    this._words[this._arithmeticPosition0] = new() { Bits = 16, Value = (ushort)(this._high >> 16) };
    this._arithmeticPosition0 = this._arithmeticPosition1;
    this._arithmeticPosition1 = this._Reserve();
    this._low <<= 16;
    this._high = this._high << 16 | 0xFFFF;
  }

  /// <summary>Flushes all three coders and returns the section's bytes.</summary>
  public byte[] Finish(int[] contextMap, (int Frequency, int Start)[][] tables) {
    this._words[this._bitWriterPosition] = new() { Bits = 16, Value = (ushort)this._bitValue };
    this._words[this._arithmeticPosition0] = new() { Bits = 16, Value = (ushort)(this._high >> 16) };
    this._words[this._arithmeticPosition1] = new() { Bits = 16, Value = (ushort)this._high };

    var state = BrunsliAnsDecoder.Signature << 16;
    var count = 2;
    for (var i = this._position - 1; i >= 0; --i) {
      ref var word = ref this._words[i];
      if (word.Bits != 0) {
        ++count;
        continue;
      }

      var (frequency, start) = tables[contextMap[word.Context]][word.Code];
      if (state >> (32 - BrunsliAnsDecoder.LogTableSize) >= frequency) {
        word.Value = (ushort)state;
        word.Bits = 16;
        state >>= 16;
        ++count;
      }

      state = ((state / (uint)frequency) << BrunsliAnsDecoder.LogTableSize) + state % (uint)frequency + (uint)start;
    }

    var output = new byte[2 * count];
    var at = 0;
    void Put(uint value) {
      output[at++] = (byte)value;
      output[at++] = (byte)(value >> 8);
    }

    Put(state >> 16);
    Put(state);
    for (var i = 0; i < this._position; ++i)
      if (this._words[i].Bits != 0)
        Put(this._words[i].Value);

    return output;
  }
}
