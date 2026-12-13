using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes baseline JPEG and sparse 16x16 Mobotix tile updates.</summary>
/// <remarks>
/// Packet and reference semantics adapted from FFmpeg libavcodec/mxpegdec.c,
/// copyright (c) 2011 Anatoly Nenashev, LGPL-2.1-or-later.
/// JPEG tables and inverse DCT are shared with the image package. Output is native full-range YUV420.
/// </remarks>
public sealed class MxpegVideoDecoder : IVideoCodecDecoder<MxpegVideoDecoder> {
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("MXPG");
  private JpegFrameHeader? _header;
  private JpegQuantTable[] _quant = new JpegQuantTable[4];
  private JpegHuffmanTable[] _dc = _Tables(true);
  private JpegHuffmanTable[] _ac = _Tables(false);
  private byte[][]? _planes;
  private bool[]? _coverage;
  private int _restart;

  public static string CodecName => "Mobotix MxPEG";
  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video &&
    (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, "mxpeg", StringComparison.OrdinalIgnoreCase));
  public static MxpegVideoDecoder Create(MediaStreamInfo stream) => new();

  private static JpegHuffmanTable[] _Tables(bool dc) {
    var tables = new JpegHuffmanTable[4];
    tables[0] = _MakeTable(dc ? JpegStandardTables.DcLuminanceBits : JpegStandardTables.AcLuminanceBits,
      dc ? JpegStandardTables.DcLuminanceValues : JpegStandardTables.AcLuminanceValues);
    tables[1] = _MakeTable(dc ? JpegStandardTables.DcChrominanceBits : JpegStandardTables.AcChrominanceBits,
      dc ? JpegStandardTables.DcChrominanceValues : JpegStandardTables.AcChrominanceValues);
    return tables;
  }

  private static JpegHuffmanTable _MakeTable(byte[] bits, byte[] values) {
    var table = new JpegHuffmanTable { Bits = bits, Values = values };
    table.BuildTables();
    return table;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty) {
      if (this._planes == null || this._header == null || this._coverage != null)
        return false;
      frame = _Picture(this._header, this._planes);
      return true;
    }

    var data = packet.Data.ToArray();
    _Require(data.Length >= 4 && data[0] == 255 && data[1] == 216, "missing SOI");
    var quant = (JpegQuantTable[])this._quant.Clone();
    var dc = (JpegHuffmanTable[])this._dc.Clone();
    var ac = (JpegHuffmanTable[])this._ac.Clone();
    var header = this._header;
    var restart = this._restart;
    var hasSof = false;
    byte[]? mask = null;
    var maskCols = 0;
    var maskRows = 0;
    var pos = 2;
    while (pos < data.Length) {
      _Require(data[pos++] == 255, "invalid marker");
      while (pos < data.Length && data[pos] == 255)
        ++pos;
      _Require(pos < data.Length, "truncated marker");
      var marker = data[pos++];
      if (marker == 217)
        return false;
      _Require(pos + 2 <= data.Length, "truncated segment length");
      var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos));
      _Require(length >= 2 && length <= data.Length - pos, "truncated segment");
      var start = pos + 2;
      var end = pos + length;
      var payload = data.AsSpan(start, length - 2);

      switch (marker) {
        case 0xC0:
          _Require(!hasSof && payload.Length == 15 && payload[5] == 3, "invalid baseline SOF");
          header = JpegMarkerParser.ParseSof(data, start, payload.Length, marker);
          _ValidateHeader(header);
          hasSof = true;
          break;
        case 0xC4:
          _ReadHuffman(payload, dc, ac);
          break;
        case 0xDB:
          _Require(payload.Length > 0 && payload.Length % 65 == 0, "invalid eight-bit DQT");
          for (var i = 0; i < payload.Length; i += 65) {
            _Require(payload[i] < 4 && !payload.Slice(i + 1, 64).Contains((byte)0), "invalid quantisation table");
          }
          foreach (var table in JpegMarkerParser.ParseDqt(data, start, payload.Length))
            quant[table.TableId] = table;
          break;
        case 0xDD:
          _Require(payload.Length == 2, "invalid restart interval");
          restart = BinaryPrimitives.ReadUInt16BigEndian(payload);
          break;
        case 0xFE:
        case 0xED:
          if (payload.StartsWith("MXM"u8)) {
            _Require(mask == null && payload.Length >= 12, "invalid MXM header");
            maskCols = BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]);
            maskRows = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]);
            var size = ((long)maskCols * maskRows + 7) / 8;
            _Require(size > 0 && size <= payload.Length - 12, "truncated MXM mask");
            mask = payload.Slice(12, (int)size).ToArray();
          }
          break;
        case 0xDA:
          if (header == null || (!hasSof && mask == null))
            return false;
          _ValidateHeader(header);
          var cols = (header.Width + 15) / 16;
          var rows = (header.Height + 15) / 16;
          if (mask != null) {
            _Require(cols == maskCols && rows == maskRows, "MXM dimensions disagree with SOF");
            if (this._header != null)
              _Require(this._header.Width == header.Width && this._header.Height == header.Height, "delta changes resolution");
          }
          _Require(payload.Length == 10 && payload[0] == 3, "expected one interleaved baseline scan");
          var scan = JpegMarkerParser.ParseSos(data, start);
          _Require(scan.SpectralStart == 0 && scan.SpectralEnd == 63 &&
            scan.SuccessiveApproxHigh == 0 && scan.SuccessiveApproxLow == 0, "non-baseline scan");
          var planes = mask == null || this._planes == null
            ? new[] { new byte[cols * rows * 256], new byte[cols * rows * 64], new byte[cols * rows * 64] }
            : new[] { (byte[])this._planes[0].Clone(), (byte[])this._planes[1].Clone(), (byte[])this._planes[2].Clone() };
          _DecodeScan(data, end, header, scan, quant, dc, ac, restart, mask, planes, cols, rows);
          bool[]? coverage = null;
          if (mask != null && (this._planes == null || this._coverage != null)) {
            coverage = this._coverage == null ? new bool[cols * rows] : (bool[])this._coverage.Clone();
            for (var tile = 0; tile < coverage.Length; ++tile)
              coverage[tile] |= (mask[tile >> 3] & (128 >> (tile & 7))) != 0;
            if (Array.TrueForAll(coverage, static present => present))
              coverage = null;
          }
          if (coverage == null)
            frame = _Picture(header, planes);
          this._header = header;
          this._quant = quant;
          this._dc = dc;
          this._ac = ac;
          this._restart = restart;
          this._planes = planes;
          this._coverage = coverage;
          return coverage == null;
        default:
          if (marker is >= 0xC0 and <= 0xCF)
            throw new NotSupportedException("MxPEG only supports baseline Huffman JPEG.");
          break;
      }
      pos = end;
    }
    throw new InvalidDataException("MxPEG packet has no complete scan.");
  }

  private static void _ValidateHeader(JpegFrameHeader header) {
    var c = header.Components;
    if (header.Precision != 8 || c.Length != 3 || c[0].HSamplingFactor != 2 || c[0].VSamplingFactor != 2 ||
      c[1].HSamplingFactor != 1 || c[1].VSamplingFactor != 1 || c[2].HSamplingFactor != 1 || c[2].VSamplingFactor != 1)
      throw new NotSupportedException("MxPEG requires eight-bit YCbCr 4:2:0.");
    _Require(header.Width > 0 && header.Height > 0 && (long)header.Width * header.Height <= 64 * 1024 * 1024,
      "invalid or excessive picture dimensions");
    _Require(c[0].Id != c[1].Id && c[0].Id != c[2].Id && c[1].Id != c[2].Id, "duplicate components");
  }

  private static void _ReadHuffman(ReadOnlySpan<byte> payload, JpegHuffmanTable[] dc, JpegHuffmanTable[] ac) {
    while (!payload.IsEmpty) {
      _Require(payload.Length >= 17, "truncated Huffman table");
      var id = payload[0];
      _Require((id >> 4) <= 1 && (id & 15) < 4, "invalid Huffman table id");
      var bits = payload.Slice(1, 16).ToArray();
      var count = 0;
      var available = 1;
      foreach (var n in bits) {
        available = available * 2 - n;
        _Require(available >= 0, "oversubscribed Huffman table");
        count += n;
      }
      _Require(count is > 0 and <= 256 && count <= payload.Length - 17, "invalid Huffman symbols");
      (id < 16 ? dc : ac)[id & 15] = _MakeTable(bits, payload.Slice(17, count).ToArray());
      payload = payload[(17 + count)..];
    }
  }

  private static void _DecodeScan(byte[] data, int start, JpegFrameHeader header, JpegScanHeader scan,
    JpegQuantTable[] quant, JpegHuffmanTable[] dc, JpegHuffmanTable[] ac, int restart, byte[]? mask,
    byte[][] planes, int cols, int rows) {
    var reader = new Entropy(data, start);
    var predictors = new int[3];
    var indices = new int[3];
    var seen = 0;
    for (var i = 0; i < 3; ++i) {
      var s = scan.Components[i];
      var ci = Array.FindIndex(header.Components, c => c.Id == s.ComponentId);
      _Require(ci >= 0 && (seen & (1 << ci)) == 0 && s.DcTableId < 4 && s.AcTableId < 4 &&
        dc[s.DcTableId] != null && ac[s.AcTableId] != null, "invalid scan tables or components");
      indices[i] = ci;
      seen |= 1 << ci;
      var q = header.Components[ci].QuantTableId;
      _Require(q < 4 && quant[q] != null, "missing quantisation table");
    }
    var block = new short[64];
    var coded = 0;
    for (var tile = 0; tile < cols * rows; ++tile) {
      if (mask != null && (mask[tile >> 3] & (128 >> (tile & 7))) == 0)
        continue;
      if (restart > 0 && coded > 0 && coded % restart == 0) {
        reader.Restart((coded / restart - 1) & 7);
        Array.Clear(predictors);
      }
      for (var i = 0; i < 3; ++i) {
        var ci = indices[i];
        var s = scan.Components[i];
        var factor = ci == 0 ? 2 : 1;
        var stride = cols * factor * 8;
        for (var y = 0; y < factor; ++y)
          for (var x = 0; x < factor; ++x) {
            Array.Clear(block);
            var category = reader.Symbol(dc[s.DcTableId]);
            _Require(category <= 11, "invalid DC category");
            predictors[ci] += reader.Receive(category);
            _Require(predictors[ci] is >= -2048 and <= 2047, "DC predictor out of range");
            block[0] = (short)predictors[ci];
            for (var k = 1; k < 64;) {
              var symbol = reader.Symbol(ac[s.AcTableId]);
              if (symbol == 0)
                break;
              var n = symbol & 15;
              if (n == 0) {
                _Require(symbol == 0xF0 && k <= 48, "invalid zero run");
                k += 16;
                continue;
              }
              k += symbol >> 4;
              _Require(k < 64 && n <= 10, "invalid AC coefficient");
              block[k++] = (short)reader.Receive(n);
            }
            var bx = (tile % cols * factor + x) * 8;
            var by = (tile / cols * factor + y) * 8;
            JpegDct.InverseDct(block, quant[header.Components[ci].QuantTableId].Values, planes[ci], by * stride + bx, stride);
          }
      }
      ++coded;
    }
    reader.Finish();
  }

  private static RawImage _Picture(JpegFrameHeader header, byte[][] planes) {
    var w = header.Width;
    var h = header.Height;
    var cw = (w + 1) / 2;
    var ch = (h + 1) / 2;
    var stride = ((w + 15) / 16) * 16;
    var lumaSize = checked(w * h);
    var chromaSize = checked(cw * ch);
    var pixels = new byte[checked(lumaSize + 2 * chromaSize)];
    static void CopyPlane(byte[] source, int stride, int width, int height, Span<byte> destination) {
      for (var y = 0; y < height; ++y)
        source.AsSpan(y * stride, width).CopyTo(destination.Slice(y * width, width));
    }
    CopyPlane(planes[0], stride, w, h, pixels.AsSpan(0, lumaSize));
    CopyPlane(planes[1], stride / 2, cw, ch, pixels.AsSpan(lumaSize, chromaSize));
    CopyPlane(planes[2], stride / 2, cw, ch, pixels.AsSpan(lumaSize + chromaSize, chromaSize));
    return new() {
      Width = w, Height = h, Format = PixelFormat.Yuv420P8, PixelData = pixels,
      ColorInfo = new() {
        Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt601, ChromaLocation = RawChromaLocation.Center,
      },
    };
  }

  private static void _Require(bool condition, string reason) {
    if (!condition)
      throw new InvalidDataException($"MxPEG: {reason}.");
  }

  // The image reader deliberately pads missing entropy with zeroes for damaged still images.
  // A delta must instead be transactional: an incomplete block must never overwrite its reference.
  private sealed class Entropy(byte[] data, int position) {
    private int _pos = position;
    private int _bits;
    private int _value;

    private int Bit() {
      if (this._bits == 0) {
        _Require(this._pos < data.Length, "truncated entropy");
        this._value = data[this._pos++];
        if (this._value == 255) {
          _Require(this._pos < data.Length && data[this._pos] == 0, "unexpected entropy marker");
          ++this._pos;
        }
        this._bits = 8;
      }
      return (this._value >> --this._bits) & 1;
    }

    public int Symbol(JpegHuffmanTable table) {
      var code = 0;
      for (var length = 1; length <= 16; ++length) {
        code = (code << 1) | this.Bit();
        if (code > table.MaxCode[length])
          continue;
        var index = code + table.ValOffset[length];
        _Require(index >= 0 && index < table.Values.Length, "invalid Huffman code");
        return table.Values[index];
      }
      throw new InvalidDataException("MxPEG: invalid Huffman code.");
    }

    public int Receive(int count) {
      if (count == 0)
        return 0;
      var value = 0;
      for (var i = 0; i < count; ++i)
        value = (value << 1) | this.Bit();
      return JpegBitReader.Extend(value, count);
    }

    private void Marker(int marker) {
      this._bits = 0;
      _Require(this._pos < data.Length && data[this._pos++] == 255, "missing entropy terminator");
      while (this._pos < data.Length && data[this._pos] == 255)
        ++this._pos;
      _Require(this._pos < data.Length && data[this._pos++] == marker, "unexpected entropy terminator");
    }

    public void Restart(int index) => this.Marker(0xD0 + index);
    public void Finish() => this.Marker(0xD9);
  }
}
