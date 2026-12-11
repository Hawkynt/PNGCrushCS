using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;

namespace FileFormat.CameraRaw;

/// <summary>The tags Panasonic RawFormat 8 describes its strips and its code with (0x39–0x48).</summary>
internal sealed class PanasonicV8Parameters {
  /// <summary>Gamma curve slopes (0x39).</summary>
  public uint[] GammaSlopes { get; } = new uint[6];
  /// <summary>Gamma curve points (0x3A).</summary>
  public uint[] GammaPoints { get; } = new uint[6];
  /// <summary>The largest value a sample may take (0x3B).</summary>
  public uint Maximum { get; set; }
  /// <summary>Each 2×2 position's prediction at the start of a strip (0x3C–0x3F).</summary>
  public uint[] Initial { get; } = new uint[4];
  /// <summary>Per difference class: the code's length (0x40, first of each pair).</summary>
  public uint[] CodeLengths { get; } = new uint[17];
  /// <summary>Per difference class: the code (0x40, second of each pair).</summary>
  public uint[] Codes { get; } = new uint[17];
  /// <summary>Per difference class: the shift applied to the difference (0x41).</summary>
  public uint[] Shifts { get; } = new uint[17];
  /// <summary>Strips across (0x42).</summary>
  public int StripColumns { get; set; }
  /// <summary>Strips down (0x43).</summary>
  public int StripRows { get; set; }
  /// <summary>Each strip's file offset (0x44).</summary>
  public long[] Offsets { get; } = new long[12];
  /// <summary>Each strip's left edge (0x45).</summary>
  public int[] Lefts { get; } = new int[12];
  /// <summary>Each strip's length in bits (0x46).</summary>
  public long[] BitLengths { get; } = new long[12];
  /// <summary>Each strip's width (0x47).</summary>
  public int[] Widths { get; } = new int[12];
  /// <summary>Each strip's height (0x48).</summary>
  public int[] Heights { get; } = new int[12];

  public int StripCount => this.StripColumns * this.StripRows;
}

/// <summary>Panasonic RawFormat 8 (GH6 and later): Huffman-coded differences in up to twelve strips.</summary>
/// <remarks>
/// Each strip is a bit stream, every 64-bit word of it read least significant bit first, that codes
/// the image two rows at a time: the four samples of each 2×2 cell in turn as a class (the Huffman
/// code) and a difference of that many bits, against the cell to the left, or for the first cell of
/// a row pair against the first cell of the pair above. The values then pass through a curve the
/// tags state, which on every camera so far is the identity.
/// <para/>
/// Sourcing: rung 1, converted from LibRaw's pana8.cpp (Copyright (C) 2022-2026 Alex Tutubalin, LibRaw
/// LLC, LGPL-2.1), keeping its arithmetic exactly, including what it does with a code that runs past
/// the strip.
/// </remarks>
internal static class PanasonicV8Decompressor {

  /// <summary>Checks the strip layout against the sensor and the file, as LibRaw does before it decodes.</summary>
  /// <exception cref="InvalidDataException">The strips do not tile the sensor or lie outside the file.</exception>
  internal static void Validate(PanasonicV8Parameters p, int width, int height, long fileLength) {
    var strips = p.StripCount;
    if (p.StripColumns is < 1 or > 5 || p.StripRows is < 1 or > 5 || strips > 12)
      throw new InvalidDataException($"Panasonic v8 states {p.StripColumns}×{p.StripRows} strips; 1 to 12 are possible.");

    Span<int> rowWidths = stackalloc int[5];
    Span<int> columnHeights = stackalloc int[5];
    for (var strip = 0; strip < strips; ++strip) {
      var top = Top(p, strip);
      rowWidths[strip / p.StripColumns] += p.Widths[strip];
      columnHeights[strip % p.StripColumns] += p.Heights[strip];
      if (p.Offsets[strip] < 0 || p.Offsets[strip] + (p.BitLengths[strip] + 7) / 8 > fileLength)
        throw new InvalidDataException($"Panasonic v8 strip {strip} lies past the end of the file.");
      if (top < 0 || top >= height || top + p.Heights[strip] is <= 0 || top + p.Heights[strip] > height
          || p.Lefts[strip] < 0 || p.Lefts[strip] >= width || p.Lefts[strip] + p.Widths[strip] is <= 0 || p.Lefts[strip] + p.Widths[strip] > width)
        throw new InvalidDataException($"Panasonic v8 strip {strip} lies outside the sensor.");

      // Every code is at least a bit long, so a strip shorter than its pixels is cut off.
      if (p.BitLengths[strip] < (long)p.Widths[strip] * p.Heights[strip])
        throw new InvalidDataException($"Panasonic v8 strip {strip} is too short for its pixels.");
    }

    for (var row = 0; row < p.StripRows; ++row)
      if (rowWidths[row] != width)
        throw new InvalidDataException("The Panasonic v8 strips do not cover the sensor's width.");
    for (var column = 0; column < p.StripColumns; ++column)
      if (columnHeights[column] != height)
        throw new InvalidDataException("The Panasonic v8 strips do not cover the sensor's height.");
  }

