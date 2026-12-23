using System;
using System.IO;
using T = FileFormat.Codecs.Pvw2.Pvw2ProbabilityTables;

namespace FileFormat.Codecs.Pvw2;

/// <summary>
/// Reads the binary decisions of one PVW2 coding pass: a jot-counting arithmetic decoder whose interval
/// is renormalised a whole byte at a time (<c>SPEC.md</c> section 7.2).
/// </summary>
internal sealed class Pvw2BinaryDecoder {

  /// <summary>Jots a fresh byte of interval is worth.</summary>
  private const int _JOTS_PER_BYTE = 256;

  /// <summary>The fixed steps of an even-odds decision, which keeps no state.</summary>
  private const int _EVEN_MORE_PROBABLE_STEP = -27;
  private const int _EVEN_LESS_PROBABLE_STEP = -38;

  /// <summary>
  /// How many zero bytes past the end of its data a pass may read before the data counts as cut off.
  /// A pass the vendor encoder wrote never reads past its own bytes; the slack only keeps a stream that
  /// ends flush with its last decision from being refused.
  /// </summary>
  private const int _OVERRUN_SLACK = 4;

  /// <summary>Two context banks — zero runs and magnitudes — of 256 states each, plus the run flag.</summary>
  public const int ContextCount = 2 * 0x100 + 1;

  /// <summary>
  /// The largest exponent an integer may state. Run lengths never exceed 2^24 and no eight-bit picture
  /// needs a coefficient beyond 2^30, so anything larger is a damaged pass, not a picture.
  /// </summary>
  private const int _MAXIMUM_EXPONENT = 40;

  private readonly byte[] _data;
  private readonly int _end;
  private readonly byte[] _contexts = new byte[ContextCount];
  private int _position;
  private long _code;
  private int _jots;

  public Pvw2BinaryDecoder(byte[] data, int start, int end) {
    this._data = data;
    this._position = start;
    this._end = end;
    var first = this._NextByte();
    this._code = first << 8 | this._NextByte();
    this._jots = _JOTS_PER_BYTE;
  }

  /// <summary>Takes one decision with the adaptive state held in context <paramref name="context"/>; true is the less probable symbol.</summary>
  public bool Decide(int context) {
    int state = this._contexts[context];
    var remaining = this._jots + T.MoreProbableStep(state);
    var threshold = T.Threshold(remaining);
    bool bit;
    if (this._code < threshold) {
      this._jots = remaining;
      this._contexts[context] = T.AfterMoreProbable(state);
      bit = false;
    } else {
      this._code -= threshold;
      this._jots += T.LessProbableStep(state);
      this._contexts[context] = T.AfterLessProbable(state);
      bit = true;
    }

    this._Renormalise();
    return bit;
  }

  /// <summary>Takes one decision at fixed, near-even odds.</summary>
  public bool DecideEven() {
    var threshold = T.Threshold(this._jots + _EVEN_MORE_PROBABLE_STEP);
    bool bit;
    if (this._code < threshold) {
      this._jots += _EVEN_MORE_PROBABLE_STEP;
      bit = false;
    } else {
      this._code -= threshold;
      this._jots += _EVEN_LESS_PROBABLE_STEP;
      bit = true;
    }

    this._Renormalise();
    return bit;
  }

  /// <summary>
  /// Reads an integer laid out like the exponent and mantissa fields of a single-precision float: a unary
  /// exponent in the contexts from <paramref name="bank"/>, one adaptive leading mantissa bit, then the
  /// rest of the mantissa at even odds.
  /// </summary>
  public int ReadInteger(int bank) {
    var exponent = 0;
    while (this.Decide(bank + exponent))
      if (++exponent > _MAXIMUM_EXPONENT)
        throw new InvalidDataException($"A PVW2 coding pass states an integer exponent above {_MAXIMUM_EXPONENT}.");

    var mantissa = 0;
    var bit = 0x400000;
    var adaptive = Math.Min(exponent, 1);
    for (var i = 1; i <= adaptive; ++i, bit >>= 1)
      if (this.Decide(bank + exponent + i * 0x7F))
        mantissa |= bit;

    var stated = Math.Min(exponent, 23);
    for (var i = adaptive; i < stated; ++i, bit >>= 1)
      if (this.DecideEven())
        mantissa |= bit;

    return exponent << 23 | mantissa;
  }

  private void _Renormalise() {
    if (this._jots > 0)
      return;

    this._jots += _JOTS_PER_BYTE;
    this._code = this._code << 8 | this._NextByte();
  }

  private byte _NextByte() {
    var position = this._position++;
    if (position < this._end)
      return this._data[position];

    if (position - this._end >= _OVERRUN_SLACK)
      throw new InvalidDataException("A PVW2 coding pass runs past the end of its plane data.");

    return 0;
  }
}
