using System;

namespace FileFormat.Codecs.Cavs;

/// <summary>
/// The advanced entropy coding (AEC) decoder of AVS+ (AVS1-P16, GY/T 257.1-2012 clause 8.4).
/// </summary>
/// <remarks>
/// Converted from FFmpeg's LGPL-2.1-or-later <c>libavcodec/cavs_aec.c</c> and <c>cavs_aec.h</c>. The
/// range and offset are each kept as an exponent and an eight-bit mantissa (rS1/rT1, valueS/valueT),
/// and probabilities as an eleven-bit logarithm of the more probable symbol's probability, exactly as
/// the clause states them. The renormalisation loops stop at the end of the payload, so truncated
/// input terminates.
/// </remarks>
internal sealed class CavsArithmeticDecoder {

  /// <summary>Table 51's largest start index is 322 (weighting_prediction), one model.</summary>
  public const int ContextCount = 323;

  private const int _LG_PMPS_INIT = 1023;
  private const int _LG_PMPS_MAX = 1023;
  private const int _LG_PMPS_REFLECT = 2047;
  private const int _LG_PMPS_BYPASS = 1023;
  private const int _LG_PMPS_STUFF = 4;
  private const int _RT1_INIT = 0xFF;

  /// <summary>The adaptation rate by cycle number, clause 8.4.4.3.5.</summary>
  private static readonly byte[] _CycleWindow = [3, 3, 4, 5];

  /// <summary>What a less probable symbol adds to lgPmps, by window; the first three only pad.</summary>
  private static readonly ushort[] _LpsIncrement = [0, 0, 0, 197, 95, 46];

  private readonly byte[] _mps = new byte[ContextCount];
  private readonly byte[] _cycle = new byte[ContextCount];
  private readonly ushort[] _lgPmps = new ushort[ContextCount];

  private int _rs1;
  private int _rt1;
  private int _vs;
  private int _vt;

  /// <summary>The reader the arithmetic decoder shares with the slice parser, or <c>null</c> between slices.</summary>
  public CavsBitReader? Reader { get; set; }

  /// <summary>Resets every context and starts decoding on the byte-aligned reader (clause 8.4.1).</summary>
  public void Start(CavsBitReader reader) {
    Array.Clear(this._mps);
    Array.Clear(this._cycle);
    Array.Fill(this._lgPmps, (ushort)_LG_PMPS_INIT);

    this.Reader = reader;
    this._rs1 = 0;
    this._rt1 = _RT1_INIT;
    this._vs = 0;
    this._vt = reader.Read(9);
    while (((this._vt >> 8) & 1) == 0 && reader.BitsLeft > 0) {
      this._vt = (this._vt << 1) | reader.ReadBit();
      ++this._vs;
    }

    this._vt &= 0xFF;
  }

  /// <summary>Decodes a bin with one context model (clause 8.4.4.3.2).</summary>
  public int Decision(int context) {
    var bin = this._DecodeBin(this._mps[context], this._lgPmps[context]);
    this._Update(context, bin);
    return bin;
  }

  /// <summary>Decodes a bin with two context models weighted together (clause 8.4.4.3.2).</summary>
  public int WeightedDecision(int context, int weightContext) {
    int predictedMps, lgPmps;
    var mps1 = this._mps[context];
    var mps2 = this._mps[weightContext];
    var lg1 = this._lgPmps[context];
    var lg2 = this._lgPmps[weightContext];
    if (mps1 == mps2) {
      predictedMps = mps1;
      lgPmps = (lg1 + lg2) / 2;
    } else if (lg1 < lg2) {
      predictedMps = mps1;
      lgPmps = _LG_PMPS_MAX - ((lg2 - lg1) >> 1);
    } else {
      predictedMps = mps2;
      lgPmps = _LG_PMPS_MAX - ((lg1 - lg2) >> 1);
    }

    var bin = this._DecodeBin(predictedMps, lgPmps);
    this._Update(context, bin);
    this._Update(weightContext, bin);
    return bin;
  }

  /// <summary>Decodes a bypass bin with its fixed probability (clause 8.4.4.3.3).</summary>
  public int Bypass() => this._DecodeBin(0, _LG_PMPS_BYPASS);

  /// <summary>Decodes aec_mb_stuffing_bit with its fixed probability (clause 8.4.4.3.4).</summary>
  public int StuffingBit() => this._DecodeBin(0, _LG_PMPS_STUFF);

  /// <summary>Adapts one context model after a bin (clause 8.4.4.3.5).</summary>
  private void _Update(int context, int bin) {
    var window = _CycleWindow[this._cycle[context]];
    if (bin != this._mps[context])
      this._cycle[context] = (byte)Math.Min(this._cycle[context] + 1, 3);
    else if (this._cycle[context] == 0)
      this._cycle[context] = 1;

    int lg = this._lgPmps[context];
    if (bin == this._mps[context])
      lg -= (lg >> window) + (lg >> (window + 2));
    else {
      lg += _LpsIncrement[window];
      if (lg > _LG_PMPS_MAX) {
        lg = _LG_PMPS_REFLECT - lg;
        this._mps[context] ^= 1;
      }
    }

    this._lgPmps[context] = (ushort)lg;
  }

  /// <summary>Decodes one bin given the predicted more probable symbol and its lgPmps (clause 8.4.4.3.2).</summary>
  private int _DecodeBin(int predictedMps, int lgPmps) {
    var reader = this.Reader!;
    var lpsRange = lgPmps >> 2;
    int rs2, rt2;
    bool wrapped;

    if (this._rt1 >= lpsRange) {
      rs2 = this._rs1;
      rt2 = this._rt1 - lpsRange;
      wrapped = false;
    } else {
      rs2 = this._rs1 + 1;
      rt2 = 256 + this._rt1 - lpsRange;
      wrapped = true;
    }

    int bin;
    if (rs2 > this._vs || (rs2 == this._vs && this._vt >= rt2)) {
      var lpsRangeOut = wrapped ? this._rt1 + lpsRange : lpsRange;

      bin = predictedMps ^ 1;
      if (rs2 == this._vs)
        this._vt -= rt2;
      else
        this._vt = 256 + ((this._vt << 1) | reader.ReadBit()) - rt2;

      while (lpsRangeOut < 0x100) {
        lpsRangeOut <<= 1;
        this._vt = (this._vt << 1) | reader.ReadBit();
      }

      this._rt1 = lpsRangeOut & 0xFF;
    } else {
      bin = predictedMps;
      this._rs1 = rs2;
      this._rt1 = rt2;
    }

    if (bin != predictedMps) {
      this._rs1 = 0;
      this._vs = 0;
      while (this._vt < 0x100 && reader.BitsLeft > 0) {
        ++this._vs;
        this._vt = (this._vt << 1) | reader.ReadBit();
      }

      this._vt &= 0xFF;
    }

    return bin;
  }
}
