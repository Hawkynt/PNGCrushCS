using System;

namespace FileFormat.Codecs.Dirac;

/// <summary>Writes Dirac / VC-2 syntax most significant bit first; the counterpart of <see cref="DiracBitReader"/>.</summary>
internal sealed class DiracBitWriter {

  private byte[] _buffer = new byte[256];
  private long _bits;

  /// <summary>Bits written so far.</summary>
  internal long BitCount => this._bits;

  /// <summary>Whole bytes the data occupies, a final partial byte included.</summary>
  internal int ByteCount => (int)((this._bits + 7) >> 3);

  internal void WriteBit(int bit) {
    var index = (int)(this._bits >> 3);
    if (index >= this._buffer.Length)
      Array.Resize(ref this._buffer, this._buffer.Length * 2);
    if (bit != 0)
      this._buffer[index] |= (byte)(0x80 >> (int)(this._bits & 7));
    ++this._bits;
  }

  internal void WriteBool(bool value) => this.WriteBit(value ? 1 : 0);

  internal void WriteBits(uint value, int count) {
    for (var i = count - 1; i >= 0; --i)
      this.WriteBit((int)(value >> i) & 1);
  }

  /// <summary>ST 2042-1 A.4.3: the interleaved exp-Golomb code of an unsigned value.</summary>
  internal void WriteUInt(uint value) {
    var coded = (ulong)value + 1;
    var top = 63 - System.Numerics.BitOperations.LeadingZeroCount(coded);
    for (var i = top - 1; i >= 0; --i) {
      this.WriteBit(0);
      this.WriteBit((int)(coded >> i) & 1);
    }

    this.WriteBit(1);
  }

  /// <summary>ST 2042-1 A.4.4: a magnitude, then a sign bit (one for negative) when it is not zero.</summary>
  internal void WriteSInt(int value) {
    var magnitude = value < 0 ? (uint)-(long)value : (uint)value;
    this.WriteUInt(magnitude);
    if (value != 0)
      this.WriteBit(value < 0 ? 1 : 0);
  }

  /// <summary>Bits the interleaved exp-Golomb code of <paramref name="value"/> takes.</summary>
  internal static int UIntLength(uint value) => 2 * (63 - System.Numerics.BitOperations.LeadingZeroCount((ulong)value + 1)) + 1;

  /// <summary>Bits the signed code of <paramref name="value"/> takes.</summary>
  internal static int SIntLength(int value) => value == 0 ? 1 : UIntLength(value < 0 ? (uint)-(long)value : (uint)value) + 1;

  internal void ByteAlign() => this._bits = (this._bits + 7) & ~7L;

  internal void WriteBytes(ReadOnlySpan<byte> bytes) {
    this.ByteAlign();
    foreach (var value in bytes)
      this.WriteBits(value, 8);
  }

  /// <summary>Pads with one bits to <paramref name="bytes"/> bytes; ones read as zero-valued coefficients.</summary>
  internal void PadWithOnesTo(int bytes) {
    while (this._bits < (long)bytes * 8)
      this.WriteBit(1);
  }

  internal byte[] ToArray() {
    var result = new byte[this.ByteCount];
    Array.Copy(this._buffer, result, result.Length);
    return result;
  }
}
