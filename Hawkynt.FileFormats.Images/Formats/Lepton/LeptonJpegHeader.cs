using System;
using System.IO;

namespace FileFormat.Lepton;

/// <summary>A Huffman table as the JPEG writer uses it: code and length per symbol.</summary>
internal sealed class LeptonHuffmanCodes {
  public readonly ushort[] Code = new ushort[256];
  public readonly byte[] Length = new byte[256];

  /// <summary>Longest end-of-band run the table can code (2^(n+1)-1 for the highest EOBn present).</summary>
  public ushort MaxEobRun { get; private set; }

  /// <summary>Builds the canonical codes from a DHT table body (16 counts, then the symbols).</summary>
  public static LeptonHuffmanCodes FromSegment(ReadOnlySpan<byte> segment) {
    var codes = new LeptonHuffmanCodes();
    var symbolIndex = 0;
    var code = 0;
    for (var bits = 1; bits <= 16; ++bits) {
      _EnsureSpace(segment, bits);
      for (var j = 0; j < segment[bits - 1]; ++j) {
        _EnsureSpace(segment, 16 + symbolIndex + 1);
        if (code >= 1 << bits)
          throw new InvalidDataException("JPEG Huffman table has too many codes for their lengths.");

        var symbol = segment[16 + symbolIndex];
        codes.Length[symbol] = (byte)bits;
        codes.Code[symbol] = (ushort)code;
        if (code == 65535)
          throw new InvalidDataException("JPEG Huffman code is too large.");

        ++symbolIndex;
        ++code;
      }

      code <<= 1;
    }

    for (var run = 14; run >= 0; --run)
      if (codes.Length[(run << 4) & 0xFF] > 0) {
        codes.MaxEobRun = (ushort)((2 << run) - 1);
        break;
      }

    return codes;
  }

  private static void _EnsureSpace(ReadOnlySpan<byte> segment, int length) {
    if (length > segment.Length)
      throw new InvalidDataException("JPEG Huffman table is truncated.");
  }
}

/// <summary>A Huffman table as the JPEG reader uses it: a binary tree of up to 256 nodes.</summary>
/// <remarks>Built as Lepton builds it, so the same malformed tables are accepted or refused.</remarks>
internal sealed class LeptonHuffmanTree {
  private const ushort _Invalid = 0xFFFF;
  private readonly ushort[] _nodes = new ushort[512];

  public LeptonHuffmanTree(LeptonHuffmanCodes codes, bool acceptInvalid) {
    var nextFree = 1;
    for (var symbol = 0; symbol < 256; ++symbol) {
      var node = 0;
      int length = codes.Length[symbol];
      if (length > 0)
        for (var bit = length - 1; bit > 0; --bit) {
          if (node > 0xFF) {
            if (!acceptInvalid)
              throw new InvalidDataException("JPEG Huffman table does not fit in 256 nodes.");
            continue;
          }

          var branch = 2 * node + ((codes.Code[symbol] >> bit) & 1);
          if (this._nodes[branch] == 0)
            this._nodes[branch] = (ushort)nextFree++;
          node = this._nodes[branch];
        }

      if (node > 0xFF) {
        if (!acceptInvalid)
          throw new InvalidDataException("JPEG Huffman table does not fit in 256 nodes.");
      } else if (length > 0)
        this._nodes[2 * node + (codes.Code[symbol] & 1)] = (ushort)(symbol + 256);
    }

    for (var i = 0; i < this._nodes.Length; ++i)
      if (this._nodes[i] == 0)
        this._nodes[i] = _Invalid;
  }

  /// <summary>Follows one branch; a result of 256 or more is a leaf holding symbol + 256.</summary>
  public int Next(int node, int bit) => this._nodes[2 * node + bit];

  public static bool IsInvalid(int node) => node == _Invalid;
}

