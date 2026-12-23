using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Brunsli;

/// <summary>Writes a <see cref="BrunsliJpegData"/> back out as the exact JPEG file it describes.</summary>
/// <remarks>
/// Converted from google/brunsli <c>jpeg_data_writer.cc</c> (MIT). Every irregularity the model
/// recorded is reproduced: padding bits, end-of-band resets, surplus zero runs and the bytes found
/// between markers. Unlike a JPEG encoder it makes no choice of its own.
/// </remarks>
internal static class BrunsliJpegSerializer {

  private sealed class _HuffmanCodeTable {
    public readonly int[] Depth = new int[512];
    public readonly int[] Code = new int[512];
  }

  /// <summary>Bits into bytes most-significant first, with a zero stuffed after every 0xFF.</summary>
  private sealed class _BitWriter(MemoryStream output) {
    private ulong _buffer;
    private int _count;

    public bool IsHealthy { get; private set; } = true;

    public void WriteBits(int count, int bits) {
      // An absent Huffman symbol has length zero; writing it would silently drop data.
      if (count == 0) {
        this.IsHealthy = false;
        return;
      }

      this._Append(count, (uint)bits);
    }

    private void _Append(int count, uint bits) {
      this._buffer = this._buffer << count | (bits & ((1UL << count) - 1));
      this._count += count;
      while (this._count >= 8) {
        this._count -= 8;
        var b = (byte)(this._buffer >> this._count);
        output.WriteByte(b);
        if (b == 0xFF)
          output.WriteByte(0);
      }

      this._buffer &= (1UL << this._count) - 1;
    }

    /// <summary>Fills the current byte with the recorded padding bits, or with ones when none were recorded.</summary>
    public bool JumpToByteBoundary(List<byte>? padding, ref int paddingPosition) {
      var count = (8 - this._count) & 7;
      if (count == 0)
        return true;

      uint pattern;
      if (padding == null)
        pattern = (1u << count) - 1;
      else {
        pattern = 0;
        for (var i = 0; i < count; ++i) {
          if (paddingPosition >= padding.Count)
            return false;

          pattern = pattern << 1 | (padding[paddingPosition++] != 0 ? 1u : 0u);
        }
      }

      this._Append(count, pattern);
      return true;
    }

    public void EmitMarker(int marker) {
      output.WriteByte(0xFF);
      output.WriteByte((byte)marker);
    }
  }

  /// <summary>The end-of-band run and correction bits a progressive scan holds back until it must flush.</summary>
  private sealed class _CodingState {
    public int EobRun;
    public _HuffmanCodeTable? CurrentAcTable;
    public readonly List<int> RefinementBits = new(64);
    public int RefinementBitCount;

    public void Flush(_BitWriter writer) {
      if (this.EobRun > 0) {
        var bits = BrunsliContext.Log2Floor((uint)this.EobRun);
        var symbol = bits << 4;
        writer.WriteBits(this.CurrentAcTable!.Depth[symbol], this.CurrentAcTable.Code[symbol]);
        if (bits > 0)
          writer.WriteBits(bits, this.EobRun & ((1 << bits) - 1));

        this.EobRun = 0;
      }

      var words = this.RefinementBitCount >> 4;
      for (var i = 0; i < words; ++i)
        writer.WriteBits(16, this.RefinementBits[i]);

      var tail = this.RefinementBitCount & 0xF;
      if (tail != 0)
        writer.WriteBits(tail, this.RefinementBits[^1]);

      this.RefinementBits.Clear();
      this.RefinementBitCount = 0;
    }

