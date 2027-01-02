using System;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>
/// One interleaved eight-bit baseline YCbCr 4:2:0 or 4:2:2 JPEG scan, reconstructed the way FFmpeg's MJPEG
/// decoder reconstructs it, for the video codecs that carry such scans in their packets.
/// </summary>
/// <remarks>
/// The arithmetic after entropy decoding follows FFmpeg libavcodec/mjpegdec.c (LGPL-2.1-or-later):
/// the DC predictor is kept dequantised and starts at <c>4 &lt;&lt; 8</c> (the level shift of 128,
/// scaled by the transform's gain of eight), the DC is clipped to sixteen bits, each AC level is
/// multiplied by its quantiser into a sixteen-bit coefficient, and the block is transformed with
/// FFmpeg's integer <c>simple_idct</c> (<see cref="DvInverseDct"/>). An inverse DCT is only specified
/// to a tolerance; matching this one is what lets a decode be compared sample for sample with
/// FFmpeg's, which the image package's libjpeg-style transform does not.
/// <para/>
/// Entropy decoding is transactional: a truncated or damaged scan throws before anything outside
/// the caller's planes changes, unlike the still-image reader, which pads missing entropy for
/// damaged photographs.
/// </remarks>
internal static class BaselineYuvScan {

  /// <summary>Builds a Huffman table ready for decoding.</summary>
  internal static JpegHuffmanTable Table(byte[] bits, byte[] values) {
    var table = new JpegHuffmanTable { Bits = bits, Values = values };
    table.BuildTables();
    return table;
  }

  /// <summary>Reads the Huffman tables of a DHT segment, refusing those no prefix code can have.</summary>
  internal static void ReadHuffmanTables(string codec, ReadOnlySpan<byte> payload, JpegHuffmanTable?[] dc, JpegHuffmanTable?[] ac) {
    while (!payload.IsEmpty) {
      Require(codec, payload.Length >= 17, "truncated Huffman table");
      var id = payload[0];
      Require(codec, (id >> 4) <= 1 && (id & 15) < 4, "invalid Huffman table id");
      var bits = payload.Slice(1, 16).ToArray();
      var count = 0;
      var available = 1;
      foreach (var n in bits) {
        available = available * 2 - n;
        Require(codec, available >= 0, "oversubscribed Huffman table");
        count += n;
      }
      Require(codec, count is > 0 and <= 256 && count <= payload.Length - 17, "invalid Huffman symbols");
      (id < 16 ? dc : ac)[id & 15] = Table(bits, payload.Slice(17, count).ToArray());
      payload = payload[(17 + count)..];
    }
  }

  /// <summary>Reads the eight-bit quantisation tables of a DQT segment.</summary>
  internal static void ReadQuantTables(string codec, byte[] data, int start, int length, JpegQuantTable?[] quant) {
    var payload = data.AsSpan(start, length);
    Require(codec, length > 0 && length % 65 == 0, "invalid eight-bit DQT");
    for (var i = 0; i < length; i += 65)
      Require(codec, payload[i] < 4 && !payload.Slice(i + 1, 64).Contains((byte)0), "invalid quantisation table");
    foreach (var table in JpegMarkerParser.ParseDqt(data, start, length))
      quant[table.TableId] = table;
  }

