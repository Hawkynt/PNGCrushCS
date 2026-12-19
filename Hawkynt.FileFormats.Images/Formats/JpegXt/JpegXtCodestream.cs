using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.JpegXt;

/// <summary>One component of a decoded JPEG XT layer, at the coefficient level.</summary>
internal sealed class JpegXtComponent {
  public int Id { get; init; }
  public int H { get; init; }
  public int V { get; init; }
  public int QuantTable { get; init; }

  /// <summary>Blocks across, padded to whole MCUs.</summary>
  public int BlocksWide { get; init; }

  /// <summary>Blocks down, padded to whole MCUs.</summary>
  public int BlocksHigh { get; init; }

  /// <summary>Blocks across that hold picture, which a non-interleaved scan covers.</summary>
  public int UsedBlocksWide { get; init; }

  /// <summary>Blocks down that hold picture.</summary>
  public int UsedBlocksHigh { get; init; }

  /// <summary>Sixty-four coefficients per block, in natural (row-major) order, blocks row by row.</summary>
  public int[] Coefficients { get; init; } = [];

  /// <summary>The quantisation table in force when the frame was decoded, natural order.</summary>
  public int[] Quantizer { get; set; } = [];
}

/// <summary>A decoded JPEG XT layer: the frame header and every component's coefficients.</summary>
internal sealed class JpegXtFrame {
  public byte Marker { get; init; }
  public int Precision { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }
  public JpegXtComponent[] Components { get; init; } = [];
  public int MaxH { get; init; }
  public int MaxV { get; init; }

  /// <summary>Whether the frame is a residual frame (SOF B1/B2/B3), whose scans carry no DC prediction.</summary>
  public bool IsResidual => this.Marker is 0xB1 or 0xB2;

  public bool IsLargeRange => this.Marker == 0xB3;
  public bool IsProgressive => this.Marker is 0xC2 or 0xB2;

  /// <summary>Bits hidden below the coded coefficients by refinement scans in boxes.</summary>
  public int HiddenBits { get; init; }

  /// <summary>Byte sum over the entropy-coded data, ISO/IEC 18477-3's legacy checksum.</summary>
  public int Checksum { get; set; }
}

/// <summary>
/// Decodes the Huffman-coded layers of a JPEG XT file to coefficients: the legacy codestream
/// (SOF0, SOF1, SOF2), residual codestreams (the XT frame types SOF B1, B2 and B3), and the hidden
/// refinement scans ISO/IEC 18477-3 carries in boxes.
/// </summary>
/// <remarks>
/// <para>
/// The legacy coding follows ITU-T T.81 Annex F and G. The XT residual coding differs in three
/// stated ways: the DC coefficient is coded like an AC one, without prediction; the symbol 0x10,
/// otherwise unused, stands for the value -32768 with its run in four raw bits; and in the
/// large-range frame a symbol 0xR0 with R above zero is a magnitude category R + 15 followed by a
/// four-bit raw run. Hidden refinement bits shift every coded coefficient up and are filled in by
/// refinement scans read from boxes after the codestream's own scans.
/// </para>
/// <para>
/// Huffman tables are built and symbols read by the JPEG package's own table and bit reader; the
/// scan logic is here because none of the three XT differences exists in an ordinary JPEG.
/// </para>
/// </remarks>
internal static class JpegXtCodestream {

  /// <summary>The most samples, over all components, a layer may hold: 128 MiB of coefficients.</summary>
  private const long _MaxSamples = 1L << 25;

  /// <summary>Tables a codestream defines; refinement boxes add to those of their layer.</summary>
  internal sealed class Tables {
    public int[]?[] Quant { get; } = new int[4][];
    public JpegHuffmanTable?[] Dc { get; } = new JpegHuffmanTable[4];
    public JpegHuffmanTable?[] Ac { get; } = new JpegHuffmanTable[4];
    public int RestartInterval { get; set; }
  }

