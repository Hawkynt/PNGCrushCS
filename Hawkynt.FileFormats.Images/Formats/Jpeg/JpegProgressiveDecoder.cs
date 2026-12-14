using System;

namespace FileFormat.Jpeg;

/// <summary>Decodes progressive JPEG entropy data into coefficient blocks (spectral selection + successive approximation).</summary>
internal static class JpegProgressiveDecoder {

  public static void DecodeScan(
    byte[] data,
    int entropyStart,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegHuffmanTable[] dcTables,
    JpegHuffmanTable[] acTables,
    JpegComponentData[] componentData,
    int restartInterval
  ) {
    var isDcScan = scan.SpectralStart == 0;
    var isFirstPass = scan.SuccessiveApproxHigh == 0;

    if (isDcScan) {
      if (isFirstPass)
        _DecodeDcFirst(data, entropyStart, frame, scan, dcTables, componentData, restartInterval);
      else
        _DecodeDcRefine(data, entropyStart, frame, scan, componentData, restartInterval);
    } else {
      if (isFirstPass)
        _DecodeAcFirst(data, entropyStart, frame, scan, acTables, componentData, restartInterval);
      else
        _DecodeAcRefine(data, entropyStart, frame, scan, acTables, componentData, restartInterval);
    }
  }

  private static void _DecodeDcFirst(
    byte[] data, int entropyStart, JpegFrameHeader frame, JpegScanHeader scan,
    JpegHuffmanTable[] dcTables, JpegComponentData[] componentData, int restartInterval
  ) {
    var reader = new JpegBitReader(data, entropyStart);
    var dcPred = new int[frame.Components.Length];
    var al = scan.SuccessiveApproxLow;

    _ForEachMcu(frame, scan, restartInterval, reader, dcPred,
      (compIdx, comp, scanComp, blockX, blockY) => {
        var dcTable = dcTables[scanComp.DcTableId];
        var block = componentData[compIdx].Blocks[blockY][blockX];

        var dcDiff = JpegHuffmanDecoder.DecodeDc(reader, dcTable);
        dcPred[compIdx] += dcDiff;
        block.Coefficients[0] = (short)(dcPred[compIdx] << al);
      });
  }

  private static void _DecodeDcRefine(
    byte[] data, int entropyStart, JpegFrameHeader frame, JpegScanHeader scan,
    JpegComponentData[] componentData, int restartInterval
  ) {
    var reader = new JpegBitReader(data, entropyStart);
    var dcPred = new int[frame.Components.Length];
    var al = scan.SuccessiveApproxLow;

    _ForEachMcu(frame, scan, restartInterval, reader, dcPred,
      (compIdx, comp, scanComp, blockX, blockY) => {
        var block = componentData[compIdx].Blocks[blockY][blockX];
        block.Coefficients[0] |= (short)(reader.ReadBit() << al);
      });
  }

  private static void _DecodeAcFirst(
    byte[] data, int entropyStart, JpegFrameHeader frame, JpegScanHeader scan,
    JpegHuffmanTable[] acTables, JpegComponentData[] componentData, int restartInterval
  ) {
    // AC-first progressive: single component per scan
    if (scan.Components.Length != 1)
      return;

    var reader = new JpegBitReader(data, entropyStart);
    var scanComp = scan.Components[0];
    var compIdx = _FindComponent(frame.Components, scanComp.ComponentId);
    if (compIdx < 0)
      return;

    var acTable = acTables[scanComp.AcTableId];
    var compData = componentData[compIdx];
    var comp = frame.Components[compIdx];
    var al = scan.SuccessiveApproxLow;
    var ss = scan.SpectralStart;
    var se = scan.SpectralEnd;

    var eobRun = 0;
    var rstCounter = 0;
    var mcuCount = 0;

    var (cols, rows) = _ScanGrid(frame, compIdx, compData);
    for (var blockY = 0; blockY < rows; ++blockY)
      for (var blockX = 0; blockX < cols; ++blockX) {
        if (restartInterval > 0 && mcuCount > 0 && mcuCount % restartInterval == 0) {
          reader.TryConsumeRestart(rstCounter);
          ++rstCounter;
          eobRun = 0;
        }

        var coef = compData.Blocks[blockY][blockX].Coefficients;

        if (eobRun > 0) {
          --eobRun;
          ++mcuCount;
          continue;
        }

        for (int k = ss; k <= se;) {
          var rs = reader.DecodeHuffman(acTable);
          var r = rs >> 4;
          var s = rs & 0x0F;

          if (s == 0) {
            if (r < 15) {
              eobRun = (1 << r) - 1;
              if (r > 0)
                eobRun += reader.ReadBits(r);
              break;
            }

            k += 16;
            continue;
          }

          k += r;
          if (k > se)
            break;

          coef[k] = (short)(reader.Receive(s) << al);
          ++k;
        }

        ++mcuCount;
      }
  }

