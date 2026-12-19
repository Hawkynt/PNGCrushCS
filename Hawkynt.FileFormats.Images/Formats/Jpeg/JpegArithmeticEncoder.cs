using System;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>Codes the scans of a DCT frame with the arithmetic coder (SOF9 sequential, SOF10 progressive).</summary>
/// <remarks>
/// <para>
/// ITU-T T.81 Annex D (the QM-coder), F.1.4 (sequential) and G.1.3 (progressive), converted from
/// libjpeg-turbo's <c>jcarith.c</c> (IJG licence; see THIRD-PARTY-NOTICE.IJG.txt). The output
/// bytes are produced with libjpeg's carry handling: a byte that may still be raised by a carry is
/// held back, runs of 0xFF behind it are counted rather than written, and zero bytes at the very end
/// of a segment are dropped ("Pacman" termination, D.1.8), which is why a coded segment from here
/// matches libjpeg's byte for byte.
/// </para>
/// <para>
/// The conditioning is always T.81's default — L = 0, U = 1, Kx = 5 — which is what libjpeg writes
/// too; the DAC segment that states it is the caller's to write.
/// </para>
/// </remarks>
internal sealed class JpegArithmeticEncoder {

  private const int _DC_BINS = 64;
  private const int _AC_BINS = 256;

  /// <summary>The default conditioning this encoder codes with (T.81 F.1.4.4.1.4, F.1.4.4.2.1).</summary>
  public const int DcLower = 0;
  public const int DcUpper = 1;
  public const int AcK = 5;

  private readonly Stream _output;
  private long _c;
  private long _a;
  private long _sc;
  private long _zc;
  private int _ct;
  private int _buffer;

  private readonly byte[][] _dcStats = new byte[JpegArithmeticConditioning.TableCount][];
  private readonly byte[][] _acStats = new byte[JpegArithmeticConditioning.TableCount][];
  private readonly byte[] _fixedBin = [JpegArithmeticTable.FixedState];

  private JpegArithmeticEncoder(Stream output) {
    this._output = output;
    this._Reset();
  }

