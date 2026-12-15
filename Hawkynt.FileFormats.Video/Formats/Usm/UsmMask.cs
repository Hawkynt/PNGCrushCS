using System;

namespace FileFormat.Usm;

/// <summary>Common aligned-packet subset of the CRI USM 56-bit masking scheme.</summary>
internal sealed class UsmMask {
  private readonly byte[] _seed;
  private readonly byte[] _audio;

  internal UsmMask(ulong key) {
    if (key >= 1UL << 56)
      throw new ArgumentOutOfRangeException(nameof(key), "USM mask keys contain 56 bits.");
    static byte B(int n) => unchecked((byte)n);
    int K(int i) => (byte)(key >> (i * 8));
    int a = K(0), b = K(1), c = K(2), d = B(K(3) - 0x34), e = B(K(4) + 0xF9),
      f = K(5) ^ 0x13, g = B(K(6) + 0x61);
    int h = d ^ 0x10, j = B(e - 0x32), k = B(f + 0xED), l = g ^ 0xF3, n = B(h - b + c);
    this._seed = [
      B(a), B(b), B(c), B(d), B(e), B(f), B(g), B(~a),
      B(b + c), B(a + b + 1), B(~c), B(~b), B(a), B(b + c - d), B(~(b + c - d)), B(b - c),
      B(2 * c), B((2 * c) ^ ~a), B(~(b - c)), B(h), B(j), B(k), B(l), B(n),
      B(k + ~a), B(0x21 - h), B(j ^ n), B(2 * l), B(n + 0x44), B(d + e), B(f - l), B((d + e) ^ h),
    ];
    this._audio = new byte[32];
    for (var i = 0; i < this._audio.Length; ++i)
      this._audio[i] = (i & 1) == 0 ? B(~this._seed[i]) : "URUC"u8[(i / 2) % 4];
  }

  internal ReadOnlyMemory<byte> Video(ReadOnlyMemory<byte> packet, int padding) {
    if (packet.Length + padding < 0x240)
      return packet;
    if (packet.Length == 0x240 || padding != 0 || (packet.Length & 7) != 0)
      throw new NotSupportedException("USM video mask threshold, padding or partial-word variant is ambiguous.");
    var bytes = packet.ToArray();
    // Decode the independent feedback lanes of the later window before the earlier one.
    for (var lane = 0; lane < 32; ++lane) {
      var previous = 0;
      for (var i = 320 + lane; i < bytes.Length; i += 32) {
        bytes[i] ^= unchecked((byte)(~this._seed[lane] ^ previous));
        previous = bytes[i];
      }
      var state = this._seed[lane];
      for (var i = 64 + lane; i < 320; i += 32) {
        state ^= bytes[i + 256];
        bytes[i] ^= state;
      }
    }
    return bytes;
  }

  internal ReadOnlyMemory<byte> Audio(ReadOnlyMemory<byte> packet, int padding) {
    if (packet.Length + padding <= 320)
      return packet;
    if (padding != 0 || (packet.Length & 7) != 0)
      throw new NotSupportedException("USM ADX mask padding or partial-word variant is ambiguous.");
    var bytes = packet.ToArray();
    for (var i = 320; i < bytes.Length; ++i)
      bytes[i] ^= this._audio[i & 31];
    return bytes;
  }
}
