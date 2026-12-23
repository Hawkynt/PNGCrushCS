using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Lepton;

/// <summary>What Lepton stores besides coefficients to rebuild the original JPEG byte for byte.</summary>
internal sealed class LeptonReconstruction {
  /// <summary>The JPEG's marker segments after SOI, up to and including each SOS, verbatim.</summary>
  public byte[] RawHeader = [];
  /// <summary>Everything after the last scan (EOI and any trailing bytes), verbatim.</summary>
  public byte[] Garbage = [];
  /// <summary>The fill bit pattern used to pad the entropy data before markers; <c>null</c> if never seen.</summary>
  public byte? PadBit;
  /// <summary>Restart markers per scan, when the encoder recorded them (older C++ files).</summary>
  public List<uint> RestartCounts = [];
  public bool RestartCountsSet;
  /// <summary>Restart markers trailing the last interval, per scan (older C++ files).</summary>
  public byte[] RestartErrors = [];
  public bool EarlyEof;
  public uint MaxComponent, MaxBandPosition, MaxDpos0, MaxDpos1, MaxDpos2, MaxDpos3;
  public byte MaxSuccessiveApproximation;

  public uint[] MaxPositions => [this.MaxDpos0, this.MaxDpos1, this.MaxDpos2, this.MaxDpos3];
}

/// <summary>MSB-first entropy-data writer with 0xFF stuffing, able to resume inside a byte.</summary>
internal sealed class LeptonJpegBitWriter {
  private byte[] _buffer = new byte[4096];
  private int _length;
  private ulong _accumulator;
  private int _bits;

  /// <summary>Starts with the <paramref name="count"/> high bits of <paramref name="overhang"/> already written.</summary>
  public LeptonJpegBitWriter(byte overhang = 0, int count = 0) {
    this._accumulator = count == 0 ? 0UL : (ulong)(overhang >> (8 - count));
    this._bits = count;
  }

  public bool IsByteAligned => this._bits == 0;

  public int Length => this._length;

  public void Write(uint value, int count) {
    if (count == 0)
      return;

    this._accumulator = (this._accumulator << count) | (value & (uint)((1UL << count) - 1));
    this._bits += count;
    while (this._bits >= 8) {
      this._bits -= 8;
      var next = (byte)(this._accumulator >> this._bits);
      this._Append(next);
      if (next == 0xFF)
        this._Append(0);
    }
  }

  /// <summary>Fills the current byte with bits of <paramref name="fill"/>, lowest bit first.</summary>
  public void Pad(byte fill) {
    var mask = 1;
    while (this._bits != 0) {
      this.Write((fill & mask) != 0 ? 1u : 0u, 1);
      mask <<= 1;
    }
  }

  public void WriteMarkerByte(byte value) {
    if (this._bits != 0)
      throw new InvalidOperationException("A marker may only follow byte-aligned entropy data.");

    this._Append(value);
  }

  /// <summary>The complete bytes written so far; an unfinished byte stays behind.</summary>
  public ReadOnlySpan<byte> Bytes => this._buffer.AsSpan(0, this._length);

  private void _Append(byte value) {
    if (this._length == this._buffer.Length)
      Array.Resize(ref this._buffer, this._buffer.Length * 2);

    this._buffer[this._length++] = value;
  }
}

/// <summary>Re-encodes stored coefficients into the original Huffman-coded scan data.</summary>
/// <remarks>
/// Converted from lepton_jpeg_rust's <c>jpeg_write.rs</c>. It must make every choice the original
/// encoder made — zero-run splitting, EOB runs, padding, restart markers — since the result is
/// compared byte for byte with the file that was compressed.
/// </remarks>
internal static class LeptonScanWriter {