  /// <summary>
  /// Decodes the scan starting at <paramref name="start"/> into padded planes of whole MCUs.
  /// </summary>
  /// <remarks>
  /// An MCU (a "tile" here) is two luma blocks wide and as many high as the luma component's vertical
  /// sampling factor, one or two, with one Cb and one Cr block: 16x16 for 4:2:0, 16x8 for 4:2:2.
  /// </remarks>
  /// <param name="codec">The codec name used in refusal messages.</param>
  /// <param name="data">The packet.</param>
  /// <param name="start">The first entropy-coded byte.</param>
  /// <param name="header">The frame header; component order defines the plane order.</param>
  /// <param name="scan">The scan header.</param>
  /// <param name="quant">Quantisation tables in zigzag order, by table id.</param>
  /// <param name="dc">DC Huffman tables by id.</param>
  /// <param name="ac">AC Huffman tables by id.</param>
  /// <param name="restart">The restart interval in coded tiles, or zero.</param>
  /// <param name="mask">Coded-tile bitmap, most significant bit first in raster order, or null for every tile.</param>
  /// <param name="planes">Y, Cb and Cr planes, <paramref name="cols"/> tiles wide: luma 16 samples a tile, chroma 8.</param>
  /// <param name="cols">Tile columns.</param>
  /// <param name="rows">Tile rows.</param>
  /// <param name="requireEoi">Whether the entropy data has to end in EOI immediately.</param>
  /// <param name="stuffed">Whether a zero follows each 0xFF of the entropy data and markers stand at restarts; THP has neither.</param>
  internal static void Decode(string codec, byte[] data, int start, JpegFrameHeader header, JpegScanHeader scan,
    JpegQuantTable?[] quant, JpegHuffmanTable?[] dc, JpegHuffmanTable?[] ac, int restart, byte[]? mask,
    byte[][] planes, int cols, int rows, bool requireEoi = true, bool stuffed = true) {
    var reader = new Entropy(codec, data, start, stuffed);
    var predictors = new int[3];
    var indices = new int[3];
    var seen = 0;
    for (var i = 0; i < 3; ++i) {
      var s = scan.Components[i];
      var ci = Array.FindIndex(header.Components, c => c.Id == s.ComponentId);
      Require(codec, ci >= 0 && (seen & (1 << ci)) == 0 && s.DcTableId < 4 && s.AcTableId < 4 &&
        dc[s.DcTableId] != null && ac[s.AcTableId] != null, "invalid scan tables or components");
      indices[i] = ci;
      seen |= 1 << ci;
      var q = header.Components[ci].QuantTableId;
      Require(codec, q < 4 && quant[q] != null, "missing quantisation table");
    }

    var lumaRows = header.Components[0].VSamplingFactor;
    Require(codec, header.Components[0].HSamplingFactor == 2 && lumaRows is 1 or 2, "unsupported sampling");
    Span<short> zigzag = stackalloc short[64];
    Span<short> block = stackalloc short[64];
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
        var table = quant[header.Components[ci].QuantTableId]!.Values;
        var across = ci == 0 ? 2 : 1;
        var down = ci == 0 ? lumaRows : 1;
        var stride = cols * across * 8;
        for (var y = 0; y < down; ++y)
          for (var x = 0; x < across; ++x) {
            zigzag.Clear();
            var category = reader.Symbol(dc[s.DcTableId]!);
            Require(codec, category <= 11, "invalid DC category");
            predictors[ci] += reader.Receive(category);
            Require(codec, predictors[ci] is >= -2048 and <= 2047, "DC predictor out of range");
            zigzag[0] = (short)predictors[ci];
            for (var k = 1; k < 64;) {
              var symbol = reader.Symbol(ac[s.AcTableId]!);
              if (symbol == 0)
                break;
              var n = symbol & 15;
              if (n == 0) {
                Require(codec, symbol == 0xF0 && k <= 48, "invalid zero run");
                k += 16;
                continue;
              }
              k += symbol >> 4;
              Require(codec, k < 64 && n <= 10, "invalid AC coefficient");
              zigzag[k++] = (short)reader.Receive(n);
            }

            var bx = (tile % cols * across + x) * 8;
            var by = (tile / cols * down + y) * 8;
            Put(zigzag, table, block, planes[ci], by * stride + bx, stride);
          }
      }
      ++coded;
    }

    if (requireEoi)
      reader.Finish();
  }

  /// <summary>Dequantises one zigzag-ordered block as FFmpeg does and writes its eight-bit samples.</summary>
  internal static void Put(ReadOnlySpan<short> zigzag, int[] quantZigZag, Span<short> block, byte[] plane, int offset, int stride) {
    var dc = zigzag[0] * quantZigZag[0] + 1024;
    block[0] = (short)Math.Clamp(dc, short.MinValue, short.MaxValue);
    for (var i = 1; i < 64; ++i)
      block[JpegZigZag.Order[i]] = unchecked((short)(zigzag[i] * quantZigZag[i]));
    DvInverseDct.Put(block, plane, offset, stride);
  }

  internal static void Require(string codec, bool condition, string reason) {
    if (!condition)
      throw new InvalidDataException($"{codec}: {reason}.");
  }

  /// <summary>Reads entropy bits and the markers that end or interrupt them.</summary>
  private sealed class Entropy(string codec, byte[] data, int position, bool stuffed) {
    private int _pos = position;
    private int _bits;
    private int _value;

    private int Bit() {
      if (this._bits == 0) {
        Require(codec, this._pos < data.Length, "truncated entropy");
        this._value = data[this._pos++];
        if (this._value == 255 && stuffed) {
          Require(codec, this._pos < data.Length && data[this._pos] == 0, "unexpected entropy marker");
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
        Require(codec, index >= 0 && index < table.Values.Length, "invalid Huffman code");
        return table.Values[index];
      }
      throw new InvalidDataException($"{codec}: invalid Huffman code.");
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
      Require(codec, this._pos < data.Length && data[this._pos++] == 255, "missing entropy terminator");
      while (this._pos < data.Length && data[this._pos] == 255)
        ++this._pos;
      Require(codec, this._pos < data.Length && data[this._pos++] == marker, "unexpected entropy terminator");
    }

    /// <summary>Goes on at a whole byte, behind the restart marker; a bare scan has none, as FFmpeg reads THP.</summary>
    public void Restart(int index) {
      if (stuffed)
        this.Marker(0xD0 + index);
      else
        this._bits = 0;
    }
    public void Finish() => this.Marker(0xD9);
  }
}
