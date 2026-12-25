using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>Reads a RealVideo 3 or 4 slice: most significant bit first, no escaping.</summary>
/// <remarks>
/// Reading past the end yields zero bits, as FFmpeg's reader does over its zeroed padding. Whether
/// that happened is reported by <see cref="BitsLeft"/> going negative, which is how the slice
/// decoder tells a slice that ran out of data from one that is finished.
/// </remarks>
internal ref struct Rv34BitReader {

  private readonly ReadOnlySpan<byte> _data;
  private int _position;

  internal Rv34BitReader(ReadOnlySpan<byte> data) {
    this._data = data;
    this._position = 0;
  }

  /// <summary>The bit the next read takes, counted from the first bit of the slice.</summary>
  internal readonly int Position => this._position;

  /// <summary>How many bits remain; negative once the reader has gone past the end.</summary>
  internal readonly int BitsLeft => (this._data.Length << 3) - this._position;

  /// <summary>Returns the next <paramref name="count"/> bits (at most 25) without consuming them.</summary>
  internal readonly int Peek(int count) {
    if (count == 0)
      return 0;

    var at = this._position >> 3;
    uint window = 0;
    for (var i = 0; i < 4; ++i) {
      window <<= 8;
      if (at + i < this._data.Length && at + i >= 0)
        window |= this._data[at + i];
    }

    window <<= this._position & 7;
    return (int)(window >> (32 - count));
  }

  internal int Read(int count) {
    var value = this.Peek(count);
    this._position += count;
    return value;
  }

  internal int ReadBit() => this.Read(1);

  internal void Skip(int count) => this._position += count;

  /// <summary>
  /// Reads an interleaved Exp-Golomb code: after an implied leading one, every further bit of the
  /// value is preceded by a zero, and a one ends the code.
  /// </summary>
  /// <returns>The coded value, or -1 when the code is longer than a 32-bit value can hold.</returns>
  internal int ReadInterleavedUnsigned() {
    uint value = 1;
    var pairs = 0;
    while (this.ReadBit() == 0) {
      if (++pairs > 31 || this.BitsLeft < 0)
        return -1;
      value = (value << 1) | (uint)this.ReadBit();
    }

    return (int)(value - 1);
  }

  /// <summary>Reads an interleaved Exp-Golomb code and maps it to a signed value: 1, -1, 2, -2, ...</summary>
  /// <returns>The value, or <see cref="int.MinValue"/> for an over-long code.</returns>
  internal int ReadInterleavedSigned() {
    var code = this.ReadInterleavedUnsigned();
    if (code < 0)
      return int.MinValue;

    return (code & 1) != 0 ? (code + 1) >> 1 : -(code >> 1);
  }

  /// <summary>Reads one code of <paramref name="vlc"/>.</summary>
  /// <returns>The symbol, or -1 when the bits match no code of the table.</returns>
  internal int ReadVlc(Rv34Vlc vlc) => vlc.Decode(ref this);
}
