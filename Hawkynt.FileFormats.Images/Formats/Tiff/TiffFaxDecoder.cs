using System;
using System.Collections.Generic;
using FileFormat.Ccitt;

namespace FileFormat.Tiff;

/// <summary>Decodes the CCITT bilevel codings a TIFF strip or tile may carry.</summary>
/// <remarks>
/// TIFF has four of them (TIFF 6.0, sections 10 and 11; TIFF Class F):
/// <list type="bullet">
/// <item>Compression 2, "CCITT RLE": T.4 one-dimensional coding (Modified Huffman) with no end-of-line
/// codes, each row starting on a byte boundary.</item>
/// <item>Compression 32771, "CCITT RLEW": the same with each row starting on a 16-bit boundary.</item>
/// <item>Compression 3, T.4: rows separated by end-of-line codes, one-dimensional, or two-dimensional
/// (Modified READ) when T4Options bit 0 is set, in which case a tag bit after each end-of-line says
/// which coding the row uses. Bit 2 pads each end-of-line out to finish on a byte boundary, which a
/// decoder that steps over leading zeros handles without being told.</item>
/// <item>Compression 4, T.6: every row two-dimensional against the row above, the first against an
/// all-white row, with no end-of-line codes.</item>
/// </list>
/// Rows come out one bit a pixel, most significant bit first, 1 for black: the fax convention, which
/// is TIFF's PhotometricInterpretation 0 (WhiteIsZero) and what libtiff delivers.
/// </remarks>
internal static class TiffFaxDecoder {

  /// <summary>Which of the four codings to read.</summary>
  internal enum Coding { Rle, RleWord, T4, T6 }

  private const int _ModePass = 0, _ModeHorizontal = 1, _ModeVerticalBase = 2, _ModeEnd = -1;

  private static readonly Dictionary<int, int> _White = _Codes(CcittHuffmanTable.WhiteTerminating, CcittHuffmanTable.WhiteMakeUp);
  private static readonly Dictionary<int, int> _Black = _Codes(CcittHuffmanTable.BlackTerminating, CcittHuffmanTable.BlackMakeUp);

  /// <summary>Run lengths by code, keyed on length and code together, shared make-up codes included.</summary>
  private static Dictionary<int, int> _Codes((int Code, int BitLength)[] terminating, (int Code, int BitLength)[] makeUp) {
    var codes = new Dictionary<int, int>();
    for (var i = 0; i < terminating.Length; ++i)
      codes[(terminating[i].BitLength << 16) | terminating[i].Code] = i;
    for (var i = 0; i < makeUp.Length; ++i)
      codes[(makeUp[i].BitLength << 16) | makeUp[i].Code] = (i + 1) * 64;
    foreach (var (code, length, run) in CcittHuffmanTable.SharedMakeUp)
      codes[(length << 16) | code] = run;
    return codes;
  }

  /// <summary>Decodes a strip or tile of the given size; rows the data does not reach stay white.</summary>
  /// <param name="data">The coded bytes, most significant bit first (FillOrder already applied).</param>
  /// <param name="width">Pixels a row.</param>
  /// <param name="rows">Rows in the strip or tile.</param>
  /// <param name="coding">Which coding the compression tag names.</param>
  /// <param name="twoDimensional">For T.4: whether T4Options allows two-dimensional rows.</param>
  public static byte[] Decode(ReadOnlySpan<byte> data, int width, int rows, Coding coding, bool twoDimensional) {
    var bytesPerRow = (width + 7) / 8;
    var output = new byte[bytesPerRow * rows];
    var reader = new _BitReader(data);
    var reference = new int[width + 4];
    var changes = new int[width + 4];
    var referenceCount = 0;

    for (var row = 0; row < rows; ++row) {
      int count;
      switch (coding) {
        case Coding.Rle:
        case Coding.RleWord:
          count = _DecodeOneDimensional(ref reader, changes, width);
          reader.Align(coding == Coding.Rle ? 8 : 16);
          break;

        case Coding.T4: {
          reader.SkipEndOfLine();

          // In two-dimensional files a tag bit follows each end-of-line: 1 for a row coded on its own.
          var oneDimensional = !twoDimensional || reader.ReadBit() == 1;

          count = oneDimensional
            ? _DecodeOneDimensional(ref reader, changes, width)
            : _DecodeTwoDimensional(ref reader, changes, reference, referenceCount, width);
          break;
        }

        default:
          count = _DecodeTwoDimensional(ref reader, changes, reference, referenceCount, width);
          break;
      }

      if (count < 0)
        break;

      _Paint(output, row * bytesPerRow, changes, count, width);
      Array.Copy(changes, reference, count);
      referenceCount = count;
    }

    return output;
  }

  /// <summary>Decodes one Modified Huffman row into its colour changes; -1 when the data has ended.</summary>
  private static int _DecodeOneDimensional(ref _BitReader reader, int[] changes, int width) {
    var x = 0;
    var count = 0;
    var black = false;
    while (x < width) {
      var run = _RunLength(ref reader, black);
      if (run < 0)
        return count > 0 || x > 0 ? count : -1;

      x = Math.Min(x + run, width);
      changes[count++] = x;
      black = !black;
    }

    return count;
  }