  /// <summary>Codes one scan of the frame's coefficients, restart markers included, to <paramref name="output"/>.</summary>
  /// <param name="output">Where the coded segment goes; the SOS segment before it is the caller's.</param>
  /// <param name="frame">The frame; <see cref="JpegFrameHeader.IsProgressive"/> picks the procedure.</param>
  /// <param name="scan">The scan to code.</param>
  /// <param name="componentData">Every component's coefficients, in frame order and zigzag order.</param>
  /// <param name="restartInterval">MCUs between restart markers, 0 for none.</param>
  public static void EncodeScan(Stream output, JpegFrameHeader frame, JpegScanHeader scan, JpegComponentData[] componentData, int restartInterval) {
    var count = scan.Components.Length;
    var indices = new int[count];
    for (var i = 0; i < count; ++i) {
      var index = Array.FindIndex(frame.Components, c => c.Id == scan.Components[i].ComponentId);
      if (index < 0)
        throw new ArgumentException($"Scan names component {scan.Components[i].ComponentId}, which the frame has not got.", nameof(scan));

      indices[i] = index;
    }

    var progressive = frame.IsProgressive;
    var encoder = new JpegArithmeticEncoder(output);
    foreach (var (_, dcTable, acTable) in scan.Components) {
      if (!progressive || scan.SpectralStart == 0 && scan.SuccessiveApproxHigh == 0)
        encoder._dcStats[dcTable] ??= new byte[_DC_BINS];
      if (!progressive || scan.SpectralEnd != 0)
        encoder._acStats[acTable] ??= new byte[_AC_BINS];
    }

    var lastDc = new int[count];
    var dcContext = new int[count];
    var restartsToGo = restartInterval;
    var restartNumber = 0;

    void Restart() {
      if (restartInterval == 0)
        return;

      if (restartsToGo == 0) {
        encoder._Finish();
        output.WriteByte(0xFF);
        output.WriteByte((byte)(JpegMarker.RST0 + restartNumber));
        restartNumber = (restartNumber + 1) & 7;
        for (var i = 0; i < count; ++i) {
          var (_, dcTable, acTable) = scan.Components[i];
          if (!progressive || scan.SpectralStart == 0 && scan.SuccessiveApproxHigh == 0) {
            Array.Clear(encoder._dcStats[dcTable]!);
            lastDc[i] = 0;
            dcContext[i] = 0;
          }

          if (!progressive || scan.SpectralEnd != 0)
            Array.Clear(encoder._acStats[acTable]!);
        }

        encoder._Reset();
        restartsToGo = restartInterval;
      }

      --restartsToGo;
    }

    void Block(int scanIndex, ReadOnlySpan<short> block) {
      if (!progressive) {
        encoder._EncodeSequential(scan.Components[scanIndex], block, ref lastDc[scanIndex], ref dcContext[scanIndex]);
        return;
      }

      if (scan.SuccessiveApproxHigh == 0) {
        if (scan.SpectralStart == 0)
          encoder._EncodeDcFirst(scan.Components[scanIndex].DcTableId, block[0] >> scan.SuccessiveApproxLow, ref lastDc[scanIndex], ref dcContext[scanIndex]);
        else
          encoder._EncodeAcFirst(scan, block);
      } else if (scan.SpectralStart == 0)
        encoder._Encode(encoder._fixedBin, 0, block[0] >> scan.SuccessiveApproxLow & 1);
      else
        encoder._EncodeAcRefine(scan, block);
    }

    var maxH = 1;
    var maxV = 1;
    foreach (var component in frame.Components) {
      maxH = Math.Max(maxH, (int)component.HSamplingFactor);
      maxV = Math.Max(maxV, (int)component.VSamplingFactor);
    }

    if (count == 1) {
      var component = frame.Components[indices[0]];
      var store = componentData[indices[0]];
      var cols = ((frame.Width * component.HSamplingFactor + maxH - 1) / maxH + 7) / 8;
      var rows = ((frame.Height * component.VSamplingFactor + maxV - 1) / maxV + 7) / 8;
      for (var by = 0; by < rows; ++by)
        for (var bx = 0; bx < cols; ++bx) {
          Restart();
          Block(0, store.Coefficients.AsSpan((by * store.WidthInBlocks + bx) * 64, 64));
        }
    } else {
      var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
      var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
      for (var mcuRow = 0; mcuRow < mcuRows; ++mcuRow)
        for (var mcuCol = 0; mcuCol < mcuCols; ++mcuCol) {
          Restart();
          for (var si = 0; si < count; ++si) {
            var component = frame.Components[indices[si]];
            var store = componentData[indices[si]];
            for (var v = 0; v < component.VSamplingFactor; ++v)
              for (var h = 0; h < component.HSamplingFactor; ++h) {
                var bx = mcuCol * component.HSamplingFactor + h;
                var by = mcuRow * component.VSamplingFactor + v;
                Block(si, store.Coefficients.AsSpan((by * store.WidthInBlocks + bx) * 64, 64));
              }
          }
        }
    }

    encoder._Finish();
  }

  /// <summary>The coder's state at the start of a coded segment, T.81 D.1.7.</summary>
  private void _Reset() {
    this._c = 0;
    this._a = 0x10000;
    this._sc = 0;
    this._zc = 0;
    this._ct = 11;
    this._buffer = -1; // nothing held back yet
  }

  private void _Emit(int value) => this._output.WriteByte((byte)value);

  private void _EmitPendingZeros() {
    for (; this._zc > 0; --this._zc)
      this._Emit(0x00);
  }

  /// <summary>Writes the held-back byte raised by a carry, and turns the stacked 0xFF bytes into pending zeros.</summary>
  private void _Carry() {
    if (this._buffer >= 0) {
      this._EmitPendingZeros();
      this._Emit(this._buffer + 1);
      if (this._buffer + 1 == 0xFF)
        this._Emit(0x00);
    }

    this._zc += this._sc;
    this._sc = 0;
  }

  /// <summary>Writes the held-back byte and the stacked 0xFF bytes, which no carry can reach any more.</summary>
  private void _Settle() {
    if (this._buffer == 0)
      ++this._zc;
    else if (this._buffer >= 0) {
      this._EmitPendingZeros();
      this._Emit(this._buffer);
    }

    if (this._sc == 0)
      return;

    this._EmitPendingZeros();
    for (; this._sc > 0; --this._sc) {
      this._Emit(0xFF);
      this._Emit(0x00);
    }
  }

