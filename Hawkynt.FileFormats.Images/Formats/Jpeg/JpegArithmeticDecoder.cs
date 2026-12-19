using System;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>Decodes the arithmetic-coded scans of a DCT frame (SOF9, SOF10) into coefficient blocks.</summary>
/// <remarks>
/// <para>
/// ITU-T T.81 Annex D (the QM-coder), F.2.4 (sequential) and G.2 (progressive), converted from
/// libjpeg-turbo's <c>jdarith.c</c> (IJG licence; see THIRD-PARTY-NOTICE.IJG.txt). The C register
/// holds the interval base and the next input bits together, with the cut between them moving with
/// the bit counter, which spares the renormalisation of C that T.81's own flowcharts do.
/// </para>
/// <para>
/// Hitting a marker inside the coded data is legal here, unlike in a Huffman scan: the coder is fed
/// zero bytes from then on until the scan's last decision is made. A decision sequence that cannot
/// end — a magnitude over fifteen bits, a run past the end of the band — stops the scan where it is,
/// as libjpeg does, and leaves its remaining blocks as they were.
/// </para>
/// <para>
/// Coefficients are kept in zigzag order like everywhere else in this decoder, so libjpeg's
/// <c>jpeg_natural_order[k]</c> is just <c>k</c> here.
/// </para>
/// </remarks>
internal sealed class JpegArithmeticDecoder {

  /// <summary>Statistics bins a DC table needs (T.81 F.1.4.4.1.3 asks for 49).</summary>
  private const int _DC_BINS = 64;

  /// <summary>Statistics bins an AC table needs (T.81 F.1.4.4.2 asks for 245).</summary>
  private const int _AC_BINS = 256;

  private readonly byte[] _data;
  private int _position;
  private bool _markerReached;

  private long _c;
  private long _a;
  private int _ct;
  private bool _failed;

  private readonly byte[][] _dcStats = new byte[JpegArithmeticConditioning.TableCount][];
  private readonly byte[][] _acStats = new byte[JpegArithmeticConditioning.TableCount][];
  private readonly byte[] _fixedBin = [JpegArithmeticTable.FixedState];

  private JpegArithmeticDecoder(byte[] data, int position) {
    this._data = data;
    this._position = position;
    this._Reset();
  }

