using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Brunsli;

/// <summary>Reads a section's bits least-significant first, as the Brunsli header sections are written.</summary>
/// <remarks>
/// Looking past the end yields zeros, which the prefix-code reader relies on when it peeks a full
/// table index near the end of a section; only bits actually consumed beyond the end make the
/// stream unhealthy.
/// </remarks>
internal sealed class BrunsliBitReader(byte[] data, int start, int length) {
  private long _bitPosition;

  /// <summary>Bytes touched so far, the last one possibly only in part.</summary>
  public int BytesConsumed => (int)((this._bitPosition + 7) >> 3);

  public bool IsHealthy => this._bitPosition <= 8L * length;

  public uint Peek(int count) {
    var byteIndex = this._bitPosition >> 3;
    ulong window = 0;
    for (var i = 0; i < 4; ++i) {
      var at = byteIndex + i;
      if (at < length)
        window |= (ulong)data[start + at] << (8 * i);
    }

    return (uint)(window >> (int)(this._bitPosition & 7)) & ~(uint.MaxValue << count);
  }

  public void Skip(int count) => this._bitPosition += count;

  public uint Read(int count) {
    var value = this.Peek(count);
    this._bitPosition += count;
    return value;
  }

  public bool ReadBit() => this.Read(1) != 0;

  /// <summary>Consumes the rest of the current byte, which must be zero bits.</summary>
  public bool FinishByte() {
    var padding = (int)((8 - (this._bitPosition & 7)) & 7);
    return this.Read(padding) == 0 && this.IsHealthy;
  }

  /// <summary>Reads 1..11 bits coding a number from 0 to 255.</summary>
  public int ReadVarLenUint8() {
    if (!this.ReadBit())
      return 0;

    var bits = (int)this.Read(3);
    return bits == 0 ? 1 : (int)this.Read(bits) + (1 << bits);
  }

  /// <summary>A number stored a bit at a time, each but the last after a continuation bit.</summary>
  public int ReadVarint(int maxBits) {
    var value = 0;
    for (var i = 0; i < maxBits; ++i) {
      if (i + 1 != maxBits && !this.ReadBit())
        break;

      value |= (int)this.Read(1) << i;
    }

    return value;
  }

  /// <summary>A number stored in chunks of <paramref name="chunkBits"/>, each after a continuation bit.</summary>
  public long ReadLimitedVarint(int chunkBits, int maxChunks) {
    long value = 0;
    for (var i = 0; i < maxChunks && this.ReadBit(); ++i)
      value |= (long)this.Read(chunkBits) << (i * chunkBits);

    return value;
  }
}

/// <summary>Writes bits least-significant first into a growing byte buffer (google/brunsli <c>Storage</c>).</summary>
internal sealed class BrunsliBitWriter {
  private byte[] _buffer = new byte[256];
  private long _bitPosition;

  public long BitPosition => this._bitPosition;
  public int BytesUsed => (int)((this._bitPosition + 7) >> 3);

  /// <summary>Appends the low <paramref name="count"/> bits of <paramref name="bits"/>; at most 56 at a time.</summary>
  public void Write(int count, ulong bits) {
    if (count == 0)
      return;

    this._EnsureCapacity(this._bitPosition + count);
    var at = (int)(this._bitPosition >> 3);
    var shift = (int)(this._bitPosition & 7);
    var value = this._buffer[at] | (bits & ((1UL << count) - 1)) << shift;
    for (var i = 0; 8 * i < shift + count; ++i)
      this._buffer[at + i] = (byte)(value >> 8 * i);

    this._bitPosition += count;
  }

  public void Write(int count, int bits) => this.Write(count, (ulong)(uint)bits);

  public void JumpToByteBoundary() {
    var used = (int)(this._bitPosition & 7);
    if (used > 0)
      this.Write(8 - used, 0);
  }

  public void AppendBytes(ReadOnlySpan<byte> bytes) {
    if ((this._bitPosition & 7) != 0)
      throw new InvalidOperationException("Bytes are only appended at a byte boundary.");

    this._EnsureCapacity(this._bitPosition + 8L * bytes.Length);
    bytes.CopyTo(this._buffer.AsSpan((int)(this._bitPosition >> 3)));
    this._bitPosition += 8L * bytes.Length;
  }

  public byte[] ToArray() => this._buffer.AsSpan(0, this.BytesUsed).ToArray();

  private void _EnsureCapacity(long bits) {
    var bytes = (bits + 7 >> 3) + 1;
    if (bytes <= this._buffer.Length)
      return;

    Array.Resize(ref this._buffer, (int)Math.Max(bytes, 2L * this._buffer.Length));
  }
}

/// <summary>Hands out the little-endian 16-bit words of a DC or AC section to the three sub-decoders that share them.</summary>
internal sealed class BrunsliWordSource(byte[] data, int start, int length) {
  private int _position;

