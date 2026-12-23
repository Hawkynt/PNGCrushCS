using System;
using System.IO;

namespace FileFormat.Codecs.Vssw;

/// <summary>One adaptive binary context of the VSSW range coder: a pair of eight-bit symbol counts.</summary>
internal struct VsswBitContext {

  internal byte Zeros;
  internal byte Ones;

  internal static VsswBitContext Fresh => new() { Zeros = 1, Ones = 1 };

  /// <summary>Halves both counts (rounding up) once their weighted total outgrows the probability table.</summary>
  internal void Rescale() {
    if (129 * this.Zeros + 128 * this.Ones <= 16383)
      return;
    this.Zeros = (byte)(this.Zeros - (this.Zeros >> 1));
    this.Ones = (byte)(this.Ones - (this.Ones >> 1));
  }

  internal void Count(int bit) {
    if (bit == 0)
      this.Zeros = (byte)(this.Zeros + 2);
    else
      this.Ones = (byte)(this.Ones + 2);
  }

  /// <summary>The eight-bit probability of a zero: <c>floor((256 * zeros + floor(total / 2)) / total) mod 256</c>.</summary>
  internal readonly uint ZeroProbability {
    get {
      var total = this.Zeros + this.Ones;
      return (uint)((256 * this.Zeros + total / 2) / total) & 255u;
    }
  }
}

/// <summary>The carry-less binary range decoder of one VSSW plane record.</summary>
/// <remarks>
/// A 24-bit interval <c>[low, high)</c> and a 24-bit code. A decision splits the interval at
/// <c>low + ((high - low) * p) >> 8</c>; a code at or above the split is a one. When fewer than 256
/// values remain, one byte is shifted in, and an interval that collapsed is reopened to the top.
/// </remarks>
internal ref struct VsswRangeDecoder {

  /// <summary>How far past the end of its data a plane may read before it is called truncated.</summary>
  private const int _OVERRUN_ALLOWANCE = 4;

  private readonly ReadOnlySpan<byte> _data;
  private int _position;
  private uint _low;
  private uint _high;
  private uint _code;

  internal VsswRangeDecoder(ReadOnlySpan<byte> data) {
    this._data = data;
    this._code = (uint)(this._Next() << 16 | this._Next() << 8 | this._Next());
    this._high = 0x1000000;
    this._low = 0;
  }

  /// <summary>The bytes the decoder has taken so far, which is where the plane record ends.</summary>
  internal readonly int Consumed => this._position;

  internal int Decode(ref VsswBitContext context) {
    context.Rescale();
    var split = this._low + ((this._high - this._low) * context.ZeroProbability >> 8);
    int bit;
    if (split <= this._code) {
      bit = 1;
      this._low = split;
    } else {
      bit = 0;
      this._high = split;
    }

    context.Count(bit);
    if (this._high - this._low < 0x100) {
      this._code = (this._code & 0xFFFF) << 8 | (uint)this._Next();
      this._low = (this._low & 0xFFFF) << 8;
      this._high = (this._high & 0xFFFF) << 8;
      if (this._low >= this._high)
        this._high = 0x1000000;
    }

    return bit;
  }

  private int _Next() {
    var position = this._position++;
    if (position < this._data.Length)
      return this._data[position];
    if (position >= this._data.Length + _OVERRUN_ALLOWANCE)
      throw new InvalidDataException("A VSSW plane record ends before its range-coded coefficients do.");
    return 0;
  }
}

/// <summary>The matching range encoder: the decoder's own interval arithmetic, emitting a byte per renormalisation.</summary>
/// <remarks>
/// On every renormalisation the top byte of the interval's low end is written, and the interval is
/// shifted and reopened exactly as the decoder does, so the decoder's code always stays inside the
/// interval and no carry is ever needed. Three bytes of <c>high - 1</c> close the record.
/// </remarks>
internal sealed class VsswRangeEncoder {

  private readonly System.Collections.Generic.List<byte> _output;
  private uint _low;
  private uint _high = 0x1000000;

  internal VsswRangeEncoder(System.Collections.Generic.List<byte> output) => this._output = output;

  internal void Encode(ref VsswBitContext context, int bit) {
    context.Rescale();
    var split = this._low + ((this._high - this._low) * context.ZeroProbability >> 8);
    if (bit != 0)
      this._low = split;
    else
      this._high = split;

    context.Count(bit);
    if (this._high - this._low < 0x100) {
      this._output.Add((byte)(this._low >> 16));
      this._low = (this._low & 0xFFFF) << 8;
      this._high = (this._high & 0xFFFF) << 8;
      if (this._low >= this._high)
        this._high = 0x1000000;
    }
  }

  internal void Finish() {
    var last = this._high - 1;
    this._output.Add((byte)(last >> 16));
    this._output.Add((byte)(last >> 8));
    this._output.Add((byte)last);
  }
}
