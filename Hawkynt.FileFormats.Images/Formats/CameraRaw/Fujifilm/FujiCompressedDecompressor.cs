using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;

namespace FileFormat.CameraRaw;

/// <summary>Decodes Fujifilm's compressed RAF sensor data, lossless and lossy, X-Trans and Bayer.</summary>
/// <remarks>
/// The sensor is cut into vertical stripes (blocks) 768 samples wide, each coded on its own, and each
/// stripe into groups of six rows. A group is held as eighteen "lines" — five red, eight green and
/// five blue — each one colour's samples of a row or two, half of them on even positions and half on
/// odd. The first two lines of each colour carry the previous group's last ones, so prediction reaches
/// back across group boundaries; the rest are decoded in six passes, every pass two lines at a time.
/// <para/>
/// A sample on an even position is predicted from the three above it and the one two lines up, an odd
/// one from its left and right neighbours and the one above. The residual is coded with an adaptive
/// Golomb-like code — a unary prefix, then as many raw bits as the running mean of past residuals in
/// that gradient context asks for, or an escape to a fixed-width value. The context is the quantised
/// local gradient, one of 41 per pass and parity. X-Trans leaves some even positions out of the
/// bitstream altogether; they are interpolated, and are exactly the positions no photosite lands on.
/// <para/>
/// Lossy files carry a quantiser per group of rows (a q-base); a residual then counts steps of
/// 2·q+1, and where the neighbourhood is flat enough one of three gentler fixed tables is used
/// instead, with its own small set of contexts.
/// <para/>
/// Sourcing: rung 1, converted from LibRaw's <c>src/decoders/fuji_compressed.cpp</c> (Alexey
/// Danilchenko, LibRaw LLC; LGPL-2.1 or CDDL-1.0) — see THIRD-PARTY-NOTICE.Fujifilm.txt. Held to
/// LibRaw's <c>raw_image</c> sample for sample on real X-Trans and GFX files, lossless and lossy.
/// </remarks>
internal static class FujiCompressedDecompressor {

  /// <summary>The two bytes that open a compressed stream, "IS" big-endian.</summary>
  internal const int Signature = 0x4953;

  /// <summary>The size of the stream header.</summary>
  internal const int HeaderSize = 16;

  /// <summary>Every stream is cut into stripes this wide.</summary>
  internal const int BlockWidth = 0x300;

  /// <summary>The line buffers in their fixed order: R0–R4, G0–G7, B0–B4.</summary>
  private const int _R0 = 0, _R1 = 1, _R2 = 2, _R3 = 3, _R4 = 4;
  private const int _G0 = 5, _G1 = 6, _G2 = 7, _G3 = 8, _G4 = 9, _G5 = 10, _G6 = 11, _G7 = 12;
  private const int _B0 = 13, _B1 = 14, _B2 = 15, _B3 = 16, _B4 = 17;
  private const int _LineCount = 18;

  /// <summary>Where a gradient count is halved, keeping the context adaptive.</summary>
  private const int _MinValue = 0x40;

  /// <summary>The stream header, as the camera wrote it.</summary>
  internal readonly record struct Header(
    bool Lossless,
    bool XTrans,
    int Bits,
    int Height,
    int RoundedWidth,
    int Width,
    int BlockSize,
    int BlocksPerRow,
    int TotalLines);