/// <summary>One frame component, with the block geometry Lepton derives for it.</summary>
internal sealed class LeptonComponent {
  public byte Id;
  /// <summary>Horizontal sampling factor (high nibble of the SOF byte).</summary>
  public int H;
  /// <summary>Vertical sampling factor (low nibble of the SOF byte).</summary>
  public int V;
  public int QuantTable;
  public int HuffmanDc;
  public int HuffmanAc;
  /// <summary>Blocks in one MCU.</summary>
  public int BlocksPerMcu;
  /// <summary>Block rows and columns covered by the MCU grid (interleaved order).</summary>
  public int BlockRows, BlockColumns;
  public int BlockCount => this.BlockRows * this.BlockColumns;
  /// <summary>Block rows and columns the component itself needs (non-interleaved order).</summary>
  public int NonInterleavedRows, NonInterleavedColumns;
}

/// <summary>Limits and arithmetic choices the Lepton coder runs with.</summary>
internal readonly record struct LeptonFeatures(bool SixteenBitDcEstimate, bool SixteenBitAdvancedPredict, bool AcceptInvalidDht, bool RejectZeroQuantizers) {
  /// <summary>What Lepton's SIMD builds and lepton_jpeg_rust use, and what a file without flags is read with.</summary>
  public static LeptonFeatures VectorRead => new(true, true, true, false);
  /// <summary>What lepton_jpeg_rust writes with: 16-bit arithmetic, flagged in the header.</summary>
  public static LeptonFeatures VectorWrite => new(true, true, false, true);

  /// <summary>Coefficient storage a file may ask for (lepton_jpeg_rust allows 512 MiB).</summary>
  public const long MaxCoefficientBytes = 256L * 1024 * 1024;
  public const int MaxDimension = 16386;
  public const int MaxScans = 4096;
}

/// <summary>The JPEG frame, tables and current scan, parsed as Lepton parses them.</summary>
/// <remarks>
/// Converted from lepton_jpeg_rust's <c>jpeg_header.rs</c>. Lepton parses only up to each SOS and
/// keeps the bytes it parsed verbatim; the same parser runs over the original JPEG when encoding
/// and over the stored header bytes when decoding, so both sides see identical state.
/// </remarks>
internal sealed class LeptonJpegHeader {
  public readonly ushort[][] QuantTables = [new ushort[64], new ushort[64], new ushort[64], new ushort[64]];
  private readonly LeptonHuffmanCodes?[,] _codes = new LeptonHuffmanCodes?[2, 4];
  private readonly LeptonHuffmanTree?[,] _trees = new LeptonHuffmanTree?[2, 4];
  public readonly LeptonComponent[] Components = [new(), new(), new(), new()];

  public int ComponentCount;
  public int Width, Height;
  public bool? Progressive;
  public int MaxH, MaxV;
  public int McuRows, McuColumns;
  public int McuCount => this.McuRows * this.McuColumns;
  public int RestartInterval;

  public int ScanComponentCount;
  public readonly int[] ScanComponents = new int[4];
  public int SpectralStart, SpectralEnd, ApproximationHigh, ApproximationLow;

  /// <summary>A sequential image whose one scan holds every component, the case that partitions.</summary>
  public bool IsSingleScan => this.Progressive == false && this.ComponentCount == this.ScanComponentCount;

  public LeptonHuffmanCodes DcCodes(int component) => this._codes[0, this.Components[component].HuffmanDc] ?? _MissingTable<LeptonHuffmanCodes>();
  public LeptonHuffmanCodes AcCodes(int component) => this._codes[1, this.Components[component].HuffmanAc] ?? _MissingTable<LeptonHuffmanCodes>();
  public LeptonHuffmanTree DcTree(int component) => this._trees[0, this.Components[component].HuffmanDc] ?? _MissingTable<LeptonHuffmanTree>();
  public LeptonHuffmanTree AcTree(int component) => this._trees[1, this.Components[component].HuffmanAc] ?? _MissingTable<LeptonHuffmanTree>();