  internal static ushort[] Decode(byte[] data, PanasonicV8Parameters p, int width, int height) {
    Validate(p, width, height, data.Length);

    var code = new Code(p);
    var output = new ushort[width * height];
    var failed = false;
    Parallel.For(0, p.StripCount, strip => {
      if (!code.DecodeStrip(data, p.Offsets[strip], (p.BitLengths[strip] + 7) / 8, p.Widths[strip], p.Heights[strip], output, width, p.Lefts[strip], Top(p, strip)))
        failed = true;
    });

    return failed ? throw new InvalidDataException("A Panasonic v8 strip is corrupt or cut short.") : output;
  }

  /// <summary>A strip's top edge: the heights of the strips above it in its column.</summary>
  private static int Top(PanasonicV8Parameters p, int strip) {
    var top = 0;
    for (var above = strip - p.StripColumns; above >= 0; above -= p.StripColumns)
      top += p.Heights[above];
    return top;
  }

  /// <summary>The Huffman code, difference classes and curve, built once from the tags.</summary>
  private sealed class Code {
    private readonly uint[] _classes = new uint[18];
    private readonly ulong[] _patterns = new ulong[17];
    private readonly ulong[] _masks = new ulong[17];
    private readonly byte[] _lookup = new byte[0x10000];
    private readonly ushort[]? _curve;
    private readonly uint _maximum;
    private readonly uint[] _initial = new uint[4];

    public Code(PanasonicV8Parameters p) {
      this._maximum = p.Maximum;
      for (var i = 0; i < 4; ++i)
        this._initial[i] = p.Initial[i] & 0xFFFF;
      for (var i = 0; i < 17; ++i)
        this._classes[i] = (p.Shifts[i] << 24) | (p.CodeLengths[i] << 16) | p.Codes[i];

      var curve = new ushort[0x10000];
      var identity = true;
      for (var i = 0u; i < 0x10000; ++i) {
        var value = _Curve(p, i);
        curve[i] = (ushort)value;
        identity &= value == i;
      }
      this._curve = identity ? null : curve;

      // Each class's code sits in the top bits of a 64-bit window.
      for (var i = 0; i < 17; ++i) {
        var length = (int)((this._classes[i] >> 16) & 0x1F);
        var codeBits = (ulong)(this._classes[i] & ((1u << length) - 1) & 0xFFFF);
        this._masks[i] = 0xFFFFUL << (64 - length);
        this._patterns[i] = codeBits << (64 - length);
      }

      var window = 0UL;
      for (var j = 0; j < 0x10000; ++j, window += 0x1000000000000UL)
        this._lookup[j] = (byte)this._Class(window);
    }

    private uint _Class(ulong window) {
      for (var i = 0; i < 16; ++i)
        if ((window & this._masks[i]) == this._patterns[i])
          return (uint)i;
      return ((this._masks[16] & window) == this._patterns[16] ? 1u : 0u) ^ 0x11u;
    }

    private static uint _Curve(PanasonicV8Parameters p, uint index) {
      var value = Math.Min(index, 0xFFFFu);
      var points = p.GammaPoints;
      var segment = 0;
      if (value >= (points[1] & 0xFFFF)) {
        segment = 1;
        if (value >= (points[2] & 0xFFFF)) {
          segment = 2;
          if (value >= (points[3] & 0xFFFF)) {
            segment = 3;
            if (value >= (points[4] & 0xFFFF))
              segment = value >= (points[5] & 0xFFFF) ? 5 : 4;
          }
        }
      }

      var point = points[segment];
      var slope = p.GammaSlopes[segment];
      var offset = value - (ushort)point;
      var shift = (int)(slope & 0x1F);
      if (shift == 31)
        return Math.Min(segment == 5 ? 0xFFFFu : (points[segment + 1] >> 16) & 0xFFFF, p.Maximum);

      if ((slope & 0x10) == 0) {
        if (shift == 15)
          return Math.Min((point >> 16) & 0xFFFF, p.Maximum);
        if (shift != 0)
          offset = (offset + (1u << (shift - 1))) >> shift;
      } else
        offset <<= (int)(slope & 0xF);

      return Math.Min(offset + ((point >> 16) & 0xFFFF), p.Maximum);
    }

