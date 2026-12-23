using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FileFormat.Lepton;

/// <summary>An adaptive binary context: how often it has seen a zero and how often a one.</summary>
/// <remarks>
/// The high byte counts zeros and the low byte counts ones; both start at one. When a count would
/// pass 255 both halve (rounding up) and the saturated one restarts at 129 — unless the other count
/// is still 1, in which case the run is long enough that the context stays pinned at 255:1. This is
/// the update lepton_jpeg_rust uses, which matches Dropbox's original bit for bit.
/// </remarks>
internal struct LeptonBranch {
  public const ushort Initial = 0x0101;

  private static readonly byte[] _ProbabilityOfZero = _BuildProbabilities();

  private ushort _counts;

  /// <summary>The zero count in the high byte and the one count in the low byte.</summary>
  public ushort Counts {
    readonly get => this._counts;
    init => this._counts = value;
  }

  /// <summary>A context that has seen nothing yet.</summary>
  public static LeptonBranch Fresh => new() { _counts = Initial };

  /// <summary>A fresh array of contexts, each at its initial 1:1 state.</summary>
  public static LeptonBranch[] NewArray(int length) {
    var result = new LeptonBranch[length];
    result.AsSpan().Fill(Fresh);
    return result;
  }

  /// <summary>The probability (in 1/256) that the next bit is zero, between 1 and 255.</summary>
  public readonly int Probability {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    get => _ProbabilityOfZero[this._counts];
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public void Record(bool bit) {
    // Rotating by a byte swaps the two counts, so one piece of code updates whichever one the bit names.
    var rotation = bit ? 8 : 0;
    var counts = (ushort)((this._counts << rotation) | (this._counts >> (16 - rotation)));
    int sum = counts + 0x100;
    if (sum > 0xFFFF) {
      var mask = counts == 0xFF01 ? 0xFF00 : 0x8100;
      sum = ((1 + (sum & 0xFFFF)) >> 1) | mask;
    }

    this._counts = (ushort)((sum << rotation) | ((sum & 0xFFFF) >> (16 - rotation)));
  }

  private static byte[] _BuildProbabilities() {
    var table = new byte[65536];
    for (var counts = 1; counts < table.Length; ++counts) {
      var zeros = counts >> 8;
      var ones = counts & 0xFF;
      table[counts] = (byte)((zeros << 8) / (zeros + ones));
    }

    return table;
  }
}

/// <summary>The VP8 boolean decoder (RFC 6386 §7) that every Lepton coefficient passes through.</summary>
/// <remarks>Reading past the end of the stream yields zero bits, as the reference decoder does.</remarks>
internal sealed class LeptonBoolDecoder {
  private readonly byte[] _data;
  private int _position;
  private ulong _value;
  private int _bits;
  private uint _range = 255;

  public LeptonBoolDecoder(byte[] data) {
    this._data = data;
    var marker = LeptonBranch.Fresh;
    if (this.Get(ref marker))
      throw new System.IO.InvalidDataException("Lepton partition does not start with its zero marker bit.");
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public bool Get(ref LeptonBranch branch) {
    if (this._bits < 8)
      this._Fill();

    var split = 1u + (uint)(((this._range - 1) * branch.Probability) >> 8);
    var scaledSplit = (ulong)split << 56;
    bool bit;
    if (this._value >= scaledSplit) {
      this._range -= split;
      this._value -= scaledSplit;
      bit = true;
    } else {
      this._range = split;
      bit = false;
    }

    branch.Record(bit);
    var shift = BitOperations.LeadingZeroCount(this._range) - 24;
    this._range <<= shift;
    this._value <<= shift;
    this._bits -= shift;
    return bit;
  }

  /// <summary>Reads a value MSB first through a binary tree of contexts; <paramref name="branches"/> has 2^n entries.</summary>
  public int GetGrid(Span<LeptonBranch> branches) {
    var decoded = 1;
    while (decoded < branches.Length)
      decoded = (decoded << 1) | (this.Get(ref branches[decoded]) ? 1 : 0);

    return decoded ^ branches.Length;
  }

  /// <summary>Counts leading ones, one context per position, up to the number of contexts.</summary>
  public int GetUnary(Span<LeptonBranch> branches) {
    for (var value = 0; value < branches.Length; ++value)
      if (!this.Get(ref branches[value]))
        return value;

    return branches.Length;
  }

  /// <summary>Reads <paramref name="count"/> bits MSB first, the bit of weight 2^i through context i.</summary>
  public int GetBits(int count, Span<LeptonBranch> branches) {
    var value = 0;
    for (var i = count - 1; i >= 0; --i)
      if (this.Get(ref branches[i]))
        value |= 1 << i;

    return value;
  }

  private void _Fill() {
    while (this._bits <= 56) {
      var next = this._position < this._data.Length ? this._data[this._position++] : (byte)0;
      this._value |= (ulong)next << (56 - this._bits);
      this._bits += 8;
    }
  }
}

/// <summary>The VP8 boolean encoder matching <see cref="LeptonBoolDecoder"/>.</summary>
/// <remarks>
/// Converted from lepton_jpeg_rust's <c>VPXBoolWriter</c>: the low end of the interval is kept in 64
/// bits behind a marker bit, six bytes leave at a time, and a carry walks back through any 0xFF
/// bytes already written. <see cref="Finish"/> writes only the bytes a decoder needs.
/// </remarks>
internal sealed class LeptonBoolEncoder {
  private byte[] _buffer = new byte[4096];
  private int _length;
  private ulong _low = 1UL << 9;
  private uint _range = 255;

