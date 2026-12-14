using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace FileFormat.Jpeg;

/// <summary>Encodes coefficient blocks into the entropy-coded segments of a progressive JPEG.</summary>
/// <remarks>
/// Converted from libjpeg-turbo's <c>jcphuff.c</c> (IJG licence, see THIRD-PARTY-NOTICE.IJG.txt):
/// the four scan coders, the end-of-band run with its buffered correction bits, and the restart
/// handling. One instance either writes a scan or, with no stream, counts the symbols that writing
/// it would use, so an optimised Huffman table is built from exactly the symbols the scan then
/// asks it for.
/// <para/>
/// Three faults sat in the coder this replaced, each enough to make libjpeg report the file corrupt:
/// <list type="bullet">
/// <item>A refinement scan treated a coefficient whose magnitude was not yet visible at this scan's
/// point transform (|c| &gt;&gt; Al == 0, but c != 0) as newly non-zero, where it is still a zero.</item>
/// <item>A refinement scan deferred a run of sixteen zeros (ZRL) until the next newly non-zero
/// coefficient, writing the correction bits of the coefficients after those sixteen zeros before
/// the ZRL that the decoder reads first. libjpeg emits the ZRL at the first non-zero coefficient
/// past the run, whatever its history.</item>
/// <item>A scan of a single component is not interleaved, so it covers only the blocks the
/// component's own dimensions need, not the ones padded out to whole MCUs; every scan of luma in a
/// subsampled picture carried a column or row of blocks too many.</item>
/// </list>
/// The first DC scan's Huffman table was also counted in raster order per component, not in the MCU
/// order it is written in, so a subsampled picture could ask its table for a symbol it lacked.
/// </remarks>
internal sealed class JpegProgressiveEncoder {

  /// <summary>libjpeg's cap on the correction bits held back for one end-of-band run.</summary>
  private const int _MAX_CORR_BITS = 1000;

  /// <summary>The longest end-of-band run a symbol can carry: EOB14 plus fourteen bits.</summary>
  private const int _MAX_EOB_RUN = 0x7FFF;

  private readonly JpegBitWriter? _writer;
  private readonly long[]? _frequencies;
  private readonly JpegHuffmanTable? _acTable;
  private readonly int _maxEobRun;
  private readonly byte[] _correctionBits = new byte[_MAX_CORR_BITS];

  private int _eobRun;
  private int _bufferedEnd;

  private JpegProgressiveEncoder(JpegBitWriter? writer, long[]? frequencies, JpegHuffmanTable? acTable, int maxEobRun) {
    this._writer = writer;
    this._frequencies = frequencies;
    this._acTable = acTable;
    this._maxEobRun = maxEobRun;
  }

  /// <summary>Writes one progressive scan's entropy-coded data, restart markers included.</summary>
  /// <param name="allowEobRuns">Whether the AC tables carry the EOBn symbols an end-of-band run
  /// longer than one block needs. Tables built by <see cref="CountScan"/> do; the standard tables
  /// of Annex K do not, so with them every band ends in its own EOB.</param>
  public static void EncodeScan(
    MemoryStream stream,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegHuffmanTable[] dcTables,
    JpegHuffmanTable[] acTables,
    JpegComponentData[] componentData,
    int restartInterval,
    bool allowEobRuns = true
  ) {
    var writer = new JpegBitWriter(stream);
    var acTable = scan.SpectralStart > 0 ? acTables[scan.Components[0].AcTableId] : null;
    var coder = new JpegProgressiveEncoder(writer, null, acTable, allowEobRuns ? _MAX_EOB_RUN : 1);
    coder._Run(stream, frame, scan, dcTables, componentData, restartInterval, null);
  }

  /// <summary>Counts the Huffman symbols one progressive scan would write.</summary>
  /// <param name="dcFrequencies">Per DC table id, 257 counters; used by a first DC scan.</param>
  /// <param name="acFrequencies">Per AC table id, 257 counters; used by an AC scan.</param>
  public static void CountScan(
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegComponentData[] componentData,
    int restartInterval,
    long[][] dcFrequencies,
    long[][] acFrequencies
  ) {
    var acCounts = scan.SpectralStart > 0 ? acFrequencies[scan.Components[0].AcTableId] : null;
    var coder = new JpegProgressiveEncoder(null, acCounts, null, _MAX_EOB_RUN);
    coder._Run(null, frame, scan, [], componentData, restartInterval, dcFrequencies);
  }