  /// <summary>Decodes one scan into the blocks of the components it carries.</summary>
  /// <param name="data">The whole file.</param>
  /// <param name="entropyStart">Where the scan's coded data begins, right after its SOS segment.</param>
  /// <param name="frame">The frame the scan belongs to; <see cref="JpegFrameHeader.IsProgressive"/> picks the procedure.</param>
  /// <param name="scan">The scan's header.</param>
  /// <param name="componentData">Every component's blocks, in frame order.</param>
  /// <param name="restartInterval">MCUs between restart markers, 0 for none.</param>
  /// <param name="conditioning">The DAC values in force for this scan.</param>
  /// <exception cref="InvalidDataException">The scan header is not one T.81 allows for this frame.</exception>
  public static void DecodeScan(
    byte[] data,
    int entropyStart,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegComponentData[] componentData,
    int restartInterval,
    JpegArithmeticConditioning conditioning
  ) {
    var progressive = frame.IsProgressive;
    _Validate(scan, progressive);

    var scanComponents = new int[scan.Components.Length];
    for (var i = 0; i < scanComponents.Length; ++i) {
      var index = Array.FindIndex(frame.Components, c => c.Id == scan.Components[i].ComponentId);
      if (index < 0)
        throw new InvalidDataException($"Scan names component {scan.Components[i].ComponentId}, which the frame has not got.");

      scanComponents[i] = index;
    }

    var decoder = new JpegArithmeticDecoder(data, entropyStart);
    var dcFirst = !progressive || scan.SpectralStart == 0 && scan.SuccessiveApproxHigh == 0;
    var hasAc = !progressive || scan.SpectralStart != 0;
    foreach (var (_, dcTable, acTable) in scan.Components) {
      if (dcFirst)
        decoder._dcStats[dcTable] ??= new byte[_DC_BINS];
      if (hasAc)
        decoder._acStats[acTable] ??= new byte[_AC_BINS];
    }

    var state = new ScanState(frame, scan, scanComponents, conditioning, progressive);
    var maxH = 1;
    var maxV = 1;
    foreach (var component in frame.Components) {
      maxH = Math.Max(maxH, (int)component.HSamplingFactor);
      maxV = Math.Max(maxV, (int)component.VSamplingFactor);
    }

    Span<short> scratch = stackalloc short[64];
    var restartsToGo = restartInterval;

    // Before every MCU but the first of an interval: step over the marker and start afresh. A scan
    // that went wrong is left alone until then, and picks up again after the marker, as in libjpeg.
    void Restart() {
      if (restartInterval == 0)
        return;

      if (restartsToGo == 0) {
        decoder._ProcessRestart(state);
        restartsToGo = restartInterval;
      }

      --restartsToGo;
    }

    if (scanComponents.Length == 1) {
      // A scan of one component is not interleaved: its MCU is one block, and the blocks run over the
      // component's own grid rather than the frame's padded one.
      var ci = scanComponents[0];
      var component = frame.Components[ci];
      var store = componentData[ci];
      var width = (frame.Width * component.HSamplingFactor + maxH - 1) / maxH;
      var height = (frame.Height * component.VSamplingFactor + maxV - 1) / maxV;
      var cols = Math.Min((width + 7) / 8, store.WidthInBlocks);
      var rows = Math.Min((height + 7) / 8, store.HeightInBlocks);
      for (var by = 0; by < rows; ++by)
        for (var bx = 0; bx < cols; ++bx) {
          Restart();
          if (!decoder._failed)
            decoder._DecodeInto(state, 0, store, bx, by, scratch);
        }

      return;
    }

    var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
    var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
    for (var mcuRow = 0; mcuRow < mcuRows; ++mcuRow)
      for (var mcuCol = 0; mcuCol < mcuCols; ++mcuCol) {
        Restart();
        for (var si = 0; si < scanComponents.Length; ++si) {
          var component = frame.Components[scanComponents[si]];
          var store = componentData[scanComponents[si]];
          for (var v = 0; v < component.VSamplingFactor; ++v)
            for (var h = 0; h < component.HSamplingFactor; ++h) {
              if (decoder._failed)
                continue;

              var bx = mcuCol * component.HSamplingFactor + h;
              var by = mcuRow * component.VSamplingFactor + v;
              if (bx < store.WidthInBlocks && by < store.HeightInBlocks)
                decoder._DecodeInto(state, si, store, bx, by, scratch);
              else {
                scratch.Clear();
                decoder._DecodeBlock(state, si, scratch);
              }
            }
        }
      }
  }

  /// <summary>What a scan's decoding procedures share: its parameters and the per-component predictors.</summary>
  private sealed class ScanState(JpegFrameHeader frame, JpegScanHeader scan, int[] scanComponents, JpegArithmeticConditioning conditioning, bool progressive) {
    public JpegScanHeader Scan { get; } = scan;
    public JpegArithmeticConditioning Conditioning { get; } = conditioning;
    public bool Progressive { get; } = progressive;
    public int[] LastDc { get; } = new int[scanComponents.Length];
    public int[] DcContext { get; } = new int[scanComponents.Length];
    public int ComponentCount => scanComponents.Length;
    public JpegFrameHeader Frame { get; } = frame;
  }

  /// <summary>Decodes into block (<paramref name="bx"/>, <paramref name="by"/>) of a component's store.</summary>
  /// <remarks>
  /// A store that keeps only DC coefficients has the block decoded whole into scratch and the DC
  /// taken from there: a sequential scan carries the AC coefficients between one DC and the next.
  /// </remarks>
  private void _DecodeInto(ScanState state, int scanIndex, JpegComponentData store, int bx, int by, Span<short> scratch) {
    var perBlock = store.CoefficientsPerBlock;
    var block = store.Coefficients.AsSpan((by * store.WidthInBlocks + bx) * perBlock, perBlock);
    if (perBlock == 64) {
      this._DecodeBlock(state, scanIndex, block);
      return;
    }

    scratch.Clear();
    scratch[0] = block[0];
    this._DecodeBlock(state, scanIndex, scratch);
    block[0] = scratch[0];
  }