    public bool BufferEndOfBand(_HuffmanCodeTable acTable, ReadOnlySpan<int> newBits, _BitWriter writer) {
      if (this.EobRun == 0)
        this.CurrentAcTable = acTable;

      ++this.EobRun;
      var count = newBits.Length;
      if (count > 0) {
        ulong bits = 0;
        foreach (var bit in newBits)
          bits = bits << 1 | (uint)bit;

        var tail = this.RefinementBitCount & 0xF;
        if (tail != 0) {
          var stuffCount = Math.Min(16 - tail, count);
          var stuff = (int)(bits >> (count - stuffCount)) & ((1 << stuffCount) - 1);
          this.RefinementBits[^1] = (this.RefinementBits[^1] << stuffCount | stuff) & 0xFFFF;
          count -= stuffCount;
          this.RefinementBitCount += stuffCount;
        }

        for (; count >= 16; count -= 16) {
          this.RefinementBits.Add((int)(bits >> (count - 16)) & 0xFFFF);
          this.RefinementBitCount += 16;
        }

        if (count > 0) {
          this.RefinementBits.Add((int)bits & ((1 << count) - 1));
          this.RefinementBitCount += count;
        }
      }

      if (this.RefinementBitCount > 0x7FFF * 63)
        return false;
      if (this.EobRun == 0x7FFF)
        this.Flush(writer);

      return true;
    }
  }

  private sealed class _State(BrunsliJpegData jpeg, MemoryStream output) {
    public readonly BrunsliJpegData Jpeg = jpeg;
    public readonly MemoryStream Output = output;
    public readonly _HuffmanCodeTable[] DcTables = [new(), new(), new(), new()];
    public readonly _HuffmanCodeTable[] AcTables = [new(), new(), new(), new()];
    public bool IsProgressive;
    public bool SeenDri;
    public int DhtIndex;
    public int DqtIndex;
    public int AppIndex;
    public int ComIndex;
    public int DataIndex;
    public int ScanIndex;
    public List<byte>? Padding;
    public int PaddingPosition;
  }

  /// <exception cref="InvalidDataException">The model does not describe a writable JPEG.</exception>
  public static byte[] Write(BrunsliJpegData jpeg) {
    if (jpeg.Version == BrunsliJpegData.FallbackVersion)
      return jpeg.OriginalJpeg ?? throw BrunsliError.Invalid("fallback stream without its JPEG");

    if ((jpeg.Version & 1) != 0 || jpeg.MarkerOrder.Count == 0)
      throw BrunsliError.Invalid("nothing to write");

    var output = new MemoryStream();
    var state = new _State(jpeg, output) { Padding = jpeg.HasZeroPaddingBit ? jpeg.PaddingBits : null };
    output.WriteByte(0xFF);
    output.WriteByte(0xD8);
    foreach (var marker in jpeg.MarkerOrder)
      if (!_WriteSection(marker, state))
        throw BrunsliError.Invalid($"cannot write marker 0x{marker:X2}");

    return output.ToArray();
  }

  private static bool _WriteSection(byte marker, _State state) {
    var jpeg = state.Jpeg;
    var output = state.Output;
    switch (marker) {
      case 0xC0 or 0xC1 or 0xC2 or 0xC9 or 0xCA:
        return _WriteSof(marker, state);
      case 0xC4:
        return _WriteDht(state);
      case >= 0xD0 and <= 0xD7:
        output.WriteByte(0xFF);
        output.WriteByte(marker);
        return true;
      case 0xD9:
        output.WriteByte(0xFF);
        output.WriteByte(0xD9);
        output.Write(jpeg.TailData);
        return true;
      case 0xDA:
        return _WriteScan(state);
      case 0xDB:
        return _WriteDqt(state);
      case 0xDD:
        state.SeenDri = true;
        output.Write([0xFF, 0xDD, 0, 4, (byte)(jpeg.RestartInterval >> 8), (byte)jpeg.RestartInterval]);
        return true;
      case >= 0xE0 and <= 0xEF:
        return _WriteStored(jpeg.AppData, ref state.AppIndex, output);
      case 0xFE:
        return _WriteStored(jpeg.ComData, ref state.ComIndex, output);
      case 0xFF:
        if (state.DataIndex >= jpeg.InterMarkerData.Count)
          return false;

        output.Write(jpeg.InterMarkerData[state.DataIndex++]);
        return true;
      default:
        return false;
    }
  }

  private static bool _WriteStored(List<byte[]> segments, ref int index, MemoryStream output) {
    if (index >= segments.Count)
      return false;

    output.WriteByte(0xFF);
    output.Write(segments[index++]);
    return true;
  }

