using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>
/// The parameters of Olympus' sensor compression, as the maker note's ImageProcessing directory
/// states them in tags 0x0640 to 0x0653.
/// </summary>
/// <remarks>
/// The same coder has carried every compressed ORF since the E-1's successors, 12-bit and the OM-1
/// Mark II's 14-bit alike; what differs between bodies is only these numbers. The defaults are the
/// values every 12-bit body writes (the E-M5's, which match the fixed coder dcraw and rawspeed
/// implement), used where a file states none.
/// </remarks>
internal readonly record struct OlympusCodecParameters(
  int LowBits = 0,          // 0x0640: low bits stored verbatim below the coded value
  int SmoothShift = 5,      // 0x0641: 1 << this bounds when the predictor averages
  int EdgeValue = 0,        // 0x0642: the neighbour assumed outside the picture
  int RefineBits = 2,       // 0x0643: refinement bits read ahead of each code
  int ContextShift = 5,     // 0x0644: how far the carried magnitude is shifted
  int SelectShift = 4,      // 0x0645: 1 << this decides which width table applies
  int SelectLimit = 3,      // 0x0646
  int WidthBaseA = 2,       // 0x0647
  int WidthBiasA = 3,       // 0x0648
  int WidthBaseB = 4,       // 0x0649
  int WidthBiasB = 7,       // 0x0650
  int WidthLimit = 15,      // 0x0651
  int EscapeLength = 12,    // 0x0652: zeros that switch to an explicit high part
  int HeaderLength = 5) {   // 0x0653: bytes of the big-endian 1 that opens the stream

  /// <summary>
  /// What every 12-bit body states. Spelled out because <c>new()</c> on a record struct is the
  /// all-zero value, not the one with these defaults.
  /// </summary>
  internal static OlympusCodecParameters Defaults => new(0, 5, 0, 2, 5, 4, 3, 2, 3, 4, 7, 15, 12, 5);

  /// <summary>The tags these come from, in declaration order.</summary>
  internal static readonly ushort[] Tags = [
    0x0640, 0x0641, 0x0642, 0x0643, 0x0644, 0x0645, 0x0646,
    0x0647, 0x0648, 0x0649, 0x0650, 0x0651, 0x0652, 0x0653,
  ];
}

/// <summary>Decodes Olympus' compressed sensor data, 12-bit and 14-bit.</summary>
/// <remarks>
/// Converted from LibRaw 0.22.3's <c>olympus_load_raw</c> (src/decoders/olympus14.cpp, LGPL-2.1 or
/// CDDL-1.0, see THIRD-PARTY-NOTICE.Olympus.txt), which generalises the fixed coder of earlier
/// releases to the parameters the maker note states.
/// <para/>
/// Each sample is predicted from the samples two to its left, two above and two diagonally up-left —
/// the same colour in a Bayer mosaic — and the difference is coded as a sign, a few refinement bits,
/// a unary-coded high part and a low part whose width adapts to the size of recent differences of
/// the same colour. The state carries across rows, so the stream decodes strictly in order.
/// <para/>
/// The stream is a plain most-significant-bit-first bit sequence; LibRaw refills it 32 and 16 bits
/// at a time, which lands on the same bits. Reads past the end of the stream return zeros, as the
/// coder looks a little ahead of the last code; more than that is a truncated file and is refused.
/// </remarks>
internal static class OlympusDecompressor {

  /// <summary>Bytes the coder may read past the end of the stream before it counts as truncated.</summary>
  private const int _LookAheadSlack = 16;

  /// <summary>Bit length of every 16-bit value: 0 for 0, 1 for 1, 2 for 2..3, and so on.</summary>
  private static readonly byte[] _BitLength = _BuildBitLength();

  private static byte[] _BuildBitLength() {
    var table = new byte[65536];
    for (int i = 0, n = 1; i < 16; ++i)
      for (var j = 0; j < 1 << i; ++j)
        table[n++] = (byte)(i + 1);

    return table;
  }

  /// <summary>The bit source, refilled the way LibRaw's buffered bit pump is.</summary>
  private sealed class BitPump(byte[] data, int start, int end) {
    public uint Count;
    public uint Storage;
    private int _position = start;

    /// <summary>How far the reads went past the end of the stream, in bytes.</summary>
    public int Overrun => Math.Max(0, this._position - end);

    private uint _Byte() {
      var at = this._position++;
      return at < end ? data[at] : 0u;
    }

    public void Replace() {
      this.Storage = this._Byte() << 24 | this._Byte() << 16 | this._Byte() << 8 | this._Byte();
      this.Count = 32;
    }

    public uint Add() {
      this.Storage = this.Storage << 16 | this._Byte() << 8 | this._Byte();
      this.Count += 16;
      return this.Count;
    }

    public uint Get(int bits) {
      while (this.Count < bits)
        this.Add();

      var value = this.Storage << (int)(32 - (this.Count & 31)) >> (32 - bits);
      this.Count -= (uint)bits;
      return value;
    }

    public void SkipBit(ref uint unread) {
      if (unread == 0) {
        this.Replace();
        unread = --this.Count;
      } else
        this.Count = --unread;
    }
  }

