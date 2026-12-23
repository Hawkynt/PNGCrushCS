using System;
using System.IO;

namespace FileFormat.Lepton;

/// <summary>MSB-first entropy-data reader that undoes 0xFF stuffing and treats the end of data as zeros.</summary>
/// <remarks>Converted from lepton_jpeg_rust's <c>BitReader</c>, without its read-ahead fast path.</remarks>
internal sealed class LeptonJpegBitReader(byte[] data, int position) {
  private ulong _bits;
  private int _bitsLeft;
  private bool _truncatedFf;
  private int _restartCount;

  public int Position { get; private set; } = position;
  public bool IsEof { get; private set; }

  public int Read(int count) {
    if (count == 0)
      return 0;

    while (this._bitsLeft < count)
      this._FillByte();

    this._bitsLeft -= count;
    return (int)((this._bits >> this._bitsLeft) & ((1UL << count) - 1));
  }

  /// <summary>Byte offset of the byte that still has unread bits (the byte after the last one read when none are left).</summary>
  public int StreamPosition {
    get {
      if (this._bitsLeft == 0 || this.IsEof)
        return this.Position;
      return (byte)this._bits == 0xFF && !this._truncatedFf ? this.Position - 2 : this.Position - 1;
    }
  }

  /// <summary>Consumes the padding of the current byte, which must be all ones or all zeros and agree with earlier padding.</summary>
  public void ReadFillBits(ref byte? padBit) {
    if (this._bitsLeft == 0 || this.IsEof)
      return;

    var count = this._bitsLeft;
    var actual = this.Read(count);
    var allOnes = (1 << count) - 1;
    if (padBit is { } known) {
      if (actual != (known & allOnes))
        throw new NotSupportedException("JPEG pads its entropy data inconsistently, which Lepton cannot reproduce.");
    } else if (actual == 0)
      padBit = 0;
    else if (actual == allOnes)
      padBit = 0xFF;
    else
      throw new NotSupportedException("JPEG pads its entropy data with mixed bits, which Lepton cannot reproduce.");
  }

  public void VerifyRestartMarker() {
    if (this.Position + 2 > data.Length || data[this.Position] != 0xFF || data[this.Position + 1] != 0xD0 + (this._restartCount & 7))
      throw new NotSupportedException("JPEG restart marker is missing or out of sequence.");

    this.Position += 2;
    ++this._restartCount;
    this._bits = 0;
    this._bitsLeft = 0;
  }

  private void _FillByte() {
    if (this.Position >= data.Length) {
      // Truncated data reads as zeros; the caller stops at the next block boundary.
      this.IsEof = true;
      this._bits <<= 8;
      this._bitsLeft += 8;
      return;
    }

    var next = data[this.Position++];
    if (next == 0xFF) {
      if (this.Position >= data.Length)
        this._truncatedFf = true;
      else if (data[this.Position] == 0)
        ++this.Position;
      else
        throw new NotSupportedException($"JPEG entropy data holds marker FF {data[this.Position]:X2} where Lepton expects none.");
    }

    this._bits = (this._bits << 8) | next;
    this._bitsLeft += 8;
  }
}

/// <summary>A JPEG decoded to the quantised coefficients and everything Lepton needs to rebuild it.</summary>
internal sealed record LeptonJpegContents(LeptonJpegHeader Header, LeptonReconstruction Reconstruction, LeptonBlockImage[] Images,
  LeptonTruncation Truncation, int ScanStart, int ScanEnd);

/// <summary>Reads a JPEG into coefficients the way Lepton's encoder does, refusing what it could not rebuild exactly.</summary>
/// <remarks>Converted from lepton_jpeg_rust's <c>jpeg_read.rs</c>.</remarks>
internal static class LeptonScanReader {