  private static bool _WriteSof(byte marker, _State state) {
    var jpeg = state.Jpeg;
    if (marker <= 0xC2)
      state.IsProgressive = marker == 0xC2;

    var count = jpeg.Components.Count;
    var length = 8 + 3 * count;
    var output = state.Output;
    output.Write([0xFF, marker, (byte)(length >> 8), (byte)length, 8,
      (byte)(jpeg.Height >> 8), (byte)jpeg.Height, (byte)(jpeg.Width >> 8), (byte)jpeg.Width, (byte)count]);
    foreach (var component in jpeg.Components) {
      if (component.QuantIndex >= jpeg.QuantTables.Count)
        return false;

      output.Write([(byte)component.Id, (byte)(component.HorizontalSampling << 4 | component.VerticalSampling), (byte)jpeg.QuantTables[component.QuantIndex].Index]);
    }

    return true;
  }

  private static bool _WriteDht(_State state) {
    var codes = state.Jpeg.HuffmanCodes;
    var length = 2;
    for (var i = state.DhtIndex; i < codes.Count; ++i) {
      length += 16;
      foreach (var count in codes[i].Counts)
        length += count;
      if (codes[i].IsLast)
        break;
    }

    var output = state.Output;
    output.Write([0xFF, 0xC4, (byte)(length >> 8), (byte)length]);
    while (true) {
      if (state.DhtIndex >= codes.Count)
        return false;

      var code = codes[state.DhtIndex++];
      var slot = code.SlotId;
      var table = (slot & 0x10) != 0 ? state.AcTables[slot - 0x10] : state.DcTables[slot];
      if (!_BuildCodeTable(code, table))
        return false;

      var total = 0;
      var maxLength = 0;
      for (var i = 0; i < code.Counts.Length; ++i) {
        if (code.Counts[i] != 0)
          maxLength = i;

        total += code.Counts[i];
      }

      // The sentinel is not written: it takes one code from the longest length.
      --total;
      output.WriteByte((byte)code.SlotId);
      for (var i = 1; i <= 16; ++i)
        output.WriteByte((byte)(i == maxLength ? code.Counts[i] - 1 : code.Counts[i]));
      for (var i = 0; i < total; ++i)
        output.WriteByte((byte)code.Values[i]);

      if (code.IsLast)
        return true;
    }
  }

  private static bool _BuildCodeTable(BrunsliHuffmanCode code, _HuffmanCodeTable table) {
    Span<int> codes = stackalloc int[256];
    Span<int> sizes = stackalloc int[257];
    var p = 0;
    for (var length = 1; length <= 16; ++length) {
      var count = code.Counts[length];
      if (p + count > 257)
        return false;

      while (count-- > 0)
        sizes[p++] = length;
    }

    if (p == 0)
      return true;

    // The sentinel's slot doubles as the loop's terminator.
    var last = p - 1;
    sizes[last] = 0;
    var next = 0;
    var size = sizes[0];
    p = 0;
    while (sizes[p] != 0) {
      while (sizes[p] == size) {
        codes[p++] = next;
        ++next;
      }

      next <<= 1;
      ++size;
    }

    for (p = 0; p < last; ++p) {
      var symbol = code.Values[p];
      if ((uint)symbol >= 256)
        return false;

      table.Depth[symbol] = sizes[p];
      table.Code[symbol] = codes[p];
    }

    return true;
  }

  private static bool _WriteDqt(_State state) {
    var tables = state.Jpeg.QuantTables;
    var length = 2;
    for (var i = state.DqtIndex; i < tables.Count; ++i) {
      length += 1 + (tables[i].Precision != 0 ? 2 : 1) * 64;
      if (tables[i].IsLast)
        break;
    }

    var output = state.Output;
    output.Write([0xFF, 0xDB, (byte)(length >> 8), (byte)length]);
    while (true) {
      if (state.DqtIndex >= tables.Count)
        return false;

      var table = tables[state.DqtIndex++];
      output.WriteByte((byte)((table.Precision << 4) + table.Index));
      for (var i = 0; i < 64; ++i) {
        var value = table.Values[BrunsliTables.NaturalOrder[i]];
        if (table.Precision != 0)
          output.WriteByte((byte)(value >> 8));

        output.WriteByte((byte)value);
      }

      if (table.IsLast)
        return true;
    }
  }