  /// <summary>Ends a coded segment with as few bytes as decode the same, T.81 D.1.8.</summary>
  private void _Finish() {
    // The value in the final interval with the most trailing zero bits.
    var temp = (this._a - 1 + this._c) & 0xFFFF0000L;
    this._c = temp < this._c ? temp + 0x8000 : temp;

    this._c <<= this._ct;
    if ((this._c & 0xF8000000L) != 0)
      this._Carry();
    else
      this._Settle();

    // The last bytes only if they are not zero: a decoder reads zeros past the end anyway.
    if ((this._c & 0x7FFF800L) == 0)
      return;

    this._EmitPendingZeros();
    var high = (int)(this._c >> 19 & 0xFF);
    this._Emit(high);
    if (high == 0xFF)
      this._Emit(0x00);

    if ((this._c & 0x7F800L) == 0)
      return;

    var low = (int)(this._c >> 11 & 0xFF);
    this._Emit(low);
    if (low == 0xFF)
      this._Emit(0x00);
  }

  /// <summary>Codes one binary decision in the statistics bin <c>stats[index]</c>, T.81 D.1.4 to D.1.6.</summary>
  private void _Encode(byte[] stats, int index, int value) {
    int bin = stats[index];
    var entry = JpegArithmeticTable.States[bin & 0x7F];
    var afterLps = (byte)(entry & 0xFF);
    var afterMps = (byte)(entry >> 8 & 0xFF);
    long qe = entry >>> 16;

    this._a -= qe;
    if (value != bin >> 7) {
      // The less probable symbol, with the conditional exchange.
      if (this._a >= qe) {
        this._c += this._a;
        this._a = qe;
      }

      stats[index] = (byte)((bin & 0x80) ^ afterLps);
    } else {
      // The more probable symbol: nothing more to do while the interval is still large enough.
      if (this._a >= 0x8000)
        return;

      if (this._a < qe) {
        this._c += this._a;
        this._a = qe;
      }

      stats[index] = (byte)((bin & 0x80) ^ afterMps);
    }

    // Renormalisation and output.
    do {
      this._a <<= 1;
      this._c <<= 1;
      if (--this._ct != 0)
        continue;

      var temp = this._c >> 19;
      if (temp > 0xFF) {
        this._Carry();
        // The three spacer bits in C keep the new byte from being 0xFF here.
        this._buffer = (int)(temp & 0xFF);
      } else if (temp == 0xFF)
        ++this._sc; // might still be raised by a carry
      else {
        this._Settle();
        this._buffer = (int)(temp & 0xFF);
      }

      this._c &= 0x7FFFF;
      this._ct += 8;
    } while (this._a < 0x8000);
  }

  /// <summary>Codes a DC difference and moves the conditioning context on, T.81 F.1.4.1 and F.1.4.4.1.</summary>
  private void _EncodeDcDifference(int table, int difference, ref int context) {
    var stats = this._dcStats[table]!;
    var at = context;
    if (difference == 0) {
      this._Encode(stats, at, 0);
      context = 0;
      return;
    }

    this._Encode(stats, at, 1);
    var v = difference;
    if (v > 0) {
      this._Encode(stats, at + 1, 0);
      at += 2;
      context = 4;
    } else {
      v = -v;
      this._Encode(stats, at + 1, 1);
      at += 3;
      context = 8;
    }

    var m = 0;
    if ((v -= 1) != 0) {
      this._Encode(stats, at, 1);
      m = 1;
      var v2 = v;
      at = 20; // X1
      while ((v2 >>= 1) != 0) {
        this._Encode(stats, at, 1);
        m <<= 1;
        ++at;
      }
    }

    this._Encode(stats, at, 0);
    if (m < (1 << DcLower) >> 1)
      context = 0;
    else if (m > (1 << DcUpper) >> 1)
      context += 8;

    at += 14;
    while ((m >>= 1) != 0)
      this._Encode(stats, at, (m & v) != 0 ? 1 : 0);
  }

