using System;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// The context one tile component's entropy coding carries from block to block.
/// </summary>
/// <remarks>
/// RFC 9924, 5.3.14 resets it at the start of every <c>tile_data()</c>, which is what makes tiles and
/// the components inside them independently decodable: PrevDC 0, PrevDcDiff 20 and Prev1stAcLevel 0.
/// It is held here as the two Rice parameters those variables select, which is how both OpenAPV
/// (<c>kparam_dc</c>, <c>kparam_ac</c>) and FFmpeg (<c>prev_k_dc</c>, <c>prev_k_level</c>) keep it:
/// <c>clip(0, 5, 20 &gt;&gt; 1)</c> is 5.
/// </remarks>
internal struct ApvEntropyState {

  internal int PreviousDc;
  internal int DcParameter;
  internal int FirstAcParameter;

  internal static ApvEntropyState Initial => new() { PreviousDc = 0, DcParameter = 5, FirstAcParameter = 0 };
}

/// <summary>
/// The h(v) codes of RFC 9924, 7, and the block coefficient syntax of 5.3.15 and 5.3.16 built on them.
/// </summary>
/// <remarks>
/// Converted from OpenAPV's <c>oapv_vlc.c</c> (<c>dec_vlc_read</c>, <c>enc_vlc_write</c>,
/// <c>oapvd_vlc_dc_coef</c>, <c>oapvd_vlc_ac_coef</c>, <c>oapve_vlc_dc_coef</c>,
/// <c>oapve_vlc_ac_coef</c>; BSD-3-Clause) and checked line by line against the normative pseudocode
/// of RFC 9924, Figures 22, 23, 26 and 27. The range checks are the ones both OpenAPV and FFmpeg's
/// <c>apv_entropy.c</c> apply, so a stream either reference refuses is refused here too: a run that
/// would step past the end of the block, and a DC or AC coefficient outside the sixteen-bit range
/// 5.3.15 requires.
/// <para/>
/// FFmpeg decodes the same codes through multi-symbol lookup tables. That is a speed technique, not
/// a different code, and the plain reading of Figure 26 is what is converted here.
/// </remarks>
internal static class ApvEntropy {

  /// <summary>The scan order of an 8x8 block, RFC 9924, Figure 5, as raster positions.</summary>
  internal static readonly byte[] ZigZag = _BuildZigZag(8, 8);

  /// <summary>
  /// The prefix table of RFC 9924, Figure 27 (<c>PrefixVLCTable</c>), indexed by the clipped quotient
  /// of the value by 2^k and by the prefix bit position.
  /// </summary>
  private static readonly byte[,] _PrefixVlc = { { 1, 0 }, { 0, 0 }, { 0, 1 } };

  /// <summary>Beyond this a Rice parameter cannot be reached by any value a coefficient can take.</summary>
  private const int _MAXIMUM_PARAMETER = 24;

  /// <summary>The parsing process for variable-length codes, RFC 9924, Figure 26.</summary>
  internal static int ReadVlc(ref ApvBitReader bits, int k) {
    var symbol = 0;
    var parseExpGolomb = false;

    if (bits.Bit() == 0) {
      if (bits.Bit() == 0) {
        symbol += 1 << k;
      } else {
        symbol += 2 << k;
        parseExpGolomb = true;
      }
    }

    if (parseExpGolomb)
      while (bits.Bit() == 0) {
        symbol += 1 << k;
        if (++k > _MAXIMUM_PARAMETER)
          throw new InvalidDataException("An APV variable-length code has a longer prefix than any coefficient value needs.");
      }

    if (k > 0)
      symbol += (int)bits.Bits(k);

    return symbol;
  }

  /// <summary>The codeword generation process, RFC 9924, Figure 27.</summary>
  internal static void WriteVlc(ApvBitWriter bits, int value, int k) {
    var symbol = value;
    var prefixRow = Math.Min(value >> k, 2);
    var bitCount = 0;

    while (symbol >= 1 << k) {
      symbol -= 1 << k;
      bits.Bit(bitCount < 2 ? _PrefixVlc[prefixRow, bitCount] : 0);
      if (bitCount >= 2)
        ++k;
      ++bitCount;
    }

    bits.Bit(bitCount < 2 ? _PrefixVlc[prefixRow, bitCount] : 1);
    if (k > 0)
      bits.Bits((uint)symbol, k);
  }