  private static bool _WriteSos(BrunsliScan scan, _State state) {
    var jpeg = state.Jpeg;
    var count = scan.Components.Count;
    var length = 6 + 2 * count;
    var output = state.Output;
    output.Write([0xFF, 0xDA, (byte)(length >> 8), (byte)length, (byte)count]);
    foreach (var component in scan.Components) {
      if (component.ComponentIndex >= jpeg.Components.Count)
        return false;

      output.Write([(byte)jpeg.Components[component.ComponentIndex].Id, (byte)((component.DcTable << 4) + component.AcTable)]);
    }

    output.Write([(byte)scan.SpectralStart, (byte)scan.SpectralEnd, (byte)(scan.SuccessiveHigh << 4 | scan.SuccessiveLow)]);
    return true;
  }

  private enum _ScanMode { Sequential, Progressive, Refinement }

  private static bool _WriteScan(_State state) {
    var jpeg = state.Jpeg;
    if (state.ScanIndex >= jpeg.Scans.Count)
      return false;

    var scan = jpeg.Scans[state.ScanIndex];
    if (!_WriteSos(scan, state))
      return false;

    var progressive = state.IsProgressive;
    var al = progressive ? scan.SuccessiveLow : 0;
    var ah = progressive ? scan.SuccessiveHigh : 0;
    var ss = progressive ? scan.SpectralStart : 0;
    var se = progressive ? scan.SpectralEnd : 63;
    var mode = !progressive || (ah == 0 && al == 0 && ss == 0 && se == 63) ? _ScanMode.Sequential
      : ah == 0 ? _ScanMode.Progressive
      : _ScanMode.Refinement;

    var writer = new _BitWriter(state.Output);
    var coding = new _CodingState();
    var restartInterval = state.SeenDri ? jpeg.RestartInterval : 0;
    var restartsToGo = restartInterval;
    var nextRestartMarker = 0;
    var blockScanIndex = 0;
    var extraZeroRunPosition = 0;
    var resetPointPosition = 0;
    var nextExtraZeroRun = scan.ExtraZeroRuns.Count > 0 ? scan.ExtraZeroRuns[0].BlockIndex : -1;
    var nextResetPoint = scan.ResetPoints.Count > 0 ? scan.ResetPoints[resetPointPosition++] : -1;
    Span<short> lastDc = stackalloc short[4];

    // A single-component scan codes one block per MCU over the component's own extent.
    var interleaved = scan.Components.Count > 1;
    if (scan.Components[0].ComponentIndex >= jpeg.Components.Count)
      return false;

    var baseComponent = jpeg.Components[scan.Components[0].ComponentIndex];
    var horizontalGroup = interleaved ? 1 : baseComponent.HorizontalSampling;
    var verticalGroup = interleaved ? 1 : baseComponent.VerticalSampling;
    var mcusPerRow = (jpeg.Width * horizontalGroup + 8 * jpeg.MaxHorizontalSampling - 1) / (8 * jpeg.MaxHorizontalSampling);
    var mcuRows = (jpeg.Height * verticalGroup + 8 * jpeg.MaxVerticalSampling - 1) / (8 * jpeg.MaxVerticalSampling);

    for (var mcuY = 0; mcuY < mcuRows; ++mcuY)
    for (var mcuX = 0; mcuX < mcusPerRow; ++mcuX) {
      if (restartInterval > 0 && restartsToGo == 0) {
        coding.Flush(writer);
        if (!writer.JumpToByteBoundary(state.Padding, ref state.PaddingPosition))
          return false;

        writer.EmitMarker(0xD0 + nextRestartMarker);
        nextRestartMarker = (nextRestartMarker + 1) & 7;
        restartsToGo = restartInterval;
        lastDc.Clear();
      }

      foreach (var scanComponent in scan.Components) {
        var component = jpeg.Components[scanComponent.ComponentIndex];
        var dcTable = state.DcTables[scanComponent.DcTable];
        var acTable = state.AcTables[scanComponent.AcTable];
        var blocksY = interleaved ? component.VerticalSampling : 1;
        var blocksX = interleaved ? component.HorizontalSampling : 1;
        for (var iy = 0; iy < blocksY; ++iy)
        for (var ix = 0; ix < blocksX; ++ix) {
          var blockY = mcuY * blocksY + iy;
          var blockX = mcuX * blocksX + ix;
          if (blockX >= component.WidthInBlocks || blockY >= component.HeightInBlocks)
            return false;

          if (blockScanIndex == nextResetPoint) {
            coding.Flush(writer);
            nextResetPoint = resetPointPosition < scan.ResetPoints.Count ? scan.ResetPoints[resetPointPosition++] : -1;
          }

          var zeroRuns = 0;
          if (blockScanIndex == nextExtraZeroRun) {
            zeroRuns = scan.ExtraZeroRuns[extraZeroRunPosition++].Count;
            nextExtraZeroRun = extraZeroRunPosition < scan.ExtraZeroRuns.Count ? scan.ExtraZeroRuns[extraZeroRunPosition].BlockIndex : -1;
          }

          var block = component.Coefficients.AsSpan((blockY * component.WidthInBlocks + blockX) * 64, 64);
          ref var dc = ref lastDc[scanComponent.ComponentIndex];
          var ok = mode switch {
            _ScanMode.Sequential => _WriteBlockSequential(block, dcTable, acTable, zeroRuns, ref dc, writer),
            _ScanMode.Progressive => _WriteBlockProgressive(block, dcTable, acTable, ss, se, al, zeroRuns, coding, ref dc, writer),
            _ => _WriteRefinementBits(block, acTable, ss, se, al, coding, writer),
          };
          if (!ok)
            return false;

          ++blockScanIndex;
        }
      }

      --restartsToGo;
    }

    coding.Flush(writer);
    if (!writer.JumpToByteBoundary(state.Padding, ref state.PaddingPosition))
      return false;

    ++state.ScanIndex;
    return writer.IsHealthy;
  }

