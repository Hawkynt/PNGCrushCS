using System.IO;
using System.Numerics;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// The context-adaptive binary arithmetic decoder of the Dirac core syntax.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/dirac_arith.c</c> and <c>dirac_arith.h</c> (Marco Gerards,
/// LGPL-2.1-or-later; see THIRD-PARTY-NOTICE.FFmpeg-Dirac.txt), which implements the Dirac
/// Specification 2.2.3 Annex B decoder with a sixteen-bit range and two bytes fetched at a time. A
/// read past the end of the block yields one bits, as Annex B requires and as encoders rely on; more
/// than four such refills mark the block damaged.
/// </remarks>
internal sealed class DiracArithmeticDecoder {

  internal const int ContextZeroParentZeroNeighbourhoodFollow1 = 0;
  internal const int ContextZeroParentNonZeroNeighbourhoodFollow1 = 1;
  internal const int ContextNonZeroParentZeroNeighbourhoodFollow1 = 2;
  internal const int ContextNonZeroParentNonZeroNeighbourhoodFollow1 = 3;
  internal const int ContextZeroParentFollow2 = 4;
  internal const int ContextZeroParentFollow5 = 7;
  internal const int ContextNonZeroParentFollow2 = 9;
  internal const int ContextCoefficientData = 14;
  internal const int ContextSignZero = 16;
  internal const int ContextZeroBlock = 18;
  internal const int ContextDeltaQuantFollow = 19;
  internal const int ContextDeltaQuantData = 20;
  private const int _CONTEXT_COUNT = 22;

  // The motion data reuses the coefficient contexts, as FFmpeg's decoder does: the decoder is reset
  // between the kinds of data, so no two of these are live at once.
  internal const int ContextSuperblockFollow = ContextZeroParentFollow5;
  internal const int ContextSuperblockData = 0;
  internal const int ContextPredictionModeRef1 = 0;
  internal const int ContextPredictionModeRef2 = 1;
  internal const int ContextGlobalBlock = 2;
  internal const int ContextVectorFollow = ContextZeroParentFollow2;
  internal const int ContextVectorData = 0;
  internal const int ContextDcFollow = ContextZeroParentFollow5;
  internal const int ContextDcData = 0;

  private static readonly byte[] _NextContext = _BuildNextContext();
  private static readonly short[,] _ProbabilityUpdate = _BuildProbabilityUpdate();

  private readonly byte[] _data;
  private readonly ushort[] _contexts = new ushort[_CONTEXT_COUNT];
  private int _position;
  private readonly int _end;
  private uint _low;
  private int _range;
  private int _counter;
  private int _overread;

  /// <summary>Starts decoding <paramref name="length"/> bytes at <paramref name="offset"/>, clipped to the data present.</summary>
  internal DiracArithmeticDecoder(byte[] data, int offset, long length) {
    this._data = data;
    var available = data.Length - offset;
    if (offset < 0 || available < 0)
      throw new InvalidDataException("A Dirac arithmetic-coded block starts outside its data unit.");

    this._position = offset;
    this._end = offset + (int)System.Math.Min(System.Math.Max(length, 0), available);

    for (var i = 0; i < 4; ++i) {
      this._low <<= 8;
      this._low |= this._position < this._end ? this._data[this._position++] : 0xFFu;
    }

    this._counter = -16;
    this._range = 0xFFFF;
    for (var i = 0; i < _CONTEXT_COUNT; ++i)
      this._contexts[i] = 0x8000;
  }

  /// <summary>Whether the block was read so far past its end that it must be damaged.</summary>
  internal bool IsDamaged => this._overread > 4;

