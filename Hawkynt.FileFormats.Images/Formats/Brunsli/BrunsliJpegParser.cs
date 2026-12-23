using System;
using System.Collections.Generic;

namespace FileFormat.Brunsli;

/// <summary>Takes a JPEG file apart into a <see cref="BrunsliJpegData"/> that writes back to the same bytes.</summary>
/// <remarks>
/// Converted from google/brunsli <c>jpeg_data_reader.cc</c> and <c>jpeg_huffman_decode.cc</c> (MIT).
/// This is an entropy-level parser that notes every choice the original encoder made; the package's
/// JPEG decoder is the one that turns coefficients into pixels. Only 8-bit Huffman-coded baseline,
/// extended and progressive JPEGs can be represented; anything else returns null so the caller can
/// store the file verbatim instead.
/// </remarks>
internal static class BrunsliJpegParser {
  private const int _ROOT_BITS = 8;
  private const int _LUT_SIZE = 1024;

  private struct _LutEntry {
    public byte Bits;
    public ushort Value;
  }

  // Valid marker bytes from 0xC0 on; anything else between markers is kept as inter-marker data.
  private static readonly byte[] _IsValidMarker = [
    1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1,
    1, 1, 0, 1, 1, 1, 0, 1, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0,
  ];

  private sealed class _Parser(byte[] data, BrunsliJpegData jpeg) {
    public readonly byte[] Data = data;
    public readonly BrunsliJpegData Jpeg = jpeg;
    public readonly _LutEntry[] DcLut = _NewLut();
    public readonly _LutEntry[] AcLut = _NewLut();
    public readonly ushort[,] ScanProgression = new ushort[4, 64];
    public bool IsProgressive;
    public bool FoundDri;
    public bool HeaderOnly;
    public int Position;

    private static _LutEntry[] _NewLut() {
      var lut = new _LutEntry[4 * _LUT_SIZE];
      lut.AsSpan().Fill(new() { Value = 0xFFFF });
      return lut;
    }

    public int ReadUint8() => this.Data[this.Position++];

    public int ReadUint16() {
      var value = this.Data[this.Position] << 8 | this.Data[this.Position + 1];
      this.Position += 2;
      return value;
    }

    public bool HasBytes(int count) => this.Position + count <= this.Data.Length;
  }

  /// <summary>Parses a complete JPEG file; null when Brunsli cannot represent it.</summary>
  public static BrunsliJpegData? Parse(byte[] data) => _Run(data, false);

  /// <summary>Parses markers up to the frame header only; enough for a fallback stream's header.</summary>
  public static BrunsliJpegData? ParseHeader(byte[] data) => _Run(data, true);

  private static BrunsliJpegData? _Run(byte[] data, bool headerOnly) {
    var jpeg = new BrunsliJpegData();
    var parser = new _Parser(data, jpeg) { HeaderOnly = headerOnly };
    try {
      return _Parse(parser) ? jpeg : null;
    } catch (IndexOutOfRangeException) {
      return null;
    }
  }