  private static (int Bits, int Value) _Category(int difference) {
    var magnitude = Math.Abs(difference);
    var value = difference < 0 ? difference - 1 : difference;
    var bits = magnitude == 0 ? 0 : BrunsliContext.Log2Floor((uint)magnitude) + 1;
    return (bits, value);
  }

  private static bool _WriteBlockSequential(ReadOnlySpan<short> coefficients, _HuffmanCodeTable dcTable, _HuffmanCodeTable acTable,
    int zeroRuns, ref short lastDc, _BitWriter writer) {
    var dc = coefficients[0];
    var (dcBits, dcValue) = _Category(dc - lastDc);
    lastDc = dc;
    if (dcBits > 16)
      return false;

    writer.WriteBits(dcTable.Depth[dcBits], dcTable.Code[dcBits]);
    if (dcBits > 0)
      writer.WriteBits(dcBits, dcValue & ((1 << dcBits) - 1));

    var run = 0;
    for (var k = 1; k < 64; ++k) {
      int value = coefficients[BrunsliTables.NaturalOrder[k]];
      if (value == 0) {
        ++run;
        continue;
      }

      for (; run > 15; run -= 16)
        writer.WriteBits(acTable.Depth[0xF0], acTable.Code[0xF0]);

      var magnitude = Math.Abs(value);
      var bits = BrunsliContext.Log2Floor((uint)magnitude) + 1;
      var symbol = (run << 4) + bits;
      writer.WriteBits(acTable.Depth[symbol], acTable.Code[symbol]);
      writer.WriteBits(bits, (value < 0 ? ~magnitude : magnitude) & ((1 << bits) - 1));
      run = 0;
    }

    for (var i = 0; i < zeroRuns; ++i) {
      writer.WriteBits(acTable.Depth[0xF0], acTable.Code[0xF0]);
      run -= 16;
    }

    if (run > 0)
      writer.WriteBits(acTable.Depth[0], acTable.Code[0]);

    return true;
  }