  /// <summary>Decodes one codestream and then the refinement scans of its boxes.</summary>
  /// <param name="data">The codestream, from SOI on.</param>
  /// <param name="hiddenBits">Refinement bits hidden below its coefficients.</param>
  /// <param name="refinements">Refinement boxes in enumerator order, each holding tables and one scan.</param>
  /// <param name="computeChecksum">Whether to sum the entropy-coded bytes for the legacy checksum.</param>
  public static JpegXtFrame Decode(byte[] data, int hiddenBits, IReadOnlyList<byte[]> refinements, bool computeChecksum) {
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      throw new InvalidDataException("JPEG XT layer does not start with SOI.");

    var tables = new Tables();
    JpegXtFrame? frame = null;
    var checksum = new _Fletcher();
    var sawEnd = false;
    var pos = 2;
    while (pos + 1 < data.Length) {
      if (data[pos] != 0xFF)
        throw new InvalidDataException($"JPEG XT layer: marker expected at offset {pos}.");

      var marker = data[pos + 1];
      if (marker == 0xFF) {
        ++pos;
        continue;
      }

      if (marker == 0xD9) {
        sawEnd = true;
        break;
      }

      if (marker is >= 0xD0 and <= 0xD7 or 0x01) {
        pos += 2;
        continue;
      }

      if (pos + 4 > data.Length)
        throw new InvalidDataException("JPEG XT layer ends inside a marker.");

      var length = (data[pos + 2] << 8) | data[pos + 3];
      if (length < 2 || pos + 2 + length > data.Length)
        throw new InvalidDataException($"JPEG XT layer: segment 0x{marker:X2} runs past the end of the data.");

      var body = pos + 4;
      var bodyLength = length - 2;
      switch (marker) {
        case 0xC4:
          _ParseDht(data, body, bodyLength, tables);
          break;
        case 0xDB:
          _ParseDqt(data, body, bodyLength, tables);
          break;
        case 0xDD:
          if (bodyLength != 2)
            throw new InvalidDataException("JPEG XT layer: DRI segment has an invalid length.");
          tables.RestartInterval = (data[body] << 8) | data[body + 1];
          break;
        case 0xC0 or 0xC1 or 0xC2 or 0xB1 or 0xB2 or 0xB3:
          if (frame != null)
            throw new InvalidDataException("JPEG XT layer holds more than one frame.");
          frame = _ParseFrame(data, body, bodyLength, marker, hiddenBits, data.Length - body);
          break;
        case 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xCD or 0xCE or 0xCF:
          throw new NotSupportedException($"JPEG XT layer uses a lossless or hierarchical frame (SOF 0x{marker:X2}), which is not supported.");
        case 0xC9 or 0xCA or 0xCB or 0xB9 or 0xBA or 0xBB:
          throw new NotSupportedException($"JPEG XT layer uses arithmetic coding (SOF 0x{marker:X2}), which is not supported.");
        case 0xF7:
          throw new NotSupportedException("JPEG XT layer uses JPEG-LS coding, which is not supported.");
        case 0xDA: {
          if (frame == null)
            throw new InvalidDataException("JPEG XT layer has a scan before its frame header.");

          var dataStart = pos + 2 + length;
          var dataEnd = JpegXtBoxes.SkipEntropyData(data, dataStart);
          if (computeChecksum)
            checksum.Update(data.AsSpan(dataStart, dataEnd - dataStart));
          _DecodeScan(frame, tables, data, body, bodyLength, dataStart, hidden: false);
          pos = dataEnd;
          continue;
        }
      }

      pos += 2 + length;
    }

    if (frame == null)
      throw new InvalidDataException("JPEG XT layer has no frame header.");
    if (!sawEnd)
      throw new InvalidDataException("JPEG XT layer is truncated: no EOI marker.");

    foreach (var refinement in refinements)
      _DecodeRefinementBox(frame, tables, refinement);

    foreach (var component in frame.Components)
      component.Quantizer = tables.Quant[component.QuantTable]
        ?? throw new InvalidDataException($"JPEG XT layer refers to quantisation table {component.QuantTable}, which is not defined.");

    frame.Checksum = checksum.Value;
    return frame;
  }

