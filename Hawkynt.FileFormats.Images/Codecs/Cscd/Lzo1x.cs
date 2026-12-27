using System;
using System.IO;

namespace FileFormat.Codecs.Cscd;

/// <summary>
/// Decompresses LZO1X — literal runs and back-references into the output already produced, the
/// compression CamStudio's reference encoder used before it offered zlib as an alternative.
/// </summary>
/// <remarks>
/// Written from "LZO stream format as understood by Linux's LZO decompressor" (Willy Tarreau, 2014;
/// updated by Dave Rodgman, 2018), which opens by saying plainly that no specification is publicly
/// available for the format and that the document describes what the Linux kernel's own decompressor
/// accepts. That is the closest thing to a specification this format has, and one place in it reads
/// two ways at once: the bit diagram for the sixteen-bit distance-and-state word that follows several
/// of the instructions could be read either as two bytes' own bit patterns in transmission order, or
/// as the reconstructed value's bits from most to least significant with "LE16" describing only how
/// the two bytes assemble into it. The two readings disagree about which four bits are distance and
/// which are state. The <c>lzop</c> command-line tool's own encoder, used to build streams of known
/// content and decode them against both readings, settles it: the state is the low two bits of the
/// reconstructed sixteen-bit value and the distance is everything above them — the second reading.
/// <para/>
/// This reads version 0 only. Version 1 adds a run-length extension for zeroes that answers a need
/// (zram) which postdates CamStudio by a decade; no version-1 stream has been found or is expected,
/// and one that named itself as such would be refused rather than guessed at.
/// <para/>
/// The decompressed length is known before this is called — it is the picture's own byte count — so
/// this fills exactly that many bytes and stops, rather than trusting the stream's own end marker to
/// arrive at the right place.
/// </remarks>
internal static class Lzo1x {

  private const int _HASH_BITS = 14;
  private const int _HASH_SIZE = 1 << _HASH_BITS;
  private const int _M2_MAX_OFFSET = 2048;
  private const int _M3_MAX_OFFSET = 16384;
  private const int _M4_MAX_OFFSET = 49151;

  /// <summary>Compresses <paramref name="input"/> into a self-terminating version-0 LZO1X bitstream.</summary>
  internal static byte[] Compress(ReadOnlySpan<byte> input) {
    using var output = new MemoryStream(Math.Max(16, input.Length / 2));
    if (input.Length == 0) {
      output.WriteByte(17);
      output.WriteByte(0);
      output.WriteByte(0);
      return output.ToArray();
    }

    var hashTable = new int[_HASH_SIZE];
    Array.Fill(hashTable, -1);

    var anchor = 0;
    var ip = 0;
    var matchStateOffset = -1;
    var firstToken = true;

    while (ip + 3 < input.Length) {
      var hash = _Hash4(input, ip);
      var candidate = hashTable[hash];
      hashTable[hash] = ip;

      var distance = candidate >= 0 ? ip - candidate : 0;
      if (candidate < 0 || distance <= 0 || distance > _M4_MAX_OFFSET || !_Matches3(input, candidate, ip)) {
        ++ip;
        continue;
      }

      var matchLen = 3;
      while (ip + matchLen < input.Length && input[candidate + matchLen] == input[ip + matchLen])
        ++matchLen;

      // M4 requires at least 3 bytes and M2/M3 cover distances up to 16384; all matches of length >= 3 are valid.
      _EmitPendingLiterals(output, input, anchor, ip - anchor, ref firstToken, ref matchStateOffset);
      matchStateOffset = _EmitMatch(output, distance, matchLen);
      firstToken = false;

      ip += matchLen;
      anchor = ip;
    }

    _EmitPendingLiterals(output, input, anchor, input.Length - anchor, ref firstToken, ref matchStateOffset);

    // End-of-stream marker: M4 opcode with h=0, length=3 (17), distance word 0 -> distance 16384.
    output.WriteByte(17);
    output.WriteByte(0);
    output.WriteByte(0);
    return output.ToArray();
  }