  public long TotalBlocks {
    get {
      var total = 0L;
      for (var i = 0; i < this.ComponentCount; ++i)
        total += this.Components[i].BlockCount;
      return total;
    }
  }

  /// <summary>Parses marker segments from <paramref name="position"/> up to the next SOS or EOI.</summary>
  /// <returns><c>true</c> at an SOS (the scan header is parsed), <c>false</c> at EOI or the end of the data.</returns>
  public bool Parse(ReadOnlySpan<byte> data, ref int position, LeptonFeatures features) {
    while (true) {
      var result = this._ParseSegment(data, ref position, features);
      if (result == _Segment.EndOfImage)
        return false;
      if (result == _Segment.StartOfScan)
        break;
    }

    if (this.ComponentCount == 0)
      throw new InvalidDataException("JPEG header reaches a scan before its frame.");

    for (var i = 0; i < this.ComponentCount; ++i) {
      var component = this.Components[i];
      if (component.H == 0 || component.V == 0 || this.QuantTables[component.QuantTable][0] == 0 || this.Progressive == null)
        throw new InvalidDataException("JPEG header is incomplete for its components.");
    }

    for (var i = 0; i < this.ComponentCount; ++i) {
      this.MaxH = Math.Max(this.MaxH, this.Components[i].H);
      this.MaxV = Math.Max(this.MaxV, this.Components[i].V);
    }

    this.McuRows = _CeilDiv(this.Height, 8 * this.MaxV);
    this.McuColumns = _CeilDiv(this.Width, 8 * this.MaxH);
    for (var i = 0; i < this.ComponentCount; ++i) {
      var component = this.Components[i];
      component.BlocksPerMcu = component.H * component.V;
      component.BlockRows = this.McuRows * component.V;
      component.BlockColumns = this.McuColumns * component.H;
      component.NonInterleavedRows = _CeilDiv(this.Height * component.V, 8 * this.MaxV);
      component.NonInterleavedColumns = _CeilDiv(this.Width * component.H, 8 * this.MaxH);
    }

    var copies = this.Progressive == true ? 2 : 1;
    if (this.TotalBlocks * 128 * copies > LeptonFeatures.MaxCoefficientBytes)
      throw new NotSupportedException($"JPEG of {this.Width}x{this.Height} needs more coefficient memory than Lepton decoding allows here.");

    return true;
  }

  /// <summary>Refuses a scan whose components lack the Huffman tables it needs.</summary>
  public void VerifyHuffmanTables(bool dc, bool ac) {
    for (var i = 0; i < this.ScanComponentCount; ++i) {
      var component = this.Components[this.ScanComponents[i]];
      if (dc && this._codes[0, component.HuffmanDc] == null)
        throw new InvalidDataException($"JPEG scan lacks the DC Huffman table of component {this.ScanComponents[i]}.");
      if (ac && this._codes[1, component.HuffmanAc] == null)
        throw new InvalidDataException($"JPEG scan lacks the AC Huffman table of component {this.ScanComponents[i]}.");
    }
  }

  private enum _Segment { Other, StartOfScan, EndOfImage }