  /// <summary>Codes the magnitude category and bits of a nonzero AC value, T.81 Figures F.8 and F.9.</summary>
  private void _EncodeAcMagnitude(byte[] stats, int at, int k, int v) {
    at += 2;
    var m = 0;
    if ((v -= 1) != 0) {
      this._Encode(stats, at, 1);
      m = 1;
      var v2 = v;
      if ((v2 >>= 1) != 0) {
        this._Encode(stats, at, 1);
        m <<= 1;
        at = k <= AcK ? 189 : 217;
        while ((v2 >>= 1) != 0) {
          this._Encode(stats, at, 1);
          m <<= 1;
          ++at;
        }
      }
    }

    this._Encode(stats, at, 0);
    at += 14;
    while ((m >>= 1) != 0)
      this._Encode(stats, at, (m & v) != 0 ? 1 : 0);
  }

  /// <summary>The magnitude of a coefficient after the point transform, which rounds towards zero.</summary>
  private static int _Shifted(short coefficient, int shift) => (coefficient < 0 ? -coefficient : coefficient) >> shift;

  /// <summary>Codes AC coefficients <paramref name="start"/> to <paramref name="end"/> of a block, T.81 Figure F.5.</summary>
  private void _EncodeAcBand(int table, ReadOnlySpan<short> block, int start, int end, int shift) {
    var stats = this._acStats[table]!;
    var last = end;
    while (last > 0 && _Shifted(block[last], shift) == 0)
      --last;

    var k = start;
    for (; k <= last; ++k) {
      var at = 3 * (k - 1);
      this._Encode(stats, at, 0); // not the end of the block
      int v;
      while ((v = _Shifted(block[k], shift)) == 0) {
        this._Encode(stats, at + 1, 0);
        at += 3;
        ++k;
      }

      this._Encode(stats, at + 1, 1);
      this._Encode(this._fixedBin, 0, block[k] < 0 ? 1 : 0);
      this._EncodeAcMagnitude(stats, at, k, v);
    }

    if (k <= end)
      this._Encode(stats, 3 * (k - 1), 1); // end of block
  }

  /// <summary>One block of a sequential scan.</summary>
  private void _EncodeSequential((byte ComponentId, byte DcTableId, byte AcTableId) component, ReadOnlySpan<short> block, ref int lastDc, ref int context) {
    var difference = block[0] - lastDc;
    lastDc = block[0];
    this._EncodeDcDifference(component.DcTableId, difference, ref context);
    this._EncodeAcBand(component.AcTableId, block, 1, 63, 0);
  }

  /// <summary>One block of a progressive first DC pass: the point-transformed DC, differenced.</summary>
  private void _EncodeDcFirst(int table, int dc, ref int lastDc, ref int context) {
    var difference = dc - lastDc;
    lastDc = dc;
    this._EncodeDcDifference(table, difference, ref context);
  }

  /// <summary>One block of a progressive first AC pass.</summary>
  private void _EncodeAcFirst(JpegScanHeader scan, ReadOnlySpan<short> block)
    => this._EncodeAcBand(scan.Components[0].AcTableId, block, scan.SpectralStart, scan.SpectralEnd, scan.SuccessiveApproxLow);

  /// <summary>One block of a progressive AC refinement, T.81 Figure G.10.</summary>
  private void _EncodeAcRefine(JpegScanHeader scan, ReadOnlySpan<short> block) {
    var stats = this._acStats[scan.Components[0].AcTableId]!;
    var al = scan.SuccessiveApproxLow;
    var ah = scan.SuccessiveApproxHigh;

    // The end of block now, and the end of block of the previous stage.
    int last = scan.SpectralEnd;
    while (last > 0 && _Shifted(block[last], al) == 0)
      --last;

    var previousLast = last;
    while (previousLast > 0 && _Shifted(block[previousLast], ah) == 0)
      --previousLast;

    int k = scan.SpectralStart;
    for (; k <= last; ++k) {
      var at = 3 * (k - 1);
      if (k > previousLast)
        this._Encode(stats, at, 0); // not the end of the block

      while (true) {
        var v = _Shifted(block[k], al);
        if (v != 0) {
          if (v >> 1 != 0)
            this._Encode(stats, at + 2, v & 1); // a coefficient nonzero before: its next bit
          else {
            this._Encode(stats, at + 1, 1); // one that becomes nonzero now
            this._Encode(this._fixedBin, 0, block[k] < 0 ? 1 : 0);
          }

          break;
        }

        this._Encode(stats, at + 1, 0);
        at += 3;
        ++k;
      }
    }

    if (k <= scan.SpectralEnd)
      this._Encode(stats, 3 * (k - 1), 1); // end of block
  }
}