  private static int _Hash4(ReadOnlySpan<byte> data, int at) {
    var v = (uint)(data[at] | (data[at + 1] << 8) | (data[at + 2] << 16) | (data[at + 3] << 24));
    return (int)((v * 2654435761u) >> (32 - _HASH_BITS));
  }

  private static bool _Matches3(ReadOnlySpan<byte> data, int a, int b)
    => data[a] == data[b] && data[a + 1] == data[b + 1] && data[a + 2] == data[b + 2];

  private static void _EmitPendingLiterals(
    MemoryStream output,
    ReadOnlySpan<byte> input,
    int start,
    int count,
    ref bool firstToken,
    ref int matchStateOffset
  ) {
    if (count == 0)
      return;

    if (firstToken) {
      if (count <= 3) {
        output.WriteByte((byte)(17 + count));
      } else if (count <= 238) {
        output.WriteByte((byte)(17 + count));
      } else {
        _EmitLongLiteralHeader(output, count);
      }

      output.Write(input.Slice(start, count));
      firstToken = false;
      matchStateOffset = -1;
      return;
    }

    if (count <= 3 && matchStateOffset >= 0) {
      var buffer = output.GetBuffer();
      buffer[matchStateOffset] |= (byte)count;
      output.Write(input.Slice(start, count));
      matchStateOffset = -1;
      return;
    }

    _EmitLongLiteralHeader(output, count);
    output.Write(input.Slice(start, count));
    matchStateOffset = -1;
  }

  private static void _EmitLongLiteralHeader(Stream output, int count) {
    var t = count - 3;
    if (t <= 15) {
      output.WriteByte((byte)t);
      return;
    }

    output.WriteByte(0);
    _WriteVariableLength(output, t - 15);
  }

  private static int _EmitMatch(MemoryStream output, int distance, int length) {
    if (length <= 8 && distance <= _M2_MAX_OFFSET) {
      var d = distance - 1;
      var statePos = (int)output.Position;
      output.WriteByte((byte)(((length - 1) << 5) | ((d & 7) << 2)));
      output.WriteByte((byte)(d >> 3));
      return statePos;
    }

    if (distance <= _M3_MAX_OFFSET) {
      var d = distance - 1;
      var l = length - 2;
      if (l <= 31) {
        output.WriteByte((byte)(32 | l));
      } else {
        output.WriteByte(32);
        _WriteVariableLength(output, l - 31);
      }

      var statePos = (int)output.Position;
      var word = d << 2;
      output.WriteByte((byte)word);
      output.WriteByte((byte)(word >> 8));
      return statePos;
    }

    {
      var d = distance - _M3_MAX_OFFSET;
      var h = (d >> 14) & 1;
      var d14 = d & 0x3FFF;
      var l = length - 2;
      if (l <= 7) {
        output.WriteByte((byte)(16 | (h << 3) | l));
      } else {
        output.WriteByte((byte)(16 | (h << 3)));
        _WriteVariableLength(output, l - 7);
      }

      var statePos = (int)output.Position;
      var word = d14 << 2;
      output.WriteByte((byte)word);
      output.WriteByte((byte)(word >> 8));
      return statePos;
    }
  }

  private static void _WriteVariableLength(Stream output, int extra) {
    while (extra > 255) {
      output.WriteByte(0);
      extra -= 255;
    }
    output.WriteByte((byte)extra);
  }

  /// <summary>Decompresses into a buffer of exactly <paramref name="outputLength"/> bytes.</summary>
  internal static byte[] Decompress(ReadOnlySpan<byte> data, int outputLength)
    => _Decompress(data, outputLength, false);

  /// <summary>Reads a complete terminated stream whose decompressed size is not known in advance.</summary>
  /// <param name="allowTrailing">Whether bytes may follow the end marker, as in containers that store more after the stream.</param>
  internal static byte[] DecompressBounded(ReadOnlySpan<byte> data, int maximumLength, bool allowTrailing = false)
    => _Decompress(data, maximumLength, true, allowTrailing);

