using System;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>Decodes a lossless JPEG frame (ITU-T T.81 Annex H, process 14, SOF3) to its component samples.</summary>
/// <remarks>
/// <para>
/// Converted from libjpeg-turbo 3.2's lossless path — <c>jdlossls.c</c> (undifferencing and the
/// point transform), <c>jddiffct.c</c> (MCU rows and restarts) and <c>jdlhuff.c</c> (the sample
/// differences) — under the IJG licence (see THIRD-PARTY-NOTICE.IJG.txt), checked against T.81 H.
/// </para>
/// <para>
/// Every sample is predicted from its left (Ra), upper (Rb) and upper-left (Rc) neighbours by the
/// scan's predictor, 1 to 7 (T.81 Table H.1), and the coded difference is added modulo 65536. The
/// first row of the scan, and the first row after each restart marker, has no row above: its first
/// sample is predicted as 2^(P - Pt - 1) and the rest from the left. Every other row's first sample
/// is predicted from the one above. The point transform Pt is undone last, by shifting left.
/// </para>
/// <para>
/// A frame may hold several scans, one a component or one for all; every component's samples end
/// up in a plane of its own size, ceil(X * Hi / Hmax) by ceil(Y * Vi / Vmax). Samples an
/// interleaved scan carries past a plane's edge to fill its last MCU are decoded and dropped, and
/// are never used as neighbours, as in libjpeg.
/// </para>
/// </remarks>
internal static class JpegLosslessDecoder {

  /// <summary>A lossless frame's samples: one plane a component, at the component's own size.</summary>
  /// <param name="Predictor">The first scan's predictor, so the picture can be written back the same way.</param>
  /// <param name="PointTransform">The first scan's point transform.</param>
  internal sealed record Planes(int Width, int Height, int Precision, ushort[][] Samples, int[] PlaneWidths, int[] PlaneHeights, int Predictor, int PointTransform);

  /// <summary>Decodes every scan of a lossless frame.</summary>
  /// <param name="data">The whole file.</param>
  /// <param name="frame">Its frame, from <see cref="JpegMarkerParser.ParseAllMarkers"/>.</param>
  /// <exception cref="InvalidDataException">A scan or table is missing or not what T.81 allows.</exception>
  /// <exception cref="NotSupportedException">The frame is outside what this decoder implements, named.</exception>
  public static Planes Decode(byte[] data, JpegFrameHeader frame) {
    if (frame.IsArithmetic)
      throw new NotSupportedException("Lossless JPEG with arithmetic coding (SOF11) is not supported: no encoder or decoder to check it against exists.");
    if (frame.Precision is < 2 or > 16)
      throw new InvalidDataException($"Lossless JPEG precision {frame.Precision} is outside 2-16.");

    var components = frame.Components;
    if (components.Length == 0)
      throw new InvalidDataException("Lossless JPEG frame has no components.");

    var maxH = 1;
    var maxV = 1;
    foreach (var component in components) {
      if (component.HSamplingFactor is < 1 or > 4 || component.VSamplingFactor is < 1 or > 4)
        throw new InvalidDataException($"Component {component.Id} has sampling factors {component.HSamplingFactor}x{component.VSamplingFactor}; T.81 allows 1-4.");

      maxH = Math.Max(maxH, (int)component.HSamplingFactor);
      maxV = Math.Max(maxV, (int)component.VSamplingFactor);
    }

    var widths = new int[components.Length];
    var heights = new int[components.Length];
    long total = 0;
    for (var ci = 0; ci < components.Length; ++ci) {
      widths[ci] = (frame.Width * components[ci].HSamplingFactor + maxH - 1) / maxH;
      heights[ci] = (frame.Height * components[ci].VSamplingFactor + maxV - 1) / maxV;
      total += (long)widths[ci] * heights[ci];
    }

    // Every difference costs at least one bit, so the data has to hold a bit a sample. A size field
    // flipped to 65535 is refused here instead of allocated.
    if (total > Math.Max((long)data.Length * 8, 1L << 16))
      throw new InvalidDataException($"A lossless JPEG frame of {frame.Width} x {frame.Height} pixels does not fit in {data.Length} bytes.");

    var planes = new ushort[components.Length][];
    for (var ci = 0; ci < components.Length; ++ci)
      planes[ci] = new ushort[widths[ci] * heights[ci]];

    var decoded = new bool[components.Length];
    var (predictor, pointTransform) = (0, 0);
    var dcTables = new JpegHuffmanTable[4];
    var acTables = new JpegHuffmanTable[4];
    var restartInterval = 0;
    var pos = 2;
    while (pos < data.Length - 1) {
      if (data[pos] != 0xFF) {
        ++pos;
        continue;
      }

      while (pos < data.Length - 1 && data[pos + 1] == 0xFF)
        ++pos;
      if (pos >= data.Length - 1)
        break;

      var marker = data[pos + 1];
      pos += 2;
      if (marker == JpegMarker.EOI)
        break;
      if (marker == JpegMarker.SOI || JpegMarker.IsRst(marker) || marker == 0x00)
        continue;
      if (pos + 1 >= data.Length)
        break;

      var length = data[pos] << 8 | data[pos + 1];
      if (length < 2 || pos + length > data.Length)
        throw new InvalidDataException($"Marker segment FF{marker:X2} runs past the end of the file.");

      var body = pos + 2;
      switch (marker) {
        case JpegMarker.DHT:
          JpegMarkerParser._ParseDhtDirect(data, body, length - 2, dcTables, acTables);
          break;
        case JpegMarker.DRI when length >= 4:
          restartInterval = data[body] << 8 | data[body + 1];
          break;
        case JpegMarker.SOS: {
          var scan = JpegMarkerParser.ParseSos(data, body);
          if (predictor == 0)
            (predictor, pointTransform) = (scan.SpectralStart, scan.SuccessiveApproxLow);

          var start = pos + length;
          _DecodeScan(data, start, frame, scan, dcTables, restartInterval, maxH, maxV, planes, widths, heights, decoded);
          pos = JpegMarkerParser.FindEntropyEnd(data, start);
          continue;
        }
      }

      pos += length;
    }

    for (var ci = 0; ci < components.Length; ++ci)
      if (!decoded[ci])
        throw new InvalidDataException($"Lossless JPEG has no scan for component {components[ci].Id}.");

    return new(frame.Width, frame.Height, frame.Precision, planes, widths, heights, predictor, pointTransform);
  }