  /// <summary>Codes one MCU row (or, for a progressive scan, the whole scan) starting at <paramref name="mcu"/>.</summary>
  /// <returns><c>true</c> once the scan is complete.</returns>
  public static bool WriteMcuRow(LeptonJpegBitWriter writer, int mcu, short[] lastDc, IReadOnlyList<LeptonBlockImage> frame,
    LeptonJpegHeader header, LeptonReconstruction reconstruction, int scanIndex) {
    var state = new LeptonScanPosition(header, mcu);
    var resetMarkers = state.CumulativeResetMarkers(header);
    var correctionBits = new List<byte>();
    Span<short> block = stackalloc short[64];
    var endOfRow = false;
    while (!endOfRow) {
      var status = LeptonScanStatus.InProgress;
      while (status == LeptonScanStatus.InProgress) {
        var component = state.Component;
        var coefficients = frame[component].Block(state.Position);
        var oldMcu = state.Mcu;
        if (header.Progressive == false) {
          for (var i = 0; i < 64; ++i)
            block[i] = coefficients[LeptonTables.ZigzagToTransposed[i]];

          var dc = block[0];
          block[0] = (short)(dc - lastDc[component]);
          lastDc[component] = dc;
          _WriteSequentialBlock(writer, header.DcCodes(component), header.AcCodes(component), block);
          status = state.Next(header);
        } else if (header.SpectralEnd == 0) {
          if (header.ApproximationHigh == 0) {
            var value = (short)(coefficients[0] >> header.ApproximationLow);
            var difference = (short)(value - lastDc[component]);
            lastDc[component] = value;
            _WriteCoefficient(writer, difference < 0, (ushort)Math.Abs((int)difference), 0, header.DcCodes(component));
          } else
            writer.Write((uint)((coefficients[0] >> header.ApproximationLow) & 1), 1);

          status = state.Next(header);
        } else {
          block.Clear();
          for (var position = header.SpectralStart; position <= header.SpectralEnd; ++position)
            block[position] = _DivideByPowerOfTwo(coefficients[LeptonTables.ZigzagToTransposed[position]], header.ApproximationLow);

          var codes = header.AcCodes(component);
          if (header.ApproximationHigh == 0) {
            _WriteAcFirst(writer, codes, block, state, header.SpectralStart, header.SpectralEnd);
            status = state.Next(header);
            if (status != LeptonScanStatus.InProgress)
              _WriteEobRun(writer, header.AcCodes(state.Component), state);
          } else {
            _WriteAcRefinement(writer, codes, block, state, header.SpectralStart, header.SpectralEnd, correctionBits);
            status = state.Next(header);
            if (status != LeptonScanStatus.InProgress) {
              _WriteEobRun(writer, header.AcCodes(state.Component), state);
              _WriteCorrectionBits(writer, correctionBits);
            }
          }
        }

        if (oldMcu != state.Mcu && state.Mcu % header.McuColumns == 0) {
          endOfRow = true;
          if (status == LeptonScanStatus.InProgress)
            return false;
        }
      }

      writer.Pad(reconstruction.PadBit ?? 0);
      if (status == LeptonScanStatus.ScanCompleted)
        return true;

      if (header.RestartInterval > 0) {
        var emit = true;
        if (reconstruction.RestartCounts.Count > 0 && reconstruction.RestartCountsSet) {
          if (scanIndex >= reconstruction.RestartCounts.Count)
            throw new InvalidDataException("Lepton restart counts miss a scan.");
          emit = resetMarkers < reconstruction.RestartCounts[scanIndex];
        }

        if (emit) {
          writer.WriteMarkerByte(0xFF);
          writer.WriteMarkerByte((byte)(0xD0 + (resetMarkers & 7)));
          ++resetMarkers;
        }

        state.ResetRestartWait(header);
        Array.Clear(lastDc);
      }
    }

    return false;
  }

  /// <summary>Codes every MCU row of the current scan of a whole (merged) image.</summary>
  public static byte[] WriteScan(IReadOnlyList<LeptonBlockImage> frame, LeptonJpegHeader header, LeptonReconstruction reconstruction,
    LeptonTruncation truncation, int scanIndex) {
    var writer = new LeptonJpegBitWriter();
    var lastDc = new short[4];
    for (var index = 0; ; ++index) {
      var row = LeptonRowSpec.At(index, frame, header.McuRows, truncation.CodedHeights);
      if (row.Done)
        break;
      if (row.Skip || !row.LastRowToCompleteMcu)
        continue;
      if (WriteMcuRow(writer, row.McuRowIndex * header.McuColumns, lastDc, frame, header, reconstruction, scanIndex))
        break;
    }

    return writer.Bytes.ToArray();
  }

  private static void _WriteSequentialBlock(LeptonJpegBitWriter writer, LeptonHuffmanCodes dcCodes, LeptonHuffmanCodes acCodes, ReadOnlySpan<short> block) {
    _WriteCoefficient(writer, block[0] < 0, _Magnitude(block[0]), 0, dcCodes);
    var position = 1;
    while (true) {
      var next = position;
      while (next < 64 && block[next] == 0)
        ++next;
      if (next == 64)
        break;

      // A run longer than fifteen is cut into ZRL codes: a zero "coefficient" after fifteen zeros.
      var zeros = Math.Min(next - position, 15);
      position += zeros + 1;
      var value = block[position - 1];
      _WriteCoefficient(writer, value < 0, _Magnitude(value), zeros, acCodes);
      if (position >= 64)
        return;
    }

    writer.Write(acCodes.Code[0x00], acCodes.Length[0x00]);
  }