    /// <summary>Decodes one strip into the sensor; false where the stream runs out.</summary>
    public bool DecodeStrip(byte[] data, long offset, long byteLength, int width, int height, ushort[] output, int stride, int left, int top) {
      var halfWidth = width >> 1;
      var halfHeight = height >> 1;
      var words = (int)((byteLength + 7) / 8);
      if (halfWidth == 0 || halfHeight == 0 || words * 8L < 9)
        return false;

      var maximum = (int)this._maximum;
      var columns = 4 * halfWidth;
      var line = new uint[columns];
      Span<uint> lineBase = stackalloc uint[4];
      Span<uint> cellBase = stackalloc uint[4];
      this._initial.CopyTo(lineBase);

      var tail = 0L;
      var available = 0;
      var word = 0;
      for (var row = 0; row < halfHeight; ++row) {
        lineBase.CopyTo(cellBase);
        for (var col = 0; col < columns; ++col) {
          ulong bits;
          if (available < 0) {
            if (word + 1 >= words)
              return false;

            available += 64;
            bits = (_Word(data, offset, word + 1) >> available) | (_Word(data, offset, word) << (64 - available));
            ++word;
          } else {
            if (word >= words)
              return false;

            bits = (_Word(data, offset, word) >> available) | (ulong)tail;
            if (available == 0) {
              available = 64;
              ++word;
            }
          }

          int index = this._lookup[(int)(bits >> 48)];
          var entry = this._classes[index];
          var shift = (int)((entry >> 24) & 0x1F);
          var length = (int)((entry >> 16) & 0x1F);
          var window = (long)(bits << length);
          var consumed = (ulong)(uint)(index - shift);
          // The difference is shifted up by the tag's value modulo 64; the class's shift above uses it modulo 32.
          var raw = (int)(ushort)((ulong)window >> ((shift - index) & 63)) << (int)((entry >> 24) & 63);
          if (index - shift <= 0)
            raw &= unchecked((int)0xFFFF0000);

          int difference;
          if (window < 0)
            difference = (ushort)raw;
          else if (index != 0)
            difference = (ushort)raw + (-1 << index) + (shift != 0 ? 0 : 1);
          else
            difference = 0;

          if (shift != 0)
            difference += 1 << (shift - 1);

          var position = col & 3;
          var slot = position switch { 1 => 2, 2 => 1, _ => position };
          var value = (int)cellBase[slot] + difference;
          line[(col & ~3) + slot] = (uint)(value < 0 ? 0 : value > maximum ? maximum : value);

          if (index <= shift)
            consumed = 0;
          tail = window << (int)consumed;
          available = (int)((uint)(available - length) - consumed);

          if (position == 3)
            line.AsSpan(col & ~3, 4).CopyTo(cellBase);
          if (col == 3)
            line.AsSpan(0, 4).CopyTo(lineBase);
        }

        var upper = output.AsSpan((top + 2 * row) * stride + left);
        var lower = output.AsSpan((top + 2 * row + 1) * stride + left);
        for (var x = 0; x < width - 1; x += 2) {
          var cell = line.AsSpan(x * 2, 4);
          upper[x] = this._Out(cell[0]);
          upper[x + 1] = this._Out(cell[1]);
          lower[x] = this._Out(cell[2]);
          lower[x + 1] = this._Out(cell[3]);
        }
      }

      return true;
    }

    private ushort _Out(uint value) => this._curve is { } curve ? curve[(ushort)value] : (ushort)value;

    /// <summary>The strip's <paramref name="index"/>th 64-bit word with each byte's bits reversed, so the stream reads from the top bit down.</summary>
    private static ulong _Word(byte[] data, long offset, int index) {
      var at = offset + index * 8L;
      Span<byte> bytes = stackalloc byte[8];
      bytes.Clear();
      if (at < data.Length)
        data.AsSpan((int)at, (int)Math.Min(8, data.Length - at)).CopyTo(bytes);
      return _ReverseBits(BinaryPrimitives.ReadUInt64LittleEndian(bytes));
    }

    private static ulong _ReverseBits(ulong v) {
      v = ((v >> 1) & 0x5555555555555555UL) | ((v & 0x5555555555555555UL) << 1);
      v = ((v >> 2) & 0x3333333333333333UL) | ((v & 0x3333333333333333UL) << 2);
      v = ((v >> 4) & 0x0F0F0F0F0F0F0F0FUL) | ((v & 0x0F0F0F0F0F0F0F0FUL) << 4);
      v = ((v >> 8) & 0x00FF00FF00FF00FFUL) | ((v & 0x00FF00FF00FF00FFUL) << 8);
      v = ((v >> 16) & 0x0000FFFF0000FFFFUL) | ((v & 0x0000FFFF0000FFFFUL) << 16);
      return (v >> 32) | (v << 32);
    }
  }
}
