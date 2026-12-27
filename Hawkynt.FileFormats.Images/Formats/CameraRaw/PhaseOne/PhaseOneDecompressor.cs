using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Independent rows of Phase One IIQ L, S, Sv2 and L16 sensor data.</summary>
/// <remarks>Converted from LibRaw load_mfbacks.cpp and decoders_libraw.cpp (rung 1).</remarks>
internal static class PhaseOneDecompressor {
  private static ReadOnlySpan<int> _Lengths => [8, 7, 6, 9, 11, 10, 5, 12, 14, 13];
  private static ReadOnlySpan<int> _Indicator => [9, 8, 0, 7, 6, 6, 5, 5, 1, 1, 1, 1, 4, 4, 4, 4, 3, 3, 3, 3, 3, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2, 2];
  private static ReadOnlySpan<int> _Skip => [5, 5, 5, 5, 4, 4, 4, 4, 3, 3, 3, 3, 3, 3, 3, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2];

  internal static void Decode(ReadOnlySpan<byte> row, Span<ushort> output, int format, bool littleEndian) {
    var bits = new WordBits(row, format == 6 || littleEndian);
    if (format == 6) {
      _DecodeSv2(ref bits, output);
      return;
    }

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
            lengths[parity] = _Lengths[(zeros - 1) * 2 + bits.Read(1)];
          else if (lengths[parity] == 0)
            throw new InvalidDataException("A Phase One row reused an uninitialized code length.");
        }
      }

      var channel = x & 1;
      var length = lengths[channel];
      var sample = length == 14 ? bits.Read(16) : prediction[channel] + bits.Read(length) + 1 - (1 << (length - 1));
      if ((uint)sample > ushort.MaxValue)
        throw new InvalidDataException("Phase One sample prediction overflowed.");
      prediction[channel] = sample;
      if (format == 5 && sample < 256)
        sample = (int)(sample * sample / 3.969f + 0.5f);
      if (format != 8 && sample > 16383)
        throw new InvalidDataException("Phase One 14-bit sample exceeds its range.");
      output[x] = (ushort)(format == 8 ? sample : sample << 2);
    }
  }

  private static void _DecodeSv2(ref WordBits bits, Span<ushort> output) {
    var baseBits = bits.Read(16) & 7;
    Span<int> indicator = stackalloc int[2];
    Span<int> previous = stackalloc int[2];
    indicator.Clear();
    previous.Clear();
    var x = 0;
    for (; x <= output.Length - 8; x += 8) {
      for (var channel = 0; channel < 2; ++channel) {
        var index = bits.Peek(7);
        bits.Read(2);
        if (index >= 32)
          indicator[channel] += (index >> 5) - 2;
        else {
          indicator[channel] = _Indicator[index];
          bits.Read(_Skip[index]);
        }
        if ((uint)indicator[channel] > 9)
          throw new InvalidDataException("Invalid Phase One Sv2 bit indicator.");
      }

      var index3 = bits.Peek(3);
      bits.Read(index3 < 4 ? 3 : 1);
      var extra = index3 < 4 ? index3 + 1 : 0;
      var take = baseBits + extra;
      for (var i = 0; i < 8; ++i) {
        var channel = i & 1;
        var check = indicator[channel];
        int sample;
        if (check == 9)
          sample = bits.Read(14);
        else {
          var shift = check - extra;
          var code = bits.Read(take);
          // The extra bits are shared by both channels, so the narrower one can end up with a negative
          // shift. Cameras do write that, always with a zero code, which adds nothing at any shift.
          if (shift < 0 && code != 0)
            throw new InvalidDataException("Invalid Phase One Sv2 prediction shift.");
          var subtract = 65535 >> (17 - baseBits - check);
          sample = previous[channel] + (code << Math.Max(shift, 0)) - subtract;
        }
        previous[channel] = sample;
        output[x + i] = (ushort)Math.Clamp((long)sample * 4, 0L, 65535L);
      }
    }
    for (; x < output.Length; ++x)
      output[x] = (ushort)(bits.Read(14) << 2);
  }

  /// <summary>MSB-first over endian-ordered 32-bit words. Each row has its own bit reservoir.</summary>
  private ref struct WordBits {
    private readonly ReadOnlySpan<byte> _data;
    private readonly bool _littleEndian;
    private int _offset;
    private ulong _buffer;
    private int _remaining;

    public WordBits(ReadOnlySpan<byte> data, bool littleEndian) {
      this._data = data;
      this._littleEndian = littleEndian;
    }

    public int Peek(int count) {
      if (count == 0)
        return 0;
      if (this._remaining < count) {
        if (this._offset > this._data.Length - 4)
          throw new InvalidDataException("Truncated Phase One row bitstream.");
        var word = this._littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(this._data[this._offset..]) : BinaryPrimitives.ReadUInt32BigEndian(this._data[this._offset..]);
        this._buffer = (this._buffer << 32) | word;
        this._remaining += 32;
        this._offset += 4;
      }
      return (int)((this._buffer >> (this._remaining - count)) & ((1UL << count) - 1));
    }

    public int Read(int count) {
      var result = this.Peek(count);
      this._remaining -= count;
      return result;
    }
  }
}