  /// <summary>Decodes one scan into the planes of the components it carries.</summary>
  private static void _DecodeScan(
    byte[] data,
    int entropyStart,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegHuffmanTable[] tables,
    int restartInterval,
    int maxH,
    int maxV,
    ushort[][] planes,
    int[] widths,
    int[] heights,
    bool[] decoded
  ) {
    var predictor = scan.SpectralStart;
    var pointTransform = scan.SuccessiveApproxLow;
    if (predictor is < 1 or > 7 || scan.SpectralEnd != 0 || scan.SuccessiveApproxHigh != 0 || pointTransform >= frame.Precision)
      throw new InvalidDataException($"Lossless scan parameters Ss={predictor} Se={scan.SpectralEnd} Ah={scan.SuccessiveApproxHigh} Al={pointTransform} are not allowed.");

    var count = scan.Components.Length;
    if (count is < 1 or > 4)
      throw new InvalidDataException($"A scan of {count} components is not allowed.");

    var indices = new int[count];
    var scanTables = new JpegHuffmanTable[count];
    for (var i = 0; i < count; ++i) {
      var (id, dcTable, _) = scan.Components[i];
      var index = Array.FindIndex(frame.Components, c => c.Id == id);
      if (index < 0)
        throw new InvalidDataException($"Scan names component {id}, which the frame has not got.");
      if (decoded[index])
        throw new InvalidDataException($"Component {id} appears in two lossless scans.");
      if (dcTable >= tables.Length || tables[dcTable] == null)
        throw new InvalidDataException($"Lossless scan uses Huffman table {dcTable}, which is not defined.");

      indices[i] = index;
      scanTables[i] = tables[dcTable];
      decoded[index] = true;
    }

    // The MCU of a scan of one component is one sample; an interleaved scan's is Hi x Vi samples of
    // each component, and the frame is covered in whole MCUs.
    var hs = new int[count];
    var vs = new int[count];
    int mcusPerRow, mcuRows;
    if (count == 1) {
      hs[0] = vs[0] = 1;
      mcusPerRow = widths[indices[0]];
      mcuRows = heights[indices[0]];
    } else {
      for (var i = 0; i < count; ++i) {
        hs[i] = frame.Components[indices[i]].HSamplingFactor;
        vs[i] = frame.Components[indices[i]].VSamplingFactor;
      }

      mcusPerRow = (frame.Width + maxH - 1) / maxH;
      mcuRows = (frame.Height + maxV - 1) / maxV;
    }

    // T.81 H.1.2.1 starts prediction afresh after a restart at the start of a row only; libjpeg
    // refuses intervals that are not whole rows of MCUs, and so does this.
    var rowsPerInterval = 0;
    if (restartInterval > 0) {
      if (restartInterval % mcusPerRow != 0)
        throw new InvalidDataException($"Lossless restart interval {restartInterval} is not a multiple of the {mcusPerRow} MCUs in a row.");

      rowsPerInterval = restartInterval / mcusPerRow;
    }

    // One MCU row of differences a component: Vi rows of mcusPerRow * Hi samples.
    var differences = new int[count][];
    for (var i = 0; i < count; ++i)
      differences[i] = new int[vs[i] * mcusPerRow * hs[i]];

    var reader = new JpegBitReader(data, entropyStart);
    var firstRow = new bool[count];
    Array.Fill(firstRow, true);
    var initial = 1 << (frame.Precision - pointTransform - 1);
    var rowsToGo = rowsPerInterval;
    var restartNumber = 0;

    for (var mcuRow = 0; mcuRow < mcuRows; ++mcuRow) {
      if (rowsPerInterval > 0) {
        if (rowsToGo == 0) {
          reader.TryConsumeRestart(restartNumber);
          restartNumber = (restartNumber + 1) & 7;
          Array.Fill(firstRow, true);
          rowsToGo = rowsPerInterval;
        }

        --rowsToGo;
      }

      // T.81 H.2.2: the differences of one MCU row, in MCU order.
      for (var mcu = 0; mcu < mcusPerRow; ++mcu)
        for (var i = 0; i < count; ++i) {
          var stride = mcusPerRow * hs[i];
          for (var v = 0; v < vs[i]; ++v)
            for (var h = 0; h < hs[i]; ++h)
              differences[i][v * stride + mcu * hs[i] + h] = _DecodeDifference(reader, scanTables[i]);
        }

      // Undifference each sample row the plane has, at the plane's width.
      for (var i = 0; i < count; ++i) {
        var ci = indices[i];
        var width = widths[ci];
        var plane = planes[ci];
        var stride = mcusPerRow * hs[i];
        for (var v = 0; v < vs[i]; ++v) {
          var y = mcuRow * vs[i] + v;
          if (y >= heights[ci])
            break;

          var row = differences[i].AsSpan(v * stride, width);
          var output = plane.AsSpan(y * width, width);
          if (firstRow[i]) {
            _UndifferenceFirstRow(row, output, initial);
            firstRow[i] = false;
          } else
            _Undifference(row, plane.AsSpan((y - 1) * width, width), output, predictor);
        }
      }
    }

    if (pointTransform == 0)
      return;

    foreach (var ci in indices) {
      var plane = planes[ci];
      for (var i = 0; i < plane.Length; ++i)
        plane[i] = (ushort)(plane[i] << pointTransform);
    }
  }