  /// <summary>Reads the frame header of a codestream without decoding it.</summary>
  public static (int Width, int Height, int Components, int Precision, byte Marker)? PeekFrame(ReadOnlySpan<byte> data) {
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      return null;

    var pos = 2;
    while (pos + 4 <= data.Length) {
      if (data[pos] != 0xFF)
        return null;

      var marker = data[pos + 1];
      if (marker == 0xFF) {
        ++pos;
        continue;
      }

      var length = (data[pos + 2] << 8) | data[pos + 3];
      if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF) or 0xB1 or 0xB2 or 0xB3 or 0xB9 or 0xBA or 0xBB) {
        if (pos + 10 > data.Length)
          return null;
        return ((data[pos + 7] << 8) | data[pos + 8], (data[pos + 5] << 8) | data[pos + 6], data[pos + 9], data[pos + 4], marker);
      }

      if (marker is 0xDA or 0xD9 || length < 2)
        return null;

      pos += 2 + length;
    }

    return null;
  }

  private static JpegXtFrame _ParseFrame(byte[] data, int body, int length, byte marker, int hiddenBits, int remaining) {
    if (length < 6)
      throw new InvalidDataException("JPEG XT layer: frame header is too short.");

    var precision = data[body];
    var height = (data[body + 1] << 8) | data[body + 2];
    var width = (data[body + 3] << 8) | data[body + 4];
    var count = data[body + 5];
    var residual = marker is 0xB1 or 0xB2 or 0xB3;
    if (residual ? precision is < 2 or > 17 : precision is not (8 or 12))
      throw new InvalidDataException($"JPEG XT layer: sample precision {precision} is invalid for SOF 0x{marker:X2}.");
    if (width == 0 || height == 0)
      throw new NotSupportedException("JPEG XT layer leaves its height to a DNL marker, which is not supported.");
    if (count is 0 or > 4 || length != 6 + 3 * count)
      throw new InvalidDataException("JPEG XT layer: frame header component count is invalid.");
    if ((long)width * height * count > _MaxSamples)
      throw new InvalidDataException($"JPEG XT layer of {width}x{height} with {count} components is larger than supported.");

    // A sequential scan spends at least two bits on every block, so a frame whose blocks the rest of
    // the data could not even begin to code is refused before its coefficients are allocated.
    var progressiveFrame = marker is 0xC2 or 0xB2;
    if (!progressiveFrame && (long)((width + 7) / 8) * ((height + 7) / 8) > (long)remaining * 4 + 64)
      throw new InvalidDataException($"JPEG XT layer of {width}x{height} is larger than its data can code.");

    var specs = new (int Id, int H, int V, int Tq)[count];
    var maxH = 1;
    var maxV = 1;
    for (var i = 0; i < count; ++i) {
      var at = body + 6 + i * 3;
      var h = data[at + 1] >> 4;
      var v = data[at + 1] & 0x0F;
      var tq = data[at + 2];
      if (h is 0 or > 4 || v is 0 or > 4 || tq > 3)
        throw new InvalidDataException("JPEG XT layer: component sampling or table index is invalid.");
      specs[i] = (data[at], h, v, tq);
      maxH = Math.Max(maxH, h);
      maxV = Math.Max(maxV, v);
    }

    var mcusX = (width + 8 * maxH - 1) / (8 * maxH);
    var mcusY = (height + 8 * maxV - 1) / (8 * maxV);
    var components = new JpegXtComponent[count];
    for (var i = 0; i < count; ++i) {
      var (id, h, v, tq) = specs[i];
      var blocksWide = mcusX * h;
      var blocksHigh = mcusY * v;
      components[i] = new() {
        Id = id, H = h, V = v, QuantTable = tq,
        BlocksWide = blocksWide, BlocksHigh = blocksHigh,
        UsedBlocksWide = ((width * h + maxH - 1) / maxH + 7) / 8,
        UsedBlocksHigh = ((height * v + maxV - 1) / maxV + 7) / 8,
        Coefficients = new int[blocksWide * blocksHigh * 64],
      };
    }

    return new() {
      Marker = marker, Precision = precision, Width = width, Height = height,
      Components = components, MaxH = maxH, MaxV = maxV, HiddenBits = hiddenBits,
    };
  }

  private static void _ParseDqt(byte[] data, int body, int length, Tables tables) {
    var end = body + length;
    while (body < end) {
      var pq = data[body] >> 4;
      var tq = data[body] & 0x0F;
      if (pq > 1 || tq > 3 || end - body - 1 < 64 * (pq + 1))
        throw new InvalidDataException("JPEG XT layer: DQT segment is invalid.");

      ++body;
      var table = new int[64];
      for (var i = 0; i < 64; ++i) {
        table[JpegZigZag.Order[i]] = pq == 0 ? data[body] : (data[body] << 8) | data[body + 1];
        body += pq + 1;
      }

      tables.Quant[tq] = table;
    }
  }

  private static void _ParseDht(byte[] data, int body, int length, Tables tables) {
    var end = body + length;
    while (body < end) {
      if (end - body < 17)
        throw new InvalidDataException("JPEG XT layer: DHT segment is truncated.");

      var tc = data[body] >> 4;
      var th = data[body] & 0x0F;
      if (tc > 1 || th > 3)
        throw new InvalidDataException("JPEG XT layer: DHT table class or index is invalid.");

      var bits = new byte[16];
      var total = 0;
      for (var i = 0; i < 16; ++i)
        total += bits[i] = data[body + 1 + i];

      if (total > 256 || end - body - 17 < total)
        throw new InvalidDataException("JPEG XT layer: DHT segment is truncated.");

      var values = data.AsSpan(body + 17, total).ToArray();
      var table = new JpegHuffmanTable { Bits = bits, Values = values };
      table.BuildTables();
      if (tc == 0)
        tables.Dc[th] = table;
      else
        tables.Ac[th] = table;

      body += 17 + total;
    }
  }

  /// <summary>Decodes a refinement box: its tables, then the one scan it carries.</summary>
  private static void _DecodeRefinementBox(JpegXtFrame frame, Tables tables, byte[] box) {
    var pos = 0;
    while (pos + 4 <= box.Length) {
      if (box[pos] != 0xFF)
        throw new InvalidDataException("JPEG XT refinement box: marker expected.");

      var marker = box[pos + 1];
      if (marker == 0xFF) {
        ++pos;
        continue;
      }

      var length = (box[pos + 2] << 8) | box[pos + 3];
      if (length < 2 || pos + 2 + length > box.Length)
        throw new InvalidDataException("JPEG XT refinement box: segment runs past the end of the box.");

      switch (marker) {
        case 0xC4:
          _ParseDht(box, pos + 4, length - 2, tables);
          break;
        case 0xDB:
          _ParseDqt(box, pos + 4, length - 2, tables);
          break;
        case 0xDD:
          tables.RestartInterval = (box[pos + 4] << 8) | box[pos + 5];
          break;
        case 0xDA:
          _DecodeScan(frame, tables, box, pos + 4, length - 2, pos + 2 + length, hidden: true);
          return;
        default:
          throw new InvalidDataException($"JPEG XT refinement box holds an unexpected marker 0x{marker:X2}.");
      }

      pos += 2 + length;
    }

    throw new InvalidDataException("JPEG XT refinement box holds no scan.");
  }

  private sealed class _ScanComponent {
    public required JpegXtComponent Component { get; init; }
    public JpegHuffmanTable? Dc { get; init; }
    public JpegHuffmanTable? Ac { get; init; }
    public int PreviousDc { get; set; }
  }

  private static void _DecodeScan(JpegXtFrame frame, Tables tables, byte[] data, int body, int length, int dataStart, bool hidden) {
    if (length < 1)
      throw new InvalidDataException("JPEG XT scan header is empty.");

    var count = data[body];
    if (count is 0 or > 4 || length != 4 + 2 * count)
      throw new InvalidDataException("JPEG XT scan header has an invalid length.");

    var ss = data[body + 1 + 2 * count];
    var se = data[body + 2 + 2 * count];
    var ah = data[body + 3 + 2 * count] >> 4;
    var al = data[body + 3 + 2 * count] & 0x0F;
    if (ss > 63 || se > 63 || ss > se)
      throw new InvalidDataException("JPEG XT scan states an invalid spectral range.");

    var refine = ah != 0;
    int low;
    if (hidden) {
      // A hidden refinement scan refines exactly one bit at the position it states.
      if (ah != al + 1)
        throw new InvalidDataException("JPEG XT hidden refinement scan must refine one bit.");
      low = al;
    } else {
      low = al + frame.HiddenBits;
      if (refine && !frame.IsProgressive)
        throw new InvalidDataException("JPEG XT sequential frame holds a refinement scan.");
    }

    var residual = frame.IsResidual;
    var needDc = ss == 0 && !residual;
    var needAc = se != 0 || residual;
    var scan = new _ScanComponent[count];
    for (var i = 0; i < count; ++i) {
      var id = data[body + 1 + 2 * i];
      var td = data[body + 2 + 2 * i] >> 4;
      var ta = data[body + 2 + 2 * i] & 0x0F;
      var component = Array.Find(frame.Components, c => c.Id == id)
        ?? throw new InvalidDataException($"JPEG XT scan refers to component {id}, which the frame does not define.");
      if (td > 3 || ta > 3)
        throw new InvalidDataException("JPEG XT scan refers to an invalid Huffman table.");
      var dc = needDc && !refine ? tables.Dc[td] ?? throw new InvalidDataException($"JPEG XT scan uses DC table {td}, which is not defined.") : null;
      var ac = needAc ? tables.Ac[ta] ?? throw new InvalidDataException($"JPEG XT scan uses AC table {ta}, which is not defined.") : null;
      scan[i] = new() { Component = component, Dc = dc, Ac = ac };
    }

    // The point transformation of a sequential scan beyond its hidden bits makes it progressive in
    // all but name, as far as end-of-band runs go.
    var progressive = ss > 0 || se < 63 || low > frame.HiddenBits || frame.IsProgressive || hidden;
    var reader = new JpegBitReader(data, dataStart);
    var eobRun = 0;
    var restartInterval = tables.RestartInterval;
    var restartsLeft = restartInterval;
    var nextRst = 0;

    void BlockAt(_ScanComponent sc, int bx, int by) {
      var c = sc.Component;
      var block = c.Coefficients.AsSpan((by * c.BlocksWide + bx) * 64, 64);
      if (refine)
        _Refine(reader, sc, block, ss, se, low, residual, ref eobRun);
      else
        _First(reader, sc, block, ss, se, low, residual, frame.IsLargeRange, progressive, ref eobRun);
    }

    void Restart() {
      if (restartInterval == 0)
        return;

      if (restartsLeft == 0) {
        if (!reader.TryConsumeRestart(nextRst))
          throw new InvalidDataException("JPEG XT scan is missing a restart marker.");
        nextRst = (nextRst + 1) & 7;
        restartsLeft = restartInterval;
        eobRun = 0;
        foreach (var sc in scan)
          sc.PreviousDc = 0;
      }

      --restartsLeft;
    }

    if (count == 1) {
      var sc = scan[0];
      var c = sc.Component;
      for (var by = 0; by < c.UsedBlocksHigh; ++by)
      for (var bx = 0; bx < c.UsedBlocksWide; ++bx) {
        Restart();
        BlockAt(sc, bx, by);
      }
    } else {
      var mcusX = frame.Components[0].BlocksWide / frame.Components[0].H;
      var mcusY = frame.Components[0].BlocksHigh / frame.Components[0].V;
      for (var my = 0; my < mcusY; ++my)
      for (var mx = 0; mx < mcusX; ++mx) {
        Restart();
        foreach (var sc in scan)
          for (var v = 0; v < sc.Component.V; ++v)
          for (var h = 0; h < sc.Component.H; ++h)
            BlockAt(sc, mx * sc.Component.H + h, my * sc.Component.V + v);
      }
    }
  }

  /// <summary>Decodes the first contribution of a scan to one block (T.81 F.2.2 and G.1.2.1/2, XT residual rules).</summary>
  private static void _First(JpegBitReader reader, _ScanComponent sc, Span<int> block, int ss, int se, int low,
    bool residual, bool largeRange, bool progressive, ref int eobRun) {
    if (ss == 0 && !residual) {
      var s = reader.DecodeHuffman(sc.Dc!);
      if (s > 15)
        throw new InvalidDataException("JPEG XT scan: DC magnitude category out of range.");
      var diff = s == 0 ? 0 : reader.Receive(s);
      sc.PreviousDc += diff;
      block[0] = sc.PreviousDc << low;
    }

    if (se == 0 && !residual)
      return;

    if (eobRun > 0) {
      --eobRun;
      return;
    }

    var k = ss > 0 ? ss : residual ? 0 : 1;
    var ac = sc.Ac!;
    do {
      var rs = reader.DecodeHuffman(ac);
      var r = rs >> 4;
      var s = rs & 0x0F;
      if (s == 0) {
        if (r == 15) {
          k += 16;
          continue;
        }

        if (r == 0 || progressive) {
          eobRun = (1 << r) - 1;
          if (r > 0)
            eobRun += reader.ReadBits(r);
          return;
        }

        if (residual && rs == 0x10) {
          k += reader.ReadBits(4);
          if (k > 63)
            throw new InvalidDataException("JPEG XT scan: coefficient run past the end of the block.");
          block[JpegZigZag.Order[k]] = -0x8000 << low;
          ++k;
          continue;
        }

        if (!largeRange)
          throw new InvalidDataException("JPEG XT scan: invalid run/size symbol.");

        s = r + 15;
        r = reader.ReadBits(4);
        if (s >= 24)
          throw new InvalidDataException("JPEG XT scan: coefficient magnitude out of range.");
      }

      k += r;
      if (k > 63)
        throw new InvalidDataException("JPEG XT scan: coefficient run past the end of the block.");
      block[JpegZigZag.Order[k]] = _Receive(reader, s) << low;
      ++k;
    } while (k <= se);
  }

  /// <summary>Reads a magnitude of up to 23 bits and extends its sign (T.81 F.2.2.1).</summary>
  private static int _Receive(JpegBitReader reader, int s) {
    if (s <= 16)
      return reader.Receive(s);

    var high = reader.ReadBits(s - 16);
    var value = (high << 16) | reader.ReadBits(16);
    return value < 1 << (s - 1) ? value + (-1 << s) + 1 : value;
  }

  /// <summary>Decodes a successive-approximation refinement of one block (T.81 G.1.2.3; XT residual rules).</summary>
  private static void _Refine(JpegBitReader reader, _ScanComponent sc, Span<int> block, int ss, int se, int low,
    bool residual, ref int eobRun) {
    if (ss == 0 && !residual)
      block[0] |= reader.ReadBit() << low;

    if (se == 0 && !residual)
      return;

    var plus = 1 << low;
    var minus = -1 << low;
    var k = ss;
    if (eobRun == 0) {
      var ac = sc.Ac!;
      for (; k <= se; ++k) {
        var rs = reader.DecodeHuffman(ac);
        var r = rs >> 4;
        var s = rs & 0x0F;
        var value = 0;
        if (s == 0) {
          if (r != 15) {
            eobRun = (1 << r) - 1;
            if (r > 0)
              eobRun += reader.ReadBits(r) + 1;
            else
              eobRun = 1;
            break;
          }
        } else {
          if (s != 1)
            throw new InvalidDataException("JPEG XT refinement scan: magnitude other than one.");
          value = reader.ReadBit() != 0 ? plus : minus;
        }

        // Step over r zero-history coefficients, refining the non-zero ones met on the way.
        while (k <= se) {
          var z = JpegZigZag.Order[k];
          if (block[z] != 0) {
            if (reader.ReadBit() != 0 && (block[z] & plus) == 0)
              block[z] += block[z] >= 0 ? plus : minus;
          } else {
            if (r == 0) {
              if (value != 0)
                block[z] = value;
              break;
            }

            --r;
          }

          ++k;
        }
      }
    }

    if (eobRun > 0) {
      // The rest of the band only collects correction bits.
      for (; k <= se; ++k) {
        var z = JpegZigZag.Order[k];
        if (block[z] != 0 && reader.ReadBit() != 0 && (block[z] & plus) == 0)
          block[z] += block[z] >= 0 ? plus : minus;
      }

      --eobRun;
    }
  }

  /// <summary>The Fletcher-style byte sum ISO/IEC 18477-3 keeps over the legacy entropy-coded data.</summary>
  private struct _Fletcher {
    private int _a;
    private int _b;

    public readonly int Value => this._a | (this._b << 8);

    public void Update(ReadOnlySpan<byte> bytes) {
      foreach (var x in bytes) {
        var sum = this._a + x;
        sum += (sum + 1) >> 8;
        this._a = sum & 0xFF;
        sum = this._b + this._a;
        sum += (sum + 1) >> 8;
        this._b = sum & 0xFF;
      }
    }
  }
}
