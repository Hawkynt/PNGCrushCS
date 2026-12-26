using System;
using System.Buffers.Binary;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// A most-significant-bit-first reader over one unescaped VC-1 bitstream unit, with the end-of-data
/// behaviour of FFmpeg's checked bit reader: past the last bit every read returns zero bits and the
/// position keeps counting, so <see cref="BitsLeft"/> going negative is how an overread is noticed.
/// </summary>
/// <remarks>
/// The decoder keeps one of these in its state and switches it between the picture, field and slice
/// units of a frame, which is why it is a class rather than the span-based reader the intra-only path uses.
/// </remarks>
internal sealed class Vc1GetBits {

  private const int _PADDING = 16;

  private readonly byte[] _data;
  private readonly int _sizeInBits;
  private int _index;

  /// <summary>Reads <paramref name="data"/>, which is copied so that the caller's buffer can be reused.</summary>
  internal Vc1GetBits(ReadOnlySpan<byte> data) {
    this._data = new byte[data.Length + _PADDING];
    data.CopyTo(this._data);
    this._sizeInBits = data.Length * 8;
  }

  /// <summary>An empty reader, for a state that has not seen a picture yet.</summary>
  internal static Vc1GetBits Empty { get; } = new([]);

  /// <summary>How many bits the unit holds.</summary>
  internal int SizeInBits => this._sizeInBits;

  /// <summary>The unit's bytes, without the reader's padding.</summary>
  internal ReadOnlySpan<byte> Bytes => this._data.AsSpan(0, this._sizeInBits >> 3);

  /// <summary>How many bits have been consumed.</summary>
  internal int BitsCount => this._index;

  /// <summary>How many bits remain; negative once a read has run past the end.</summary>
  internal int BitsLeft => this._sizeInBits - this._index;

  private ulong _Window() {
    var byteIndex = this._index >> 3;
    if (byteIndex + 8 > this._data.Length)
      return 0;
    return BinaryPrimitives.ReadUInt64BigEndian(this._data.AsSpan(byteIndex)) << (this._index & 7);
  }

  /// <summary>Returns the next <paramref name="count"/> bits (at most 32) without consuming them.</summary>
  internal int ShowBits(int count) {
    if (count == 0)
      return 0;
    return (int)(uint)(this._Window() >> (64 - count));
  }

  /// <summary>Consumes <paramref name="count"/> bits.</summary>
  internal void SkipBits(int count) {
    var next = (long)this._index + count;
    // Like FFmpeg's checked reader, the position stops a little past the end instead of running away.
    this._index = (int)Math.Min(next, this._sizeInBits + 64L);
  }

  /// <summary>Reads <paramref name="count"/> bits (0 to 32) as an unsigned number.</summary>
  internal int GetBits(int count) {
    var value = this.ShowBits(count);
    this.SkipBits(count);
    return value;
  }

  /// <summary>Reads <paramref name="count"/> bits (0 to 32) as an unsigned number.</summary>
  internal uint GetBitsLong(int count) {
    var value = count == 0 ? 0u : (uint)(this._Window() >> (64 - count));
    this.SkipBits(count);
    return value;
  }

  /// <summary>Reads one bit.</summary>
  internal int GetBits1() => this.GetBits(1);

  /// <summary>Reads <paramref name="count"/> bits as a two's complement number.</summary>
  internal int GetSBits(int count) {
    var value = this.GetBits(count);
    return (value << (32 - count)) >> (32 - count);
  }

  /// <summary>The ternary code 0, 10, 11 read as 0, 1, 2.</summary>
  internal int Decode012() => this.GetBits1() == 0 ? 0 : this.GetBits1() + 1;

  /// <summary>The ternary code 1, 01, 00 read as 0, 1, 2.</summary>
  internal int Decode210() => this.GetBits1() != 0 ? 0 : 2 - this.GetBits1();

  /// <summary>
  /// Counts bits up to <paramref name="length"/> of them until one equals <paramref name="stop"/>, which is
  /// consumed too.
  /// </summary>
  internal int GetUnary(int stop, int length) {
    var i = 0;
    while (i < length && this.GetBits1() != stop)
      ++i;
    return i;
  }

  /// <summary>Reads one variable-length code and returns its symbol, or -1 for a code the table lacks.</summary>
  internal int GetVlc(Vc1Vlc table) => table.Read(this);

  /// <summary>Moves to the next byte boundary.</summary>
  internal void AlignToByte() {
    var rest = (-this._index) & 7;
    this.SkipBits(rest);
  }
}