  /// <summary>Reads and validates the header at the start of a compressed stream.</summary>
  /// <returns>False where the bytes are not a compressed stream or state an impossible geometry.</returns>
  /// <remarks>The checks are LibRaw's: anything they let through decodes within fixed bounds.</remarks>
  internal static bool TryReadHeader(ReadOnlySpan<byte> data, out Header header) {
    header = default;
    if (data.Length < HeaderSize)
      return false;

    var signature = BinaryPrimitives.ReadUInt16BigEndian(data);
    var lossless = data[2];
    var rawType = data[3];
    var bits = data[4];
    int height = BinaryPrimitives.ReadUInt16BigEndian(data[5..]);
    int roundedWidth = BinaryPrimitives.ReadUInt16BigEndian(data[7..]);
    int width = BinaryPrimitives.ReadUInt16BigEndian(data[9..]);
    int blockSize = BinaryPrimitives.ReadUInt16BigEndian(data[11..]);
    int blocksPerRow = data[13];
    int totalLines = BinaryPrimitives.ReadUInt16BigEndian(data[14..]);

    if (signature != Signature || lossless > 1
        || height is > 0x4002 or < 6 || height % 6 != 0
        || blockSize != BlockWidth
        || width is > 0x4200 or < 0x300 || width % 24 != 0
        || roundedWidth > 0x4200 || roundedWidth < blockSize || roundedWidth % blockSize != 0 || roundedWidth - width >= blockSize
        || blocksPerRow is 0 or > 0x10 || blocksPerRow != roundedWidth / blockSize
        || totalLines is 0 or > 0xAAB || totalLines != height / 6
        || bits is not (12 or 14 or 16) || rawType is not (16 or 0))
      return false;

    header = new(lossless == 1, rawType == 16, bits, height, roundedWidth, width, blockSize, blocksPerRow, totalLines);
    return true;
  }