  private static bool _Parse(_Parser p) {
    var data = p.Data;
    var jpeg = p.Jpeg;
    if (data.Length < 2 || data[0] != 0xFF || data[1] != 0xD8)
      return false;

    p.Position = 2;
    var foundSof = false;
    int marker;
    do {
      var skipped = _FindNextMarker(data, p.Position);
      if (skipped > 0) {
        jpeg.MarkerOrder.Add(0xFF);
        jpeg.InterMarkerData.Add(data[p.Position..(p.Position + skipped)]);
        p.Position += skipped;
      }

      if (p.Position + 2 > data.Length || data[p.Position] != 0xFF)
        return false;

      marker = data[p.Position + 1];
      p.Position += 2;
      var ok = true;
      switch (marker) {
        case 0xC0 or 0xC1 or 0xC2:
          p.IsProgressive = marker == 0xC2;
          ok = _ProcessSof(p);
          foundSof = true;
          break;
        case 0xC4:
          ok = _ProcessDht(p);
          break;
        case >= 0xD0 and <= 0xD7 or 0xD9:
          break;
        case 0xDA:
          ok = p.HeaderOnly || (foundSof && _ProcessScan(p));
          break;
        case 0xDB:
          ok = _ProcessDqt(p);
          break;
        case 0xDD:
          ok = _ProcessDri(p);
          break;
        case >= 0xE0 and <= 0xEF:
          ok = _ProcessStored(p, jpeg.AppData);
          break;
        case 0xFE:
          ok = _ProcessStored(p, jpeg.ComData);
          break;
        default:
          // Arithmetic coding, lossless, hierarchical and anything unknown.
          return false;
      }

      if (!ok)
        return false;

      jpeg.MarkerOrder.Add((byte)marker);
      if (p.HeaderOnly && foundSof)
        return true;
    } while (marker != 0xD9);

    if (!foundSof)
      return false;

    if (p.Position < data.Length)
      jpeg.TailData = data[p.Position..];

    // Components name their DQT destination; the model refers to the table's position instead.
    foreach (var component in jpeg.Components) {
      var index = jpeg.QuantTables.FindIndex(table => table.Index == component.QuantIndex);
      if (index < 0)
        return false;

      component.QuantIndex = index;
    }

    return jpeg.HuffmanCodes.Count is > 0 and < BrunsliDecoder.MaxDhtTables;
  }

  private static int _FindNextMarker(byte[] data, int position) {
    var skipped = 0;
    while (position + 1 < data.Length && (data[position] != 0xFF || data[position + 1] < 0xC0 || _IsValidMarker[data[position + 1] - 0xC0] == 0)) {
      ++position;
      ++skipped;
    }

    return skipped;
  }

  private static bool _ProcessSof(_Parser p) {
    var jpeg = p.Jpeg;
    if (jpeg.Width != 0 || !p.HasBytes(8))
      return false;

    var start = p.Position;
    var length = p.ReadUint16();
    var precision = p.ReadUint8();
    var height = p.ReadUint16();
    var width = p.ReadUint16();
    var count = p.ReadUint8();
    if (precision != 8 || height == 0 || width == 0 || count is < 1 or > 4 || !p.HasBytes(3 * count))
      return false;

    jpeg.Width = width;
    jpeg.Height = height;
    Span<bool> seen = stackalloc bool[256];
    for (var i = 0; i < count; ++i) {
      var id = p.ReadUint8();
      if (seen[id])
        return false;

      seen[id] = true;
      var factor = p.ReadUint8();
      var component = new BrunsliComponent {
        Id = id,
        HorizontalSampling = factor >> 4,
        VerticalSampling = factor & 0xF,
        QuantIndex = p.ReadUint8(),
      };
      if (component.HorizontalSampling is < 1 or > BrunsliDecoder.MaxSampling || component.VerticalSampling is < 1 or > BrunsliDecoder.MaxSampling)
        return false;

      jpeg.Components.Add(component);
    }

    if (!BrunsliDecoder.UpdateSubsamplingDerivatives(jpeg))
      return false;

    foreach (var component in jpeg.Components) {
      if (jpeg.MaxHorizontalSampling % component.HorizontalSampling != 0 || jpeg.MaxVerticalSampling % component.VerticalSampling != 0)
        return false;

      if (!p.HeaderOnly)
        component.Coefficients = new short[component.BlockCount * 64];
    }

    return start + length == p.Position;
  }