  /// <summary>One sample difference, T.81 H.2.2: a Huffman-coded size SSSS, then SSSS bits; 16 means 32768.</summary>
  private static int _DecodeDifference(JpegBitReader reader, JpegHuffmanTable table) {
    var size = reader.DecodeHuffman(table);
    return size switch {
      0 => 0,
      16 => 32768,
      > 16 => throw new InvalidDataException($"Lossless difference category {size} is above 16."),
      _ => reader.Receive(size)
    };
  }

  /// <summary>The first row of a scan or restart interval: 2^(P-Pt-1), then each sample from its left.</summary>
  private static void _UndifferenceFirstRow(ReadOnlySpan<int> differences, Span<ushort> output, int initial) {
    var ra = (differences[0] + initial) & 0xFFFF;
    output[0] = (ushort)ra;
    for (var x = 1; x < output.Length; ++x) {
      ra = (differences[x] + ra) & 0xFFFF;
      output[x] = (ushort)ra;
    }
  }

  /// <summary>Any later row: the first sample from above, the rest by the scan's predictor (T.81 Table H.1).</summary>
  private static void _Undifference(ReadOnlySpan<int> differences, ReadOnlySpan<ushort> above, Span<ushort> output, int predictor) {
    int rb = above[0];
    var ra = (differences[0] + rb) & 0xFFFF;
    output[0] = (ushort)ra;
    for (var x = 1; x < output.Length; ++x) {
      var rc = rb;
      rb = above[x];
      var prediction = predictor switch {
        1 => ra,
        2 => rb,
        3 => rc,
        4 => ra + rb - rc,
        5 => ra + ((rb - rc) >> 1),
        6 => rb + ((ra - rc) >> 1),
        _ => (ra + rb) >> 1
      };

      ra = (differences[x] + prediction) & 0xFFFF;
      output[x] = (ushort)ra;
    }
  }
}
