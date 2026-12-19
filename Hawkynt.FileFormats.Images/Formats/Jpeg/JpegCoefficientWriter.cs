using System;
using System.IO;
using System.Linq;

namespace FileFormat.Jpeg;

/// <summary>Writes a JpegImage (coefficient-level) to JPEG byte stream.
/// Supports optional two-pass optimal Huffman coding and baseline/progressive modes.</summary>
internal static class JpegCoefficientWriter {

  /// <summary>Writes a complete JPEG file from coefficients.</summary>
  public static byte[] Write(JpegImage image, JpegMode mode, bool optimizeHuffman, bool stripMetadata) {
    using var stream = new MemoryStream();
    _WritePreamble(stream, image, stripMetadata);

    // Determine SOF marker
    var sofMarker = mode == JpegMode.Progressive ? JpegMarker.SOF2 : JpegMarker.SOF0;
    JpegMarkerWriter.WriteSof(stream, sofMarker, image.Frame);

    if (mode == JpegMode.Progressive)
      _WriteProgressive(stream, image, optimizeHuffman);
    else
      _WriteBaseline(stream, image, optimizeHuffman);

    JpegMarkerWriter.WriteEoi(stream);
    return stream.ToArray();
  }

  /// <summary>Writes a complete arithmetic-coded JPEG from coefficients: SOF9, or SOF10 when <paramref name="progressive"/>.</summary>
  /// <remarks>
  /// The scans are those the Huffman writer would write — one interleaved scan, or the progressive
  /// script — with the luma tables numbered 0 and the chroma ones 1, each preceded by the DAC
  /// segment libjpeg writes for it. The coefficients are the image's own, so a Huffman file
  /// transcoded to this decodes to the very same picture.
  /// </remarks>
  public static byte[] WriteArithmetic(JpegImage image, bool progressive, bool stripMetadata) {
    using var stream = new MemoryStream();
    _WritePreamble(stream, image, stripMetadata);

    var source = image.Frame;
    var frame = new JpegFrameHeader {
      Precision = source.Precision,
      Width = source.Width,
      Height = source.Height,
      Components = source.Components,
      IsProgressive = progressive,
      SofMarker = progressive ? JpegMarker.SOF10 : JpegMarker.SOF9,
    };
    JpegMarkerWriter.WriteSof(stream, frame.SofMarker, frame);

    // As libjpeg's write_scan_header: the DAC segment, then the restart interval where it is new.
    var components = _WithDummyBlocks(frame, image.ComponentData);
    var first = true;
    foreach (var scan in progressive ? _ProgressiveScans(frame) : [_SequentialScan(frame)]) {
      JpegMarkerWriter.WriteDac(stream, scan, progressive, JpegArithmeticEncoder.DcLower, JpegArithmeticEncoder.DcUpper, JpegArithmeticEncoder.AcK);
      if (first && image.RestartInterval > 0)
        JpegMarkerWriter.WriteDri(stream, image.RestartInterval);

      first = false;
      JpegMarkerWriter.WriteSos(stream, scan);
      JpegArithmeticEncoder.EncodeScan(stream, frame, scan, components, image.RestartInterval);
    }

    JpegMarkerWriter.WriteEoi(stream);
    return stream.ToArray();
  }

  /// <summary>
  /// The coefficients with every block that only pads an interleaved MCU replaced the way libjpeg's
  /// transcoder replaces it: no AC coefficients, and the DC of the block coded just before it.
  /// </summary>
  /// <remarks>
  /// Such blocks lie past a component's own edge and never reach the picture, so what they hold is
  /// the encoder's choice. Making libjpeg's choice (<c>jctrans.c</c>, <c>compress_output</c>) codes
  /// them in almost nothing and makes the output byte for byte what <c>jpegtran -arithmetic</c>
  /// writes. A frame of one component has no such blocks: its scan is not interleaved.
  /// </remarks>
  private static JpegComponentData[] _WithDummyBlocks(JpegFrameHeader frame, JpegComponentData[] source) {
    if (frame.Components.Length == 1)
      return source;

    var maxH = frame.Components.Max(c => (int)c.HSamplingFactor);
    var maxV = frame.Components.Max(c => (int)c.VSamplingFactor);
    var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
    var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
    var result = new JpegComponentData[source.Length];
    var realCols = new int[source.Length];
    var realRows = new int[source.Length];
    for (var c = 0; c < source.Length; ++c) {
      var component = frame.Components[c];
      result[c] = new() {
        WidthInBlocks = source[c].WidthInBlocks,
        HeightInBlocks = source[c].HeightInBlocks,
        Coefficients = (short[])source[c].Coefficients.Clone(),
      };
      realCols[c] = ((frame.Width * component.HSamplingFactor + maxH - 1) / maxH + 7) / 8;
      realRows[c] = ((frame.Height * component.VSamplingFactor + maxV - 1) / maxV + 7) / 8;
    }

    for (var mcuRow = 0; mcuRow < mcuRows; ++mcuRow)
      for (var mcuCol = 0; mcuCol < mcuCols; ++mcuCol) {
        short previousDc = 0;
        for (var c = 0; c < source.Length; ++c) {
          var component = frame.Components[c];
          var store = result[c];
          for (var v = 0; v < component.VSamplingFactor; ++v)
            for (var h = 0; h < component.HSamplingFactor; ++h) {
              var bx = mcuCol * component.HSamplingFactor + h;
              var by = mcuRow * component.VSamplingFactor + v;
              var block = store.Coefficients.AsSpan((by * store.WidthInBlocks + bx) * 64, 64);
              if (bx >= realCols[c] || by >= realRows[c]) {
                block.Clear();
                block[0] = previousDc;
              }

              previousDc = block[0];
            }
        }
      }

    return result;
  }