  private bool _IsGathering => this._writer == null;

  private void _Run(
    MemoryStream? stream,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegHuffmanTable[] dcTables,
    JpegComponentData[] componentData,
    int restartInterval,
    long[][]? dcFrequencies
  ) {
    var isDc = scan.SpectralStart == 0;
    var isFirst = scan.SuccessiveApproxHigh == 0;
    if (!isDc && scan.Components.Length != 1)
      throw new InvalidOperationException("A progressive AC scan holds exactly one component.");

    var al = scan.SuccessiveApproxLow;
    var ss = scan.SpectralStart;
    var se = scan.SpectralEnd;

    var scanComponents = new int[scan.Components.Length];
    for (var i = 0; i < scanComponents.Length; ++i) {
      scanComponents[i] = _FindComponent(frame.Components, scan.Components[i].ComponentId);
      if (scanComponents[i] < 0)
        throw new InvalidOperationException($"The scan names component {scan.Components[i].ComponentId}, which the frame has not got.");
    }

    var lastDc = new int[scanComponents.Length];
    var restartsToGo = restartInterval;
    var nextRestart = 0;

    void EncodeBlock(int scanIndex, ReadOnlySpan<short> block) {
      if (isDc) {
        if (isFirst)
          this._EncodeDcFirst(block, al, ref lastDc[scanIndex], dcTables, dcFrequencies, scan.Components[scanIndex].DcTableId);
        else
          this._writer?.WriteBits((block[0] >> al) & 1, 1);
      } else if (isFirst)
        this._EncodeAcFirst(block, ss, se, al);
      else
        this._EncodeAcRefine(block, ss, se, al);
    }

    void BeforeMcu() {
      if (restartInterval <= 0)
        return;

      if (restartsToGo == 0) {
        this._EmitRestart(stream, nextRestart);
        Array.Clear(lastDc);
        restartsToGo = restartInterval;
        nextRestart = (nextRestart + 1) & 7;
      }

      --restartsToGo;
    }

    if (scanComponents.Length == 1) {
      // Not interleaved: one block is one MCU, and the scan covers just the blocks the component's
      // own sample grid needs (A.2.2), not the ones the frame pads it to.
      var compIdx = scanComponents[0];
      var (blocksWide, blocksHigh) = ComponentBlocks(frame, compIdx);
      var data = componentData[compIdx];
      for (var by = 0; by < blocksHigh; ++by)
        for (var bx = 0; bx < blocksWide; ++bx) {
          BeforeMcu();
          EncodeBlock(0, data.Coefficients.AsSpan((by * data.WidthInBlocks + bx) * 64, 64));
        }
    } else {
      var maxH = 1;
      var maxV = 1;
      foreach (var comp in frame.Components) {
        maxH = Math.Max(maxH, comp.HSamplingFactor);
        maxV = Math.Max(maxV, comp.VSamplingFactor);
      }

      var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
      var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
      for (var mcuRow = 0; mcuRow < mcuRows; ++mcuRow)
        for (var mcuCol = 0; mcuCol < mcuCols; ++mcuCol) {
          BeforeMcu();
          for (var si = 0; si < scanComponents.Length; ++si) {
            var comp = frame.Components[scanComponents[si]];
            var data = componentData[scanComponents[si]];
            for (var v = 0; v < comp.VSamplingFactor; ++v)
              for (var h = 0; h < comp.HSamplingFactor; ++h) {
                var bx = mcuCol * comp.HSamplingFactor + h;
                var by = mcuRow * comp.VSamplingFactor + v;
                EncodeBlock(si, data.Coefficients.AsSpan((by * data.WidthInBlocks + bx) * 64, 64));
              }
          }
        }
    }

    this._EmitEobRun();
    this._writer?.FlushBits();
  }

  private void _EncodeDcFirst(
    ReadOnlySpan<short> block, int al, ref int lastDc,
    JpegHuffmanTable[] dcTables, long[][]? dcFrequencies, int tableId
  ) {
    // The DC point transform is an arithmetic shift (G.1.2.1), unlike the AC one.
    var value = block[0] >> al;
    var diff = value - lastDc;
    lastDc = value;

    var magnitude = diff < 0 ? -diff : diff;
    var bits = diff < 0 ? diff - 1 : diff;
    var size = 32 - BitOperations.LeadingZeroCount((uint)magnitude);

    if (this._writer == null) {
      ++dcFrequencies![tableId][size];
      return;
    }

    var table = dcTables[tableId];
    _WriteSymbol(this._writer, table, size);
    if (size > 0)
      this._writer.WriteBits(bits, size);
  }

