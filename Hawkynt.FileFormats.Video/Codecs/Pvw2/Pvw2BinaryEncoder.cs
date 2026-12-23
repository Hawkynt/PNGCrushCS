using System;
using System.Collections.Generic;
using T = FileFormat.Codecs.Pvw2.Pvw2ProbabilityTables;

namespace FileFormat.Codecs.Pvw2;

/// <summary>
/// The mirror of <see cref="Pvw2BinaryDecoder"/>: every less probable decision adds the decoder's
/// threshold to the code value, every renormalisation shifts it up a byte, and the finished value is
/// written big-endian in exactly two bytes more than there were renormalisations (<c>SPEC.md</c> section 13).
/// </summary>
internal sealed class Pvw2BinaryEncoder {

  private const int _JOTS_PER_BYTE = 256;
  private const int _EVEN_MORE_PROBABLE_STEP = -27;
  private const int _EVEN_LESS_PROBABLE_STEP = -38;

  /// <summary>The low bytes of the code value still open to carries: three bytes, since one addition is below 2^16.</summary>
  private const int _WINDOW_BITS = 24;

  private readonly byte[] _contexts = new byte[Pvw2BinaryDecoder.ContextCount];

  /// <summary>The settled high bytes of the code value, most significant first; a carry may still ripple into them.</summary>
  private readonly List<byte> _high = [];

  private int _window;
  private int _jots = _JOTS_PER_BYTE;

  /// <summary>Codes one decision in context <paramref name="context"/>; true is the less probable symbol.</summary>
  public void Decide(int context, bool bit) {
    int state = this._contexts[context];
    var remaining = this._jots + T.MoreProbableStep(state);
    if (bit) {
      this._Add(T.Threshold(remaining));
      this._jots += T.LessProbableStep(state);
      this._contexts[context] = T.AfterLessProbable(state);
    } else {
      this._jots = remaining;
      this._contexts[context] = T.AfterMoreProbable(state);
    }

    this._Renormalise();
  }

  /// <summary>Codes one decision at fixed, near-even odds.</summary>
  public void DecideEven(bool bit) {
    if (bit) {
      this._Add(T.Threshold(this._jots + _EVEN_MORE_PROBABLE_STEP));
      this._jots += _EVEN_LESS_PROBABLE_STEP;
    } else
      this._jots += _EVEN_MORE_PROBABLE_STEP;

    this._Renormalise();
  }

  /// <summary>Writes <paramref name="value"/> in the float-shaped integer layout <see cref="Pvw2BinaryDecoder.ReadInteger"/> reads.</summary>
  public void WriteInteger(int bank, int value) {
    var exponent = value >> 23;
    var mantissa = value & 0x7FFFFF;
    for (var i = 0; i < exponent; ++i)
      this.Decide(bank + i, true);
    this.Decide(bank + exponent, false);

    var bit = 0x400000;
    var adaptive = Math.Min(exponent, 1);
    for (var i = 1; i <= adaptive; ++i, bit >>= 1)
      this.Decide(bank + exponent + i * 0x7F, (mantissa & bit) != 0);

    var stated = Math.Min(exponent, 23);
    for (var i = adaptive; i < stated; ++i, bit >>= 1)
      this.DecideEven((mantissa & bit) != 0);
  }

  /// <summary>The finished pass: the code value in two bytes more than there were renormalisations.</summary>
  public byte[] Finish() {
    // The window holds three bytes, one more than the closing length leaves room for; that leading byte
    // is zero whenever the decisions coded are a valid sequence.
    if (this._window >> 16 != 0 && this._high.Count == 0 || this._high.Count > 0 && this._high[0] != 0)
      throw new InvalidOperationException("The PVW2 code value outgrew its closing length.");

    var bytes = new byte[this._high.Count + 2];
    if (this._high.Count > 0) {
      for (var i = 1; i < this._high.Count; ++i)
        bytes[i - 1] = this._high[i];
      bytes[^3] = (byte)(this._window >> 16);
    }

    bytes[^2] = (byte)(this._window >> 8);
    bytes[^1] = (byte)this._window;
    return bytes;
  }

  private void _Add(int amount) {
    this._window += amount;
    if (this._window >> _WINDOW_BITS == 0)
      return;

    this._window &= (1 << _WINDOW_BITS) - 1;
    for (var i = this._high.Count - 1; ; --i) {
      if (i < 0)
        throw new InvalidOperationException("A PVW2 code value carry ran past its first byte.");
      if (++this._high[i] != 0)
        break;
    }
  }

  private void _Renormalise() {
    if (this._jots > 0)
      return;

    this._jots += _JOTS_PER_BYTE;
    this._high.Add((byte)(this._window >> 16));
    this._window = this._window << 8 & (1 << _WINDOW_BITS) - 1;
  }
}