  private static byte[] _Decompress(ReadOnlySpan<byte> data, int outputLength, bool requireEnd, bool allowTrailing = false) {
    var output = new byte[requireEnd ? Math.Min(outputLength, Math.Max(256, Math.Min(data.Length, int.MaxValue / 2) * 2)) : outputLength];
    var op = 0;
    var ip = 0;
    var state = 0;

    if (data.Length == 0) {
      if (requireEnd)
        throw new InvalidDataException("Empty LZO1X stream.");
      return output;
    }

    // The first byte only, before any instruction has run: version marker, a short literal copy,
    // or a long literal copy, in that priority — everything else falls through to the ordinary
    // instruction dispatch below with state left at zero, exactly as if a previous instruction had
    // copied no literals.
    var first = data[0];
    if (first == 17 && !(requireEnd && data.Length == 3 && data[1] == 0 && data[2] == 0)) {
      if (data.Length < 5)
        throw new InvalidDataException(
          "An LZO1X stream opens with the version marker (17) but is too short to carry one.");

      var version = data[1];
      if (version != 0)
        throw new NotSupportedException($"An LZO1X stream states bitstream version {version}. Only version 0 is read.");

      ip = 2;
    } else if (first is >= 18 and <= 21) {
      state = first - 17;
      ip = 1;
      _CopyLiterals(data, ref output, outputLength, ref ip, ref op, state);
    } else if (first >= 22) {
      var length = first - 17;
      ip = 1;
      _CopyLiterals(data, ref output, outputLength, ref ip, ref op, length);
      state = 4;
    }

    while (requireEnd || op < outputLength) {
      if (ip >= data.Length)
        throw new InvalidDataException(
          $"An LZO1X stream ran out of instructions {outputLength - op} byte(s) short of the picture it is coding.");

      var instruction = data[ip++];
      int length;
      int distance;

      if (instruction < 16) {
        if (state == 0) {
          length = 3 + _VariableLength(data, ref ip, instruction, 15);
          state = 4;
          _CopyLiterals(data, ref output, outputLength, ref ip, ref op, length);
          continue;
        }

        var d = (instruction >> 2) & 3;
        var s = instruction & 3;
        var h = _ReadByte(data, ref ip);
        if (state == 4) {
          length = 3;
          distance = (h << 2) + d + 2049;
        } else {
          length = 2;
          distance = (h << 2) + d + 1;
        }

        _CopyMatch(ref output, outputLength, ref op, distance, length);
        state = s;
        _CopyLiterals(data, ref output, outputLength, ref ip, ref op, state);
        continue;
      }

      if (instruction < 32) {
        var h = (instruction >> 3) & 1;
        length = 2 + _VariableLength(data, ref ip, instruction & 7, 7);
        var word = _ReadWord(data, ref ip);
        var d14 = word >> 2;
        var s = word & 3;

        distance = 16384 + (h << 14) + d14;
        if (distance == 16384) {
          if (requireEnd) {
            if (instruction != 17 || word != 0 || (ip != data.Length && !allowTrailing))
              throw new InvalidDataException("Invalid LZO1X end marker or trailing bytes.");
            return output.AsSpan(0, op).ToArray();
          }
          return output; // end of stream
        }

        _CopyMatch(ref output, outputLength, ref op, distance, length);
        state = s;
        _CopyLiterals(data, ref output, outputLength, ref ip, ref op, state);
        continue;
      }

      if (instruction < 64) {
        length = 2 + _VariableLength(data, ref ip, instruction & 0x1F, 31);
        var word = _ReadWord(data, ref ip);
        var d14 = word >> 2;
        var s = word & 3;

        distance = d14 + 1;
        _CopyMatch(ref output, outputLength, ref op, distance, length);
        state = s;
        _CopyLiterals(data, ref output, outputLength, ref ip, ref op, state);
        continue;
      }

      if (instruction < 128) {
        var l = (instruction >> 5) & 1;
        var d = (instruction >> 2) & 7;
        var s = instruction & 3;
        var h = _ReadByte(data, ref ip);

        length = 3 + l;
        distance = (h << 3) + d + 1;
        _CopyMatch(ref output, outputLength, ref op, distance, length);
        state = s;
        _CopyLiterals(data, ref output, outputLength, ref ip, ref op, state);
        continue;
      }

      {
        var l = (instruction >> 5) & 3;
        var d = (instruction >> 2) & 7;
        var s = instruction & 3;
        var h = _ReadByte(data, ref ip);

        length = 5 + l;
        distance = (h << 3) + d + 1;
        _CopyMatch(ref output, outputLength, ref op, distance, length);
        state = s;
        _CopyLiterals(data, ref output, outputLength, ref ip, ref op, state);
      }
    }

    return output;
  }