  /// <summary>
  /// Reads one 8x8 block's coefficients, RFC 9924, Figures 22 and 23, into <paramref name="coefficients"/>
  /// in raster order. The span must be zero on entry.
  /// </summary>
  internal static void DecodeBlock(ref ApvBitReader bits, scoped Span<int> coefficients, ref ApvEntropyState state) {
    var absDcDifference = ReadVlc(ref bits, state.DcParameter);
    var dc = state.PreviousDc;
    if (absDcDifference != 0)
      dc += bits.Bit() == 0 ? absDcDifference : -absDcDifference;

    if (dc is < short.MinValue or > short.MaxValue)
      throw new InvalidDataException($"An APV DC coefficient decodes to {dc}, outside the range RFC 9924, 5.3.15 allows.");

    coefficients[0] = dc;
    state.PreviousDc = dc;
    state.DcParameter = Math.Min(absDcDifference >> 1, 5);

    var scanPosition = 1;
    var runParameter = 0;
    var levelParameter = state.FirstAcParameter;
    var firstAc = true;
    while (true) {
      var run = ReadVlc(ref bits, runParameter);
      if (run > 64 - scanPosition)
        throw new InvalidDataException($"An APV zero run of {run} at scan position {scanPosition} steps past the end of the block.");

      scanPosition += run;
      if (scanPosition == 64)
        return;

      runParameter = Math.Min(run >> 2, 2);

      var level = ReadVlc(ref bits, levelParameter) + 1;
      var value = bits.Bit() == 0 ? level : -level;
      if (value is < short.MinValue or > short.MaxValue)
        throw new InvalidDataException($"An APV AC coefficient decodes to {value}, outside the range RFC 9924, 5.3.15 allows.");

      coefficients[ZigZag[scanPosition++]] = value;
      levelParameter = Math.Min(level >> 2, 4);
      if (firstAc) {
        firstAc = false;
        state.FirstAcParameter = levelParameter;
      }

      if (scanPosition == 64)
        return;
    }
  }

  /// <summary>Writes one 8x8 block whose coefficients are given in raster order.</summary>
  internal static void EncodeBlock(ApvBitWriter bits, ReadOnlySpan<int> coefficients, ref ApvEntropyState state) {
    var dc = coefficients[0];
    var difference = dc - state.PreviousDc;
    var absDifference = Math.Abs(difference);
    WriteVlc(bits, absDifference, state.DcParameter);
    if (absDifference != 0)
      bits.Bit(difference < 0 ? 1 : 0);

    state.PreviousDc = dc;
    state.DcParameter = Math.Min(absDifference >> 1, 5);

    var runParameter = 0;
    var levelParameter = state.FirstAcParameter;
    var firstAc = true;
    var run = 0;
    for (var scanPosition = 1; scanPosition < 64; ++scanPosition) {
      var value = coefficients[ZigZag[scanPosition]];
      if (value == 0) {
        ++run;
        continue;
      }

      WriteVlc(bits, run, runParameter);
      runParameter = Math.Min(run >> 2, 2);
      run = 0;

      var level = Math.Abs(value);
      WriteVlc(bits, level - 1, levelParameter);
      bits.Bit(value < 0 ? 1 : 0);
      levelParameter = Math.Min(level >> 2, 4);
      if (firstAc) {
        firstAc = false;
        state.FirstAcParameter = levelParameter;
      }
    }

    // A block ending in zeros states the run that reaches its end, Figure 23.
    if (run > 0)
      WriteVlc(bits, run, runParameter);
  }

  /// <summary>The zig-zag scan of RFC 9924, Figure 5, for a block of the given size.</summary>
  private static byte[] _BuildZigZag(int width, int height) {
    var scan = new byte[width * height];
    var position = 1;
    for (var line = 1; line < width + height - 1; ++line) {
      if ((line & 1) != 0) {
        var x = Math.Min(line, width - 1);
        var y = Math.Max(0, line - (width - 1));
        for (; x >= 0 && y < height; --x, ++y)
          scan[position++] = (byte)(y * width + x);
      } else {
        var y = Math.Min(line, height - 1);
        var x = Math.Max(0, line - (height - 1));
        for (; y >= 0 && x < width; ++x, --y)
          scan[position++] = (byte)(y * width + x);
      }
    }

    return scan;
  }
}
