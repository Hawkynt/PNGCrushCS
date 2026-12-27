using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Independent rows of Phase One IIQ L, S, Sv2 and L16 sensor data.</summary>
/// <remarks>Converted from LibRaw 0.22 <c>phase_one_load_raw_c</c> (load_mfbacks.cpp) and <c>decode_S_type</c>
/// (decoders_libraw.cpp), rung 1. The arithmetic follows LibRaw's integer types exactly: predictions wrap at sixteen
/// bits and the Sv2 shifts use unsigned 32-bit values, so samples LibRaw accepts with a warning decode the same here.</remarks>
internal static class PhaseOneDecompressor {
  private static ReadOnlySpan<int> _Lengths => [8, 7, 6, 9, 11, 10, 5, 12, 14, 13];
  private static ReadOnlySpan<byte> _Indicator => [9, 8, 0, 7, 6, 6, 5, 5, 1, 1, 1, 1, 4, 4, 4, 4, 3, 3, 3, 3, 3, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2, 2];
  private static ReadOnlySpan<byte> _Skip => [5, 5, 5, 5, 4, 4, 4, 4, 3, 3, 3, 3, 3, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2];
  private static ReadOnlySpan<byte> _UsedCorrection => [3, 3, 3, 3, 1, 1, 1, 1];
  private static ReadOnlySpan<byte> _ExtraBits => [1, 2, 3, 4, 0, 0, 0, 0];

  /// <summary>Decodes one row of IIQ L (3), S (5) or L16 (8); <paramref name="row"/> runs from the row's offset to the end of the payload.</summary>
  internal static void Decode(ReadOnlySpan<byte> row, Span<ushort> output, int format, bool littleEndian) {
    if (format == 6) {
      DecodeSv2(row, output);
      return;
    }

    var bits = new WordBits(row, littleEndian, padWithZeros: false);
    Span<int> lengths = stackalloc int[2];
    Span<int> prediction = stackalloc int[2];
    lengths.Clear();
    prediction.Clear();
    for (var x = 0; x < output.Length; ++x) {
      if (x >= (output.Length & ~7))
        lengths[0] = lengths[1] = 14;
      else if ((x & 7) == 0) {
        for (var parity = 0; parity < 2; ++parity) {
          var zeros = 0;
          while (zeros < 5 && bits.Read(1) == 0)
            ++zeros;
          if (zeros > 0)
            lengths[parity] = _Lengths[(zeros - 1) * 2 + (int)bits.Read(1)];
          else if (lengths[parity] == 0)
            throw new InvalidDataException("A Phase One row reused an uninitialized code length.");
        }
      }

      var channel = x & 1;
      var length = lengths[channel];
      if (length == 14)
        prediction[channel] = (int)bits.Read(16);
      else
        prediction[channel] += (int)bits.Read(length) + 1 - (1 << (length - 1));

      // LibRaw keeps the prediction as an int but stores the sample in a ushort: an overflow only warns.
      var sample = (ushort)prediction[channel];
      if (format == 5 && sample < 256)
        sample = (ushort)(sample * sample / 3.969f + 0.5f);
      output[x] = format == 8 ? sample : (ushort)(sample << 2);
    }
  }

  /// <summary>Decodes one IIQ Sv2 row: little-endian 32-bit words, read most significant bit first.</summary>
  internal static void DecodeSv2(ReadOnlySpan<byte> row, Span<ushort> output) {
    var bits = new WordBits(row, littleEndian: true, padWithZeros: true);
    var width = output.Length;
    Span<uint> check = stackalloc uint[2];
    Span<int> previous = stackalloc int[2];
    check.Clear();
    previous.Clear();

    var initial = (int)(bits.Read(16) & 7);
    var x = 0;
    if (width - 7 > 0) {
      var blocks = ((width - 8) >> 3) + 1;
      var subtractBase = (uint)(17 - initial);
      for (var block = 0; block < blocks; ++block) {
        for (var channel = 0; channel < 2; ++channel) {
          var index = (int)bits.Peek(7);
          bits.Read(2);
          if (index >= 32)
            check[channel] = unchecked((uint)(index >> 5) + check[channel] - 2);
          else {
            check[channel] = _Indicator[index];
            bits.Read(_Skip[index]);
          }
        }

        var selector = (int)bits.Peek(3);
        bits.Read(_UsedCorrection[selector]);
        var take = initial + _ExtraBits[selector];
        // Unsigned like LibRaw's bp_shift and pix_sub: a shift past 31 bits takes its low five bits, as on x86.
        Span<int> shift = [unchecked((int)(check[0] - _ExtraBits[selector])), unchecked((int)(check[1] - _ExtraBits[selector]))];
        Span<int> subtract = [0xFFFF >> unchecked((int)(subtractBase - check[0])), 0xFFFF >> unchecked((int)(subtractBase - check[1]))];
        for (var i = 0; i < 8; ++i) {
          var channel = i & 1;
          int value;
          if (check[channel] == 9)
            value = (int)bits.Read(14);
          else
            value = unchecked((int)((uint)previous[channel] + ((uint)bits.Read(take) << shift[channel]) - (uint)subtract[channel]));
          output[x + i] = (ushort)Math.Clamp(unchecked(value << 2), 0, 0xFFFF);
          previous[channel] = value;
        }

        x += 8;
      }
    }

    for (; x < width; ++x)
      output[x] = (ushort)(bits.Read(14) << 2);
  }

  /// <summary>Most significant bit first over 32-bit words in the given byte order. Each row has its own reservoir.</summary>
  private ref struct WordBits {
    private readonly ReadOnlySpan<byte> _data;
    private readonly bool _littleEndian;
    private readonly bool _padWithZeros;
    private int _offset;
    private ulong _buffer;
    private int _remaining;

    public WordBits(ReadOnlySpan<byte> data, bool littleEndian, bool padWithZeros) {
      this._data = data;
      this._littleEndian = littleEndian;
      this._padWithZeros = padWithZeros;
    }

    public uint Peek(int count) {
      if (count == 0)
        return 0;
      if (this._remaining < count) {
        uint word;
        if (this._offset <= this._data.Length - 4)
          word = this._littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(this._data[this._offset..]) : BinaryPrimitives.ReadUInt32BigEndian(this._data[this._offset..]);
        else if (this._padWithZeros)
          word = 0;
        else
          throw new InvalidDataException("Truncated Phase One row bitstream.");
        this._buffer = (this._buffer << 32) | word;
        this._remaining += 32;
        this._offset += 4;
      }
      return (uint)((this._buffer >> (this._remaining - count)) & ((1UL << count) - 1));
    }

    public uint Read(int count) {
      var result = this.Peek(count);
      this._remaining -= count;
      return result;
    }
  }
}