  private static bool _ProcessSos(_Parser p) {
    var jpeg = p.Jpeg;
    if (!p.HasBytes(3))
      return false;

    var start = p.Position;
    var length = p.ReadUint16();
    var count = p.ReadUint8();
    if (count < 1 || count > jpeg.Components.Count || !p.HasBytes(2 * count))
      return false;

    var scan = new BrunsliScan();
    Span<bool> seen = stackalloc bool[256];
    for (var i = 0; i < count; ++i) {
      var id = p.ReadUint8();
      if (seen[id])
        return false;

      seen[id] = true;
      var componentIndex = -1;
      for (var j = 0; j < jpeg.Components.Count; ++j)
        if (jpeg.Components[j].Id == id)
          componentIndex = j;

      if (componentIndex < 0)
        return false;

      var tables = p.ReadUint8();
      if (tables >> 4 > 3 || (tables & 0xF) > 3)
        return false;

      scan.Components.Add(new(componentIndex, tables >> 4, tables & 0xF));
    }

    if (!p.HasBytes(3))
      return false;

    scan.SpectralStart = p.ReadUint8();
    scan.SpectralEnd = p.ReadUint8();
    if (scan.SpectralStart > 63 || scan.SpectralEnd < scan.SpectralStart || scan.SpectralEnd > 63)
      return false;

    var approximation = p.ReadUint8();
    scan.SuccessiveHigh = approximation >> 4;
    scan.SuccessiveLow = approximation & 0xF;

    // Every table the scan uses must have been defined.
    foreach (var component in scan.Components) {
      var foundDc = false;
      var foundAc = false;
      foreach (var code in jpeg.HuffmanCodes)
        if (code.SlotId == component.DcTable)
          foundDc = true;
        else if (code.SlotId == component.AcTable + 16)
          foundAc = true;

      if ((scan.SpectralStart == 0 && !foundDc) || (scan.SpectralEnd > 0 && !foundAc))
        return false;
    }

    jpeg.Scans.Add(scan);
    return start + length == p.Position;
  }

  private static bool _ProcessDht(_Parser p) {
    if (!p.HasBytes(2))
      return false;

    var start = p.Position;
    var length = p.ReadUint16();
    if (length == 2)
      return false;

    Span<bool> seen = stackalloc bool[256];
    while (p.Position < start + length) {
      if (!p.HasBytes(17))
        return false;

      var code = new BrunsliHuffmanCode { SlotId = p.ReadUint8() };
      var isAc = (code.SlotId & 0x10) != 0;
      var index = code.SlotId - (isAc ? 0x10 : 0);
      if (index is < 0 or > 3)
        return false;

      var lut = isAc ? p.AcLut : p.DcLut;
      var totalCount = 0;
      var space = 1 << 16;
      var maxDepth = 1;
      for (var i = 1; i <= 16; ++i) {
        var count = p.ReadUint8();
        if (count != 0)
          maxDepth = i;

        code.Counts[i] = count;
        totalCount += count;
        space -= count * (1 << (16 - i));
      }

      if (totalCount > (isAc ? 256 : 12) || !p.HasBytes(totalCount))
        return false;

      seen.Clear();
      for (var i = 0; i < totalCount; ++i) {
        var value = p.ReadUint8();
        if ((!isAc && value > 11) || seen[value])
          return false;

        seen[value] = true;
        code.Values[i] = value;
      }

      // An extra symbol gets the all-ones code, so it can be told apart from real ones.
      ++code.Counts[maxDepth];
      code.Values[totalCount] = 256;
      space -= 1 << (16 - maxDepth);
      if (space < 0)
        return false;

      var table = lut.AsSpan(index * _LUT_SIZE, _LUT_SIZE);
      // With an incomplete code, slots no code reaches must read as invalid rather than stale.
      if (space > 0 && table[0].Value != 0xFFFF)
        table.Fill(new() { Value = 0xFFFF });

      code.IsLast = p.Position == start + length;
      _BuildLut(code.Counts, code.Values, table);
      p.Jpeg.HuffmanCodes.Add(code);
    }

    return start + length == p.Position;
  }