  public LeptonBoolEncoder() {
    // A leading zero bit keeps a carry from ever leaving the first byte.
    var marker = LeptonBranch.Fresh;
    this.Put(false, ref marker);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public void Put(bool bit, ref LeptonBranch branch) {
    var split = 1u + (uint)(((this._range - 1) * branch.Probability) >> 8);
    branch.Record(bit);
    if (bit) {
      this._low += split;
      this._range -= split;
    } else
      this._range = split;

    var shift = BitOperations.LeadingZeroCount(this._range) - 24;
    this._range <<= shift;
    this._low <<= shift;
    if ((this._low & (ulong.MaxValue << 57)) != 0)
      this._FlushSixBytes();
  }

  public void PutGrid(int value, Span<LeptonBranch> branches) {
    var index = BitOperations.Log2((uint)branches.Length) - 1;
    var serialized = 1;
    while (true) {
      var bit = ((value >> index) & 1) != 0;
      this.Put(bit, ref branches[serialized]);
      if (index == 0)
        break;

      serialized = (serialized << 1) | (bit ? 1 : 0);
      --index;
    }
  }

  public void PutUnary(int value, Span<LeptonBranch> branches) {
    for (var i = 0; i < branches.Length; ++i) {
      var bit = value != i;
      this.Put(bit, ref branches[i]);
      if (!bit)
        break;
    }
  }

  public void PutBits(int value, int count, Span<LeptonBranch> branches) {
    for (var i = count - 1; i >= 0; --i)
      this.Put(((value >> i) & 1) != 0, ref branches[i]);
  }

  /// <summary>Flushes what is left of the interval and returns the whole stream.</summary>
  public byte[] Finish() {
    var low = this._low;
    var streamBits = 64 - BitOperations.LeadingZeroCount(low) - 2;
    low <<= 63 - streamBits;
    if ((low & (1UL << 63)) != 0)
      this._Carry();

    var shift = 63;
    for (var i = 0; i < (streamBits + 7) >> 3; ++i) {
      shift -= 8;
      this._Append((byte)(low >> shift));
    }

    return this._buffer.AsSpan(0, this._length).ToArray();
  }

  private void _FlushSixBytes() {
    // 48 bits leave; 8 stay for precision, one is the marker and one may be a carry.
    var leftover = BitOperations.LeadingZeroCount(this._low) + 2;
    var aligned = BitOperations.RotateLeft(this._low, leftover);
    if ((aligned & 1) != 0)
      this._Carry();

    for (var i = 0; i < 6; ++i)
      this._Append((byte)(aligned >> (56 - 8 * i)));

    this._low = ((aligned & 0xFFFF) | 0x20000) >> leftover;
  }

  private void _Carry() {
    var at = this._length - 1;
    while (this._buffer[at] == 0xFF) {
      this._buffer[at] = 0;
      --at;
    }

    ++this._buffer[at];
  }

  private void _Append(byte value) {
    if (this._length == this._buffer.Length)
      Array.Resize(ref this._buffer, this._buffer.Length * 2);

    this._buffer[this._length++] = value;
  }
}