  private static void _DecodeAcRefine(
    byte[] data, int entropyStart, JpegFrameHeader frame, JpegScanHeader scan,
    JpegHuffmanTable[] acTables, JpegComponentData[] componentData, int restartInterval
  ) {
    if (scan.Components.Length != 1)
      return;

    var reader = new JpegBitReader(data, entropyStart);
    var scanComp = scan.Components[0];
    var compIdx = _FindComponent(frame.Components, scanComp.ComponentId);
    if (compIdx < 0)
      return;

    var acTable = acTables[scanComp.AcTableId];
    var compData = componentData[compIdx];
    var al = scan.SuccessiveApproxLow;
    var ss = scan.SpectralStart;
    var se = scan.SpectralEnd;
    var p1 = 1 << al;
    var m1 = (-1) << al;

    var eobRun = 0;
    var rstCounter = 0;
    var mcuCount = 0;

    var (cols, rows) = _ScanGrid(frame, compIdx, compData);
    for (var blockY = 0; blockY < rows; ++blockY)
      for (var blockX = 0; blockX < cols; ++blockX) {
        if (restartInterval > 0 && mcuCount > 0 && mcuCount % restartInterval == 0) {
          reader.TryConsumeRestart(rstCounter);
          ++rstCounter;
          eobRun = 0;
        }

        var coef = compData.Blocks[blockY][blockX].Coefficients;

        if (eobRun > 0) {
          // Refine existing non-zero coefficients
          for (var k = ss; k <= se; ++k)
            if (coef[k] != 0) {
              var bit = reader.ReadBit();
              if (bit != 0)
                if ((coef[k] & p1) == 0)
                  coef[k] += (short)(coef[k] > 0 ? p1 : m1);
            }

          --eobRun;
          ++mcuCount;
          continue;
        }

        var k2 = ss;
        while (k2 <= se) {
          var rs = reader.DecodeHuffman(acTable);
          var r = rs >> 4;
          var s = rs & 0x0F;

          if (s == 0) {
            if (r < 15) {
              eobRun = (1 << r) - 1;
              if (r > 0)
                eobRun += reader.ReadBits(r);

              // Refine remaining non-zero
              while (k2 <= se) {
                if (coef[k2] != 0) {
                  var bit = reader.ReadBit();
                  if (bit != 0)
                    if ((coef[k2] & p1) == 0)
                      coef[k2] += (short)(coef[k2] > 0 ? p1 : m1);
                }

                ++k2;
              }

              break;
            }

            // ZRL: skip 16 zero/refine
            for (var i = 0; i < 16 && k2 <= se;) {
              if (coef[k2] != 0) {
                var bit = reader.ReadBit();
                if (bit != 0)
                  if ((coef[k2] & p1) == 0)
                    coef[k2] += (short)(coef[k2] > 0 ? p1 : m1);
              } else
                ++i;

              ++k2;
            }

            continue;
          }

          // The new coefficient's sign comes first in the stream, ahead of the correction bits of the
          // coefficients walked past on the way to it (G.1.2.3; libjpeg's decode_mcu_AC_refine reads
          // it there too). Reading it after them took a correction bit for the sign and every bit
          // after that one place late, until the next end-of-band.
          var sign = reader.ReadBit();

          // A new coefficient goes at the r-th zero counting from here — and the walk to it has to
          // carry on past any non-zero it meets, refining each. Stopping after r zeros and writing
          // wherever that landed overwrites a coefficient that was already there, which is what this
          // did: whole rows of a block came out wrong wherever a refinement scan met that case.
          var target = r;
          var placed = false;
          while (k2 <= se) {
            if (coef[k2] != 0) {
              var bit = reader.ReadBit();
              if (bit != 0)
                if ((coef[k2] & p1) == 0)
                  coef[k2] += (short)(coef[k2] > 0 ? p1 : m1);
            } else {
              if (target == 0) {
                placed = true;
                break;
              }

              --target;
            }

            ++k2;
          }

          if (!placed)
            break;

          coef[k2] = (short)(sign != 0 ? p1 : m1);
          ++k2;
        }

        ++mcuCount;
      }
  }

