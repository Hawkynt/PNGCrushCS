using System;
using System.IO;

namespace FileFormat.Codecs.IgCodec;

/// <summary>
/// FastLZ 0.1.0 block compression, levels 1 and 2 — converted from Ariya Hidayat's MIT-licensed
/// <c>fastlz.c</c> of June 2007 (see <c>THIRD-PARTY-NOTICE.FastLZ.txt</c>).
/// </summary>
/// <remarks>
/// A block is a sequence of instructions. The top three bits of an instruction byte are a match
/// length (biased by two), or zero for a run of up to 32 literals whose count minus one is the low
/// five bits; the low five bits of a match are the high part of its distance. Level 2 extends the
/// length with 255-continued bytes and adds a 16-bit far distance behind the escape distance byte
/// 255 with high part 31. The first byte's top three bits state the level (0 or 1), which a level-1
/// stream gets for free because it always begins with a literal run.
/// <para/>
/// The decompressor checks every read and write against its buffers, which the upstream "safe" mode
/// does only for writes.
/// </remarks>
internal static class FastLz {

  private const int _MAX_COPY = 32;
  private const int _MAX_LEN = 264;
  private const int _MAX_DISTANCE_LEVEL1 = 8192;
  private const int _MAX_DISTANCE = 8191;
  private const int _MAX_FAR_DISTANCE = 65535 + _MAX_DISTANCE - 1;
  private const int _HASH_LOG = 13;
  private const int _HASH_SIZE = 1 << _HASH_LOG;
  private const int _HASH_MASK = _HASH_SIZE - 1;

  /// <summary>The level a block states in the top three bits of its first byte (1 or 2; others are invalid).</summary>
  public static int LevelOf(ReadOnlySpan<byte> block) => block.IsEmpty ? 0 : (block[0] >> 5) + 1;

  /// <summary>The most bytes <see cref="Compress"/> can write for <paramref name="length"/> input bytes.</summary>
  public static int MaxCompressedLength(int length) => Math.Max(66, length + length / _MAX_COPY + 2);

  /// <summary>Decompresses one block into <paramref name="output"/>; returns the bytes written.</summary>
  /// <exception cref="InvalidDataException">The block is truncated, refers outside its output, or needs more room than given.</exception>
  public static int Decompress(ReadOnlySpan<byte> input, Span<byte> output) {
    if (input.IsEmpty)
      return 0;

    var level = LevelOf(input);
    if (level is not (1 or 2))
      throw new InvalidDataException($"FastLZ block states level {level}; only levels 1 and 2 exist.");

    var ip = 0;
    var op = 0;
    var control = input[ip++] & 31;

    while (true) {
      if (control >= 32) {
        var length = (control >> 5) - 1;
        var reference = op - ((control & 31) << 8);
        if (length == 6) {
          if (level == 1)
            length += _Next(input, ref ip);
          else {
            int code;
            do {
              code = _Next(input, ref ip);
              length += code;
            } while (code == 255);
          }
        }

        var low = _Next(input, ref ip);
        reference -= low;
        if (level == 2 && low == 255 && (control & 31) == 31) {
          var far = _Next(input, ref ip) << 8;
          far |= _Next(input, ref ip);
          reference = op - far - _MAX_DISTANCE;
        }

        length += 3;
        if (length > output.Length - op)
          throw new InvalidDataException("FastLZ match runs past the end of the output.");
        // The reference is biased by one: distance zero is the byte just written.
        var from = reference - 1;
        if (from < 0)
          throw new InvalidDataException("FastLZ match refers to data before the start of the output.");

        for (var i = 0; i < length; ++i)
          output[op++] = output[from + i];
      } else {
        var count = control + 1;
        if (count > output.Length - op)
          throw new InvalidDataException("FastLZ literal run overflows the output.");
        if (count > input.Length - ip)
          throw new InvalidDataException("FastLZ literal run is truncated.");
        input.Slice(ip, count).CopyTo(output[op..]);
        ip += count;
        op += count;
      }

      if (ip >= input.Length)
        return op;
      control = input[ip++];
    }
  }

  private static int _Next(ReadOnlySpan<byte> input, ref int ip) {
    if (ip >= input.Length)
      throw new InvalidDataException("FastLZ match instruction is truncated.");
    return input[ip++];
  }

  private static int _Hash(ReadOnlySpan<byte> data, int p) {
    var v = data[p] | data[p + 1] << 8;
    v ^= (data[p + 1] | data[p + 2] << 8) ^ (v >> (16 - _HASH_LOG));
    return v & _HASH_MASK;
  }

