using System;

namespace FileFormat.Usm;

/// <summary>CRI USM 56-bit masking scheme with explicitly selected byte coverage.</summary>
internal sealed class UsmMask {
  private readonly byte[] _seed;
  private readonly byte[] _audio;

  internal UsmMask(ulong key) {
    if (key >= 1UL << 56)
      throw new ArgumentOutOfRangeException(nameof(key), "USM mask keys contain 56 bits.");
    static byte B(int n) => unchecked((byte)n);
    int K(int i) => unchecked((byte)(key >> (i * 8)));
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

  internal ReadOnlyMemory<byte> Video(ReadOnlyMemory<byte> packet, ReadOnlyMemory<byte> stored, UsmMaskLayout layout, bool encrypt = false) {
    var length = layout == UsmMaskLayout.PaddedWords ? stored.Length : packet.Length;
    if (layout == UsmMaskLayout.CommonAligned) {
      if (stored.Length < 576)
        return packet;
      if (length == 576 || stored.Length != length || (length & 7) != 0)
        throw new NotSupportedException("USM video mask layout is ambiguous; select a layout explicitly.");
    }
    var end = layout == UsmMaskLayout.PaddedWords ? length & ~7 : length;
    if (end < 576 || (layout == UsmMaskLayout.PaddedWords && end == 576))
      return packet;
    var bytes = (layout == UsmMaskLayout.PaddedWords ? stored : packet).ToArray();
    // The early window depends on later plaintext, so direction determines phase order.
    if (encrypt)
      this._Early(bytes);
    for (var lane = 0; lane < 32; ++lane) {
      var previous = 0;
      for (var i = 320 + lane; i < end; i += 32) {
        var before = bytes[i];
        bytes[i] ^= unchecked((byte)(~this._seed[lane] ^ previous));
        previous = encrypt ? before : bytes[i];
      }
    }
    if (!encrypt)
      this._Early(bytes);
    return bytes.AsMemory(0, packet.Length);
  }

  private void _Early(byte[] bytes) {
    for (var lane = 0; lane < 32; ++lane) {
      var state = this._seed[lane];
      for (var i = 64 + lane; i < 320; i += 32) {
        state ^= bytes[i + 256];
        bytes[i] ^= state;
      }
    }
  }

  internal ReadOnlyMemory<byte> Audio(ReadOnlyMemory<byte> packet, ReadOnlyMemory<byte> stored, UsmMaskLayout layout) {
    var length = layout == UsmMaskLayout.PaddedWords ? stored.Length : packet.Length;
    if (layout == UsmMaskLayout.CommonAligned) {
      if (stored.Length <= 320)
        return packet;
      if (stored.Length != length || (length & 7) != 0)
        throw new NotSupportedException("USM ADX mask layout is ambiguous; select a layout explicitly.");
    }
    var end = layout == UsmMaskLayout.PaddedWords ? length & ~7 : length;
    if (end <= 320)
      return packet;
    var bytes = (layout == UsmMaskLayout.PaddedWords ? stored : packet).ToArray();
    for (var i = 320; i < end; ++i)
      bytes[i] ^= this._audio[i & 31];
    return bytes.AsMemory(0, packet.Length);
  }
}