  private _Segment _ParseSegment(ReadOnlySpan<byte> data, ref int position, LeptonFeatures features) {
    if (position >= data.Length)
      return _Segment.EndOfImage;
    if (data[position] != 0xFF)
      throw new InvalidDataException("JPEG header holds something other than a marker.");
    if (position + 2 > data.Length)
      throw new InvalidDataException("JPEG header ends inside a marker.");

    var marker = data[position + 1];
    if (marker == 0xD9) {
      position += 2;
      return _Segment.EndOfImage;
    }

    if (position + 4 > data.Length)
      throw new InvalidDataException("JPEG header ends inside a marker.");

    var size = (data[position + 2] << 8) | data[position + 3];
    if (size < 2)
      throw new InvalidDataException("JPEG marker segment is too short.");
    if (position + 2 + size > data.Length)
      throw new InvalidDataException("JPEG marker segment is truncated.");

    var segment = data.Slice(position + 4, size - 2);
    position += 2 + size;
    switch (marker) {
      case 0xC4:
        this._ParseHuffmanTables(segment, features);
        break;
      case 0xDB:
        this._ParseQuantTables(segment, features);
        break;
      case 0xDD:
        _Require(segment, 0, 2);
        this.RestartInterval = (segment[0] << 8) | segment[1];
        break;
      case 0xDA:
        this._ParseScanHeader(segment);
        return _Segment.StartOfScan;
      case 0xC0 or 0xC1 or 0xC2:
        this._ParseFrame(segment, marker == 0xC2);
        break;
      case 0xC3: throw new NotSupportedException("Lepton does not code lossless JPEG (SOF3).");
      case 0xC5: throw new NotSupportedException("Lepton does not code differential sequential JPEG (SOF5).");
      case 0xC6: throw new NotSupportedException("Lepton does not code differential progressive JPEG (SOF6).");
      case 0xC7: throw new NotSupportedException("Lepton does not code differential lossless JPEG (SOF7).");
      case 0xC9: throw new NotSupportedException("Lepton does not code arithmetic-coded JPEG (SOF9).");
      case 0xCA: throw new NotSupportedException("Lepton does not code arithmetic-coded progressive JPEG (SOF10).");
      case 0xCB: throw new NotSupportedException("Lepton does not code arithmetic-coded lossless JPEG (SOF11).");
      case 0xCD or 0xCE or 0xCF: throw new NotSupportedException("Lepton does not code arithmetic-coded differential JPEG.");
      case >= 0xE0 and <= 0xEF or 0xFE:
        break;
      case >= 0xD0 and <= 0xD7: throw new InvalidDataException("JPEG restart marker out of place in the header.");
      case 0xD8: throw new InvalidDataException("JPEG start-of-image marker out of place in the header.");
      default: throw new InvalidDataException($"JPEG header holds unknown marker FF {marker:X2}.");
    }

    return _Segment.Other;
  }

  private void _ParseHuffmanTables(ReadOnlySpan<byte> segment, LeptonFeatures features) {
    var at = 0;
    while (at < segment.Length) {
      var tableClass = segment[at] >> 4;
      var index = segment[at] & 15;
      if (tableClass >= 2 || index >= 4)
        break;

      ++at;
      var codes = LeptonHuffmanCodes.FromSegment(segment[at..]);
      this._codes[tableClass, index] = codes;
      this._trees[tableClass, index] = new LeptonHuffmanTree(codes, features.AcceptInvalidDht);
      _Require(segment, at, 16);
      var skip = 16;
      for (var i = 0; i < 16; ++i)
        skip += segment[at + i];
      at += skip;
    }

    if (at != segment.Length)
      throw new InvalidDataException("JPEG DHT segment size does not match its tables.");
  }

  private void _ParseQuantTables(ReadOnlySpan<byte> segment, LeptonFeatures features) {
    var at = 0;
    while (at < segment.Length) {
      var precision = segment[at] >> 4;
      var index = segment[at] & 15;
      if (precision >= 2 || index >= 4)
        throw new InvalidDataException("JPEG DQT segment names an invalid table.");

      ++at;
      var width = precision == 0 ? 1 : 2;
      _Require(segment, at, 64 * width);
      var table = this.QuantTables[index];
      for (var i = 0; i < 64; ++i) {
        table[i] = width == 1 ? segment[at + i] : (ushort)((segment[at + 2 * i] << 8) | segment[at + 2 * i + 1]);
        if (table[i] != 0)
          continue;
        if (features.RejectZeroQuantizers)
          throw new NotSupportedException("Lepton does not code JPEG with a zero quantiser.");
        break;
      }

      at += 64 * width;
    }

    if (at != segment.Length)
      throw new InvalidDataException("JPEG DQT segment size does not match its tables.");
  }