  /// <summary>Compresses <paramref name="input"/> at level 1 or 2 into <paramref name="output"/>, byte-identical to upstream.</summary>
  /// <returns>The bytes written; <paramref name="output"/> needs <see cref="MaxCompressedLength"/> bytes.</returns>
  public static int Compress(ReadOnlySpan<byte> input, Span<byte> output, int level) {
    if (level is not (1 or 2))
      throw new ArgumentOutOfRangeException(nameof(level), level, "FastLZ has levels 1 and 2.");

    var length = input.Length;
    var op = 0;
    if (length < 4) {
      if (length == 0)
        return 0;
      output[op++] = (byte)(length - 1);
      input.CopyTo(output[op..]);
      return length + 1;
    }

    var ipBound = length - 2;
    var ipLimit = length - 12;
    var table = new int[_HASH_SIZE];
    var ip = 0;

    var copy = 2;
    output[op++] = _MAX_COPY - 1;
    output[op++] = input[ip++];
    output[op++] = input[ip++];

    while (ip < ipLimit) {
      var len = 3;
      var anchor = ip;
      int reference;
      int distance;
      var matched = false;

      if (level == 2 && input[ip] == input[ip - 1] && input[ip - 1] == input[ip + 1] && input[ip] == input[ip + 2]) {
        // A run: the two bytes before and after the current one repeat it.
        distance = 1;
        ip += 3;
        reference = anchor + 2;
        matched = true;
      } else {
        var hash = _Hash(input, ip);
        reference = table[hash];
        distance = anchor - reference;
        table[hash] = anchor;

        var maximum = level == 1 ? _MAX_DISTANCE_LEVEL1 : _MAX_FAR_DISTANCE;
        if (distance != 0 && distance < maximum
            && input[reference] == input[ip] && input[reference + 1] == input[ip + 1] && input[reference + 2] == input[ip + 2]) {
          reference += 3;
          ip += 3;
          matched = true;
          // A far match must be at least five bytes long to pay for its longer code.
          if (level == 2 && distance >= _MAX_DISTANCE) {
            if (input[ip] != input[reference] || input[ip + 1] != input[reference + 1]) {
              matched = false;
            } else {
              ip += 2;
              reference += 2;
              len += 2;
            }
          }
        }
      }

      if (!matched) {
        output[op++] = input[anchor++];
        ip = anchor;
        if (++copy == _MAX_COPY) {
          copy = 0;
          output[op++] = _MAX_COPY - 1;
        }
        continue;
      }

      ip = anchor + len;
      --distance;
      if (distance == 0) {
        var run = input[ip - 1];
        while (ip < ipBound) {
          if (input[reference++] != run)
            break;
          ++ip;
        }
      } else {
        // The upstream loop compares and advances both pointers even on the mismatching byte.
        while (true) {
          var stop = false;
          for (var i = 0; i < 8; ++i)
            if (input[reference++] != input[ip++]) {
              stop = true;
              break;
            }
          if (stop)
            break;
          while (ip < ipBound)
            if (input[reference++] != input[ip++])
              break;
          break;
        }
      }

      if (copy != 0)
        output[op - copy - 1] = (byte)(copy - 1);
      else
        --op;
      copy = 0;

      ip -= 3;
      len = ip - anchor;

      if (level == 2) {
        if (distance < _MAX_DISTANCE) {
          if (len < 7) {
            output[op++] = (byte)((len << 5) + (distance >> 8));
            output[op++] = (byte)distance;
          } else {
            output[op++] = (byte)((7 << 5) + (distance >> 8));
            for (len -= 7; len >= 255; len -= 255)
              output[op++] = 255;
            output[op++] = (byte)len;
            output[op++] = (byte)distance;
          }
        } else {
          distance -= _MAX_DISTANCE;
          if (len < 7)
            output[op++] = (byte)((len << 5) + 31);
          else {
            output[op++] = (7 << 5) + 31;
            for (len -= 7; len >= 255; len -= 255)
              output[op++] = 255;
            output[op++] = (byte)len;
          }
          output[op++] = 255;
          output[op++] = (byte)(distance >> 8);
          output[op++] = (byte)distance;
        }
      } else {
        while (len > _MAX_LEN - 2) {
          output[op++] = (byte)((7 << 5) + (distance >> 8));
          output[op++] = _MAX_LEN - 2 - 7 - 2;
          output[op++] = (byte)distance;
          len -= _MAX_LEN - 2;
        }
        if (len < 7) {
          output[op++] = (byte)((len << 5) + (distance >> 8));
          output[op++] = (byte)distance;
        } else {
          output[op++] = (byte)((7 << 5) + (distance >> 8));
          output[op++] = (byte)(len - 7);
          output[op++] = (byte)distance;
        }
      }

      // Hash the two positions at the end of the match, then assume literals follow.
      table[_Hash(input, ip)] = ip;
      ++ip;
      table[_Hash(input, ip)] = ip;
      ++ip;
      output[op++] = _MAX_COPY - 1;
    }

    while (ip <= ipBound + 1) {
      output[op++] = input[ip++];
      if (++copy == _MAX_COPY) {
        copy = 0;
        output[op++] = _MAX_COPY - 1;
      }
    }

    if (copy != 0)
      output[op - copy - 1] = (byte)(copy - 1);
    else
      --op;

    if (level == 2)
      output[0] |= 1 << 5;
    return op;
  }
}