  /// <summary>Decodes a compressed stream into the full sensor.</summary>
  /// <param name="file">The whole file.</param>
  /// <param name="offset">Where the stream (its header) starts.</param>
  /// <param name="length">How many bytes the stream may take, at most.</param>
  /// <param name="header">The stream's header, from <see cref="TryReadHeader"/>.</param>
  /// <param name="pattern">The colour of each position of the filter cell, row-major: 6×6 for X-Trans, 2×2 for Bayer.</param>
  /// <param name="patternWidth">The cell's width and height, 6 or 2.</param>
  /// <returns><see cref="Header.Width"/> × <see cref="Header.Height"/> samples.</returns>
  /// <exception cref="InvalidDataException">The stream is truncated or does not decode.</exception>
  internal static ushort[] Decompress(byte[] file, long offset, long length, Header header, byte[] pattern, int patternWidth) {
    if (patternWidth != (header.XTrans ? 6 : 2) || pattern.Length < patternWidth * patternWidth)
      throw new InvalidDataException("The colour filter does not match the compressed stream's layout.");

    var end = Math.Min(file.LongLength, offset + length);
    var blocks = header.BlocksPerRow;
    var position = offset + HeaderSize;
    if (position + 4L * blocks > end)
      throw new InvalidDataException("The compressed stream is truncated before its block sizes.");

    var blockSizes = new long[blocks];
    for (var i = 0; i < blocks; ++i)
      blockSizes[i] = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)(position + 4L * i)));

    var dataStart = position + ((4L * blocks + 0xF) & ~0xFL);

    // A lossy stream states a quantiser per group of rows and stripe, each stripe's list padded to 16.
    byte[]? qBases = null;
    var qStep = (header.TotalLines + 0xF) & ~0xF;
    if (!header.Lossless) {
      var count = blocks * qStep;
      if (dataStart + count > end)
        throw new InvalidDataException("The compressed stream is truncated in its quantiser table.");

      qBases = file.AsSpan((int)dataStart, count).ToArray();
      dataStart += count;
    }

    var blockOffsets = new long[blocks];
    blockOffsets[0] = dataStart;
    for (var i = 1; i < blocks; ++i)
      blockOffsets[i] = blockOffsets[i - 1] + blockSizes[i - 1];

    // Every stripe must lie within the file; a stripe that runs past its end is a truncated file.
    // Each coded sample costs at least one bit, so a stripe far too short for its samples is refused
    // before anything is allocated for it.
    long totalBytes = 0;
    for (var i = 0; i < blocks; ++i) {
      if (blockOffsets[i] + blockSizes[i] > end)
        throw new InvalidDataException($"Compressed stripe {i} runs past the end of the file.");

      totalBytes += blockSizes[i];
    }

    if (totalBytes * 8 * 4 < (long)header.Width * header.Height)
      throw new InvalidDataException("The compressed stream is far too short for the sensor it describes.");

    var raw = new ushort[header.Width * header.Height];
    var failure = (Exception?)null;
    Parallel.For(0, blocks, (block, state) => {
      try {
        var stripeWidth = block + 1 == blocks ? header.Width - header.BlockSize * block : header.BlockSize;
        var stripe = new Stripe(file, blockOffsets[block], blockSizes[block], header, pattern, patternWidth);
        stripe.Decode(raw, block, stripeWidth, qBases, block * qStep);
      } catch (InvalidDataException exception) {
        failure = exception;
        state.Stop();
      }
    });

    if (failure != null)
      throw new InvalidDataException(failure.Message, failure);

    return raw;
  }

  /// <summary>One quantisation table and what goes with it.</summary>
  private sealed class QTable {
    public sbyte[] Table = [];
    public int QBase;
    public int MaxGrad;
    public int GradMultiplier;
    public int TotalValues;
    public int RawBits;
  }

  /// <summary>One stripe's decoding state: its bits, its eighteen lines and its gradient contexts.</summary>
  private sealed class Stripe {
    private readonly byte[] _file;
    private readonly long _start;
    private readonly long _length;
    private readonly Header _header;
    private readonly byte[] _pattern;
    private readonly int _patternWidth;

    private readonly int _lineWidth;
    private readonly int _stride;
    private readonly ushort[] _lines;
    private readonly int _maxValue;
    private int _maxBits;

    /// <summary>Main table first, then the three lossy ones.</summary>
    private readonly QTable[] _q = [new(), new(), new(), new()];

    /// <summary>Gradient contexts: [set] for even positions, [3 + set] for odd, 41 pairs each; lossy ones [parity * 3 + set][table], 5 pairs each.</summary>
    private readonly int[][] _grad1 = new int[6][];
    private readonly int[][] _grad2 = new int[6][];
    private readonly int[][][] _lossy1 = new int[6][][];
    private readonly int[][][] _lossy2 = new int[6][][];

    private long _position;
    private int _bit;
    private int _errors;

    public Stripe(byte[] file, long start, long length, Header header, byte[] pattern, int patternWidth) {
      this._file = file;
      this._start = start;
      this._length = length;
      this._header = header;
      this._pattern = pattern;
      this._patternWidth = patternWidth;
      this._lineWidth = header.XTrans ? header.BlockSize * 2 / 3 : header.BlockSize >> 1;
      this._stride = this._lineWidth + 2;
      this._lines = new ushort[_LineCount * this._stride];
      this._maxValue = (1 << header.Bits) - 1;

      for (var i = 0; i < 6; ++i) {
        this._grad1[i] = new int[41];
        this._grad2[i] = new int[41];
        this._lossy1[i] = [new int[5], new int[5], new int[5]];
        this._lossy2[i] = [new int[5], new int[5], new int[5]];
      }

      var tableSize = 2 << header.Bits;
      if (header.Lossless) {
        this._InitMainTable(0, tableSize);
        this._InitMainGrads();
      } else {
        this._InitLossyTables(tableSize);
        for (var k = 0; k < 3; ++k) {
          var maxDiff = Math.Max(2, (this._q[k + 1].TotalValues + 0x20) >> 6);
          for (var set = 0; set < 6; ++set) {
            Array.Fill(this._lossy1[set][k], maxDiff);
            Array.Fill(this._lossy2[set][k], 1);
          }
        }
      }
    }

    public void Decode(ushort[] raw, int block, int stripeWidth, byte[]? qBases, int qOffset) {
      var currentQBase = -1;
      for (var line = 0; line < this._header.TotalLines; ++line) {
        if (qBases != null) {
          var qBase = qBases[qOffset + line];
          if (line == 0 || qBase != currentQBase) {
            this._InitMainTable(qBase, 2 << this._header.Bits);
            this._InitMainGrads();
            currentQBase = qBase;
          }
        }

        if (this._header.XTrans)
          this._DecodeXTransGroup();
        else
          this._DecodeBayerGroup();

        // The last two lines of each colour become the first two of the next group.
        this._CopyLine(_R3, _R0);
        this._CopyLine(_R4, _R1);
        this._CopyLine(_G6, _G0);
        this._CopyLine(_G7, _G1);
        this._CopyLine(_B3, _B0);
        this._CopyLine(_B4, _B1);

        this._Emit(raw, block, line, stripeWidth);

        this._ClearFrom(_R2, 3);
        this._ClearFrom(_G2, 6);
        this._ClearFrom(_B2, 3);
      }

      if (this._errors != 0)
        throw new InvalidDataException("The compressed stream holds residuals outside the range its header allows.");
    }

    private void _CopyLine(int from, int to)
      => Array.Copy(this._lines, from * this._stride, this._lines, to * this._stride, this._stride);

    private void _ClearFrom(int first, int count) {
      Array.Clear(this._lines, first * this._stride, count * this._stride);
      var at = first * this._stride;
      var above = at - this._stride;
      this._lines[at] = this._lines[above + 1];
      this._lines[at + this._lineWidth + 1] = this._lines[above + this._lineWidth];
    }

    /// <summary>Writes the six rows of a group into the sensor, each photosite from its colour's line.</summary>
    private void _Emit(ushort[] raw, int block, int line, int stripeWidth) {
      var width = this._header.Width;
      var baseIndex = this._header.BlockSize * block + 6 * width * line;
      for (var row = 0; row < 6; ++row) {
        var output = baseIndex + row * width;
        for (var pixel = 0; pixel < stripeWidth; ++pixel) {
          int colour, index;
          if (this._header.XTrans) {
            colour = this._pattern[row * 6 + pixel % 6];
            var third = pixel % 3;
            index = (((pixel * 2 / 3) & 0x7FFFFFFE) | (third & 1)) + (third >> 1);
          } else {
            colour = this._pattern[(row & 1) * 2 + (pixel & 1)];
            index = pixel >> 1;
          }

          var lineIndex = colour switch {
            0 => _R2 + (row >> 1),
            2 => _B2 + (row >> 1),
            _ => _G2 + row,
          };
          raw[output + pixel] = this._lines[lineIndex * this._stride + 1 + index];
        }
      }
    }

    /// <summary>The X-Trans group: some even positions are left out of the stream and interpolated.</summary>
    private void _DecodeXTransGroup() {
      this._Pass(_R2, EvenKind.Interpolated, _G2, EvenKind.Coded, 0);
      this._Extend(_R2, _R4);
      this._Extend(_G2, _G7);
      this._Pass(_G3, EvenKind.Coded, _B2, EvenKind.Interpolated, 1);
      this._Extend(_G2, _G7);
      this._Extend(_B2, _B4);
      this._Pass(_R3, EvenKind.CodedUnlessMultipleOfFour, _G4, EvenKind.Interpolated, 2);
      this._Extend(_R2, _R4);
      this._Extend(_G2, _G7);
      this._Pass(_G5, EvenKind.Coded, _B3, EvenKind.InterpolatedAtTwoModFour, 0);
      this._Extend(_G2, _G7);
      this._Extend(_B2, _B4);
      this._Pass(_R4, EvenKind.InterpolatedAtTwoModFour, _G6, EvenKind.Coded, 1);
      this._Extend(_R2, _R4);
      this._Extend(_G2, _G7);
      this._Pass(_G7, EvenKind.Interpolated, _B4, EvenKind.CodedUnlessMultipleOfFour, 2);
      this._Extend(_G2, _G7);
      this._Extend(_B2, _B4);
    }

    /// <summary>The Bayer group: every position is in the stream.</summary>
    private void _DecodeBayerGroup() {
      this._Pass(_R2, EvenKind.Coded, _G2, EvenKind.Coded, 0);
      this._Extend(_R2, _R4);
      this._Extend(_G2, _G7);
      this._Pass(_G3, EvenKind.Coded, _B2, EvenKind.Coded, 1);
      this._Extend(_G2, _G7);
      this._Extend(_B2, _B4);
      this._Pass(_R3, EvenKind.Coded, _G4, EvenKind.Coded, 2);
      this._Extend(_R2, _R4);
      this._Extend(_G2, _G7);
      this._Pass(_G5, EvenKind.Coded, _B3, EvenKind.Coded, 0);
      this._Extend(_G2, _G7);
      this._Extend(_B2, _B4);
      this._Pass(_R4, EvenKind.Coded, _G6, EvenKind.Coded, 1);
      this._Extend(_R2, _R4);
      this._Extend(_G2, _G7);
      this._Pass(_G7, EvenKind.Coded, _B4, EvenKind.Coded, 2);
      this._Extend(_G2, _G7);
      this._Extend(_B2, _B4);
    }

    private enum EvenKind { Coded, Interpolated, CodedUnlessMultipleOfFour, InterpolatedAtTwoModFour }

    /// <summary>
    /// Two lines side by side: even positions of both, and once eight even ones are in, the odd
    /// positions trailing behind (an odd sample needs its even neighbours on both sides).
    /// </summary>
    private void _Pass(int lineA, EvenKind kindA, int lineB, EvenKind kindB, int set) {
      var width = this._lineWidth;
      var baseA = lineA * this._stride + 1;
      var baseB = lineB * this._stride + 1;
      int even = 0, odd = 1;
      while (even < width || odd < width) {
        if (even < width) {
          this._Even(baseA, even, kindA, set);
          this._Even(baseB, even, kindB, set);
          even += 2;
        }

        if (even > 8) {
          this._DecodeOdd(baseA + odd, 3 + set);
          this._DecodeOdd(baseB + odd, 3 + set);
          odd += 2;
        }
      }
    }

    private void _Even(int lineBase, int position, EvenKind kind, int set) {
      var coded = kind switch {
        EvenKind.Coded => true,
        EvenKind.Interpolated => false,
        EvenKind.CodedUnlessMultipleOfFour => (position & 3) != 0,
        _ => (position & 3) != 2,
      };
      if (coded)
        this._DecodeEven(lineBase + position, set);
      else
        this._InterpolateEven(lineBase + position);
    }

    /// <summary>Copies each line's first and last sample out into the line below's padding.</summary>
    private void _Extend(int first, int last) {
      var width = this._lineWidth;
      for (var i = first; i <= last; ++i) {
        var at = i * this._stride;
        var above = at - this._stride;
        this._lines[at] = this._lines[above + 1];
        this._lines[at + width + 1] = this._lines[above + width];
      }
    }

    private void _InterpolateEven(int at) {
      var lines = this._lines;
      var stride = this._stride;
      int rb = lines[at - stride];
      int rc = lines[at - stride - 1];
      int rd = lines[at - stride + 1];
      int rf = lines[at - 2 * stride];
      var diffRcRb = Math.Abs(rc - rb);
      var diffRfRb = Math.Abs(rf - rb);
      var diffRdRb = Math.Abs(rd - rb);
      if (diffRcRb > diffRfRb && diffRcRb > diffRdRb)
        lines[at] = (ushort)((rf + rd + 2 * rb) >> 2);
      else if (diffRdRb > diffRcRb && diffRdRb > diffRfRb)
        lines[at] = (ushort)((rf + rc + 2 * rb) >> 2);
      else
        lines[at] = (ushort)((rd + rc + 2 * rb) >> 2);
    }

    private void _DecodeEven(int at, int set) {
      var lines = this._lines;
      var stride = this._stride;
      int rb = lines[at - stride];
      int rc = lines[at - stride - 1];
      int rd = lines[at - stride + 1];
      int rf = lines[at - 2 * stride];
      var diffRcRb = Math.Abs(rc - rb);
      var diffRfRb = Math.Abs(rf - rb);
      var diffRdRb = Math.Abs(rd - rb);

      var (q, grad1, grad2) = this._Context(diffRfRb + diffRcRb, set);
      var grad = q.GradMultiplier * q.Table[this._maxValue + rb - rf] + q.Table[this._maxValue + rc - rb];

      int interpolation;
      if (diffRcRb > diffRfRb && diffRcRb > diffRdRb)
        interpolation = rf + rd + 2 * rb;
      else if (diffRdRb > diffRcRb && diffRdRb > diffRfRb)
        interpolation = rf + rc + 2 * rb;
      else
        interpolation = rd + rc + 2 * rb;

      lines[at] = this._Residual(q, grad1, grad2, grad, interpolation >> 2);
    }

    private void _DecodeOdd(int at, int set) {
      var lines = this._lines;
      var stride = this._stride;
      int ra = lines[at - 1];
      int rb = lines[at - stride];
      int rc = lines[at - stride - 1];
      int rd = lines[at - stride + 1];
      int rg = lines[at + 1];

      var (q, grad1, grad2) = this._Context(Math.Abs(rb - rc) + Math.Abs(rc - ra), set);
      var grad = q.GradMultiplier * q.Table[this._maxValue + rb - rc] + q.Table[this._maxValue + rc - ra];

      var interpolation = (rb > rc && rb > rd) || (rb < rc && rb < rd)
        ? (rg + ra + 2 * rb) >> 2
        : (ra + rg) >> 1;

      lines[at] = this._Residual(q, grad1, grad2, grad, interpolation);
    }

    /// <summary>The main table and its contexts, or a lossy one where the neighbourhood is flat enough.</summary>
    private (QTable Table, int[] Grad1, int[] Grad2) _Context(int activity, int set) {
      for (var i = 1; this._q[0].QBase >= i && i < 4; ++i)
        if (activity <= this._q[i].MaxGrad)
          return (this._q[i], this._lossy1[set][i - 1], this._lossy2[set][i - 1]);

      return (this._q[0], this._grad1[set], this._grad2[set]);
    }

    /// <summary>Reads one residual in its gradient context and applies it to the prediction.</summary>
    private ushort _Residual(QTable q, int[] grad1, int[] grad2, int grad, int interpolation) {
      var gradient = Math.Abs(grad);
      var sample = this._ZeroBits();
      int code;
      if (sample < this._maxBits - q.RawBits - 1) {
        var decBits = _BitDiff(grad1[gradient], grad2[gradient]);
        code = this._ReadBits(decBits) + (sample << decBits);
      } else
        code = this._ReadBits(q.RawBits) + 1;

      if (code < 0 || code >= q.TotalValues)
        ++this._errors;

      code = (code & 1) != 0 ? -1 - code / 2 : code / 2;

      grad1[gradient] += Math.Abs(code);
      if (grad2[gradient] == _MinValue) {
        grad1[gradient] >>= 1;
        grad2[gradient] >>= 1;
      }

      ++grad2[gradient];

      var step = 2 * q.QBase + 1;
      var value = grad < 0 ? interpolation - code * step : interpolation + code * step;
      if (value < -q.QBase)
        value += q.TotalValues * step;
      else if (value > q.QBase + this._maxValue)
        value -= q.TotalValues * step;

      return value >= 0 ? (ushort)Math.Min(value, this._maxValue) : (ushort)0;
    }

    private static int _BitDiff(int value1, int value2) {
      var decBits = 0;
      if (value2 < value1)
        while (decBits <= 14 && (value2 << ++decBits) < value1) { }

      return decBits;
    }

    /// <summary>
    /// The byte under the cursor. Past the stripe's last byte one zero byte reads, as LibRaw pads its
    /// buffer; moving beyond that is the end of the data.
    /// </summary>
    private int _Current => this._position < this._length ? this._file[this._start + this._position] : 0;

    private void _Advance() {
      if (++this._position > this._length)
        throw new InvalidDataException("A compressed stripe ends before its samples do.");
    }

    /// <summary>Counts zero bits up to and through the next one bit.</summary>
    private int _ZeroBits() {
      var count = 0;
      while (true) {
        var bit = (this._Current >> (7 - this._bit)) & 1;
        if (++this._bit == 8) {
          this._bit = 0;
          this._Advance();
        }

        if (bit != 0)
          return count;

        ++count;
      }
    }

    /// <summary>Reads bits, most significant first.</summary>
    private int _ReadBits(int count) {
      var value = 0;
      while (count > 0) {
        var available = 8 - this._bit;
        var take = Math.Min(available, count);
        var bits = (this._Current >> (available - take)) & ((1 << take) - 1);
        value = (value << take) | bits;
        count -= take;
        this._bit += take;
        if (this._bit == 8) {
          this._bit = 0;
          this._Advance();
        }
      }

      return value;
    }

    private void _InitMainGrads() {
      var maxDiff = Math.Max(2, (this._q[0].TotalValues + 0x20) >> 6);
      for (var set = 0; set < 6; ++set) {
        Array.Fill(this._grad1[set], maxDiff);
        Array.Fill(this._grad2[set], 1);
      }
    }

    private void _InitMainTable(int qBase, int tableSize) {
      var q = this._q[0];
      if (q.Table.Length != tableSize)
        q.Table = new sbyte[tableSize];

      var maxValue = this._maxValue + 1;
      Span<int> points = [qBase, 3 * qBase + 0x12, 5 * qBase + 0x43, 7 * qBase + 0x114, this._maxValue];
      if (points[1] >= maxValue || points[1] < qBase + 1)
        points[1] = qBase + 1;
      if (points[2] < points[1] || points[2] >= maxValue)
        points[2] = points[1];
      if (points[3] < points[2] || points[3] >= maxValue)
        points[3] = points[2];

      _SetupTable(q.Table, points);
      q.QBase = qBase;
      q.MaxGrad = 0;
      q.TotalValues = (points[4] + 2 * qBase) / (2 * qBase + 1) + 1;
      q.RawBits = _Log2Ceil(q.TotalValues);
      q.GradMultiplier = 9;
      this._maxBits = 4 * _Log2Ceil(points[4] + 1);
    }

    /// <summary>The three fixed tables a lossy stream falls back to where the gradient is small.</summary>
    private void _InitLossyTables(int tableSize) {
      var max = this._maxValue;
      Span<int> points = stackalloc int[5];
      (int QBase, int MaxGrad, int P1, int P2, int P3)[] specs = [
        (0, 5, 0x12, 0x43, 0x114),
        (1, 6, 0x15, 0x48, 0x11B),
        (2, 7, 0x18, 0x4D, 0x122),
      ];

      for (var k = 0; k < 3; ++k) {
        var (qBase, maxGrad, p1, p2, p3) = specs[k];
        var q = this._q[k + 1];
        q.Table = new sbyte[tableSize];
        q.QBase = qBase;
        q.MaxGrad = maxGrad;
        q.GradMultiplier = 3;
        q.TotalValues = (max + 2 * qBase) / (2 * qBase + 1) + 1;
        q.RawBits = _Log2Ceil(q.TotalValues);

        points[0] = qBase;
        points[1] = max >= p1 ? p1 : points[0] + 1;
        points[2] = max >= p2 ? p2 : points[1];
        points[3] = max >= p3 ? p3 : points[2];
        points[4] = max;
        _SetupTable(q.Table, points);
      }

      // The main table is set per group of rows from the stream's own quantiser.
      this._q[0].QBase = -1;
    }

    /// <summary>Quantises a difference of -max..max to -4..4 at the four thresholds.</summary>
    private static void _SetupTable(sbyte[] table, ReadOnlySpan<int> points) {
      var index = 0;
      for (var value = -points[4]; value <= points[4]; ++value, ++index)
        table[index] = value switch {
          _ when value <= -points[3] => -4,
          _ when value <= -points[2] => -3,
          _ when value <= -points[1] => -2,
          _ when value < -points[0] => -1,
          _ when value <= points[0] => 0,
          _ when value < points[1] => 1,
          _ when value < points[2] => 2,
          _ when value < points[3] => 3,
          _ => 4,
        };
    }

    private static int _Log2Ceil(int value) {
      var result = 0;
      if (value-- != 0)
        do
          ++result;
        while ((value >>= 1) != 0);

      return result;
    }
  }
}
