using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Tiff;

/// <summary>TIFF LZW (TIFF 6.0, section 13): MSB-first codes of 9 to 12 bits, Clear 256, EndOfInformation 257.</summary>
/// <remarks>
/// The code width grows one code earlier than the table's size would suggest: the writer switches to
/// n+1 bits once the next free code reaches 2^n − 1 ("early change"), and the reader one entry before
/// that, because it adds each entry a code later than the writer does. This is what libtiff and every
/// other TIFF reader expect; a coder that switches at 2^n reads its own output and nobody else's.
/// <para/>
/// Files from before TIFF 5.0's revision of the scheme pack the codes least significant bit first and
/// switch widths at 2^n. libtiff tells them by their first bytes — a Clear code written that way
/// leaves the first byte 0 and the low bit of the second set — and so does this.
/// </remarks>
internal static class TiffLzwCompressor {

  private const int _CLEAR = 256;
  private const int _END = 257;
  private const int _FIRST_FREE = 258;
  private const int _MAX_BITS = 12;
  private const int _TABLE_SIZE = 1 << _MAX_BITS;

  /// <summary>Decodes up to <paramref name="expectedLength"/> bytes; a stream ending early yields what it holds.</summary>
  public static byte[] Decompress(ReadOnlySpan<byte> data, int expectedLength) {
    var output = new byte[expectedLength];
    var written = 0;
    var oldStyle = data.Length >= 2 && data[0] == 0 && (data[1] & 1) != 0;

    var prefix = new short[_TABLE_SIZE];
    var suffix = new byte[_TABLE_SIZE];
    var length = new short[_TABLE_SIZE];
    for (var i = 0; i < 256; ++i) {
      suffix[i] = (byte)i;
      length[i] = 1;
    }

    var bits = 9;
    var next = _FIRST_FREE;
    var old = -1;
    long position = 0;
    var totalBits = (long)data.Length * 8;

    while (written < expectedLength && position + bits <= totalBits) {
      var code = oldStyle ? _ReadLsb(data, ref position, bits) : _ReadMsb(data, ref position, bits);
      if (code == _END)
        break;

      if (code == _CLEAR) {
        bits = 9;
        next = _FIRST_FREE;
        old = -1;
        continue;
      }

      if (old < 0) {
        if (code >= 256)
          break;

        output[written++] = (byte)code;
        old = code;
        continue;
      }

      byte first;
      if (code < next && (code < 256 || code >= _FIRST_FREE)) {
        first = _Emit(code, prefix, suffix, length, output, ref written);
      } else if (code == next) {
        // The code being defined right now: the previous string and its own first byte.
        var start = written;
        first = _Emit(old, prefix, suffix, length, output, ref written);
        if (written < output.Length && written > start)
          output[written++] = first;
      } else
        break;

      if (next < _TABLE_SIZE) {
        prefix[next] = (short)old;
        suffix[next] = first;
        length[next] = (short)(length[old] + 1);
        ++next;
      }

      var limit = oldStyle ? 1 << bits : (1 << bits) - 1;
      if (next >= limit && bits < _MAX_BITS)
        ++bits;

      old = code;
    }

    return written == expectedLength ? output : output.AsSpan(0, written).ToArray();
  }

  /// <summary>Writes a code's string, clipped to the buffer, and returns its first byte.</summary>
  private static byte _Emit(int code, short[] prefix, byte[] suffix, short[] length, byte[] output, ref int written) {
    int count = length[code];
    var end = written + count;
    var c = code;
    for (var at = end - 1; at >= written && c >= 0; --at) {
      if (at < output.Length)
        output[at] = suffix[c];
      c = prefix[c];
    }

    written = Math.Min(end, output.Length);
    return suffix[_Root(code, prefix, length)];
  }

  private static int _Root(int code, short[] prefix, short[] length) {
    while (length[code] > 1)
      code = prefix[code];
    return code;
  }

  private static int _ReadMsb(ReadOnlySpan<byte> data, ref long position, int bits) {
    var value = 0;
    for (var i = 0; i < bits; ++i, ++position)
      value = (value << 1) | ((data[(int)(position >> 3)] >> (7 - (int)(position & 7))) & 1);
    return value;
  }

  private static int _ReadLsb(ReadOnlySpan<byte> data, ref long position, int bits) {
    var value = 0;
    for (var i = 0; i < bits; ++i, ++position)
      value |= ((data[(int)(position >> 3)] >> (int)(position & 7)) & 1) << i;
    return value;
  }

  /// <summary>Encodes data, starting with a Clear code and ending with EndOfInformation.</summary>
  public static byte[] Compress(ReadOnlySpan<byte> data) {
    var writer = new _BitWriter(data.Length / 2 + 16);
    var bits = 9;
    var next = _FIRST_FREE;
    var table = new Dictionary<int, int>(_TABLE_SIZE);

    writer.Write(_CLEAR, bits);
    if (data.Length == 0) {
      writer.Write(_END, bits);
      return writer.ToArray();
    }

    int current = data[0];
    for (var i = 1; i < data.Length; ++i) {
      var key = (current << 8) | data[i];
      if (table.TryGetValue(key, out var code)) {
        current = code;
        continue;
      }

      writer.Write(current, bits);
      table[key] = next++;

      // The table is nearly full: start over, as libtiff does, before a 13-bit code would be needed.
      if (next >= _TABLE_SIZE - 2) {
        writer.Write(_CLEAR, bits);
        table.Clear();
        bits = 9;
        next = _FIRST_FREE;
      } else if (next > (1 << bits) - 1)
        ++bits;

      current = data[i];
    }

    writer.Write(current, bits);
    // The reader adds an entry for that last code too, which may widen the EndOfInformation code
    // or, with the table full, call for a Clear first.
    if (next + 1 >= _TABLE_SIZE - 2) {
      writer.Write(_CLEAR, bits);
      bits = 9;
    } else if (next + 1 > (1 << bits) - 1)
      ++bits;
    writer.Write(_END, bits);
    return writer.ToArray();
  }

  private sealed class _BitWriter(int capacity) {
    private readonly MemoryStream _stream = new(capacity);
    private int _buffer;
    private int _count;

    public void Write(int value, int bits) {
      this._buffer = (this._buffer << bits) | value;
      this._count += bits;
      while (this._count >= 8) {
        this._count -= 8;
        this._stream.WriteByte((byte)(this._buffer >> this._count));
      }

      this._buffer &= (1 << this._count) - 1;
    }

    public byte[] ToArray() {
      if (this._count > 0)
        this._stream.WriteByte((byte)(this._buffer << (8 - this._count)));
      this._count = 0;
      return this._stream.ToArray();
    }
  }
}