  private static bool _WriteBlockProgressive(ReadOnlySpan<short> coefficients, _HuffmanCodeTable dcTable, _HuffmanCodeTable acTable,
    int ss, int se, int al, int zeroRuns, _CodingState coding, ref short lastDc, _BitWriter writer) {
    var eobRunAllowed = ss > 0;
    if (ss == 0) {
      var dc = (short)(coefficients[0] >> al);
      var (bits, value) = _Category(dc - lastDc);
      lastDc = dc;
      if (bits > 16)
        return false;

      writer.WriteBits(dcTable.Depth[bits], dcTable.Code[bits]);
      if (bits > 0)
        writer.WriteBits(bits, value & ((1 << bits) - 1));

      ++ss;
    }

    if (ss > se)
      return true;

    var run = 0;
    for (var k = ss; k <= se; ++k) {
      int value = coefficients[BrunsliTables.NaturalOrder[k]];
      if (value == 0) {
        ++run;
        continue;
      }

      var magnitude = Math.Abs(value) >> al;
      if (magnitude == 0) {
        ++run;
        continue;
      }

      coding.Flush(writer);
      for (; run > 15; run -= 16)
        writer.WriteBits(acTable.Depth[0xF0], acTable.Code[0xF0]);

      var bits = BrunsliContext.Log2Floor((uint)magnitude) + 1;
      var symbol = (run << 4) + bits;
      writer.WriteBits(acTable.Depth[symbol], acTable.Code[symbol]);
      writer.WriteBits(bits, (value < 0 ? ~magnitude : magnitude) & ((1 << bits) - 1));
      run = 0;
    }

    if (zeroRuns > 0) {
      coding.Flush(writer);
      for (var i = 0; i < zeroRuns; ++i) {
        writer.WriteBits(acTable.Depth[0xF0], acTable.Code[0xF0]);
        run -= 16;
      }
    }

    if (run > 0) {
      coding.BufferEndOfBand(acTable, [], writer);
      if (!eobRunAllowed)
        coding.Flush(writer);
    }

    return true;
  }

  private static bool _WriteRefinementBits(ReadOnlySpan<short> coefficients, _HuffmanCodeTable acTable, int ss, int se, int al,
    _CodingState coding, _BitWriter writer) {
    var eobRunAllowed = ss > 0;
    if (ss == 0) {
      writer.WriteBits(1, (coefficients[0] >> al) & 1);
      ++ss;
    }

    if (ss > se)
      return true;

    Span<int> magnitudes = stackalloc int[64];
    var eob = 0;
    for (var k = ss; k <= se; ++k) {
      magnitudes[k] = (short)Math.Abs((int)coefficients[BrunsliTables.NaturalOrder[k]]) >> al;
      if (magnitudes[k] == 1)
        eob = k;
    }

    var run = 0;
    Span<int> refinementBits = stackalloc int[64];
    var refinementCount = 0;
    for (var k = ss; k <= se; ++k) {
      if (magnitudes[k] == 0) {
        ++run;
        continue;
      }

      while (run > 15 && k <= eob) {
        coding.Flush(writer);
        writer.WriteBits(acTable.Depth[0xF0], acTable.Code[0xF0]);
        run -= 16;
        for (var i = 0; i < refinementCount; ++i)
          writer.WriteBits(1, refinementBits[i]);

        refinementCount = 0;
      }

      if (magnitudes[k] > 1) {
        refinementBits[refinementCount++] = magnitudes[k] & 1;
        continue;
      }

      coding.Flush(writer);
      var symbol = (run << 4) + 1;
      var newNonZeroBit = coefficients[BrunsliTables.NaturalOrder[k]] < 0 ? 0 : 1;
      writer.WriteBits(acTable.Depth[symbol], acTable.Code[symbol]);
      writer.WriteBits(1, newNonZeroBit);
      for (var i = 0; i < refinementCount; ++i)
        writer.WriteBits(1, refinementBits[i]);

      refinementCount = 0;
      run = 0;
    }

    if (run > 0 || refinementCount > 0) {
      if (!coding.BufferEndOfBand(acTable, refinementBits[..refinementCount], writer))
        return false;
      if (!eobRunAllowed)
        coding.Flush(writer);
    }

    return true;
  }
}