  public static LeptonJpegContents Read(byte[] jpeg, LeptonFeatures features) {
    if (jpeg.Length < 2 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
      throw new InvalidDataException("JPEG must start with FF D8.");

    var header = new LeptonJpegHeader();
    var reconstruction = new LeptonReconstruction();
    var position = 2;
    var rawHeader = new MemoryStream();
    if (!_ParseNextHeader(jpeg, ref position, header, reconstruction, rawHeader, features))
      throw new InvalidDataException("JPEG holds no scan.");

    var truncation = new LeptonTruncation(header);
    var images = new LeptonBlockImage[header.ComponentCount];
    for (var i = 0; i < images.Length; ++i)
      images[i] = LeptonBlockImage.ForRows(header, i, 0, header.Components[0].BlockRows);

    var scanStart = position;
    var reader = new LeptonJpegBitReader(jpeg, position);
    _ReadFirstScan(header, reader, images, reconstruction);
    var scanEnd = reader.StreamPosition;
    if (scanStart + 2 > scanEnd)
      throw new InvalidDataException("JPEG scan holds no data.");

    if (header.IsSingleScan) {
      if (reconstruction.EarlyEof) {
        truncation.Truncate(header, reconstruction.MaxPositions);
        // A truncated file keeps its last two bytes as trailing data, so the decoder can tell it
        // apart from one that ended properly with EOI.
        scanEnd -= 2;
        if (scanEnd <= scanStart)
          throw new NotSupportedException("Truncated JPEG ends too early for Lepton.");
        reconstruction.Garbage = jpeg[scanEnd..];
      } else
        reconstruction.Garbage = jpeg[scanEnd..];
    } else {
      if (reconstruction.EarlyEof)
        throw new NotSupportedException("Lepton codes truncation only in baseline JPEG.");

      position = reader.StreamPosition;
      var scans = 1;
      while (_ParseNextHeader(jpeg, ref position, header, reconstruction, rawHeader, features)) {
        if (++scans > LeptonFeatures.MaxScans)
          throw new NotSupportedException($"JPEG has more than {LeptonFeatures.MaxScans} scans.");

        reader = new LeptonJpegBitReader(jpeg, position);
        _ReadProgressiveScan(header, reader, images, reconstruction);
        if (reconstruction.EarlyEof)
          throw new NotSupportedException("Lepton codes truncation only in baseline JPEG.");
        position = reader.StreamPosition;
      }

      scanEnd = position;
      // The header parser consumed the EOI; it is kept at the head of the trailing data.
      var garbage = new byte[2 + jpeg.Length - position];
      garbage[0] = 0xFF;
      garbage[1] = 0xD9;
      jpeg.AsSpan(position).CopyTo(garbage.AsSpan(2));
      reconstruction.Garbage = garbage;
    }

    reconstruction.RawHeader = rawHeader.ToArray();
    return new(header, reconstruction, images, truncation, scanStart, scanEnd);
  }

  /// <summary>Parses headers up to the next SOS, appending the bytes parsed to the raw header (less a final EOI).</summary>
  private static bool _ParseNextHeader(byte[] jpeg, ref int position, LeptonJpegHeader header, LeptonReconstruction reconstruction,
    MemoryStream rawHeader, LeptonFeatures features) {
    var start = position;
    var found = header.Parse(jpeg, ref position, features);
    var parsed = jpeg.AsSpan(start, position - start);
    if (found) {
      rawHeader.Write(parsed);
      reconstruction.MaxBandPosition = Math.Max(reconstruction.MaxBandPosition, (uint)header.SpectralEnd);
      reconstruction.MaxSuccessiveApproximation = (byte)Math.Max(reconstruction.MaxSuccessiveApproximation, Math.Max(header.ApproximationLow, header.ApproximationHigh));
      for (var i = 0; i < header.ScanComponentCount; ++i)
        reconstruction.MaxComponent = Math.Max(reconstruction.MaxComponent, (uint)header.ScanComponents[i]);
      return true;
    }

    if (parsed.Length > 2)
      rawHeader.Write(parsed[..^2]);
    return false;
  }

  private static void _ReadFirstScan(LeptonJpegHeader header, LeptonJpegBitReader reader, LeptonBlockImage[] images, LeptonReconstruction reconstruction) {
    var state = new LeptonScanPosition(header, 0);
    var status = LeptonScanStatus.InProgress;
    while (status != LeptonScanStatus.ScanCompleted) {
      state.ResetRestartWait(header);
      if (header.Progressive == false)
        status = _ReadSequentialInterval(header, reader, images, reconstruction, state);
      else if (header.SpectralEnd == 0 && header.ApproximationHigh == 0) {
        header.VerifyHuffmanTables(true, false);
        var lastDc = new short[4];
        while (status == LeptonScanStatus.InProgress) {
          var component = state.Component;
          var block = images[component].BlockForWriting(state.Position);
          var value = (short)(_ReadDc(reader, header.DcTree(component)) + lastDc[component]);
          lastDc[component] = value;
          block[0] = (short)(value << header.ApproximationLow);
          status = state.Next(header);
        }
      } else
        throw new NotSupportedException("Progressive JPEG must start with its DC scan.");

      reader.ReadFillBits(ref reconstruction.PadBit);
      if (status == LeptonScanStatus.RestartIntervalExpired) {
        reader.VerifyRestartMarker();
        status = LeptonScanStatus.InProgress;
      }
    }
  }

  private static LeptonScanStatus _ReadSequentialInterval(LeptonJpegHeader header, LeptonJpegBitReader reader, LeptonBlockImage[] images,
    LeptonReconstruction reconstruction, LeptonScanPosition state) {
    header.VerifyHuffmanTables(true, true);
    var status = LeptonScanStatus.InProgress;
    var lastDc = new short[4];
    Span<short> block = stackalloc short[64];
    while (status == LeptonScanStatus.InProgress) {
      var component = state.Component;
      if (!reader.IsEof)
        _RecordMaxPosition(reconstruction, component, (uint)state.Position);

      block.Clear();
      var end = _ReadSequentialBlock(reader, header.DcTree(component), header.AcTree(component), block);
      if (end > 1 && block[end - 1] == 0)
        throw new NotSupportedException("JPEG ends a block after a zero coefficient, which Lepton cannot reproduce.");

      block[0] = (short)(block[0] + lastDc[component]);
      lastDc[component] = block[0];
      var target = images[component].BlockForWriting(state.Position);
      for (var i = 0; i < 64; ++i)
        target[LeptonTables.ZigzagToTransposed[i]] = block[i];

      status = state.Next(header);
      if (reader.IsEof) {
        status = LeptonScanStatus.ScanCompleted;
        reconstruction.EarlyEof = true;
      }
    }

    return status;
  }

  private static void _RecordMaxPosition(LeptonReconstruction reconstruction, int component, uint position) {
    switch (component) {
      case 0: reconstruction.MaxDpos0 = Math.Max(reconstruction.MaxDpos0, position); break;
      case 1: reconstruction.MaxDpos1 = Math.Max(reconstruction.MaxDpos1, position); break;
      case 2: reconstruction.MaxDpos2 = Math.Max(reconstruction.MaxDpos2, position); break;
      default: reconstruction.MaxDpos3 = Math.Max(reconstruction.MaxDpos3, position); break;
    }
  }

  /// <summary>Decodes one baseline block in zigzag order and returns where its EOB fell (64 if none).</summary>
  private static int _ReadSequentialBlock(LeptonJpegBitReader reader, LeptonHuffmanTree dcTree, LeptonHuffmanTree acTree, Span<short> block) {
    var end = 64;
    block[0] = _ReadDc(reader, dcTree);
    var eofFixup = false;
    var position = 1;
    while (position < 64) {
      if (!_ReadCoefficient(reader, acTree, out var zeros, out var value)) {
        end = position;
        break;
      }

      if (zeros + position >= 64) {
        eofFixup = true;
        break;
      }

      position += zeros;
      block[position++] = value;
    }

    if (eofFixup) {
      // Past the end of truncated data the reader yields zeros, which can decode to anything.
      if (!reader.IsEof)
        throw new NotSupportedException("JPEG zero run runs past the end of its block.");
      for (; position < end; ++position)
        block[position] = 0;
      if (end > 0)
        block[end - 1] = 1;
    }

    return end;
  }

  private static int _NextSymbol(LeptonJpegBitReader reader, LeptonHuffmanTree tree) {
    var node = 0;
    while (node < 256)
      node = tree.Next(node, reader.Read(1));

    if (LeptonHuffmanTree.IsInvalid(node))
      throw new InvalidDataException("JPEG entropy data holds an invalid Huffman code.");

    return node - 256;
  }

  /// <summary>A run/size symbol and its value; <c>false</c> for an end of block.</summary>
  private static bool _ReadCoefficient(LeptonJpegBitReader reader, LeptonHuffmanTree tree, out int zeros, out short value) {
    var symbol = _NextSymbol(reader, tree);
    zeros = symbol >> 4;
    var size = symbol & 15;
    value = _Extend(size, reader.Read(size));
    return symbol != 0;
  }

  private static short _ReadDc(LeptonJpegBitReader reader, LeptonHuffmanTree tree) {
    if (!_ReadCoefficient(reader, tree, out var zeros, out var value))
      return 0;
    if (zeros != 0)
      throw new InvalidDataException("JPEG DC symbol carries a zero run.");
    return value;
  }

  private static short _Extend(int size, int bits) {
    var half = (1 << size) >> 1;
    return (bits & half) != 0 ? (short)bits : (short)(bits - (1 << size) + 1);
  }

  private static void _ReadProgressiveScan(LeptonJpegHeader header, LeptonJpegBitReader reader, LeptonBlockImage[] images, LeptonReconstruction reconstruction) {
    var state = new LeptonScanPosition(header, 0);
    var status = LeptonScanStatus.InProgress;
    Span<short> block = stackalloc short[64];
    while (status != LeptonScanStatus.ScanCompleted) {
      state.ResetRestartWait(header);
      if (header.SpectralEnd == 0) {
        if (header.ApproximationHigh == 0)
          throw new NotSupportedException("Progressive JPEG has two first DC scans.");

        header.VerifyHuffmanTables(true, false);
        while (status == LeptonScanStatus.InProgress) {
          var target = images[state.Component].BlockForWriting(state.Position);
          target[0] = (short)(target[0] + (reader.Read(1) << header.ApproximationLow));
          status = state.Next(header);
        }
      } else {
        if (header.SpectralStart == 0 || header.SpectralEnd >= 64 || header.SpectralStart >= header.SpectralEnd)
          throw new InvalidDataException($"Progressive JPEG AC scan has an invalid band {header.SpectralStart}..{header.SpectralEnd}.");

        header.VerifyHuffmanTables(false, true);
        if (header.ApproximationHigh == 0) {
          if (header.ScanComponentCount != 1)
            throw new InvalidDataException("Progressive JPEG AC scan interleaves components.");

          block.Clear();
          while (status == LeptonScanStatus.InProgress) {
            var component = state.Component;
            var target = images[component].BlockForWriting(state.Position);
            if (state.EobRun == 0) {
              var end = _ReadAcFirst(reader, header.AcTree(component), block, state, header.SpectralStart, header.SpectralEnd);
              state.CheckOptimalEobRun(end == header.SpectralStart, header.AcCodes(component));
              for (var position = header.SpectralStart; position < end; ++position)
                target[LeptonTables.ZigzagToTransposed[position]] = (short)(block[position] << header.ApproximationLow);
            }

            status = state.SkipEobRun(header);
            if (status == LeptonScanStatus.InProgress)
              status = state.Next(header);
          }
        } else {
          while (status == LeptonScanStatus.InProgress) {
            var component = state.Component;
            var target = images[component].BlockForWriting(state.Position);
            for (var position = header.SpectralStart; position <= header.SpectralEnd; ++position)
              block[position] = target[LeptonTables.ZigzagToTransposed[position]];

            if (state.EobRun == 0) {
              var end = _ReadAcRefinement(reader, header.AcTree(component), block, state, header.SpectralStart, header.SpectralEnd);
              state.CheckOptimalEobRun(end == header.SpectralStart, header.AcCodes(component));
            } else
              _ReadEobRunRefinement(reader, block, state, header.SpectralStart, header.SpectralEnd);

            for (var position = header.SpectralStart; position <= header.SpectralEnd; ++position) {
              var at = LeptonTables.ZigzagToTransposed[position];
              target[at] = (short)(target[at] + (block[position] << header.ApproximationLow));
            }

            status = state.Next(header);
          }
        }
      }

      reader.ReadFillBits(ref reconstruction.PadBit);
      if (status == LeptonScanStatus.RestartIntervalExpired) {
        reader.VerifyRestartMarker();
        status = LeptonScanStatus.InProgress;
      }
    }
  }

  private static int _ReadAcFirst(LeptonJpegBitReader reader, LeptonHuffmanTree tree, Span<short> block, LeptonScanPosition state, int from, int to) {
    var position = from;
    while (position <= to) {
      var symbol = _NextSymbol(reader, tree);
      var run = symbol >> 4;
      var size = symbol & 15;
      if (run == 15 || size > 0) {
        var bits = reader.Read(size);
        if (run + position > to)
          throw new InvalidDataException("JPEG zero run runs past the end of its band.");
        for (; run > 0; --run)
          block[position++] = 0;
        block[position++] = _Extend(size, bits);
      } else {
        state.EobRun = reader.Read(run) + (1 << run) - 1;
        break;
      }
    }

    return position;
  }

  private static int _ReadAcRefinement(LeptonJpegBitReader reader, LeptonHuffmanTree tree, Span<short> block, LeptonScanPosition state, int from, int to) {
    var position = from;
    var end = to;
    while (position <= to) {
      var symbol = _NextSymbol(reader, tree);
      var run = symbol >> 4;
      var size = symbol & 15;
      if (run == 15 || size > 0) {
        short value = size switch {
          0 => 0,
          1 => (short)(reader.Read(1) == 0 ? -1 : 1),
          _ => throw new InvalidDataException("JPEG refinement scan codes a coefficient larger than one."),
        };
        while (true) {
          if (block[position] == 0) {
            if (run > 0)
              --run;
            else {
              block[position++] = value;
              break;
            }
          } else {
            var bit = (short)reader.Read(1);
            block[position] = block[position] > 0 ? bit : (short)-bit;
          }

          if (position >= to)
            throw new InvalidDataException("JPEG refinement run runs past the end of its band.");
          ++position;
        }
      } else {
        end = position;
        state.EobRun = reader.Read(run) + (1 << run);
        _ReadEobRunRefinement(reader, block, state, position, to);
        break;
      }
    }

    return end;
  }

  private static void _ReadEobRunRefinement(LeptonJpegBitReader reader, Span<short> block, LeptonScanPosition state, int from, int to) {
    for (var position = from; position <= to; ++position)
      if (block[position] != 0) {
        var bit = (short)reader.Read(1);
        block[position] = block[position] > 0 ? bit : (short)-bit;
      }

    --state.EobRun;
  }
}