  /// <summary>Refuses scan parameters T.81 does not allow, as libjpeg's <c>start_pass</c> does.</summary>
  private static void _Validate(JpegScanHeader scan, bool progressive) {
    foreach (var (_, dcTable, acTable) in scan.Components)
      if (dcTable >= JpegArithmeticConditioning.TableCount || acTable >= JpegArithmeticConditioning.TableCount)
        throw new InvalidDataException($"Scan selects arithmetic conditioning table {Math.Max(dcTable, acTable)}; only 0-3 exist.");

    if (!progressive)
      return;

    var ss = scan.SpectralStart;
    var se = scan.SpectralEnd;
    var bad = ss == 0
      ? se != 0
      : se < ss || se > 63 || scan.Components.Length != 1;
    if (!bad && scan.SuccessiveApproxHigh != 0)
      bad = scan.SuccessiveApproxHigh - 1 != scan.SuccessiveApproxLow;
    if (bad || scan.SuccessiveApproxLow > 13)
      throw new InvalidDataException($"Progressive scan parameters Ss={ss} Se={se} Ah={scan.SuccessiveApproxHigh} Al={scan.SuccessiveApproxLow} are not allowed.");
  }

  /// <summary>Decodes one block with whichever procedure the scan calls for.</summary>
  private void _DecodeBlock(ScanState state, int scanIndex, Span<short> block) {
    if (!state.Progressive) {
      this._DecodeSequential(state, scanIndex, block);
      return;
    }

    var scan = state.Scan;
    if (scan.SuccessiveApproxHigh == 0) {
      if (scan.SpectralStart == 0)
        this._DecodeDcFirst(state, scanIndex, block);
      else
        this._DecodeAcFirst(state, block);
    } else if (scan.SpectralStart == 0) {
      // T.81 G.1.3.1: the next bit of the two's complement DC value, at probability one half.
      if (this._Decode(this._fixedBin, 0) != 0)
        block[0] |= (short)(1 << scan.SuccessiveApproxLow);
    } else
      this._DecodeAcRefine(state, block);
  }

  /// <summary>Restarts the coder and its statistics after a restart marker, T.81 F.2.4.3 / G.2.</summary>
  private void _ProcessRestart(ScanState state) {
    this._StepOverRestartMarker();
    var scan = state.Scan;
    for (var i = 0; i < state.ComponentCount; ++i) {
      var (_, dcTable, acTable) = scan.Components[i];
      if (!state.Progressive || scan.SpectralStart == 0 && scan.SuccessiveApproxHigh == 0) {
        Array.Clear(this._dcStats[dcTable]!);
        state.LastDc[i] = 0;
        state.DcContext[i] = 0;
      }

      if (!state.Progressive || scan.SpectralStart != 0)
        Array.Clear(this._acStats[acTable]!);
    }

    this._Reset();
  }

  /// <summary>Moves past the next RSTn marker, skipping anything before it, as libjpeg's resynchronisation does.</summary>
  private void _StepOverRestartMarker() {
    var data = this._data;
    for (var at = this._position; at + 1 < data.Length; ++at) {
      if (data[at] != 0xFF)
        continue;

      var marker = data[at + 1];
      if (marker is 0x00 or 0xFF)
        continue;

      if (!JpegMarker.IsRst(marker)) {
        // Another marker: the scan is over early. Leave the reader before it, feeding zeros.
        this._position = at;
        this._markerReached = true;
        return;
      }

      // A restart marker out of sequence is taken anyway; the data after it is what there is.
      this._position = at + 2;
      this._markerReached = false;
      return;
    }

    this._position = data.Length;
    this._markerReached = true;
  }

  /// <summary>Puts the coder in the state T.81 D.2.7 starts a coded segment with.</summary>
  private void _Reset() {
    this._c = 0;
    this._a = 0;
    this._ct = -16; // the first two bytes are read before the first decision
    this._failed = false;
  }

  /// <summary>The next byte of coded data with stuffing removed, or zero once a marker has been met.</summary>
  private int _NextByte() {
    if (this._markerReached)
      return 0;

    var data = this._data;
    if (this._position >= data.Length) {
      this._markerReached = true;
      return 0;
    }

    var value = data[this._position++];
    if (value != 0xFF)
      return value;

    // Fill bytes may precede the byte after 0xFF.
    var at = this._position;
    while (at < data.Length && data[at] == 0xFF)
      ++at;

    if (at < data.Length && data[at] == 0x00) {
      this._position = at + 1;
      return 0xFF;
    }

    // A marker: stay in front of it, so a restart finds it, and feed zeros from here on.
    this._position = at - 1;
    this._markerReached = true;
    return 0;
  }

