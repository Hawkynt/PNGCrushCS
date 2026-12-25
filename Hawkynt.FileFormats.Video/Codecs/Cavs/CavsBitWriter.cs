using System;

namespace FileFormat.Codecs.Cavs;

/// <summary>
/// A most-significant-bit-first writer, optionally inserting the Annex A marker that keeps coded
/// data from imitating a start code.
/// </summary>
/// <remarks>
/// With <see cref="PreventStartCodeEmulation"/> set, the writer inserts the two bits <c>10</c>
/// whenever it is six bits into a byte and the 22 bits before are all zero, which is the only place
/// a byte-aligned <c>00 00 0x</c> with <c>x</c> below 4 could otherwise form. The result is exactly
/// the byte-aligned <c>00 00 02</c> a decoder strips (GB/T 20090.2 Annex A). The zero count restarts
/// after every start code, because the decoder looks for the pattern only inside a unit's payload.
/// </remarks>
internal sealed class CavsBitWriter {

  private byte[] _buffer;
  private long _bitCount;
  private int _zeroRun;

  public CavsBitWriter(int capacity = 256) => this._buffer = new byte[Math.Max(16, capacity)];

  /// <summary>Whether Annex A markers are inserted.</summary>
  public bool PreventStartCodeEmulation { get; set; }

  /// <summary>Bits written so far.</summary>
  public long BitCount => this._bitCount;

  /// <summary>Whether the next bit starts a byte.</summary>
  public bool IsByteAligned => (this._bitCount & 7) == 0;

  /// <summary>Writes the low <paramref name="count"/> bits of <paramref name="value"/>, most significant first.</summary>
  public void WriteBits(int count, uint value) {
    for (var i = count - 1; i >= 0; --i)
      this.WriteBit((int)((value >> i) & 1));
  }

  /// <summary>Writes one bit.</summary>
  public void WriteBit(int bit) {
    if (this.PreventStartCodeEmulation && (this._bitCount & 7) == 6 && this._zeroRun >= 22) {
      this._Raw(1);
      this._Raw(0);
      this._zeroRun = 1;
    }

    this._Raw(bit);
    this._zeroRun = bit != 0 ? 0 : this._zeroRun + 1;
  }

  /// <summary>Writes an unsigned exp-Golomb code (ue(v)).</summary>
  public void WriteUnsignedGolomb(int value) {
    var codeNumber = (uint)value + 1;
    var length = 31 - System.Numerics.BitOperations.LeadingZeroCount(codeNumber);
    this.WriteBits(length, 0);
    this.WriteBits(length + 1, codeNumber);
  }

  /// <summary>Writes a signed exp-Golomb code (se(v)).</summary>
  public void WriteSignedGolomb(int value) => this.WriteUnsignedGolomb(value > 0 ? 2 * value - 1 : -2 * value);

  /// <summary>Writes a k-th order exp-Golomb code as the 2D-VLC reads it.</summary>
  public void WriteGolomb(int value, int order) {
    this.WriteUnsignedGolomb(value >> order);
    if (order > 0)
      this.WriteBits(order, (uint)(value & ((1 << order) - 1)));
  }

  /// <summary>Pads with zero bits to the next byte boundary, never inserting a marker.</summary>
  public void AlignWithZeros() {
    while ((this._bitCount & 7) != 0)
      this._Raw(0);
  }

  /// <summary>
  /// Ends a unit's data with the stuffing of clause 5.8.2.4: a one bit, then zeros to the byte boundary.
  /// </summary>
  public void WriteStuffing() {
    this.WriteBit(1);
    this.AlignWithZeros();
  }

  /// <summary>Writes a byte-aligned start code 00 00 01 <paramref name="code"/>.</summary>
  public void WriteStartCode(int code) {
    if (!this.IsByteAligned)
      throw new InvalidOperationException("A start code must begin on a byte boundary.");

    foreach (var b in (ReadOnlySpan<byte>)[0, 0, 1, (byte)code])
      for (var i = 7; i >= 0; --i)
        this._Raw((b >> i) & 1);
    this._zeroRun = 0;
  }

  /// <summary>The bytes written, the last one padded with zeros.</summary>
  public byte[] ToArray() => this._buffer.AsSpan(0, (int)((this._bitCount + 7) >> 3)).ToArray();

  private void _Raw(int bit) {
    var index = (int)(this._bitCount >> 3);
    if (index >= this._buffer.Length)
      Array.Resize(ref this._buffer, this._buffer.Length * 2);
    if (bit != 0)
      this._buffer[index] |= (byte)(0x80 >> (int)(this._bitCount & 7));
    ++this._bitCount;
  }
}