  /// <summary>The one interleaved scan of a sequential file: tables 0 for the first component, 1 for the rest.</summary>
  private static JpegScanHeader _SequentialScan(JpegFrameHeader frame) {
    var components = new (byte ComponentId, byte DcTableId, byte AcTableId)[frame.Components.Length];
    for (var i = 0; i < components.Length; ++i) {
      var table = (byte)(i == 0 ? 0 : 1);
      components[i] = (frame.Components[i].Id, table, table);
    }

    return new() { Components = components, SpectralStart = 0, SpectralEnd = 63 };
  }

  /// <summary>The scans of the standard progressive script that the frame's components allow.</summary>
  private static System.Collections.Generic.List<JpegScanHeader> _ProgressiveScans(JpegFrameHeader frame) {
    var script = frame.Components.Length == 1
      ? JpegStandardTables.ProgressiveScanScriptGrayscale
      : JpegStandardTables.ProgressiveScanScript;

    var scans = new System.Collections.Generic.List<JpegScanHeader>();
    foreach (var (ss, se, ah, al, components) in script) {
      if (components.Any(ci => ci >= frame.Components.Length))
        continue;

      var scanComponents = new (byte ComponentId, byte DcTableId, byte AcTableId)[components.Length];
      for (var i = 0; i < components.Length; ++i) {
        var table = (byte)(components[i] == 0 ? 0 : 1);
        scanComponents[i] = (frame.Components[components[i]].Id, table, table);
      }

      scans.Add(new() {
        Components = scanComponents,
        SpectralStart = (byte)ss,
        SpectralEnd = (byte)se,
        SuccessiveApproxHigh = (byte)ah,
        SuccessiveApproxLow = (byte)al
      });
    }

    return scans;
  }

  /// <summary>SOI, the JFIF segment, the preserved segments and the quantisation tables.</summary>
  private static void _WritePreamble(MemoryStream stream, JpegImage image, bool stripMetadata) {
    JpegMarkerWriter.WriteSoi(stream);

    // A lossless transcode's MarkerSegments were parsed straight off the source file, and
    // JpegMarkerParser captures every APPn (including APP0) — so a JFIF-bearing source already
    // carries its own APP0 in there. Writing the canonical one unconditionally on top of that
    // duplicated it verbatim in the output. Only fall back to synthesizing one when nothing
    // preserved already provides it (fresh encodes, or stripped output).
    var hasPreservedJfif = !stripMetadata && image.MarkerSegments.Any(s => s.Marker == JpegMarker.APP0);
    if (!hasPreservedJfif)
      JpegMarkerWriter.WriteApp0Jfif(stream);

    // Write preserved markers (unless stripping)
    if (!stripMetadata)
      foreach (var seg in image.MarkerSegments)
        JpegMarkerWriter.WriteMarkerSegment(stream, seg);

    // Write quantization tables
    foreach (var qt in image.QuantTables) {
      if (qt == null)
        continue;
      JpegMarkerWriter.WriteDqt(stream, qt.TableId, qt.Values, qt.Is16Bit);
    }
  }