  /// <summary>Decodes one binary decision in the statistics bin <c>stats[index]</c>, T.81 D.2.4 to D.2.6.</summary>
  private int _Decode(byte[] stats, int index) {
    // Renormalisation and data input.
    while (this._a < 0x8000) {
      if (--this._ct < 0) {
        this._c = this._c << 8 | (long)this._NextByte();
        if ((this._ct += 8) < 0 && ++this._ct == 0)
          this._a = 0x8000; // two initial bytes are in; this becomes 0x10000 below
      }

      this._a <<= 1;
    }

    int bin = stats[index];
    var entry = JpegArithmeticTable.States[bin & 0x7F];
    var afterLps = (byte)(entry & 0xFF);
    var afterMps = (byte)(entry >> 8 & 0xFF);
    long qe = entry >>> 16;

    var temp = this._a - qe;
    this._a = temp;
    temp <<= this._ct;
    if (this._c >= temp) {
      this._c -= temp;
      // The less probable symbol's subinterval, with the conditional exchange.
      if (this._a < qe) {
        this._a = qe;
        stats[index] = (byte)((bin & 0x80) ^ afterMps);
      } else {
        this._a = qe;
        stats[index] = (byte)((bin & 0x80) ^ afterLps);
        bin ^= 0x80;
      }
    } else if (this._a < 0x8000) {
      // The more probable symbol's subinterval, with the conditional exchange.
      if (this._a < qe) {
        stats[index] = (byte)((bin & 0x80) ^ afterLps);
        bin ^= 0x80;
      } else
        stats[index] = (byte)((bin & 0x80) ^ afterMps);
    }

    return bin >> 7;
  }

  /// <summary>
  /// Decodes a DC difference in the conditioning context the previous one left, T.81 F.2.4.1, and
  /// sets the context for the next (F.1.4.4.1.2).
  /// </summary>
  /// <returns>The difference, or <c>null</c> when the magnitude overflowed and the scan has to stop.</returns>
  private int? _DecodeDcDifference(ScanState state, int scanIndex) {
    var table = state.Scan.Components[scanIndex].DcTableId;
    var stats = this._dcStats[table]!;
    var at = state.DcContext[scanIndex];
    if (this._Decode(stats, at) == 0) {
      state.DcContext[scanIndex] = 0;
      return 0;
    }

    var sign = this._Decode(stats, at + 1);
    at += 2 + sign;
    var m = this._Decode(stats, at);
    if (m != 0) {
      at = 20; // X1
      while (this._Decode(stats, at) != 0) {
        if ((m <<= 1) == 0x8000) {
          this._failed = true;
          return null;
        }

        ++at;
      }
    }

    var conditioning = state.Conditioning;
    if (m < (1 << conditioning.DcLower[table]) >> 1)
      state.DcContext[scanIndex] = 0;
    else if (m > (1 << conditioning.DcUpper[table]) >> 1)
      state.DcContext[scanIndex] = 12 + sign * 4;
    else
      state.DcContext[scanIndex] = 4 + sign * 4;

    var v = m;
    at += 14;
    while ((m >>= 1) != 0)
      if (this._Decode(stats, at) != 0)
        v |= m;

    ++v;
    return sign != 0 ? -v : v;
  }

  /// <summary>Decodes the magnitude and bits of a nonzero AC coefficient at index <paramref name="k"/>, T.81 F.2.4.2.</summary>
  /// <returns>The coefficient, or <c>null</c> when the magnitude overflowed.</returns>
  private int? _DecodeAcValue(byte[] stats, int at, int k, int kx) {
    var sign = this._Decode(this._fixedBin, 0);
    at += 2;
    var m = this._Decode(stats, at);
    if (m != 0 && this._Decode(stats, at) != 0) {
      m <<= 1;
      at = k <= kx ? 189 : 217;
      while (this._Decode(stats, at) != 0) {
        if ((m <<= 1) == 0x8000) {
          this._failed = true;
          return null;
        }

        ++at;
      }
    }

    var v = m;
    at += 14;
    while ((m >>= 1) != 0)
      if (this._Decode(stats, at) != 0)
        v |= m;

    ++v;
    return sign != 0 ? -v : v;
  }

