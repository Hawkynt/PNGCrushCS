using System;
using System.IO;

namespace FileFormat.Vividas;

/// <summary>The XOR obfuscation of Vividas VIV files: key derivation and the keystream.</summary>
/// <remarks>
/// Adapted from FFmpeg libavformat/vividas.c (LGPL-2.1-or-later). A 32-bit key is spread over a
/// 187-byte block, one bit in each of 32 chosen bytes. The keystream is a run of little-endian 32-bit
/// words, the <c>n</c>-th of which is the key times <c>n</c> (counting from one): the file's track header
/// and track index share one run, and every sample block starts a run of its own. FFmpeg's aligned and
/// tail cases of <c>decode_block</c> are exactly this byte-wise view of the same run.
/// </remarks>
internal static class VividasCipher {

  internal const int KeyBlockSize = 187;

  /// <summary>The byte of the key block that holds each key bit (copied from FFmpeg's <c>keybits</c>).</summary>
  private static readonly byte[] _KeyBits = [
    20, 52, 111, 10, 27, 71, 142, 53,
    82, 138, 1, 78, 86, 121, 183, 85,
    105, 152, 39, 140, 172, 11, 64, 144,
    155, 6, 71, 163, 186, 49, 126, 43,
  ];

  /// <summary>Reads the key out of a 187-byte key block.</summary>
  public static uint DecodeKey(ReadOnlySpan<byte> block) {
    if (block.Length < KeyBlockSize)
      throw new InvalidDataException($"A Vividas key block is {KeyBlockSize} bytes; {block.Length} remain.");

    uint key = 0;
    for (var i = 0; i < 32; ++i)
      key |= (uint)((block[_KeyBits[i]] >> ((i * 5 + 3) & 7)) & 1) << i;
    return key;
  }

  /// <summary>Plants <paramref name="key"/> into a key block whose other bits are left as they are.</summary>
  public static void EncodeKey(Span<byte> block, uint key) {
    if (block.Length < KeyBlockSize)
      throw new ArgumentException($"A Vividas key block is {KeyBlockSize} bytes.", nameof(block));

    for (var i = 0; i < 32; ++i) {
      var shift = (i * 5 + 3) & 7;
      var mask = (byte)(1 << shift);
      if (((key >> i) & 1) != 0)
        block[_KeyBits[i]] |= mask;
      else
        block[_KeyBits[i]] &= (byte)~mask;
    }
  }

  /// <summary>XORs <paramref name="data"/> in place with the keystream of <paramref name="key"/>, starting at byte <paramref name="position"/> of the run.</summary>
  /// <returns>The run position after the data.</returns>
  public static long Apply(Span<byte> data, uint key, long position) {
    for (var i = 0; i < data.Length; ++i, ++position) {
      var word = unchecked(key * (uint)(position / 4 + 1));
      data[i] ^= (byte)(word >> (int)(8 * (position & 3)));
    }

    return position;
  }

  /// <summary>Reads a Vividas variable-length number (seven bits a byte, most significant first, high bit = more).</summary>
  public static bool TryReadVarlen(ReadOnlySpan<byte> data, ref int at, out long value) {
    value = 0;
    for (var count = 0; ; ++count) {
      if (at >= data.Length || count >= 9)
        return false;
      var b = data[at++];
      value = (value << 7) | (uint)(b & 0x7F);
      if ((b & 0x80) == 0)
        return true;
    }
  }

  /// <summary>The bytes a variable-length number takes.</summary>
  public static int VarlenSize(long value) {
    var size = 1;
    while ((value >>= 7) != 0)
      ++size;
    return size;
  }

  /// <summary>Writes a variable-length number.</summary>
  public static void WriteVarlen(Stream output, long value) {
    var size = VarlenSize(value);
    for (var i = size - 1; i >= 0; --i)
      output.WriteByte((byte)((byte)((value >> (7 * i)) & 0x7F) | (i > 0 ? 0x80 : 0)));
  }

  /// <summary>
  /// The value of a length field that counts its own bytes plus <paramref name="rest"/> bytes after it.
  /// </summary>
  public static long SelfInclusive(long rest) {
    var total = rest + 1;
    while (VarlenSize(total) + rest != total)
      total = rest + VarlenSize(total);
    return total;
  }
}