  private static void _WriteBaseline(MemoryStream stream, JpegImage image, bool optimizeHuffman) {
    var frame = image.Frame;
    var numComponents = frame.Components.Length;

    // Build scan header for all components
    var scanComponents = new (byte ComponentId, byte DcTableId, byte AcTableId)[numComponents];
    for (var i = 0; i < numComponents; ++i) {
      var dcId = (byte)(i == 0 ? 0 : 1);
      var acId = (byte)(i == 0 ? 0 : 1);
      scanComponents[i] = (frame.Components[i].Id, dcId, acId);
    }

    var scan = new JpegScanHeader {
      Components = scanComponents,
      SpectralStart = 0,
      SpectralEnd = 63,
      SuccessiveApproxHigh = 0,
      SuccessiveApproxLow = 0
    };

    // Build or optimize Huffman tables
    var dcTables = new JpegHuffmanTable[4];
    var acTables = new JpegHuffmanTable[4];

    if (optimizeHuffman) {
      _BuildOptimalTables(frame, scan, image.ComponentData, dcTables, acTables, image.RestartInterval);
    } else {
      // Use standard tables
      dcTables[0] = _MakeTable(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues);
      dcTables[1] = _MakeTable(JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues);
      acTables[0] = _MakeTable(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues);
      acTables[1] = _MakeTable(JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues);
    }

    // Write Huffman tables
    _WriteDhtTables(stream, dcTables, acTables, scan);

    // Write DRI if needed
    if (image.RestartInterval > 0)
      JpegMarkerWriter.WriteDri(stream, image.RestartInterval);

    // Write SOS + entropy data
    JpegMarkerWriter.WriteSos(stream, scan);
    JpegBaselineEncoder.Encode(stream, frame, scan, dcTables, acTables, image.ComponentData, image.RestartInterval);
  }

  private static void _WriteProgressive(MemoryStream stream, JpegImage image, bool optimizeHuffman) {
    var frame = image.Frame;
    var isGrayscale = frame.Components.Length == 1;
    var scanScript = isGrayscale
      ? JpegStandardTables.ProgressiveScanScriptGrayscale
      : JpegStandardTables.ProgressiveScanScript;

    // For progressive, we need multiple scans
    // First, build tables for all scans
    var dcTables = new JpegHuffmanTable[4];
    var acTables = new JpegHuffmanTable[4];

    if (!optimizeHuffman) {
      dcTables[0] = _MakeTable(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues);
      dcTables[1] = _MakeTable(JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues);
      acTables[0] = _MakeTable(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues);
      acTables[1] = _MakeTable(JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues);
    }

    if (image.RestartInterval > 0)
      JpegMarkerWriter.WriteDri(stream, image.RestartInterval);

    var scans = new System.Collections.Generic.List<JpegScanHeader>();
    foreach (var (ss, se, ah, al, components) in scanScript) {
      // Skip scans referencing components that don't exist
      var validComponents = true;
      foreach (var ci in components)
        if (ci >= frame.Components.Length) {
          validComponents = false;
          break;
        }

      if (!validComponents)
        continue;

      var scanComps = new (byte ComponentId, byte DcTableId, byte AcTableId)[components.Length];
      for (var i = 0; i < components.Length; ++i) {
        var ci = components[i];
        var dcId = (byte)(ci == 0 ? 0 : 1);
        var acId = (byte)(ci == 0 ? 0 : 1);
        scanComps[i] = (frame.Components[ci].Id, dcId, acId);
      }

      scans.Add(new JpegScanHeader {
        Components = scanComps,
        SpectralStart = (byte)ss,
        SpectralEnd = (byte)se,
        SuccessiveApproxHigh = (byte)ah,
        SuccessiveApproxLow = (byte)al
      });
    }

    // Every scan is its own entropy-coded segment, starting byte-aligned with fresh state and
    // reading the coefficients only, so the scans are coded side by side and written in order.
    var coded = new (JpegHuffmanTable[] Dc, JpegHuffmanTable[] Ac, byte[] Entropy)[scans.Count];
    System.Threading.Tasks.Parallel.For(0, scans.Count, index => {
      var scan = scans[index];
      var scanDc = dcTables;
      var scanAc = acTables;
      if (optimizeHuffman) {
        // Build per-scan optimal tables
        scanDc = new JpegHuffmanTable[4];
        scanAc = new JpegHuffmanTable[4];
        _BuildOptimalTablesForScan(frame, scan, image.ComponentData, scanDc, scanAc, image.RestartInterval);
      }

      // The standard tables have no EOBn symbols for runs of bands.
      using var entropy = new MemoryStream();
      JpegProgressiveEncoder.EncodeScan(
        entropy, frame, scan, scanDc, scanAc, image.ComponentData, image.RestartInterval,
        allowEobRuns: optimizeHuffman);
      coded[index] = (scanDc, scanAc, entropy.ToArray());
    });

    for (var index = 0; index < scans.Count; ++index) {
      _WriteProgressiveDhtTables(stream, coded[index].Dc, coded[index].Ac, scans[index]);
      JpegMarkerWriter.WriteSos(stream, scans[index]);
      stream.Write(coded[index].Entropy);
    }
  }