  private static void _ForEachMcu(
    JpegFrameHeader frame,
    JpegScanHeader scan,
    int restartInterval,
    JpegBitReader reader,
    int[] dcPred,
    Action<int, JpegComponentInfo, (byte ComponentId, byte DcTableId, byte AcTableId), int, int> blockAction
  ) {
    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      if (comp.HSamplingFactor > maxH) maxH = comp.HSamplingFactor;
      if (comp.VSamplingFactor > maxV) maxV = comp.VSamplingFactor;
    }

    var mcuWidth = maxH * 8;
    var mcuHeight = maxV * 8;
    var mcuCols = (frame.Width + mcuWidth - 1) / mcuWidth;
    var mcuRows = (frame.Height + mcuHeight - 1) / mcuHeight;

    // For interleaved scans with multiple components
    var isInterleaved = scan.Components.Length > 1;
    var rstCounter = 0;
    var mcuCount = 0;

    if (isInterleaved) {
      for (var mcuRow = 0; mcuRow < mcuRows; ++mcuRow)
        for (var mcuCol = 0; mcuCol < mcuCols; ++mcuCol) {
          if (restartInterval > 0 && mcuCount > 0 && mcuCount % restartInterval == 0) {
            reader.TryConsumeRestart(rstCounter);
            ++rstCounter;
            Array.Clear(dcPred);
          }

          for (var ci = 0; ci < scan.Components.Length; ++ci) {
            var scanComp = scan.Components[ci];
            var compIdx = _FindComponent(frame.Components, scanComp.ComponentId);
            if (compIdx < 0)
              continue;
            var comp = frame.Components[compIdx];

            for (var v = 0; v < comp.VSamplingFactor; ++v)
              for (var h = 0; h < comp.HSamplingFactor; ++h) {
                var bx = mcuCol * comp.HSamplingFactor + h;
                var by = mcuRow * comp.VSamplingFactor + v;
                blockAction(compIdx, comp, scanComp, bx, by);
              }
          }

          ++mcuCount;
        }
    } else {
      // Non-interleaved: single component
      var scanComp = scan.Components[0];
      var compIdx = _FindComponent(frame.Components, scanComp.ComponentId);
      if (compIdx < 0)
        return;
      var comp = frame.Components[compIdx];

      var blockCols = (frame.Width * comp.HSamplingFactor + maxH * 8 - 1) / (maxH * 8);
      var blockRows = (frame.Height * comp.VSamplingFactor + maxV * 8 - 1) / (maxV * 8);

      var blockCount = 0;
      for (var by = 0; by < blockRows; ++by)
        for (var bx = 0; bx < blockCols; ++bx) {
          if (restartInterval > 0 && blockCount > 0 && blockCount % restartInterval == 0) {
            reader.TryConsumeRestart(rstCounter);
            ++rstCounter;
            Array.Clear(dcPred);
          }

          blockAction(compIdx, comp, scanComp, bx, by);
          ++blockCount;
        }
    }
  }

  /// <summary>The blocks a non-interleaved scan of one component carries: its own grid, not the MCU grid.</summary>
  /// <remarks>
  /// A scan of one component covers ceil(componentWidth/8) by ceil(componentHeight/8) blocks in the
  /// component's raster order (ITU-T T.81 A.2.2). The store is allocated on the interleaved grid, which
  /// for a subsampled picture whose size is not a multiple of the MCU has padding blocks to the right
  /// and below; walking those as well put every block from the end of the first row onwards one
  /// position late, so the luma of a 17x9 4:2:2 progressive picture came out right only in its first
  /// block row.
  /// </remarks>
  private static (int Cols, int Rows) _ScanGrid(JpegFrameHeader frame, int compIdx, JpegComponentData compData) {
    var maxH = 1;
    var maxV = 1;
    foreach (var c in frame.Components) {
      if (c.HSamplingFactor > maxH) maxH = c.HSamplingFactor;
      if (c.VSamplingFactor > maxV) maxV = c.VSamplingFactor;
    }

    var comp = frame.Components[compIdx];
    var cols = (frame.Width * comp.HSamplingFactor + maxH * 8 - 1) / (maxH * 8);
    var rows = (frame.Height * comp.VSamplingFactor + maxV * 8 - 1) / (maxV * 8);
    return (Math.Min(cols, compData.WidthInBlocks), Math.Min(rows, compData.HeightInBlocks));
  }

  private static int _FindComponent(JpegComponentInfo[] components, byte id) {
    for (var i = 0; i < components.Length; ++i)
      if (components[i].Id == id)
        return i;
    return -1;
  }
}
