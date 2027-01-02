using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Xan;

/// <summary>The byte packing of Origin's Xan pictures: repeats from up to 128 KiB back, each with up to three new bytes before it.</summary>
/// <remarks>Unpacking is converted from FFmpeg's <c>libavcodec/xan.c</c> (LGPL-2.1-or-later); packing is new.</remarks>
internal static class XanPacking {

  private const int _LONGEST_LITERALS = 112;
  private const int _LONGEST_REPEAT = 1028;
  private const int _FARTHEST = 1 << 17;
  private const int _HASH_BITS = 15;
  private const int _CANDIDATES = 48;

  /// <summary>Unpacks up to <paramref name="limit"/> bytes.</summary>
  public static byte[] Unpack(ReadOnlySpan<byte> source, int limit) {
    // No byte stands for more than 1028 / 4 others, so damage cannot ask for more memory than that.
    var target = new byte[Math.Min(limit, source.Length * 257L)];
    var (at, filled) = (0, 0);
    while (filled < target.Length && at < source.Length) {
      var code = source[at++];
      int literals, distance = 0, repeat = 0;
      switch (code) {
        case < 0x80:
          _Need(source, at, 1);
          literals = code & 3;
          distance = ((code & 0x60) << 3 | source[at++]) + 1;
          repeat = (code >> 2 & 7) + 3;
          break;

        case < 0xC0:
          _Need(source, at, 2);
          literals = source[at] >> 6;
          distance = (BinaryPrimitives.ReadUInt16BigEndian(source[at..]) & 0x3FFF) + 1;
          repeat = (code & 0x3F) + 4;
          at += 2;
          break;

        case < 0xE0:
          _Need(source, at, 3);
          literals = code & 3;
          distance = ((code & 0x10) << 12 | BinaryPrimitives.ReadUInt16BigEndian(source[at..])) + 1;
          repeat = ((code & 0x0C) << 6 | source[at + 2]) + 5;
          at += 3;
          break;

        case < 0xFC:
          literals = ((code & 0x1F) + 1) * 4;
          break;

        default:
          literals = code & 3;
          break;
      }

      _Need(source, at, literals);
      if (literals + repeat > target.Length - filled || distance > filled + literals)
        throw new InvalidDataException("Packed Xan colors go past their end or repeat what is not there.");

      source.Slice(at, literals).CopyTo(target.AsSpan(filled));
      at += literals;
      filled += literals;
      for (var end = filled + repeat; filled < end; ++filled)
        target[filled] = target[filled - distance];

      if (code >= 0xFC)
        break;
    }

    return target[..filled];
  }

  /// <summary>Packs all of <paramref name="source"/>.</summary>
  public static byte[] Pack(ReadOnlySpan<byte> source) {
    using var output = new MemoryStream(source.Length / 2 + 16);
    var heads = new int[1 << _HASH_BITS];
    Array.Fill(heads, -1);
    var earlier = new int[source.Length];
    var (at, start) = (0, 0);
    var next = _Find(source, 0, heads, earlier);
    while (at < source.Length) {
      var found = next;
      _Insert(source, at, heads, earlier);
      next = at + 1 < source.Length ? _Find(source, at + 1, heads, earlier) : default;
      if (found.Gain <= 0 || next.Gain > found.Gain) {
        ++at;
        continue;
      }

      start = _WriteBlocks(output, source, start, at);
      _WriteRepeat(output, source[start..at], found.Distance, found.Length);
      for (var i = at + 1; i < at + found.Length; ++i)
        _Insert(source, i, heads, earlier);

      start = at += found.Length;
      next = at < source.Length ? _Find(source, at, heads, earlier) : default;
    }

    start = _WriteBlocks(output, source, start, source.Length);
    output.WriteByte((byte)(0xFC | source.Length - start));
    output.Write(source[start..]);
    return output.ToArray();
  }

  private readonly record struct Repeat(int Distance, int Length, int Gain);

  private static Repeat _Find(ReadOnlySpan<byte> source, int at, int[] heads, int[] earlier) {
    if (at + 3 > source.Length)
      return default;

    var best = default(Repeat);
    var rest = source[at..Math.Min(source.Length, at + _LONGEST_REPEAT)];
    for (var (from, tries) = (heads[_Hash(source, at)], _CANDIDATES); from >= 0 && at - from <= _FARTHEST && tries > 0; from = earlier[from], --tries) {
      var length = source[from..].CommonPrefixLength(rest);
      var distance = at - from;
      var gain = length - _Cost(distance, length);
      if (gain > best.Gain)
        best = new(distance, length, gain);
      if (length == rest.Length)
        break;
    }

    return best;
  }

  /// <summary>The bytes a repeat takes, or so many that it never pays where no form can say it.</summary>
  private static int _Cost(int distance, int length) => length switch {
    >= 3 and <= 10 when distance <= 1 << 10 => 2,
    >= 4 and <= 67 when distance <= 1 << 14 => 3,
    >= 5 => 4,
    _ => length,
  };

  private static void _Insert(ReadOnlySpan<byte> source, int at, int[] heads, int[] earlier) {
    if (at + 3 > source.Length)
      return;

    ref var head = ref heads[_Hash(source, at)];
    earlier[at] = head;
    head = at;
  }

  private static int _Hash(ReadOnlySpan<byte> source, int at)
    => (int)((uint)(source[at] | source[at + 1] << 8 | source[at + 2] << 16) * 2654435761u >> 32 - _HASH_BITS);

  /// <summary>Writes new bytes in blocks of four and more until at most three are left, and returns where those begin.</summary>
  private static int _WriteBlocks(MemoryStream output, ReadOnlySpan<byte> source, int start, int end) {
    while (end - start >= 4) {
      var length = Math.Min(end - start, _LONGEST_LITERALS) & ~3;
      output.WriteByte((byte)(0xE0 | length / 4 - 1));
      output.Write(source.Slice(start, length));
      start += length;
    }

    return start;
  }

  private static void _WriteRepeat(MemoryStream output, ReadOnlySpan<byte> literals, int distance, int length) {
    var (back, count) = (distance - 1, literals.Length);
    Span<byte> code = stackalloc byte[4];
    switch (_Cost(distance, length)) {
      case 2:
        code[0] = (byte)(back >> 3 & 0x60 | length - 3 << 2 | count);
        code[1] = (byte)back;
        code = code[..2];
        break;

      case 3:
        code[0] = (byte)(0x80 | length - 4);
        BinaryPrimitives.WriteUInt16BigEndian(code[1..], (ushort)(count << 14 | back));
        code = code[..3];
        break;

      default:
        code[0] = (byte)(0xC0 | back >> 12 & 0x10 | length - 5 >> 6 & 0x0C | count);
        BinaryPrimitives.WriteUInt16BigEndian(code[1..], (ushort)back);
        code[3] = (byte)(length - 5);
        break;
    }

    output.Write(code);
    output.Write(literals);
  }

  private static void _Need(ReadOnlySpan<byte> source, int at, int count) {
    if (source.Length - at < count)
      throw new InvalidDataException("Packed Xan colors end early.");
  }
}