  /// <summary>
  /// The variable-length extension every opcode class with an <c>L</c> field falls back on when that
  /// field reads zero: a run of 255-valued zero bytes, each worth 255, ended by the first non-zero
  /// byte, which is added on top.
  /// </summary>
  private static int _VariableLength(ReadOnlySpan<byte> data, ref int ip, int l, int baseExtend) {
    if (l != 0)
      return l;

    var extra = baseExtend;
    while (true) {
      var b = _ReadByte(data, ref ip);
      if (b != 0) {
        if (extra > int.MaxValue - b)
          throw new InvalidDataException("LZO1X length overflows.");
        extra += b;
        return extra;
      }

      if (extra > int.MaxValue - 255)
        throw new InvalidDataException("LZO1X length overflows.");
      extra += 255;
    }
  }

  private static void _CopyLiterals(ReadOnlySpan<byte> data, ref byte[] output, int maximumLength, ref int ip, ref int op, int count) {
    if (count == 0)
      return;

    if (count < 0 || count > data.Length - ip || count > maximumLength - op)
      throw new InvalidDataException(
        $"An LZO1X stream names {count} literal byte(s) at compressed offset {ip} and only {data.Length - ip} remain.");

    _EnsureCapacity(ref output, maximumLength, op + count);
    data.Slice(ip, count).CopyTo(output.AsSpan(op, count));
    ip += count;
    op += count;
  }

  private static void _EnsureCapacity(ref byte[] output, int maximumLength, int required) {
    if (required <= output.Length)
      return;
    var capacity = (int)Math.Min(maximumLength, Math.Max(required, (long)output.Length * 2));
    Array.Resize(ref output, capacity);
  }

  private static byte _ReadByte(ReadOnlySpan<byte> data, ref int ip) {
    if (ip >= data.Length)
      throw new InvalidDataException("An LZO1X instruction names an extra byte that is not there.");

    return data[ip++];
  }

  private static int _ReadWord(ReadOnlySpan<byte> data, ref int ip) {
    if (ip + 1 >= data.Length)
      throw new InvalidDataException("An LZO1X instruction names a two-byte distance word that is not there.");

    var word = data[ip] | (data[ip + 1] << 8);
    ip += 2;
    return word;
  }

  /// <summary>Copies a back-reference, byte by byte so a distance shorter than the length repeats
  /// correctly rather than reading ahead of what has been written.</summary>
  private static void _CopyMatch(ref byte[] output, int maximumLength, ref int op, int distance, int length) {
    if (distance <= 0 || distance > op)
      throw new InvalidDataException(
        $"An LZO1X match at output offset {op} names a distance of {distance}, which reaches before the start of "
        + "the picture.");

    if (length < 0 || length > maximumLength - op)
      throw new InvalidDataException(
        $"An LZO1X match at output offset {op} of length {length} would write past the end of the {maximumLength}-byte picture.");

    _EnsureCapacity(ref output, maximumLength, op + length);
    var source = op - distance;
    for (var i = 0; i < length; ++i)
      output[op + i] = output[source + i];

    op += length;
  }
}
