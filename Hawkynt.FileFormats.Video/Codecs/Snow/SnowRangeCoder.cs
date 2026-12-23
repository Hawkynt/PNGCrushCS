using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Codecs.Snow;

/// <summary>
/// The state transition tables Snow's range coder moves its contexts along.
/// </summary>
/// <remarks>
/// Converted from <c>ff_build_rac_states</c> in FFmpeg's <c>libavcodec/rangecoder.c</c>, copyright (c)
/// 2004 Michael Niedermayer, LGPL-2.1-or-later. Snow does not transmit a table: both ends build it
/// from the adaptation factor <c>0.05 * 2^32</c> and the largest probability <c>256 - 8</c>, so the
/// arithmetic here — 64-bit, with FFmpeg's own rounding — is the table.
/// </remarks>
internal static class SnowStateTransitions {

  /// <summary>The adaptation factor both FFmpeg ends use: <c>0.05 * 2^32</c>, truncated.</summary>
  private const int _FACTOR = 214748364;

  /// <summary>The largest state a one-bit may move a context to.</summary>
  private const int _MAX_PROBABILITY = 256 - 8;

  internal static readonly byte[] Zero;
  internal static readonly byte[] One;

  static SnowStateTransitions() => (Zero, One) = _Build(_FACTOR, _MAX_PROBABILITY);

  private static (byte[] Zero, byte[] One) _Build(int factor, int maxProbability) {
    const long one = 1L << 32;
    var zeroState = new byte[256];
    var oneState = new byte[256];

    var lastP8 = 0;
    var p = one / 2;
    for (var i = 0; i < 128; ++i) {
      var p8 = (int)((256 * p + one / 2) >> 32);
      if (p8 <= lastP8)
        p8 = lastP8 + 1;
      if (lastP8 != 0 && lastP8 < 256 && p8 <= maxProbability)
        oneState[lastP8] = (byte)p8;

      p += ((one - p) * factor + one / 2) >> 32;
      lastP8 = p8;
    }

    for (var i = 256 - maxProbability; i <= maxProbability; ++i) {
      if (oneState[i] != 0)
        continue;

      p = (i * one + 128) >> 8;
      p += ((one - p) * factor + one / 2) >> 32;
      var p8 = (int)((256 * p + one / 2) >> 32);
      if (p8 <= i)
        p8 = i + 1;
      if (p8 > maxProbability)
        p8 = maxProbability;
      oneState[i] = (byte)p8;
    }

    for (var i = 1; i < 255; ++i)
      zeroState[i] = (byte)(256 - oneState[256 - i]);

    return (zeroState, oneState);
  }
}

/// <summary>
/// Reads bits and whole numbers out of a Snow packet's range-coded body.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/rangecoder.h</c> (<c>get_rac</c>, <c>refill</c>,
/// <c>ff_init_range_decoder</c>) and the <c>get_symbol</c> / <c>get_symbol2</c> readers of
/// <c>libavcodec/snowdec.c</c>, copyright (c) 2004 Michael Niedermayer, LGPL-2.1-or-later.
/// <para/>
/// A byte the packet does not have reads as nought, as it does from FFmpeg's zero padding, and the
/// read position stops at the end; the frame decoder asks <see cref="Exhausted"/> exactly where FFmpeg
/// compares its byte pointer with the end of the packet.
/// </remarks>
internal sealed class SnowRangeDecoder {

  private readonly byte[] _data;
  private int _position;
  private int _end;
  private int _low;
  private int _range;

  internal SnowRangeDecoder(byte[] data) {
    this._data = data;
    this._end = data.Length;
    this._range = 0xFF00;
    this._low = (this._Byte(0) << 8) | this._Byte(1);
    this._position = 2;
    if (this._low < 0xFF00)
      return;

    // A stream that opens on 0xFF00 or above is one FFmpeg treats as already spent.
    this._low = 0xFF00;
    this._end = this._position;
  }

  /// <summary>Whether the coder has consumed every byte of the packet, as FFmpeg judges it.</summary>
  internal bool Exhausted => this._position >= this._end;

  private int _Byte(int index) => index < this._data.Length ? this._data[index] : 0;

  /// <summary>Reads one bit against a state, and moves that state along.</summary>
  internal int Bit(byte[] states, int index) {
    var state = states[index];
    var split = this._range * state >> 8;
    this._range -= split;

    int bit;
    if (this._low < this._range) {
      states[index] = SnowStateTransitions.Zero[state];
      bit = 0;
    } else {
      this._low -= this._range;
      states[index] = SnowStateTransitions.One[state];
      this._range = split;
      bit = 1;
    }

    if (this._range < 0x100)
      this._Refill();

    return bit;
  }

  private void _Refill() {
    this._range <<= 8;
    this._low <<= 8;
    if (this._position < this._end)
      this._low += this._data[this._position++];
  }

  /// <summary>
  /// Reads a whole number from the thirty-two states at <paramref name="offset"/>: a zero flag, the
  /// exponent in unary over states 1 to 10, the mantissa over 22 to 31 and the sign over 11 to 21.
  /// </summary>
  internal int Symbol(byte[] states, int offset, bool signed) {
    if (this.Bit(states, offset) != 0)
      return 0;

    var exponent = 0;
    while (this.Bit(states, offset + 1 + Math.Min(exponent, 9)) != 0) {
      ++exponent;
      if (exponent > 31)
        throw new InvalidDataException("A Snow number states an exponent larger than any 32-bit value has.");
    }

    var magnitude = 1u;
    for (var i = exponent - 1; i >= 0; --i)
      magnitude += magnitude + (uint)this.Bit(states, offset + 22 + Math.Min(i, 9));

    var negative = signed && this.Bit(states, offset + 11 + Math.Min(exponent, 10)) != 0;
    return negative ? (int)(0u - magnitude) : (int)magnitude;
  }