  internal int ReadBit(int context) {
    int probabilityZero = this._contexts[context];
    var low = this._low;
    var range = this._range;
    var rangeTimesProbability = (range * probabilityZero) >> 16;

    var bit = (low >> 16) >= (uint)rangeTimesProbability ? 1 : 0;
    if (bit != 0) {
      low -= (uint)rangeTimesProbability << 16;
      range -= rangeTimesProbability;
    } else
      range = rangeTimesProbability;

    this._contexts[context] = (ushort)(this._contexts[context] + _ProbabilityUpdate[probabilityZero >> 8, bit]);

    // Renormalise: FFmpeg's count-leading-zeros form, which differs from the bit-at-a-time loop only
    // for a range of one and is what the reference decoding was measured with.
    var shift = 14 - _Log2Sixteen(range - 1) + ((range - 1) >> 15);
    low <<= shift;
    range = (range << shift) & 0xFFFF;
    this._counter += shift;

    if (this._counter >= 0) {
      int fetched;
      if (this._position + 1 < this._end) {
        fetched = (this._data[this._position] << 8) | this._data[this._position + 1];
        this._position += 2;
      } else {
        // Past the end every bit is a one.
        var high = this._position < this._end ? this._data[this._position] : 0xFF;
        fetched = (high << 8) | 0xFF;
        this._position = this._end;
        ++this._overread;
      }

      low += (uint)(fetched << this._counter);
      this._counter -= 16;
    }

    this._low = low;
    this._range = range;
    return bit;
  }

  /// <summary>Dirac Specification B.4.2 <c>read_uint</c>: an adaptive interleaved exp-Golomb code.</summary>
  internal int ReadUInt(int followContext, int dataContext) {
    var value = 1;
    while (this.ReadBit(followContext) == 0) {
      if (value >= 0x40000000)
        throw new InvalidDataException("A Dirac arithmetic-coded value overflows 31 bits.");
      value <<= 1;
      value += this.ReadBit(dataContext);
      followContext = _NextContext[followContext];
    }

    return value - 1;
  }

  /// <summary>Dirac Specification B.4.3 <c>read_sint</c>; the sign context follows the data context.</summary>
  internal int ReadSInt(int followContext, int dataContext) {
    var value = this.ReadUInt(followContext, dataContext);
    if (value != 0 && this.ReadBit(dataContext + 1) != 0)
      value = -value;
    return value;
  }

  private static int _Log2Sixteen(int value) => value <= 0 ? 0 : BitOperations.Log2((uint)value);

  private static byte[] _BuildNextContext() {
    var next = new byte[_CONTEXT_COUNT];
    next[ContextZeroParentZeroNeighbourhoodFollow1] = ContextZeroParentFollow2;
    next[ContextZeroParentNonZeroNeighbourhoodFollow1] = ContextZeroParentFollow2;
    next[ContextZeroParentFollow2] = ContextZeroParentFollow2 + 1;
    next[ContextZeroParentFollow2 + 1] = ContextZeroParentFollow2 + 2;
    next[ContextZeroParentFollow2 + 2] = ContextZeroParentFollow2 + 3;
    next[ContextZeroParentFollow2 + 3] = ContextZeroParentFollow2 + 4;
    next[ContextZeroParentFollow2 + 4] = ContextZeroParentFollow2 + 4;
    next[ContextNonZeroParentZeroNeighbourhoodFollow1] = ContextNonZeroParentFollow2;
    next[ContextNonZeroParentNonZeroNeighbourhoodFollow1] = ContextNonZeroParentFollow2;
    next[ContextNonZeroParentFollow2] = ContextNonZeroParentFollow2 + 1;
    next[ContextNonZeroParentFollow2 + 1] = ContextNonZeroParentFollow2 + 2;
    next[ContextNonZeroParentFollow2 + 2] = ContextNonZeroParentFollow2 + 3;
    next[ContextNonZeroParentFollow2 + 3] = ContextNonZeroParentFollow2 + 4;
    next[ContextNonZeroParentFollow2 + 4] = ContextNonZeroParentFollow2 + 4;
    next[ContextDeltaQuantFollow] = ContextDeltaQuantFollow;
    return next;
  }

  private static short[,] _BuildProbabilityUpdate() {
    var update = new short[256, 2];
    for (var i = 0; i < 256; ++i) {
      update[i, 0] = (short)DiracTables.ArithmeticProbability[255 - i];
      update[i, 1] = (short)-DiracTables.ArithmeticProbability[i];
    }

    return update;
  }
}