  private static void _BuildOptimalTables(
    JpegFrameHeader frame, JpegScanHeader scan, JpegComponentData[] componentData,
    JpegHuffmanTable[] dcTables, JpegHuffmanTable[] acTables, int restartInterval
  ) {
    var dcFreqs = new long[4][];
    var acFreqs = new long[4][];
    for (var i = 0; i < 4; ++i) {
      dcFreqs[i] = new long[256];
      acFreqs[i] = new long[256];
    }

    JpegBaselineEncoder.CountFrequencies(frame, scan, componentData, dcFreqs, acFreqs, restartInterval);

    for (var i = 0; i < 4; ++i) {
      if (_HasFrequencies(dcFreqs[i]))
        dcTables[i] = JpegHuffmanTable.FromFrequencies(dcFreqs[i], 15);
      if (_HasFrequencies(acFreqs[i]))
        acTables[i] = JpegHuffmanTable.FromFrequencies(acFreqs[i], 255);
    }

    // Ensure at least standard tables exist
    dcTables[0] ??= _MakeTable(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues);
    dcTables[1] ??= _MakeTable(JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues);
    acTables[0] ??= _MakeTable(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues);
    acTables[1] ??= _MakeTable(JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues);
  }

  private static void _BuildOptimalTablesForScan(
    JpegFrameHeader frame, JpegScanHeader scan, JpegComponentData[] componentData,
    JpegHuffmanTable[] dcTables, JpegHuffmanTable[] acTables, int restartInterval
  ) {
    // The counts come from the coder that writes the scan, run without a stream, so a table never
    // lacks a symbol the scan then asks it for.
    var dcFreqs = new long[4][];
    var acFreqs = new long[4][];
    for (var i = 0; i < 4; ++i) {
      dcFreqs[i] = new long[257];
      acFreqs[i] = new long[257];
    }

    JpegProgressiveEncoder.CountScan(frame, scan, componentData, restartInterval, dcFreqs, acFreqs);

    for (var i = 0; i < 4; ++i) {
      if (_HasFrequencies(dcFreqs[i]))
        dcTables[i] = JpegHuffmanTable.FromFrequencies(dcFreqs[i], 15);
      if (_HasFrequencies(acFreqs[i]))
        acTables[i] = JpegHuffmanTable.FromFrequencies(acFreqs[i], 255);
    }
  }

  /// <summary>Writes the tables a progressive scan uses: DC ones for a first DC scan, the AC one for
  /// an AC scan, none for a DC refinement, whose bits are not Huffman-coded.</summary>
  private static void _WriteProgressiveDhtTables(MemoryStream stream, JpegHuffmanTable[] dcTables, JpegHuffmanTable[] acTables, JpegScanHeader scan) {
    var written = new bool[4];
    if (scan.SpectralStart == 0) {
      if (scan.SuccessiveApproxHigh != 0)
        return;

      foreach (var comp in scan.Components)
        if (!written[comp.DcTableId] && dcTables[comp.DcTableId] != null) {
          JpegMarkerWriter.WriteDht(stream, 0, comp.DcTableId, dcTables[comp.DcTableId]);
          written[comp.DcTableId] = true;
        }

      return;
    }

    foreach (var comp in scan.Components)
      if (!written[comp.AcTableId] && acTables[comp.AcTableId] != null) {
        JpegMarkerWriter.WriteDht(stream, 1, comp.AcTableId, acTables[comp.AcTableId]);
        written[comp.AcTableId] = true;
      }
  }

  private static void _WriteDhtTables(MemoryStream stream, JpegHuffmanTable[] dcTables, JpegHuffmanTable[] acTables, JpegScanHeader scan) {
    // Only write tables referenced by this scan
    var writtenDc = new bool[4];
    var writtenAc = new bool[4];

    foreach (var comp in scan.Components) {
      if (!writtenDc[comp.DcTableId] && dcTables[comp.DcTableId] != null) {
        JpegMarkerWriter.WriteDht(stream, 0, comp.DcTableId, dcTables[comp.DcTableId]);
        writtenDc[comp.DcTableId] = true;
      }

      if (!writtenAc[comp.AcTableId] && acTables[comp.AcTableId] != null && scan.SpectralEnd > 0) {
        JpegMarkerWriter.WriteDht(stream, 1, comp.AcTableId, acTables[comp.AcTableId]);
        writtenAc[comp.AcTableId] = true;
      }
    }
  }

  private static bool _HasFrequencies(long[] freq) {
    foreach (var f in freq)
      if (f > 0)
        return true;
    return false;
  }

  private static JpegHuffmanTable _MakeTable(byte[] bits, byte[] values) {
    var table = new JpegHuffmanTable { Bits = (byte[])bits.Clone(), Values = (byte[])values.Clone() };
    table.BuildTables();
    return table;
  }

  private static int _FindComponent(JpegComponentInfo[] components, byte id) {
    for (var i = 0; i < components.Length; ++i)
      if (components[i].Id == id)
        return i;
    return -1;
  }
}