  /// <summary>Decodes a compressed stream into <paramref name="width"/> × <paramref name="height"/> samples.</summary>
  /// <param name="data">The whole file.</param>
  /// <param name="offset">Where the stream starts (its header included).</param>
  /// <param name="length">How long the stream is.</param>
  /// <exception cref="InvalidDataException">The header is wrong or the stream ends before the picture does.</exception>
  public static ushort[] Decode(byte[] data, int offset, int length, int width, int height, OlympusCodecParameters p) {
    var end = offset + length;
    if (offset < 0 || length < 0 || end > data.Length)
      throw new InvalidDataException("The Olympus sensor data runs past the end of the file.");

    // The stream opens with the number 1 written big-endian in HeaderLength bytes, then two zeros.
    var header = p.HeaderLength;
    if (header is <= 0 or > 8 || length < header + 2)
      throw new InvalidDataException("The Olympus sensor data does not open with its stream header.");

    ulong opening = 0;
    for (var i = 0; i < header; ++i)
      opening = opening << 8 | data[offset + i];

    if (opening != 1 || data[offset + header] != 0 || data[offset + header + 1] != 0)
      throw new InvalidDataException("The Olympus sensor data does not open with its stream header.");

    if (p.LowBits is < 0 or > 15 || p.RefineBits is < 0 or > 15 || p.ContextShift is < 0 or > 31 || p.SmoothShift is < 0 or > 30)
      throw new InvalidDataException("The Olympus maker note states compression parameters no camera writes.");

    var pump = new BitPump(data, offset + header + 2, end);
    var raw = new ushort[(long)width * height];

    var smooth = 1 << p.SmoothShift;
    var select = 1 << (p.SelectShift & 31);
    var escape = Math.Max(1, p.EscapeLength);
    Span<uint> context = stackalloc uint[4];
    int lpred = 0, pred1 = 0, glc = 0, gcode = 0;

    for (var row = 0; row < height; ++row) {
      var rowAt = row * width;
      for (var col = 0; col < width; ++col) {
        var previous = gcode;
        gcode = glc;

        var psel = col > 1 && select >= previous ? (int)context[3] + 1 : 0;
        context[3] = context[2];
        context[2] = (uint)psel;

        int wbits;
        if (col > 1) {
          int highBitCount = _BitLength[previous & 0xffff];
          var t1 = psel >= p.SelectLimit ? p.WidthBiasA : p.WidthBiasB;
          var t2 = psel >= p.SelectLimit ? p.WidthBaseA : p.WidthBaseB;
          wbits = t2 + Math.Max(highBitCount - t1, -1) + 1;
        } else
          wbits = p.WidthBaseB;

        if (wbits > p.WidthLimit)
          wbits = p.WidthLimit;

        if (wbits is >= 16 or < 0)
          throw new InvalidDataException("The Olympus sensor data asks for a code wider than the coder allows.");

        var code = _Code(pump, wbits, p, escape, ref glc, out var lowBits, out var refineBits);
        int carried;
        if (p.RefineBits != 0) {
          var v = col < 2 ? 0 : pred1;
          if (p.RefineBits == 1) {
            code = refineBits + 2 * (v + code);
            carried = v + (code >> 1);
          } else {
            code = refineBits + 4 * (v + code);
            carried = ((code >> 1) & unchecked((int)0xFFFFFFFE)) + v + (code >> 2);
          }
        } else
          carried = 0;

        pred1 = (int)context[0];
        context[0] = p.ContextShift == 15 ? 0 : (uint)(carried >> p.ContextShift);

        var w = col < 2 ? p.EdgeValue : (int)context[1];
        var n = row < 2 ? p.EdgeValue : raw[rowAt - 2 * width + col] >> p.LowBits;
        var nw = row < 2 || col < 2 ? p.EdgeValue : raw[rowAt - 2 * width + col - 2] >> p.LowBits;
        context[1] = (uint)lpred;

        if (w < n || nw < w) {
          if (nw <= n && w >= n)
            n = w;
          else if (nw < n || w >= n) {
            if (nw > w || w >= n) {
              if (Math.Abs(n - nw) > smooth)
                n += w - nw;
              else if (Math.Abs(w - nw) <= smooth)
                n = (n + w) >> 1;
              else
                n = n + w - nw;
            }
          } else
            n = w;
        }

        lpred = code + n;
        raw[rowAt + col] = (ushort)(lowBits + ((code + n) << p.LowBits));
      }

      if (pump.Overrun > _LookAheadSlack)
        throw new InvalidDataException($"The Olympus sensor data ends at row {row} of {height}; the file is truncated.");
    }

    return raw;
  }

  /// <summary>One coded difference: sign, refinement bits, low bits, unary high part, adaptive low part.</summary>
  private static int _Code(BitPump pump, int wbits, in OlympusCodecParameters p, int escape, ref int glc, out int lowBits, out int refineBits) {
    if (pump.Count == 0)
      pump.Replace();

    var signAt = (int)--pump.Count;
    var sign = (int)(pump.Storage >> signAt) & 1;
    refineBits = p.RefineBits != 0 ? (int)pump.Get(p.RefineBits) : 0;
    lowBits = p.LowBits != 0 ? (int)pump.Get(p.LowBits) : 0;

    var unread = pump.Count;
    uint high = 0;
    while (true) {
      pump.SkipBit(ref unread);
      if (((pump.Storage >> (int)unread) & 1) != 0)
        break;

      if (++high == (uint)escape) {
        high = 0;
        if (wbits != 15) {
          var explicitBits = (uint)(15 - wbits);
          while (unread < explicitBits)
            unread = pump.Add();

          high = pump.Storage << (int)(32 - (unread & 31)) >> (wbits + 17);
          unread -= explicitBits;
          pump.Count = unread;
        }

        pump.SkipBit(ref unread);
        break;
      }
    }

    uint low;
    if (wbits < 1)
      low = 0;
    else {
      while (unread < wbits)
        unread = pump.Add();

      low = pump.Storage << (int)(32 - (unread & 31)) >> (32 - (wbits & 31));
      pump.Count = unread - (uint)wbits;
    }

    glc = (int)(low | high << wbits);
    return glc ^ -sign;
  }
}