  private static void _BuildLut(int[] counts, int[] symbols, Span<_LutEntry> lut) {
    Span<int> remaining = stackalloc int[17];
    var total = 0;
    for (var length = 1; length <= 16; ++length) {
      remaining[length] = counts[length];
      total += counts[length];
    }

    var rootSize = 1 << _ROOT_BITS;
    if (total == 1) {
      lut[..rootSize].Fill(new() { Bits = 0, Value = (ushort)symbols[0] });
      return;
    }

    var key = 0;
    var index = 0;
    for (var length = 1; length <= _ROOT_BITS; ++length)
      for (; remaining[length] > 0; --remaining[length]) {
        var reps = 1 << (_ROOT_BITS - length);
        lut.Slice(key, reps).Fill(new() { Bits = (byte)length, Value = (ushort)symbols[index++] });
        key += reps;
      }

    var table = rootSize;
    var tableSize = 0;
    var tableBits = 0;
    var low = 0;
    for (var length = _ROOT_BITS + 1; length <= 16; ++length)
      for (; remaining[length] > 0; --remaining[length]) {
        if (low >= tableSize) {
          table += tableSize;
          tableBits = _NextTableBits(remaining, length);
          tableSize = 1 << tableBits;
          low = 0;
          lut[key] = new() { Bits = (byte)(tableBits + _ROOT_BITS), Value = (ushort)(table - key) };
          ++key;
        }

        var bits = length - _ROOT_BITS;
        var reps = 1 << (tableBits - bits);
        lut.Slice(table + low, reps).Fill(new() { Bits = (byte)bits, Value = (ushort)symbols[index++] });
        low += reps;
      }
  }

  private static int _NextTableBits(Span<int> count, int length) {
    var left = 1 << (length - _ROOT_BITS);
    while (length < 16) {
      left -= count[length];
      if (left <= 0)
        break;

      ++length;
      left <<= 1;
    }

    return length - _ROOT_BITS;
  }

  private static bool _ProcessDqt(_Parser p) {
    if (!p.HasBytes(2))
      return false;

    var start = p.Position;
    var length = p.ReadUint16();
    if (length == 2)
      return false;

    var tables = p.Jpeg.QuantTables;
    while (p.Position < start + length && tables.Count < 4) {
      if (!p.HasBytes(1))
        return false;

      var head = p.ReadUint8();
      var precision = head >> 4;
      var index = head & 0xF;
      if (precision > 1 || index > 3 || !p.HasBytes((precision + 1) * 64))
        return false;

      var table = new BrunsliQuantTable { Index = index, Precision = precision };
      for (var i = 0; i < 64; ++i) {
        var value = precision != 0 ? p.ReadUint16() : p.ReadUint8();
        if (value == 0)
          return false;

        table.Values[BrunsliTables.NaturalOrder[i]] = value;
      }

      table.IsLast = p.Position == start + length;
      tables.Add(table);
    }

    return start + length == p.Position;
  }

  private static bool _ProcessDri(_Parser p) {
    if (p.FoundDri || !p.HasBytes(4))
      return false;

    p.FoundDri = true;
    var start = p.Position;
    var length = p.ReadUint16();
    p.Jpeg.RestartInterval = p.ReadUint16();
    return start + length == p.Position;
  }

  private static bool _ProcessStored(_Parser p, List<byte[]> target) {
    if (!p.HasBytes(2))
      return false;

    var length = p.ReadUint16();
    if (length < 2 || !p.HasBytes(length - 2))
      return false;

    // Kept with its marker byte and length, as the stream stores it.
    target.Add(p.Data[(p.Position - 3)..(p.Position + length - 2)]);
    p.Position += length - 2;
    return true;
  }

  /// <summary>Reads the entropy-coded data, noting each irregularity the bytes cannot be rebuilt without.</summary>
  private sealed class _BitReader {
    private readonly byte[] _data;
    private int _position;
    private ulong _value;
    private int _bitsLeft;
    private int _nextMarker;