  /// <summary>Decodes coefficients <paramref name="start"/> to <paramref name="end"/>, T.81 Figure F.20.</summary>
  private void _DecodeAcBand(int acTable, int kx, Span<short> block, int start, int end, int shift) {
    var stats = this._acStats[acTable]!;
    for (var k = start; k <= end; ++k) {
      var at = 3 * (k - 1);
      if (this._Decode(stats, at) != 0)
        return; // end of block

      while (this._Decode(stats, at + 1) == 0) {
        at += 3;
        if (++k > end) {
          this._failed = true;
          return;
        }
      }

      if (this._DecodeAcValue(stats, at, k, kx) is not { } value)
        return;

      block[k] = (short)(value << shift);
    }
  }

  /// <summary>One block of a sequential scan: DC difference then AC coefficients 1 to 63.</summary>
  private void _DecodeSequential(ScanState state, int scanIndex, Span<short> block) {
    if (this._DecodeDcDifference(state, scanIndex) is not { } difference)
      return;

    // The predictor wraps at sixteen bits, as T.81 F.2.1.3.1 has it computed modulo 65536.
    state.LastDc[scanIndex] = (state.LastDc[scanIndex] + difference) & 0xFFFF;
    block[0] = (short)state.LastDc[scanIndex];

    var acTable = state.Scan.Components[scanIndex].AcTableId;
    this._DecodeAcBand(acTable, state.Conditioning.AcK[acTable], block, 1, 63, 0);
  }

  /// <summary>One block of a progressive scan's first DC pass, T.81 G.2.</summary>
  private void _DecodeDcFirst(ScanState state, int scanIndex, Span<short> block) {
    if (this._DecodeDcDifference(state, scanIndex) is not { } difference)
      return;

    state.LastDc[scanIndex] = (state.LastDc[scanIndex] + difference) & 0xFFFF;
    block[0] = (short)(state.LastDc[scanIndex] << state.Scan.SuccessiveApproxLow);
  }

  /// <summary>One block of a progressive scan's first pass over an AC band, T.81 G.2.</summary>
  private void _DecodeAcFirst(ScanState state, Span<short> block) {
    var scan = state.Scan;
    var acTable = scan.Components[0].AcTableId;
    this._DecodeAcBand(acTable, state.Conditioning.AcK[acTable], block, scan.SpectralStart, scan.SpectralEnd, scan.SuccessiveApproxLow);
  }

  /// <summary>One block of a progressive AC refinement scan, T.81 Figure G.10 read backwards.</summary>
  private void _DecodeAcRefine(ScanState state, Span<short> block) {
    var scan = state.Scan;
    var stats = this._acStats[scan.Components[0].AcTableId]!;
    var plusOne = (short)(1 << scan.SuccessiveApproxLow);
    var minusOne = (short)(-1 << scan.SuccessiveApproxLow);

    // The end of block of the previous stage: past it, every coefficient is still zero.
    var previousEnd = scan.SpectralEnd;
    while (previousEnd > 0 && block[previousEnd] == 0)
      --previousEnd;

    for (var k = (int)scan.SpectralStart; k <= scan.SpectralEnd; ++k) {
      var at = 3 * (k - 1);
      if (k > previousEnd && this._Decode(stats, at) != 0)
        return; // end of block

      while (true) {
        if (block[k] != 0) {
          // A coefficient nonzero before gets its next bit, in the direction of its sign.
          if (this._Decode(stats, at + 2) != 0)
            block[k] += block[k] < 0 ? minusOne : plusOne;

          break;
        }

        if (this._Decode(stats, at + 1) != 0) {
          // A coefficient that becomes nonzero now.
          block[k] = this._Decode(this._fixedBin, 0) != 0 ? minusOne : plusOne;
          break;
        }

        at += 3;
        if (++k > scan.SpectralEnd) {
          this._failed = true;
          return;
        }
      }
    }
  }
}