  private void _EncodeAcFirst(ReadOnlySpan<short> block, int ss, int se, int al) {
    // Only the coefficients visible at this precision, |c| >> Al != 0, are visited; the zeros
    // between two of them are the run.
    var mask = _MagnitudeMask(block, 1 << al) & _RangeMask(ss, se);
    var previous = ss - 1;
    while (mask != 0) {
      var k = BitOperations.TrailingZeroCount(mask);
      mask &= mask - 1;
      var run = k - previous - 1;
      previous = k;

      // The AC point transform drops the low bits of the magnitude, not of the two's complement
      // (G.1.2.2): an arithmetic shift would send -1 to -1 instead of to zero.
      int value = block[k];
      int magnitude;
      int bits;
      if (value < 0) {
        magnitude = -value >> al;
        bits = ~magnitude;
      } else {
        magnitude = value >> al;
        bits = magnitude;
      }

      this._EmitEobRun();

      for (; run > 15; run -= 16)
        this._EmitAcSymbol(0xF0);

      var size = 32 - BitOperations.LeadingZeroCount((uint)magnitude);
      this._EmitAcSymbol((run << 4) | size);
      this._writer?.WriteBits(bits, size);
    }

    if (previous < se && ++this._eobRun >= this._maxEobRun)
      this._EmitEobRun();
  }

  private void _EncodeAcRefine(ReadOnlySpan<short> block, int ss, int se, int al) {
    // At this scan's precision a coefficient is still zero (|c| >> Al == 0), becomes non-zero in
    // this scan (== 1), or was non-zero already and only gains a correction bit (> 1).
    var range = _RangeMask(ss, se);
    var nonZero = _MagnitudeMask(block, 1 << al) & range;
    var history = _MagnitudeMask(block, 2 << al) & range;
    var fresh = nonZero & ~history;
    var lastNew = fresh == 0 ? -1 : 63 - BitOperations.LeadingZeroCount(fresh);

    // This block's correction bits are held after those of the run before it, and move to the
    // front of the buffer once everything ahead of them has gone out.
    var pendingStart = this._bufferedEnd;
    var pending = 0;
    var run = 0; // zeros since the last new coefficient, the old ones in between not counting
    var previous = ss - 1;
    while (nonZero != 0) {
      var k = BitOperations.TrailingZeroCount(nonZero);
      nonZero &= nonZero - 1;
      run += k - previous - 1;
      previous = k;

      // A ZRL goes out at the first non-zero coefficient past the run, before that coefficient's
      // own correction bit, unless an EOB will absorb the run anyway.
      while (run > 15 && k <= lastNew) {
        this._EmitEobRun();
        this._EmitAcSymbol(0xF0);
        run -= 16;
        this._EmitCorrectionBits(pendingStart, pending);
        pendingStart = 0;
        pending = 0;
      }

      int value = block[k];
      if ((history >> k & 1) != 0) {
        this._correctionBits[pendingStart + pending++] = (byte)(((value < 0 ? -value : value) >> al) & 1);
        continue;
      }

      this._EmitEobRun();
      this._EmitAcSymbol((run << 4) | 1);
      this._writer?.WriteBits(value < 0 ? 0 : 1, 1);
      this._EmitCorrectionBits(pendingStart, pending);
      pendingStart = 0;
      pending = 0;
      run = 0;
    }

    run += se - previous;
    if (run > 0 || pending > 0) {
      ++this._eobRun;
      this._bufferedEnd = pendingStart + pending;
      if (this._eobRun >= this._maxEobRun || this._bufferedEnd > _MAX_CORR_BITS - 64 + 1)
        this._EmitEobRun();
    }
  }