    public ulong Value => this._value;
    public int BitsLeft { get => this._bitsLeft; set => this._bitsLeft = value; }

    public _BitReader(byte[] data, int position) {
      this._data = data;
      this.Reset(position);
    }

    public void Reset(int position) {
      this._position = position;
      this._value = 0;
      this._bitsLeft = 0;
      this._nextMarker = this._data.Length - 2;
      this.Fill();
    }

    private byte _NextByte() {
      if (this._position >= this._nextMarker) {
        ++this._position;
        return 0;
      }

      var c = this._data[this._position++];
      if (c != 0xFF)
        return c;

      if (this._data[this._position] == 0)
        ++this._position;
      else
        this._nextMarker = this._position - 1;

      return c;
    }

    public void Fill() {
      if (this._bitsLeft > 16)
        return;

      for (; this._bitsLeft <= 56; this._bitsLeft += 8)
        this._value = this._value << 8 | this._NextByte();
    }

    public int ReadBits(int count) {
      this.Fill();
      var value = (int)((this._value >> (this._bitsLeft - count)) & ((1UL << count) - 1));
      this._bitsLeft -= count;
      return value;
    }

    /// <summary>Whether the reader has run well past the next marker, a sure sign of broken data.</summary>
    public bool IsUnhealthy => this._position > this._nextMarker + 32;

    /// <summary>Records the padding bits of the last byte and returns where parsing continues, or -1.</summary>
    public int Finish(BrunsliJpegData jpeg) {
      var padCount = this._bitsLeft & 7;
      if (padCount > 0) {
        var mask = (1UL << padCount) - 1;
        var bits = (this._value >> (this._bitsLeft - padCount)) & mask;
        if (bits != mask)
          jpeg.HasZeroPaddingBit = true;

        for (var i = padCount - 1; i >= 0; --i)
          jpeg.PaddingBits.Add((byte)((bits >> i) & 1));
      }

      // Give back the whole bytes read ahead, and the escape before a given-back zero.
      for (var unused = this._bitsLeft >> 3; unused > 0; --unused) {
        --this._position;
        if (this._position < this._nextMarker && this._data[this._position] == 0 && this._data[this._position - 1] == 0xFF)
          --this._position;
      }

      return this._position > this._nextMarker ? -1 : this._position;
    }
  }

  private static int _ReadSymbol(_LutEntry[] lut, int offset, _BitReader reader) {
    reader.Fill();
    var at = offset + (int)((reader.Value >> (reader.BitsLeft - 8)) & 0xFF);
    var bits = lut[at].Bits - 8;
    if (bits > 0) {
      reader.BitsLeft -= 8;
      at += lut[at].Value;
      at += (int)((reader.Value >> (reader.BitsLeft - bits)) & ((1UL << bits) - 1));
    }

    reader.BitsLeft -= lut[at].Bits;
    return lut[at].Value;
  }

  private static int _Extend(int bits, int count) => bits >= 1 << (count - 1) ? bits : bits - (1 << count) + 1;