  private void _ParseScanHeader(ReadOnlySpan<byte> segment) {
    _Require(segment, 0, 1);
    this.ScanComponentCount = segment[0];
    if (this.ScanComponentCount == 0)
      throw new InvalidDataException("JPEG scan has no components.");
    if (this.ScanComponentCount > this.ComponentCount)
      throw new InvalidDataException($"JPEG scan names {this.ScanComponentCount} components of a {this.ComponentCount}-component frame.");

    var at = 1;
    for (var i = 0; i < this.ScanComponentCount; ++i) {
      _Require(segment, at, 2);
      var component = 0;
      while (component < this.ComponentCount && segment[at] != this.Components[component].Id)
        ++component;
      if (component == this.ComponentCount)
        throw new InvalidDataException("JPEG scan names a component the frame does not have.");

      this.ScanComponents[i] = component;
      this.Components[component].HuffmanDc = segment[at + 1] >> 4;
      this.Components[component].HuffmanAc = segment[at + 1] & 15;
      if (this.Components[component].HuffmanDc >= 4 || this.Components[component].HuffmanAc >= 4)
        throw new InvalidDataException("JPEG scan names a Huffman table beyond the four allowed.");
      at += 2;
    }

    _Require(segment, at, 3);
    this.SpectralStart = segment[at];
    this.SpectralEnd = segment[at + 1];
    this.ApproximationHigh = segment[at + 2] >> 4;
    this.ApproximationLow = segment[at + 2] & 15;
    if (this.SpectralStart > this.SpectralEnd || this.SpectralEnd > 63)
      throw new InvalidDataException("JPEG scan spectral selection is out of range.");
    if (this.ApproximationHigh >= 12 || this.ApproximationLow >= 12)
      throw new InvalidDataException("JPEG scan successive approximation is out of range.");
  }

  private void _ParseFrame(ReadOnlySpan<byte> segment, bool progressive) {
    if (this.Progressive != null)
      throw new InvalidDataException("JPEG has more than one frame header.");

    this.Progressive = progressive;
    _Require(segment, 0, 6);
    if (segment[0] != 8)
      throw new NotSupportedException($"Lepton codes only 8-bit JPEG, not {segment[0]}-bit.");

    this.Height = (segment[1] << 8) | segment[2];
    this.Width = (segment[3] << 8) | segment[4];
    if (this.Width == 0 || this.Height == 0)
      throw new InvalidDataException("JPEG frame has a zero dimension.");
    if ((long)this.Width * this.Height > (long)LeptonFeatures.MaxDimension * LeptonFeatures.MaxDimension)
      throw new NotSupportedException($"JPEG of {this.Width}x{this.Height} exceeds Lepton's {LeptonFeatures.MaxDimension}x{LeptonFeatures.MaxDimension} pixel limit.");

    this.ComponentCount = segment[5];
    if (this.ComponentCount > 3)
      throw new NotSupportedException($"Lepton codes at most three components, not {this.ComponentCount}.");

    var at = 6;
    for (var i = 0; i < this.ComponentCount; ++i) {
      _Require(segment, at, 3);
      var component = this.Components[i];
      component.Id = segment[at];
      component.H = segment[at + 1] >> 4;
      component.V = segment[at + 1] & 15;
      if (component.H > 2 || component.V > 2)
        throw new NotSupportedException("Lepton codes sampling factors up to 2 only.");
      if (segment[at + 2] >= 4)
        throw new InvalidDataException("JPEG component names a quantisation table beyond the four allowed.");
      component.QuantTable = segment[at + 2];
      at += 3;
    }
  }

  private static void _Require(ReadOnlySpan<byte> segment, int at, int length) {
    if (at + length > segment.Length)
      throw new InvalidDataException("JPEG marker segment is too short for its contents.");
  }

  private static int _CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;

  private static T _MissingTable<T>() => throw new InvalidDataException("JPEG scan uses a Huffman table that was never defined.");
}
