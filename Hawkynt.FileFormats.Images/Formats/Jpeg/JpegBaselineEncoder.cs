using System;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>Encodes coefficient blocks into baseline JPEG entropy data.</summary>
internal static class JpegBaselineEncoder {

  /// <summary>Encodes all coefficient blocks as a single baseline scan.</summary>
  public static void Encode(
    MemoryStream stream,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegHuffmanTable[] dcTables,
    JpegHuffmanTable[] acTables,
    JpegComponentData[] componentData,
    int restartInterval
  ) {
    var writer = new JpegBitWriter(stream);
    var dcPred = new int[frame.Components.Length];

    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      if (comp.HSamplingFactor > maxH) maxH = comp.HSamplingFactor;
      if (comp.VSamplingFactor > maxV) maxV = comp.VSamplingFactor;
    }

    var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
    var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);

    var rstCounter = 0;
    var mcuCount = 0;

    for (var mcuRow = 0; mcuRow < mcuRows; ++mcuRow)
      for (var mcuCol = 0; mcuCol < mcuCols; ++mcuCol) {
        if (restartInterval > 0 && mcuCount > 0 && mcuCount % restartInterval == 0) {
          writer.FlushBits();
          JpegMarkerWriter.WriteMarker(stream, (byte)(JpegMarker.RST0 + (rstCounter & 7)));
          ++rstCounter;
          Array.Clear(dcPred);
        }

        for (var ci = 0; ci < scan.Components.Length; ++ci) {
          var scanComp = scan.Components[ci];
          var compIdx = _FindComponent(frame.Components, scanComp.ComponentId);
          if (compIdx < 0)
            continue;

          var comp = frame.Components[compIdx];
          var dcTable = dcTables[scanComp.DcTableId];
          var acTable = acTables[scanComp.AcTableId];
          var compData = componentData[compIdx];

          for (var v = 0; v < comp.VSamplingFactor; ++v)
            for (var h = 0; h < comp.HSamplingFactor; ++h) {
              var bx = mcuCol * comp.HSamplingFactor + h;
              var by = mcuRow * comp.VSamplingFactor + v;

              if (bx >= compData.WidthInBlocks || by >= compData.HeightInBlocks) {
                // Encode an empty block for padding
                JpegHuffmanEncoder.EncodeDc(writer, dcTable, -dcPred[compIdx]);
                dcPred[compIdx] = 0;
                writer.WriteHuffmanCode(acTable.EhufCo[0x00], acTable.EhufSi[0x00]); // EOB
                continue;
              }

              var block = compData.Coefficients.AsSpan((by * compData.WidthInBlocks + bx) * 64, 64);

              // Encode DC
              var dcDiff = block[0] - dcPred[compIdx];
              dcPred[compIdx] = block[0];
              JpegHuffmanEncoder.EncodeDc(writer, dcTable, dcDiff);

              // Encode AC
              JpegHuffmanEncoder.EncodeAcBlock(writer, acTable, block, 1, 63);
            }
        }

        ++mcuCount;
      }

    writer.FlushBits();
  }

  /// <summary>Counts symbol frequencies for two-pass optimal Huffman (pass 1).</summary>
  /// <remarks>
  /// Counts are sums, and the only thing a block's symbols depend on beyond its own coefficients is
  /// the DC predictor, which is the DC of the component's previous block in MCU order, or zero
  /// after a restart. So bands of MCU rows are counted side by side, each starting from the
  /// predictors it can read straight off the coefficients, and their counts added up.
  /// </remarks>
  public static void CountFrequencies(
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegComponentData[] componentData,
    long[][] dcFreqs,
    long[][] acFreqs,
    int restartInterval
  ) {
    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      if (comp.HSamplingFactor > maxH) maxH = comp.HSamplingFactor;
      if (comp.VSamplingFactor > maxV) maxV = comp.VSamplingFactor;
    }

    var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
    var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);

    const int rowsPerBand = 8;
    var bands = (mcuRows + rowsPerBand - 1) / rowsPerBand;
    if (bands <= 1) {
      _CountMcuRows(frame, scan, componentData, dcFreqs, acFreqs, restartInterval, mcuCols, 0, mcuRows);
      return;
    }

    var partials = new (long[][] Dc, long[][] Ac)[bands];
    System.Threading.Tasks.Parallel.For(0, bands, band => {
      var dc = new long[dcFreqs.Length][];
      var ac = new long[acFreqs.Length][];
      for (var i = 0; i < dc.Length; ++i) dc[i] = new long[dcFreqs[i].Length];
      for (var i = 0; i < ac.Length; ++i) ac[i] = new long[acFreqs[i].Length];
      var first = band * rowsPerBand;
      _CountMcuRows(frame, scan, componentData, dc, ac, restartInterval, mcuCols, first, Math.Min(mcuRows, first + rowsPerBand));
      partials[band] = (dc, ac);
    });

    foreach (var (dc, ac) in partials) {
      for (var i = 0; i < dc.Length; ++i)
        for (var s = 0; s < dc[i].Length; ++s)
          dcFreqs[i][s] += dc[i][s];
      for (var i = 0; i < ac.Length; ++i)
        for (var s = 0; s < ac[i].Length; ++s)
          acFreqs[i][s] += ac[i][s];
    }
  }

  private static void _CountMcuRows(
    JpegFrameHeader frame, JpegScanHeader scan, JpegComponentData[] componentData,
    long[][] dcFreqs, long[][] acFreqs, int restartInterval, int mcuCols, int firstRow, int endRow
  ) {
    var dcPred = new int[frame.Components.Length];
    var mcuCount = firstRow * mcuCols;

    // The predictors the band starts from: each component's last block of the MCU before it,
    // unless a restart falls on the band's first MCU.
    if (mcuCount > 0 && !(restartInterval > 0 && mcuCount % restartInterval == 0)) {
      var previousRow = (mcuCount - 1) / mcuCols;
      var previousCol = (mcuCount - 1) % mcuCols;
      foreach (var scanComp in scan.Components) {
        var compIdx = _FindComponent(frame.Components, scanComp.ComponentId);
        if (compIdx < 0)
          continue;

        var comp = frame.Components[compIdx];
        var compData = componentData[compIdx];
        var bx = previousCol * comp.HSamplingFactor + comp.HSamplingFactor - 1;
        var by = previousRow * comp.VSamplingFactor + comp.VSamplingFactor - 1;
        dcPred[compIdx] = bx < compData.WidthInBlocks && by < compData.HeightInBlocks
          ? compData.Coefficients[(by * compData.WidthInBlocks + bx) * 64]
          : 0;
      }
    }

    for (var mcuRow = firstRow; mcuRow < endRow; ++mcuRow)
      for (var mcuCol = 0; mcuCol < mcuCols; ++mcuCol) {
        if (restartInterval > 0 && mcuCount > 0 && mcuCount % restartInterval == 0)
          Array.Clear(dcPred);

        for (var ci = 0; ci < scan.Components.Length; ++ci) {
          var scanComp = scan.Components[ci];
          var compIdx = _FindComponent(frame.Components, scanComp.ComponentId);
          if (compIdx < 0)
            continue;

          var comp = frame.Components[compIdx];
          var compData = componentData[compIdx];

          for (var v = 0; v < comp.VSamplingFactor; ++v)
            for (var h = 0; h < comp.HSamplingFactor; ++h) {
              var bx = mcuCol * comp.HSamplingFactor + h;
              var by = mcuRow * comp.VSamplingFactor + v;

              if (bx >= compData.WidthInBlocks || by >= compData.HeightInBlocks) {
                JpegHuffmanEncoder.CountDcFrequencies(dcFreqs[scanComp.DcTableId], -dcPred[compIdx]);
                dcPred[compIdx] = 0;
                ++acFreqs[scanComp.AcTableId][0x00]; // EOB
                continue;
              }

              var block = compData.Coefficients.AsSpan((by * compData.WidthInBlocks + bx) * 64, 64);

              var dcDiff = block[0] - dcPred[compIdx];
              dcPred[compIdx] = block[0];
              JpegHuffmanEncoder.CountDcFrequencies(dcFreqs[scanComp.DcTableId], dcDiff);
              JpegHuffmanEncoder.CountAcFrequencies(acFreqs[scanComp.AcTableId], block, 1, 63);
            }
        }

        ++mcuCount;
      }
  }

  private static int _FindComponent(JpegComponentInfo[] components, byte id) {
    for (var i = 0; i < components.Length; ++i)
      if (components[i].Id == id)
        return i;
    return -1;
  }
}