  private static bool _DecodeBlock(_Parser p, int dcOffset, int acOffset, int ss, int se, int al, ref int eobRun,
    ref bool resetState, ref int zeroRuns, _BitReader reader, ref short lastDc, Span<short> coefficients) {
    var scale = 1 << al;
    var eobRunAllowed = ss > 0;
    if (ss == 0) {
      var s = _ReadSymbol(p.DcLut, dcOffset, reader);
      if (s >= 12)
        return false;

      var difference = s > 0 ? _Extend(reader.ReadBits(s), s) : 0;
      var coefficient = difference + lastDc;
      var dc = coefficient * scale;
      coefficients[0] = (short)dc;
      if (dc != coefficients[0])
        return false;

      lastDc = (short)coefficient;
      ++ss;
    }

    if (ss > se)
      return true;

    if (eobRun > 0) {
      --eobRun;
      return true;
    }

    zeroRuns = 0;
    for (var k = ss; k <= se; ++k) {
      var symbol = _ReadSymbol(p.AcLut, acOffset, reader);
      if (symbol >= 256)
        return false;

      var r = symbol >> 4;
      var s = symbol & 15;
      if (s > 0) {
        k += r;
        if (k > se || s + al >= 12)
          return false;

        coefficients[BrunsliTables.NaturalOrder[k]] = (short)(_Extend(reader.ReadBits(s), s) * scale);
        zeroRuns = 0;
      } else if (r == 15) {
        k += 15;
        ++zeroRuns;
      } else {
        // Two end-of-band runs in a row: the original encoder reset its state here.
        if (eobRunAllowed && k == ss && eobRun == 0)
          resetState = true;

        eobRun = 1 << r;
        if (r > 0) {
          if (!eobRunAllowed)
            return false;

          eobRun += reader.ReadBits(r);
        }

        break;
      }
    }

    --eobRun;
    return true;
  }

  private static bool _RefineBlock(_Parser p, int acOffset, int ss, int se, int al, ref int eobRun, ref bool resetState,
    _BitReader reader, Span<short> coefficients) {
    var scale = 1 << al;
    var eobRunAllowed = ss > 0;
    if (ss == 0) {
      var s = reader.ReadBits(1);
      coefficients[0] = (short)((ushort)coefficients[0] | s * scale);
      ++ss;
    }

    if (ss > se)
      return true;

    var p1 = scale;
    var m1 = -scale;
    var k = ss;
    var inZeroRun = false;
    if (eobRun <= 0) {
      for (; k <= se; ++k) {
        var s = _ReadSymbol(p.AcLut, acOffset, reader);
        if (s >= 256)
          return false;

        var r = s >> 4;
        s &= 15;
        if (s != 0) {
          if (s != 1)
            return false;

          s = reader.ReadBits(1) != 0 ? p1 : m1;
          inZeroRun = false;
        } else {
          if (r != 15) {
            if (eobRunAllowed && k == ss && eobRun == 0)
              resetState = true;

            eobRun = 1 << r;
            if (r > 0) {
              if (!eobRunAllowed)
                return false;

              eobRun += reader.ReadBits(r);
            }

            break;
          }

          inZeroRun = true;
        }

        do {
          var natural = BrunsliTables.NaturalOrder[k];
          var coefficient = coefficients[natural];
          if (coefficient != 0) {
            if (reader.ReadBits(1) != 0 && (coefficient & p1) == 0)
              coefficient = (short)(coefficient + (coefficient >= 0 ? p1 : m1));

            coefficients[natural] = coefficient;
          } else if (--r < 0)
            break;

          ++k;
        } while (k <= se);

        if (s == 0)
          continue;

        if (k > se)
          return false;

        coefficients[BrunsliTables.NaturalOrder[k]] = (short)s;
      }
    }

    if (inZeroRun)
      return false;

    if (eobRun > 0)
      for (; k <= se; ++k) {
        var natural = BrunsliTables.NaturalOrder[k];
        var coefficient = coefficients[natural];
        if (coefficient == 0)
          continue;

        if (reader.ReadBits(1) != 0 && (coefficient & p1) == 0)
          coefficient = (short)(coefficient + (coefficient >= 0 ? p1 : m1));

        coefficients[natural] = coefficient;
      }

    --eobRun;
    return true;
  }