  /// <summary>Decodes one Modified READ row against the row above; -1 when the data has ended.</summary>
  /// <remarks>
  /// b1 is the first changing element on the reference line to the right of a0 and of the colour
  /// opposite to a0's, b2 the next change after it (T.4, 4.2.1.3.1). The modes then place a1 (and in
  /// horizontal mode a2) relative to them.
  /// </remarks>
  private static int _DecodeTwoDimensional(ref _BitReader reader, int[] changes, int[] reference, int referenceCount, int width) {
    var a0 = -1;
    var black = false;
    var count = 0;

    while (a0 < width) {
      var mode = _Mode(ref reader);
      if (mode == _ModeEnd)
        return count > 0 || a0 > 0 ? count : -1;

      var i = 0;
      while (i < referenceCount && reference[i] <= a0)
        ++i;
      if ((i & 1) != (black ? 1 : 0))
        ++i;

      var b1 = i < referenceCount ? reference[i] : width;
      var b2 = i + 1 < referenceCount ? reference[i + 1] : width;
      var start = a0 < 0 ? 0 : a0;

      switch (mode) {
        case _ModePass:
          a0 = b2;
          break;

        case _ModeHorizontal: {
          var first = _RunLength(ref reader, black);
          var second = _RunLength(ref reader, !black);
          if (first < 0 || second < 0)
            return count > 0 ? count : -1;

          var a1 = Math.Min(start + first, width);
          var a2 = Math.Min(a1 + second, width);
          changes[count++] = a1;
          changes[count++] = a2;
          a0 = a2;
          break;
        }

        default: {
          var a1 = Math.Min(Math.Max(b1 + _VerticalOffset(mode), 0), width);
          changes[count++] = a1;
          a0 = a1;
          black = !black;
          break;
        }
      }
    }

    return count;
  }

  private static int _VerticalOffset(int mode) => (mode - _ModeVerticalBase) switch {
    1 => -1,
    2 => 1,
    3 => -2,
    4 => 2,
    5 => -3,
    6 => 3,
    _ => 0,
  };

  /// <summary>Reads a two-dimensional mode code (T.4, table 4).</summary>
  private static int _Mode(ref _BitReader reader) {
    if (reader.ReadBit() is var b1 && b1 != 0)
      return b1 == 1 ? _ModeVerticalBase : _ModeEnd;          // 1: V0
    if (reader.ReadBit() is var b2 && b2 == 1)
      return reader.ReadBit() switch { 0 => 3, 1 => 4, _ => _ModeEnd };   // 010 VL1, 011 VR1
    if (b2 < 0)
      return _ModeEnd;
    if (reader.ReadBit() is var b3 && b3 == 1)
      return _ModeHorizontal;                                  // 001
    if (b3 < 0)
      return _ModeEnd;
    if (reader.ReadBit() is var b4 && b4 == 1)
      return _ModePass;                                        // 0001
    if (b4 < 0)
      return _ModeEnd;
    if (reader.ReadBit() is var b5 && b5 == 1)
      return reader.ReadBit() switch { 0 => 5, 1 => 6, _ => _ModeEnd };   // 000010 VL2, 000011 VR2
    if (b5 < 0)
      return _ModeEnd;
    if (reader.ReadBit() is var b6 && b6 == 1)
      return reader.ReadBit() switch { 0 => 7, 1 => 8, _ => _ModeEnd };   // 0000010 VL3, 0000011 VR3

    // Seven zeros: an end-of-line, end-of-block or extension code, none of which is a mode.
    return _ModeEnd;
  }

  /// <summary>One run length: make-up codes until a terminating one; -1 when no code matches.</summary>
  private static int _RunLength(ref _BitReader reader, bool black) {
    var codes = black ? _Black : _White;
    var total = 0;
    while (true) {
      var code = 0;
      var run = -1;
      for (var length = 1; length <= 13; ++length) {
        var bit = reader.ReadBit();
        if (bit < 0)
          return -1;

        code = (code << 1) | bit;
        if (codes.TryGetValue((length << 16) | code, out run))
          break;
      }

      if (run < 0)
        return -1;

      total += run;
      if (run < 64)
        return total;
    }
  }

  /// <summary>Sets the black runs of a row from its list of changes, the first run being white.</summary>
  private static void _Paint(byte[] output, int offset, int[] changes, int count, int width) {
    var at = 0;
    for (var i = 0; i < count; ++i) {
      var until = Math.Min(changes[i], width);
      if ((i & 1) == 1)
        for (var x = at; x < until; ++x)
          output[offset + (x >> 3)] |= (byte)(0x80 >> (x & 7));

      at = Math.Max(at, until);
    }
  }

  private ref struct _BitReader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private long _bit;

    public int ReadBit() {
      var index = this._bit >> 3;
      if (index >= this._data.Length)
        return -1;

      var bit = (this._data[(int)index] >> (7 - (int)(this._bit & 7))) & 1;
      ++this._bit;
      return bit;
    }

    /// <summary>Moves to the next multiple of the given number of bits.</summary>
    public void Align(int bits) => this._bit = (this._bit + bits - 1) / bits * bits;

    /// <summary>Steps over fill and any end-of-line codes that come next.</summary>
    /// <remarks>
    /// An end-of-line is eleven zeros and a one, and fill may put any number of further zeros before
    /// it. No run or mode code has eleven zeros in a row, so counting them tells the two apart
    /// without consuming a code that merely starts with zeros.
    /// </remarks>
    public void SkipEndOfLine() {
      while (true) {
        var zeros = 0;
        var probe = this._bit;
        while (true) {
          var index = probe >> 3;
          if (index >= this._data.Length)
            return;
          if (((this._data[(int)index] >> (7 - (int)(probe & 7))) & 1) != 0)
            break;
          ++zeros;
          ++probe;
        }

        if (zeros < 11)
          return;

        this._bit = probe + 1;
      }
    }
  }
}
