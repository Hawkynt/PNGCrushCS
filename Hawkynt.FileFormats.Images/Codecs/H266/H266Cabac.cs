using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FileFormat.Codecs.H266;

/// <summary>One context variable: two estimates of the probability of a 1, and how fast each adapts.</summary>
internal struct H266ContextState {
  internal ushort Fast;
  internal ushort Slow;
  internal byte FastShift;
  internal byte SlowShift;
}

/// <summary>The arithmetic decoder and its context variables (clause 9.3).</summary>
internal sealed class H266Cabac {

  private byte[] _data = [];
  private int _next;
  private int _padding;

  /// <summary>The offset register with <see cref="_ahead"/> bits not yet asked for below it.</summary>
  private ulong _value;
  private int _ahead;
  private uint _range;

  internal readonly H266ContextState[] Contexts = new H266ContextState[H266Contexts.Count];

  /// <summary>The running estimate of the Rice parameter per colour component (<c>StatCoeff</c>).</summary>
  internal readonly int[] Statistics = new int[3];

  /// <summary>Begins at a byte of the slice data (clause 9.3.2.5).</summary>
  internal void Start(byte[] data, int offset) {
    this._data = data;
    this._next = offset;
    this._padding = 0;
    this._value = 0;
    this._ahead = -9;
    this._range = 510;
    this._Refill();
  }

  /// <summary>Begins at the byte after the terminating bit just decoded.</summary>
  internal void Restart() {
    var consumed = this._next + this._padding - (this._ahead >> 3);
    this.Start(this._data, Math.Min(consumed, this._data.Length));
  }

  /// <summary>Sets every context for a slice type and quantiser (clause 9.3.2.2).</summary>
  internal void Initialize(int table, int qp, int statistics) {
    var initial = table switch { 0 => H266Contexts.InitI, 1 => H266Contexts.InitP, _ => H266Contexts.InitB };
    var shifts = H266Contexts.Shift;
    qp = H266Math.Clip(qp, 0, 63) - 16;
    for (var i = 0; i < this.Contexts.Length; ++i) {
      var slope = (initial[i] >> 3) - 4;
      var offset = (initial[i] & 7) * 18 + 1;
      var probability = (ushort)H266Math.Clip(((slope * qp) >> 1) + offset, 1, 127);
      var fast = (shifts[i] >> 2) + 2;
      this.Contexts[i] = new() {
        Fast = (ushort)(probability << 3),
        Slow = (ushort)(probability << 7),
        FastShift = (byte)fast,
        SlowShift = (byte)((shifts[i] & 3) + 3 + fast),
      };
    }

    this.Statistics.AsSpan().Fill(statistics);
  }

  private void _Refill() {
    var left = this._data.Length - this._next;
    if (left >= 4) {
      this._value = (this._value << 32) | BinaryPrimitives.ReadUInt32BigEndian(this._data.AsSpan(this._next));
      this._next += 4;
      this._ahead += 32;
      return;
    }

    for (var i = 0; i < 4; ++i, --left) {
      this._value <<= 8;
      if (left > 0)
        this._value |= this._data[this._next++];
      else if (++this._padding > 16)
        throw new InvalidDataException("The data of an H.266 slice ends before its last block.");
    }

    this._ahead += 32;
  }

  /// <summary>Decodes a bin with a context (clause 9.3.4.3.2).</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  internal int Bit(int context) {
    if (this._ahead < 8)
      this._Refill();

    ref var state = ref this.Contexts[context];
    var probability = state.Slow + 16 * state.Fast;
    var bit = probability >> 14;
    var range = this._range;
    var lps = ((range >> 5) * (uint)((bit != 0 ? 32767 - probability : probability) >> 9) >> 1) + 4;
    range -= lps;
    var scaled = (ulong)range << this._ahead;
    if (this._value >= scaled) {
      this._value -= scaled;
      range = lps;
      bit ^= 1;
    }

    var shift = BitOperations.LeadingZeroCount(range) - 23;
    this._range = range << shift;
    this._ahead -= shift;

    state.Fast = (ushort)(state.Fast - (state.Fast >> state.FastShift) + ((-bit & 1023) >> state.FastShift));
    state.Slow = (ushort)(state.Slow - (state.Slow >> state.SlowShift) + ((-bit & 16383) >> state.SlowShift));
    return bit;
  }

  internal bool Flag(int context) => this.Bit(context) != 0;

  /// <summary>Decodes a bin of even odds (clause 9.3.4.3.4).</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  internal int Bypass() {
    if (this._ahead < 1)
      this._Refill();

    var scaled = (ulong)this._range << --this._ahead;
    if (this._value < scaled)
      return 0;

    this._value -= scaled;
    return 1;
  }

  internal int Bypass(int count) {
    var value = 0;
    while (--count >= 0)
      value = (value << 1) | this.Bypass();

    return value;
  }

  /// <summary>Decodes the bin that ends a slice, tile or row (clause 9.3.4.3.5).</summary>
  internal bool Terminate() {
    if (this._ahead < 8)
      this._Refill();

    this._range -= 2;
    if (this._value >= (ulong)this._range << this._ahead)
      return true;

    if (this._range < 256) {
      this._range <<= 1;
      --this._ahead;
    }

    return false;
  }

  /// <summary>Counts ones up to a limit, the bins even.</summary>
  internal int Unary(int from, int limit) {
    while (from < limit && this.Bypass() != 0)
      ++from;

    return from;
  }

  /// <summary>Truncated binary code of values up to <paramref name="maximum"/> (clause 9.3.3.4).</summary>
  internal int TruncatedBinary(int maximum) {
    var count = maximum + 1;
    var bits = H266Math.Log2(count);
    var shorter = (1 << (bits + 1)) - count;
    var value = this.Bypass(bits);
    return value < shorter ? value : ((value << 1) | this.Bypass()) - shorter;
  }

  /// <summary>Exp-Golomb code of order <paramref name="k"/> (clause 9.3.3.5).</summary>
  internal int ExpGolomb(int k, int maximum) {
    var value = 0L;
    while (this.Bypass() != 0) {
      value += 1L << k++;
      if (value > maximum)
        break;
    }

    if (value <= maximum)
      value += this.Bypass(k);

    return value <= maximum
      ? (int)value
      : throw new InvalidDataException($"An H.266 slice holds a value above {maximum}, the highest its syntax element allows.");
  }

  /// <summary>Exp-Golomb code whose prefix is limited (clause 9.3.3.6).</summary>
  internal int LimitedExpGolomb(int k, int maximumPrefix, int suffixBits) {
    var prefix = this.Unary(0, maximumPrefix);
    var suffix = this.Bypass(prefix == maximumPrefix ? suffixBits : prefix + k);
    return suffix + (((1 << prefix) - 1) << k);
  }
}