  /// <summary>
  /// Reads an unsigned number in the coefficient coder's adaptive Golomb-like code, whose first
  /// unary step is worth <c>2^log2</c>.
  /// </summary>
  internal int Symbol2(byte[] states, int offset, int log2) {
    var step = log2 >= 0 ? 1 << log2 : 1;
    var value = 0;

    while (log2 < 28 && this.Bit(states, offset + 4 + log2) != 0) {
      value += step;
      ++log2;
      if (log2 > 0)
        step += step;
    }

    for (var i = log2 - 1; i >= 0; --i)
      value += this.Bit(states, offset + 31 - i) << i;

    return value;
  }
}

/// <summary>
/// Writes bits and whole numbers into a Snow packet's range-coded body.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/rangecoder.h</c> and <c>rangecoder.c</c>
/// (<c>put_rac</c>, <c>renorm_encoder</c>, <c>ff_rac_terminate</c>) and the <c>put_symbol</c> /
/// <c>put_symbol2</c> writers of <c>libavcodec/snowenc.c</c>, copyright (c) 2004 Michael Niedermayer,
/// LGPL-2.1-or-later. Termination is FFmpeg's version 0: the decoder is told the packet length by
/// the container, so the last byte held back for a possible carry is never written.
/// </remarks>
internal sealed class SnowRangeEncoder {

  private byte[] _bytes = new byte[4096];
  private int _length;
  private int _low;
  private int _range = 0xFF00;
  private int _outstandingCount;
  private int _outstandingByte = -1;

  /// <summary>
  /// How many bytes a decoder has taken by the time it has read what was written so far: the two it
  /// starts with and one per renormalisation, which both ends make at the same points.
  /// </summary>
  internal int DecoderPosition { get; private set; } = 2;

  /// <summary>Writes one bit against a state, and moves that state along.</summary>
  internal void Bit(byte[] states, int index, int bit) {
    var state = states[index];
    var split = this._range * state >> 8;

    if (bit == 0) {
      this._range -= split;
      states[index] = SnowStateTransitions.Zero[state];
    } else {
      this._low += this._range - split;
      this._range = split;
      states[index] = SnowStateTransitions.One[state];
    }

    if (this._range < 0x100)
      this._Renormalise();
  }

  /// <summary>Writes a whole number in the layout <see cref="SnowRangeDecoder.Symbol"/> reads.</summary>
  internal void Symbol(byte[] states, int offset, int value, bool signed) {
    if (value == 0) {
      this.Bit(states, offset, 1);
      return;
    }

    var magnitude = Math.Abs(value);
    var exponent = BitOperations.Log2((uint)magnitude);
    var limited = Math.Min(exponent, 10);

    this.Bit(states, offset, 0);
    for (var i = 0; i < exponent; ++i)
      this.Bit(states, offset + 1 + Math.Min(i, 9), 1);

    this.Bit(states, offset + 1 + Math.Min(exponent, 9), 0);

    for (var i = exponent - 1; i >= 0; --i)
      this.Bit(states, offset + 22 + Math.Min(i, 9), (magnitude >> i) & 1);

    if (signed)
      this.Bit(states, offset + 11 + limited, value < 0 ? 1 : 0);
  }

  /// <summary>Writes an unsigned number in the layout <see cref="SnowRangeDecoder.Symbol2"/> reads.</summary>
  internal void Symbol2(byte[] states, int offset, int value, int log2) {
    var step = log2 >= 0 ? 1 << log2 : 1;

    while (value >= step) {
      this.Bit(states, offset + 4 + log2, 1);
      value -= step;
      ++log2;
      if (log2 > 0)
        step += step;
    }

    this.Bit(states, offset + 4 + log2, 0);

    for (var i = log2 - 1; i >= 0; --i)
      this.Bit(states, offset + 31 - i, (value >> i) & 1);
  }

  /// <summary>Finishes the coded run and hands back its bytes.</summary>
  internal byte[] Terminate() {
    this._range = 0xFF;
    this._low += 0xFF;
    this._Renormalise();
    this._range = 0xFF;
    this._Renormalise();

    return this._bytes.AsSpan(0, this._length).ToArray();
  }

  private void _Renormalise() {
    ++this.DecoderPosition;
    if (this._low < 0xFF01 || this._low >= 0x10000) {
      var carry = this._low >= 0x10000 ? 1 : 0;
      if (this._outstandingByte >= 0)
        this._Write((byte)(this._outstandingByte + carry));

      var fill = (byte)(carry != 0 ? 0x00 : 0xFF);
      for (; this._outstandingCount > 0; --this._outstandingCount)
        this._Write(fill);

      this._outstandingByte = (this._low >> 8) & 0xFF;
    } else
      ++this._outstandingCount;

    this._low = (this._low & 0xFF) << 8;
    this._range <<= 8;
  }

  private void _Write(byte value) {
    if (this._length == this._bytes.Length)
      Array.Resize(ref this._bytes, this._bytes.Length * 2);

    this._bytes[this._length++] = value;
  }
}