  /// <summary>A Huffman symbol (run, size) followed by the value's low bits, ones-complemented when negative.</summary>
  private static void _WriteCoefficient(LeptonJpegBitWriter writer, bool negative, ushort magnitude, int zeros, LeptonHuffmanCodes codes) {
    var size = LeptonTables.BitLength(magnitude);
    var symbol = ((zeros << 4) | size) & 0xFF;
    var shift = symbol & 15;
    var bits = ((uint)codes.Code[symbol] << shift) | (negative ? (1u << shift) - 1 : 0u);
    writer.Write(bits ^ magnitude, codes.Length[symbol] + shift);
  }

  private static void _WriteAcFirst(LeptonJpegBitWriter writer, LeptonHuffmanCodes codes, ReadOnlySpan<short> block, LeptonScanPosition state, int from, int to) {
    var zeros = 0;
    for (var position = from; position <= to; ++position) {
      var value = block[position];
      if (value == 0) {
        ++zeros;
        continue;
      }

      _WriteEobRun(writer, codes, state);
      for (; zeros >= 16; zeros -= 16)
        writer.Write(codes.Code[0xF0], codes.Length[0xF0]);
      _WriteCoefficient(writer, value < 0, _Magnitude(value), zeros, codes);
      zeros = 0;
    }

    if (zeros <= 0)
      return;

    if (codes.MaxEobRun == 0)
      throw new InvalidDataException("JPEG AC table has no end-of-band code to end a block with.");
    if (++state.EobRun == codes.MaxEobRun)
      _WriteEobRun(writer, codes, state);
  }

  private static void _WriteAcRefinement(LeptonJpegBitWriter writer, LeptonHuffmanCodes codes, ReadOnlySpan<short> block, LeptonScanPosition state,
    int from, int to, List<byte> correctionBits) {
    var end = from;
    for (var position = to; position >= from; --position)
      if (block[position] is 1 or -1) {
        end = position + 1;
        break;
      }

    if (end > from && state.EobRun > 0) {
      _WriteEobRun(writer, codes, state);
      _WriteCorrectionBits(writer, correctionBits);
    }

    var zeros = 0;
    for (var position = from; position < end; ++position) {
      var value = block[position];
      if (value == 0) {
        if (++zeros == 16) {
          writer.Write(codes.Code[0xF0], codes.Length[0xF0]);
          _WriteCorrectionBits(writer, correctionBits);
          zeros = 0;
        }
      } else if (value is 1 or -1) {
        _WriteCoefficient(writer, value < 0, 1, zeros, codes);
        _WriteCorrectionBits(writer, correctionBits);
        zeros = 0;
      } else
        correctionBits.Add((byte)(value & 1));
    }

    for (var position = end; position <= to; ++position)
      if (block[position] != 0)
        correctionBits.Add((byte)(block[position] & 1));

    if (end > to)
      return;

    if (codes.MaxEobRun == 0)
      throw new InvalidDataException("JPEG AC table has no end-of-band code to end a block with.");
    if (++state.EobRun == codes.MaxEobRun) {
      _WriteEobRun(writer, codes, state);
      _WriteCorrectionBits(writer, correctionBits);
    }
  }

  private static void _WriteEobRun(LeptonJpegBitWriter writer, LeptonHuffmanCodes codes, LeptonScanPosition state) {
    if (state.EobRun <= 0)
      return;

    var size = LeptonTables.BitLength((uint)state.EobRun) - 1;
    var symbol = (size << 4) & 0xFF;
    writer.Write(codes.Code[symbol], codes.Length[symbol]);
    writer.Write((uint)(state.EobRun - (1 << size)), size);
    state.EobRun = 0;
  }

  private static void _WriteCorrectionBits(LeptonJpegBitWriter writer, List<byte> correctionBits) {
    foreach (var bit in correctionBits)
      writer.Write(bit, 1);
    correctionBits.Clear();
  }

  private static short _DivideByPowerOfTwo(short value, int power) => (short)((value < 0 ? value + ((1 << power) - 1) : value) >> power);

  private static ushort _Magnitude(short value) => (ushort)Math.Abs((int)value);
}