  private static bool _ProcessScan(_Parser p) {
    if (!_ProcessSos(p))
      return false;

    var jpeg = p.Jpeg;
    var data = p.Data;
    var scan = jpeg.Scans[^1];
    var interleaved = scan.Components.Count > 1;
    int mcusPerRow;
    int mcuRows;
    if (interleaved) {
      mcusPerRow = jpeg.McuColumns;
      mcuRows = jpeg.McuRows;
    } else {
      var c = jpeg.Components[scan.Components[0].ComponentIndex];
      mcusPerRow = (jpeg.Width * c.HorizontalSampling + 8 * jpeg.MaxHorizontalSampling - 1) / (8 * jpeg.MaxHorizontalSampling);
      mcuRows = (jpeg.Height * c.VerticalSampling + 8 * jpeg.MaxVerticalSampling - 1) / (8 * jpeg.MaxVerticalSampling);
    }

    Span<short> lastDc = stackalloc short[4];
    var reader = new _BitReader(data, p.Position);
    var restartsToGo = jpeg.RestartInterval;
    var nextRestartMarker = 0;
    var eobRun = -1;
    var blockScanIndex = 0;
    var al = p.IsProgressive ? scan.SuccessiveLow : 0;
    var ah = p.IsProgressive ? scan.SuccessiveHigh : 0;
    var ss = p.IsProgressive ? scan.SpectralStart : 0;
    var se = p.IsProgressive ? scan.SpectralEnd : 63;
    var scanMask = (ushort)(ah == 0 ? 0xFFFF << al : 1 << al);
    var refinementMask = (ushort)((1 << al) - 1);
    foreach (var component in scan.Components)
      for (var k = ss; k <= se; ++k) {
        ref var progression = ref p.ScanProgression[component.ComponentIndex, k];
        if ((progression & scanMask) != 0 || (progression & refinementMask) != 0)
          return false;

        progression |= scanMask;
      }

    if (al > 10)
      return false;

    for (var mcuY = 0; mcuY < mcuRows; ++mcuY)
    for (var mcuX = 0; mcuX < mcusPerRow; ++mcuX) {
      if (jpeg.RestartInterval > 0) {
        if (restartsToGo == 0) {
          var position = reader.Finish(jpeg);
          if (position < 0 || position + 2 > data.Length || data[position] != 0xFF || data[position + 1] != 0xD0 + nextRestartMarker)
            return false;

          reader.Reset(position + 2);
          nextRestartMarker = (nextRestartMarker + 1) & 7;
          restartsToGo = jpeg.RestartInterval;
          lastDc.Clear();
          if (eobRun > 0)
            return false;

          eobRun = -1;
        }

        --restartsToGo;
      }

      if (reader.IsUnhealthy)
        return false;

      foreach (var scanComponent in scan.Components) {
        var component = jpeg.Components[scanComponent.ComponentIndex];
        var dcOffset = scanComponent.DcTable * _LUT_SIZE;
        var acOffset = scanComponent.AcTable * _LUT_SIZE;
        var blocksY = interleaved ? component.VerticalSampling : 1;
        var blocksX = interleaved ? component.HorizontalSampling : 1;
        for (var iy = 0; iy < blocksY; ++iy)
        for (var ix = 0; ix < blocksX; ++ix) {
          var blockIndex = (mcuY * blocksY + iy) * component.WidthInBlocks + mcuX * blocksX + ix;
          var coefficients = component.Coefficients.AsSpan(blockIndex * 64, 64);
          var resetState = false;
          var zeroRuns = 0;
          var ok = ah == 0
            ? _DecodeBlock(p, dcOffset, acOffset, ss, se, al, ref eobRun, ref resetState, ref zeroRuns, reader, ref lastDc[scanComponent.ComponentIndex], coefficients)
            : _RefineBlock(p, acOffset, ss, se, al, ref eobRun, ref resetState, reader, coefficients);
          if (!ok)
            return false;

          if (resetState)
            scan.ResetPoints.Add(blockScanIndex);
          if (zeroRuns > 0)
            scan.ExtraZeroRuns.Add(new(blockScanIndex, zeroRuns));

          ++blockScanIndex;
        }
      }
    }

    if (eobRun > 0)
      return false;

    var end = reader.Finish(jpeg);
    if (end < 0 || end > data.Length)
      return false;

    p.Position = end;
    return true;
  }
}
