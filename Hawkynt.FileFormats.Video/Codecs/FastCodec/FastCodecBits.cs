using System;
using System.Buffers.Binary;

namespace FileFormat.Codecs;

/// <summary>
/// Reads FastCodec's bit stream: 32-bit little-endian words, each consumed from its most significant
/// bit down. Words past the end of the packet read as zero, as the vendor's prefetching reader
/// tolerates; <see cref="Position"/> tells the caller whether the stream ran past its end.
/// </summary>
internal ref struct FastCodecBitReader {

  private readonly ReadOnlySpan<byte> _data;
  private long _position;

  public FastCodecBitReader(ReadOnlySpan<byte> data) => this._data = data;

  /// <summary>Bits consumed so far.</summary>
  public readonly long Position => this._position;

  /// <summary>The next <paramref name="count"/> bits (0 to 32) without consuming them.</summary>
  public readonly uint Peek(int count) {
    if (count == 0)
      return 0;

    var word = this._position >> 5;
    var window = ((ulong)this._Word(word) << 32) | this._Word(word + 1);
    return (uint)((window << (int)(this._position & 31)) >> (64 - count));
  }

  public void Skip(int count) => this._position += count;

  /// <summary>Reads <paramref name="count"/> bits (0 to 32), most significant first.</summary>
  public uint Read(int count) {
    var value = this.Peek(count);
    this._position += count;
    return value;
  }

  private readonly uint _Word(long index) {
    var offset = index * 4;
    if (offset + 4 <= this._data.Length)
      return BinaryPrimitives.ReadUInt32LittleEndian(this._data[(int)offset..]);

    var word = 0u;
    for (var i = 0; i < 4 && offset + i < this._data.Length; ++i)
      word |= (uint)this._data[(int)offset + i] << (8 * i);

    return word;
  }
}

/// <summary>
/// Writes FastCodec's bit stream: fields packed most significant bit first into 32-bit words that are
/// stored little-endian.
/// </summary>
internal struct FastCodecBitWriter {

  private byte[] _buffer;
  private int _length;
  private ulong _pending;
  private int _pendingBits;

  public FastCodecBitWriter(int capacity) => this._buffer = new byte[Math.Max(capacity, 64)];

  /// <summary>Appends the low <paramref name="count"/> bits (0 to 32) of <paramref name="value"/>.</summary>
  public void Write(uint value, int count) {
    if (count == 0)
      return;

    this._pending = (this._pending << count) | (value & (uint.MaxValue >> (32 - count)));
    this._pendingBits += count;
    if (this._pendingBits < 32)
      return;

    this._pendingBits -= 32;
    this._Append((uint)(this._pending >> this._pendingBits));
    this._pending &= (1UL << this._pendingBits) - 1;
  }

  /// <summary>
  /// Flushes the pending bits left-aligned into one more word (written even when nothing is pending),
  /// then the four bytes the vendor counts into every packet's length without writing; they are zero
  /// here.
  /// </summary>
  public byte[] Finish() {
    this._Append(this._pendingBits == 0 ? 0u : (uint)(this._pending << (32 - this._pendingBits)));
    this._Append(0u);
    return this._buffer.AsSpan(0, this._length).ToArray();
  }

  private void _Append(uint word) {
    if (this._length + 4 > this._buffer.Length)
      Array.Resize(ref this._buffer, this._buffer.Length * 2);

    BinaryPrimitives.WriteUInt32LittleEndian(this._buffer.AsSpan(this._length), word);
    this._length += 4;
  }
}