  /// <summary>Whether a word past the end was asked for.</summary>
  public bool Overrun { get; private set; }

  public int Position => this._position;

  public uint NextWord() {
    uint value = 0;
    if (this._position + 1 < length)
      value = (uint)(data[start + this._position] | data[start + this._position + 1] << 8);
    else
      this.Overrun = true;

    this._position += 2;
    return value;
  }
}

/// <summary>Raw bits interleaved into the word stream, 16 at a time (google/brunsli <c>BitSource</c>).</summary>
internal struct BrunsliBitSource {
  private uint _value;
  private int _bitPosition;

  public void Init(BrunsliWordSource input) {
    this._value = input.NextWord();
    this._bitPosition = 0;
  }

  public uint ReadBits(int count, BrunsliWordSource input) {
    if (this._bitPosition + count > 16)
      this._value |= input.NextWord() << 16;

    var result = (this._value >> this._bitPosition) & ((1u << count) - 1);
    this._bitPosition += count;
    if (this._bitPosition > 16) {
      this._bitPosition -= 16;
      this._value >>= 16;
    }

    return result;
  }

  /// <summary>Whether the unused bits of the last word are all zero.</summary>
  public readonly bool Finish() => ((this._value >> this._bitPosition) & ((1u << (16 - this._bitPosition)) - 1)) == 0;
}

/// <summary>The binary arithmetic decoder of the coefficient sections.</summary>
internal struct BrunsliArithmeticDecoder {
  private uint _low;
  private uint _high;
  private uint _value;

  public void Init(BrunsliWordSource input) {
    this._low = 0;
    this._high = uint.MaxValue;
    this._value = input.NextWord();
    this._value = this._value << 16 | input.NextWord();
  }

  /// <summary>Reads a bit that is zero with probability <paramref name="probability"/>/256.</summary>
  public int ReadBit(int probability, BrunsliWordSource input) {
    var split = this._low + (uint)((ulong)(this._high - this._low) * (uint)probability >> 8);
    int bit;
    if (this._value > split) {
      this._low = split + 1;
      bit = 1;
    } else {
      this._high = split;
      bit = 0;
    }

    if (((this._low ^ this._high) >> 16) == 0) {
      this._value = this._value << 16 | input.NextWord();
      this._low <<= 16;
      this._high = this._high << 16 | 0xFFFF;
    }

    return bit;
  }

  /// <summary>Reads a bit and adapts its probability to it.</summary>
  public int ReadBit(ref BrunsliProbability probability, BrunsliWordSource input) {
    var bit = this.ReadBit(probability.Value, input);
    probability.Add(bit);
    return bit;
  }
}

/// <summary>The rANS decoder of the coefficient sections; its final state doubles as a checksum.</summary>
internal struct BrunsliAnsDecoder {
  public const int LogTableSize = 10;
  public const int TableSize = 1 << LogTableSize;
  public const uint Signature = 0x13;

  private uint _state;

  public void Init(BrunsliWordSource input) {
    this._state = input.NextWord();
    this._state = this._state << 16 | input.NextWord();
  }

  public int ReadSymbol(BrunsliAnsTable table, BrunsliWordSource input) {
    var entry = table.Entries[this._state & (TableSize - 1)];
    this._state = (entry >> 16 & 0x7FF) * (this._state >> LogTableSize) + (entry & 0xFFFF);
    if (this._state < 1 << 16)
      this._state = this._state << 16 | input.NextWord();

    return (int)(entry >> 27);
  }

  public readonly bool CheckSignature() => this._state == Signature << 16;
}

/// <summary>One ANS decoding table: symbol, frequency and offset packed per slot.</summary>
internal sealed class BrunsliAnsTable {

  /// <summary>Symbol in bits 27..31, frequency in bits 16..26, offset in bits 0..15.</summary>
  public readonly uint[] Entries = new uint[BrunsliAnsDecoder.TableSize];

  /// <summary>Lays out the slots; false when the counts do not fill the table exactly.</summary>
  public bool Init(IReadOnlyList<int> counts) {
    var position = 0;
    for (var symbol = 0; symbol < counts.Count; ++symbol)
    for (var j = 0; j < counts[symbol]; ++j, ++position) {
      if (position >= BrunsliAnsDecoder.TableSize)
        return false;

      this.Entries[position] = (uint)symbol << 27 | (uint)counts[symbol] << 16 | (uint)j;
    }

    return position == BrunsliAnsDecoder.TableSize;
  }
}

/// <summary>Thrown for a stream that is not valid Brunsli; carries a short reason.</summary>
internal static class BrunsliError {
  public static InvalidDataException Invalid(string reason) => new($"Invalid Brunsli stream: {reason}.");
}