  /// <summary>Bit k set where |coefficient k| is at least <paramref name="minimum"/>.</summary>
  private static ulong _MagnitudeMask(ReadOnlySpan<short> block, int minimum) {
    if (Vector256.IsHardwareAccelerated) {
      ref var first = ref MemoryMarshal.GetReference(block);
      var floor = Vector256.Create((short)(minimum - 1));
      var q0 = Vector256.GreaterThan(Vector256.Abs(Vector256.LoadUnsafe(ref first, 0)), floor).ExtractMostSignificantBits();
      var q1 = Vector256.GreaterThan(Vector256.Abs(Vector256.LoadUnsafe(ref first, 16)), floor).ExtractMostSignificantBits();
      var q2 = Vector256.GreaterThan(Vector256.Abs(Vector256.LoadUnsafe(ref first, 32)), floor).ExtractMostSignificantBits();
      var q3 = Vector256.GreaterThan(Vector256.Abs(Vector256.LoadUnsafe(ref first, 48)), floor).ExtractMostSignificantBits();
      return q0 | ((ulong)q1 << 16) | ((ulong)q2 << 32) | ((ulong)q3 << 48);
    }

    if (Vector128.IsHardwareAccelerated) {
      ref var first = ref MemoryMarshal.GetReference(block);
      var floor = Vector128.Create((short)(minimum - 1));
      ulong lanes = 0;
      for (var i = 0; i < 8; ++i)
        lanes |= (ulong)Vector128.GreaterThan(Vector128.Abs(Vector128.LoadUnsafe(ref first, (nuint)(i * 8))), floor).ExtractMostSignificantBits() << (i * 8);
      return lanes;
    }

    ulong mask = 0;
    for (var k = 0; k < 64; ++k) {
      int value = block[k];
      if ((value < 0 ? -value : value) >= minimum)
        mask |= 1UL << k;
    }

    return mask;
  }

  /// <summary>Bits start..end inclusive.</summary>
  private static ulong _RangeMask(int start, int end)
    => (end >= 63 ? ulong.MaxValue : (1UL << (end + 1)) - 1) & ~((1UL << start) - 1);

  /// <summary>Writes the pending end-of-band run and the correction bits it carries.</summary>
  private void _EmitEobRun() {
    if (this._eobRun <= 0)
      return;

    var run = this._eobRun;
    var size = 31 - BitOperations.LeadingZeroCount((uint)run);
    this._EmitAcSymbol(size << 4);
    if (size > 0)
      this._writer?.WriteBits(run, size);

    this._eobRun = 0;
    this._EmitCorrectionBits(0, this._bufferedEnd);
    this._bufferedEnd = 0;
  }

  private void _EmitCorrectionBits(int start, int count) {
    if (this._writer == null)
      return;

    for (var i = 0; i < count; ++i)
      this._writer.WriteBits(this._correctionBits[start + i], 1);
  }

  private void _EmitRestart(MemoryStream? stream, int restartNumber) {
    this._EmitEobRun();
    if (this._writer == null)
      return;

    this._writer.FlushBits();
    JpegMarkerWriter.WriteMarker(stream!, (byte)(JpegMarker.RST0 + restartNumber));
  }

  private void _EmitAcSymbol(int symbol) {
    if (this._writer == null)
      ++this._frequencies![symbol];
    else
      _WriteSymbol(this._writer, this._acTable!, symbol);
  }

  private static void _WriteSymbol(JpegBitWriter writer, JpegHuffmanTable table, int symbol) {
    var length = table.EhufSi[symbol];
    if (length == 0)
      throw new InvalidOperationException($"The Huffman table has no code for symbol 0x{symbol:X2}.");

    writer.WriteHuffmanCode(table.EhufCo[symbol], length);
  }

  /// <summary>The blocks a component's own samples cover, rounded up to whole blocks only.</summary>
  internal static (int Wide, int High) ComponentBlocks(JpegFrameHeader frame, int compIdx) {
    var maxH = 1;
    var maxV = 1;
    foreach (var c in frame.Components) {
      maxH = Math.Max(maxH, c.HSamplingFactor);
      maxV = Math.Max(maxV, c.VSamplingFactor);
    }

    var comp = frame.Components[compIdx];
    var samplesWide = (frame.Width * comp.HSamplingFactor + maxH - 1) / maxH;
    var samplesHigh = (frame.Height * comp.VSamplingFactor + maxV - 1) / maxV;
    return ((samplesWide + 7) / 8, (samplesHigh + 7) / 8);
  }

  private static int _FindComponent(JpegComponentInfo[] components, byte id) {
    for (var i = 0; i < components.Length; ++i)
      if (components[i].Id == id)
        return i;
    return -1;
  }
}
