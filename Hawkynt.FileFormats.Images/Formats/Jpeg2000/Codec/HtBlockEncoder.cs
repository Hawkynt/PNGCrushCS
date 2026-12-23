using System;
using System.Collections.Generic;
using System.Numerics;

namespace FileFormat.Jpeg2000.Codec;

/// <summary>
/// Codes one code-block with the High-Throughput block coder of ITU-T T.814 | ISO/IEC 15444-15
/// clause 7: a single HT cleanup pass, as every HT encoder in practice emits.
/// </summary>
/// <remarks>
/// Converted from OpenJPH's <c>ojph_block_encoder.cpp</c> (<c>ojph_encode_codeblock32</c> and the
/// table set-up before it), Copyright (c) 2019 Aous Naman, Copyright (c) 2019 Kakadu Software Pty Ltd,
/// Copyright (c) 2019 The University of New South Wales, under the BSD 2-Clause licence reproduced in
/// THIRD-PARTY-NOTICE.OpenJPH.txt. The VLC source tables are T.814 Tables C.2/C.3, shared with the
/// decoder in <see cref="HtVlcTables"/>.
/// <para>
/// The caller signals the block with <c>missing MSBs = Kmax - 1</c> and one coding pass, as OpenJPH
/// does: the cleanup pass then sits on the least significant bit-plane and carries every magnitude
/// bit, so the coding is lossless with respect to the quantized coefficients.
/// </para>
/// </remarks>
internal static class HtBlockEncoder {

  // index (c_q << 8) + (rho << 4) + eps; value (cwd << 8) + (cwd_len << 4) + e_k
  private static readonly ushort[] _vlcTable0 = _BuildVlcTable(HtVlcTables.Initial);
  private static readonly ushort[] _vlcTable1 = _BuildVlcTable(HtVlcTables.NonInitial);
  private static readonly (byte Pre, byte PreLength, byte Suffix, byte SuffixLength)[] _uvlc = _BuildUvlcTable();
  private static readonly int[] _melExponent = [0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 5];

  /// <summary>Codes the quantized coefficients (row-major, <paramref name="width"/> by <paramref name="height"/>).</summary>
  /// <returns>The cleanup segment; empty when every coefficient is zero (the block is then not included).</returns>
  internal static byte[] Encode(int[] coefficients, int width, int height) {
    var any = false;
    foreach (var c in coefficients)
      if (c != 0) {
        any = true;
        break;
      }
    if (!any)
      return [];

    var mel = new MelWriter();
    var vlc = new VlcWriter();
    var ms = new MagSgnWriter();

    var eVal = new byte[width / 2 + 4];
    var cxVal = new byte[width / 2 + 4];
    Span<int> eQ = stackalloc int[8];
    Span<uint> s = stackalloc uint[8];
    Span<int> rho = stackalloc int[2];
    Span<int> eQmax = stackalloc int[2];

    // Initial line pair of quads.
    var lep = 0;
    var lcxp = 0;
    eVal[0] = 0;
    cxVal[0] = 0;
    var cQ0 = 0;
    for (var x = 0; x < width; x += 4) {
      _LoadQuad(coefficients, width, height, 0, x, eQ, s, 0, ref rho[0], ref eQmax[0]);

      var uq0Full = Math.Max(eQmax[0], 1);
      var uQ0 = uq0Full - 1;
      var uQ1 = 0;
      var eps0 = uQ0 > 0 ? _Eps(eQ, 0, eQmax[0]) : 0;

      eVal[lep] = (byte)Math.Max(eVal[lep], eQ[1]);
      ++lep;
      eVal[lep] = (byte)eQ[3];
      cxVal[lcxp] = (byte)(cxVal[lcxp] | ((rho[0] & 2) >> 1));
      ++lcxp;
      cxVal[lcxp] = (byte)((rho[0] & 8) >> 3);

      var tuple0 = _vlcTable0[(cQ0 << 8) + (rho[0] << 4) + eps0];
      vlc.Encode(tuple0 >> 8, (tuple0 >> 4) & 7);
      if (cQ0 == 0)
        mel.Encode(rho[0] != 0);
      _EmitMagSgn(ms, rho[0], uq0Full, tuple0, s, 0);

      if (x + 2 < width) {
        _LoadQuad(coefficients, width, height, 0, x + 2, eQ, s, 4, ref rho[1], ref eQmax[1]);

        var cQ1 = (rho[0] >> 1) | (rho[0] & 1);
        var uq1Full = Math.Max(eQmax[1], 1);
        uQ1 = uq1Full - 1;
        var eps1 = uQ1 > 0 ? _Eps(eQ, 4, eQmax[1]) : 0;

        eVal[lep] = (byte)Math.Max(eVal[lep], eQ[5]);
        ++lep;
        eVal[lep] = (byte)eQ[7];
        // OpenJPH writes "lcxp[0] |= lcxp[0] | ..." here, which is the same as "|=".
        cxVal[lcxp] = (byte)(cxVal[lcxp] | ((rho[1] & 2) >> 1));
        ++lcxp;
        cxVal[lcxp] = (byte)((rho[1] & 8) >> 3);

        var tuple1 = _vlcTable0[(cQ1 << 8) + (rho[1] << 4) + eps1];
        vlc.Encode(tuple1 >> 8, (tuple1 >> 4) & 7);
        if (cQ1 == 0)
          mel.Encode(rho[1] != 0);
        _EmitMagSgn(ms, rho[1], uq1Full, tuple1, s, 4);
      }

      if (uQ0 > 0 && uQ1 > 0)
        mel.Encode(Math.Min(uQ0, uQ1) > 2);

      if (uQ0 > 2 && uQ1 > 2) {
        vlc.Encode(_uvlc[uQ0 - 2].Pre, _uvlc[uQ0 - 2].PreLength);
        vlc.Encode(_uvlc[uQ1 - 2].Pre, _uvlc[uQ1 - 2].PreLength);
        vlc.Encode(_uvlc[uQ0 - 2].Suffix, _uvlc[uQ0 - 2].SuffixLength);
        vlc.Encode(_uvlc[uQ1 - 2].Suffix, _uvlc[uQ1 - 2].SuffixLength);
      } else if (uQ0 > 2 && uQ1 > 0) {
        vlc.Encode(_uvlc[uQ0].Pre, _uvlc[uQ0].PreLength);
        vlc.Encode(uQ1 - 1, 1);
        vlc.Encode(_uvlc[uQ0].Suffix, _uvlc[uQ0].SuffixLength);
      } else {
        vlc.Encode(_uvlc[uQ0].Pre, _uvlc[uQ0].PreLength);
        vlc.Encode(_uvlc[uQ1].Pre, _uvlc[uQ1].PreLength);
        vlc.Encode(_uvlc[uQ0].Suffix, _uvlc[uQ0].SuffixLength);
        vlc.Encode(_uvlc[uQ1].Suffix, _uvlc[uQ1].SuffixLength);
      }

      cQ0 = (rho[1] >> 1) | (rho[1] & 1);
      s.Clear();
      eQ.Clear();
      rho.Clear();
      eQmax.Clear();
    }

    eVal[lep + 1] = 0;

    // Non-initial line pairs.
    for (var y = 2; y < height; y += 2) {
      lep = 0;
      var maxE = Math.Max(eVal[0], eVal[1]) - 1;
      eVal[0] = 0;
      lcxp = 0;
      cQ0 = cxVal[0] + (cxVal[1] << 2);
      cxVal[0] = 0;

      for (var x = 0; x < width; x += 4) {
        _LoadQuad(coefficients, width, height, y, x, eQ, s, 0, ref rho[0], ref eQmax[0]);

        var kappa = (rho[0] & (rho[0] - 1)) != 0 ? Math.Max(1, maxE) : 1;
        var uq0Full = Math.Max(eQmax[0], kappa);
        var uQ0 = uq0Full - kappa;
        var uQ1 = 0;
        var eps0 = uQ0 > 0 ? _Eps(eQ, 0, eQmax[0]) : 0;

        eVal[lep] = (byte)Math.Max(eVal[lep], eQ[1]);
        ++lep;
        maxE = Math.Max(eVal[lep], eVal[lep + 1]) - 1;
        eVal[lep] = (byte)eQ[3];
        cxVal[lcxp] = (byte)(cxVal[lcxp] | ((rho[0] & 2) >> 1));
        ++lcxp;
        var cQ1 = cxVal[lcxp] + (cxVal[lcxp + 1] << 2);
        cxVal[lcxp] = (byte)((rho[0] & 8) >> 3);

        var tuple0 = _vlcTable1[(cQ0 << 8) + (rho[0] << 4) + eps0];
        vlc.Encode(tuple0 >> 8, (tuple0 >> 4) & 7);
        if (cQ0 == 0)
          mel.Encode(rho[0] != 0);
        _EmitMagSgn(ms, rho[0], uq0Full, tuple0, s, 0);

        if (x + 2 < width) {
          _LoadQuad(coefficients, width, height, y, x + 2, eQ, s, 4, ref rho[1], ref eQmax[1]);

          kappa = (rho[1] & (rho[1] - 1)) != 0 ? Math.Max(1, maxE) : 1;
          cQ1 |= ((rho[0] & 4) >> 1) | ((rho[0] & 8) >> 2);
          var uq1Full = Math.Max(eQmax[1], kappa);
          uQ1 = uq1Full - kappa;
          var eps1 = uQ1 > 0 ? _Eps(eQ, 4, eQmax[1]) : 0;

          eVal[lep] = (byte)Math.Max(eVal[lep], eQ[5]);
          ++lep;
          maxE = Math.Max(eVal[lep], eVal[lep + 1]) - 1;
          eVal[lep] = (byte)eQ[7];
          cxVal[lcxp] = (byte)(cxVal[lcxp] | ((rho[1] & 2) >> 1));
          ++lcxp;
          cQ0 = cxVal[lcxp] + (cxVal[lcxp + 1] << 2);
          cxVal[lcxp] = (byte)((rho[1] & 8) >> 3);

          var tuple1 = _vlcTable1[(cQ1 << 8) + (rho[1] << 4) + eps1];
          vlc.Encode(tuple1 >> 8, (tuple1 >> 4) & 7);
          if (cQ1 == 0)
            mel.Encode(rho[1] != 0);
          _EmitMagSgn(ms, rho[1], uq1Full, tuple1, s, 4);
        }

        vlc.Encode(_uvlc[uQ0].Pre, _uvlc[uQ0].PreLength);
        vlc.Encode(_uvlc[uQ1].Pre, _uvlc[uQ1].PreLength);
        vlc.Encode(_uvlc[uQ0].Suffix, _uvlc[uQ0].SuffixLength);
        vlc.Encode(_uvlc[uQ1].Suffix, _uvlc[uQ1].SuffixLength);

        cQ0 |= ((rho[1] & 4) >> 1) | ((rho[1] & 8) >> 2);
        s.Clear();
        eQ.Clear();
        rho.Clear();
        eQmax.Clear();
      }
    }

    _TerminateMelVlc(mel, vlc);
    ms.Terminate();

    var melVlcLength = mel.Bytes.Count + vlc.Bytes.Count;
    if (melVlcLength >= 1 << 12)
      throw new InvalidOperationException("HTJ2K: the MEL and VLC segments outgrew the 12-bit interface locator.");

    var result = new byte[ms.Bytes.Count + melVlcLength];
    ms.Bytes.CopyTo(result, 0);
    mel.Bytes.CopyTo(result, ms.Bytes.Count);
    var at = ms.Bytes.Count + mel.Bytes.Count;
    for (var i = vlc.Bytes.Count - 1; i >= 0; --i)
      result[at++] = vlc.Bytes[i];

    // The interface locator word: the MEL+VLC length, split over the last two bytes (T.814 7.1.2).
    result[^1] = (byte)(melVlcLength >> 4);
    result[^2] = (byte)((result[^2] & 0xF0) | (melVlcLength & 0xF));
    return result;
  }

  /// <summary>Reads one quad (two columns of two rows) into slots [slot, slot+4) of e_q and s.</summary>
  private static void _LoadQuad(
    int[] coefficients, int width, int height, int y, int x,
    Span<int> eQ, Span<uint> s, int slot, ref int rho, ref int eQmax
  ) {
    var hasBelow = y + 1 < height;
    _Sample(coefficients[y * width + x], 1, eQ, s, slot, ref rho, ref eQmax);
    _Sample(hasBelow ? coefficients[(y + 1) * width + x] : 0, 2, eQ, s, slot + 1, ref rho, ref eQmax);
    if (x + 1 < width) {
      _Sample(coefficients[y * width + x + 1], 4, eQ, s, slot + 2, ref rho, ref eQmax);
      _Sample(hasBelow ? coefficients[(y + 1) * width + x + 1] : 0, 8, eQ, s, slot + 3, ref rho, ref eQmax);
    }
  }

  private static void _Sample(int q, int bit, Span<int> eQ, Span<uint> s, int slot, ref int rho, ref int eQmax) {
    if (q == 0)
      return;

    // val = 2 mu; e = bit length of (2 mu - 1); s = 2 (mu - 1) + sign.
    var val = 2u * (uint)Math.Abs((long)q);
    rho += bit;
    eQ[slot] = 32 - BitOperations.LeadingZeroCount(val - 1);
    eQmax = Math.Max(eQmax, eQ[slot]);
    s[slot] = val - 2 + (q < 0 ? 1u : 0u);
  }

  private static int _Eps(Span<int> eQ, int slot, int eQmax)
    => (eQ[slot] == eQmax ? 1 : 0)
       | (eQ[slot + 1] == eQmax ? 2 : 0)
       | (eQ[slot + 2] == eQmax ? 4 : 0)
       | (eQ[slot + 3] == eQmax ? 8 : 0);

  private static void _EmitMagSgn(MagSgnWriter ms, int rho, int uq, ushort tuple, Span<uint> s, int slot) {
    for (var i = 0; i < 4; ++i) {
      var m = (rho & (1 << i)) != 0 ? uq - ((tuple >> i) & 1) : 0;
      ms.Encode(m >= 32 ? s[slot + i] : s[slot + i] & ((1u << m) - 1), m);
    }
  }

  private static void _TerminateMelVlc(MelWriter mel, VlcWriter vlc) {
    if (mel.Run > 0)
      mel.EmitBit(1);

    mel.Pending <<= mel.RemainingBits;
    var melMask = (0xFF << mel.RemainingBits) & 0xFF;
    var vlcMask = 0xFF >> (8 - vlc.UsedBits);
    if ((melMask | vlcMask) == 0)
      return;

    var fuse = mel.Pending | vlc.Pending;
    if ((((fuse ^ mel.Pending) & melMask) | ((fuse ^ vlc.Pending) & vlcMask)) == 0 && fuse != 0xFF && vlc.Bytes.Count > 1)
      mel.Bytes.Add((byte)fuse);
    else {
      mel.Bytes.Add((byte)mel.Pending);
      vlc.Bytes.Add((byte)vlc.Pending);
    }
  }

  private sealed class MelWriter {
    internal readonly List<byte> Bytes = [];
    internal int RemainingBits = 8;
    internal int Pending;
    internal int Run;
    private int _k;
    private int _threshold = 1;

    internal void EmitBit(int v) {
      this.Pending = (this.Pending << 1) + v;
      if (--this.RemainingBits != 0)
        return;
      this.Bytes.Add((byte)this.Pending);
      this.RemainingBits = this.Pending == 0xFF ? 7 : 8;
      this.Pending = 0;
    }

    internal void Encode(bool bit) {
      if (!bit) {
        if (++this.Run < this._threshold)
          return;
        this.EmitBit(1);
        this.Run = 0;
        this._k = Math.Min(12, this._k + 1);
        this._threshold = 1 << _melExponent[this._k];
        return;
      }

      this.EmitBit(0);
      var t = _melExponent[this._k];
      while (t > 0)
        this.EmitBit((this.Run >> --t) & 1);
      this.Run = 0;
      this._k = Math.Max(0, this._k - 1);
      this._threshold = 1 << _melExponent[this._k];
    }
  }

  /// <summary>The VLC segment grows backwards from the end of the block; bytes are kept in emission order.</summary>
  private sealed class VlcWriter {
    internal readonly List<byte> Bytes = [0xFF];
    internal int UsedBits = 4;
    internal int Pending = 0xF;
    private bool _lastGreaterThan8F = true;

    internal void Encode(int codeword, int length) {
      while (length > 0) {
        var available = 8 - (this._lastGreaterThan8F ? 1 : 0) - this.UsedBits;
        var t = Math.Min(available, length);
        this.Pending |= (codeword & ((1 << t) - 1)) << this.UsedBits;
        this.UsedBits += t;
        available -= t;
        length -= t;
        codeword >>= t;
        if (available != 0)
          continue;

        if (this._lastGreaterThan8F && this.Pending != 0x7F) {
          this._lastGreaterThan8F = false;
          continue; // one bit is left: no stuffing is needed after all
        }

        this.Bytes.Add((byte)this.Pending);
        this._lastGreaterThan8F = this.Pending > 0x8F;
        this.Pending = 0;
        this.UsedBits = 0;
      }
    }
  }

  private sealed class MagSgnWriter {
    internal readonly List<byte> Bytes = [];
    private int _maxBits = 8;
    private int _usedBits;
    private uint _pending;

    internal void Encode(uint codeword, int length) {
      while (length > 0) {
        var t = Math.Min(this._maxBits - this._usedBits, length);
        this._pending |= (codeword & ((1u << t) - 1)) << this._usedBits;
        this._usedBits += t;
        codeword = t >= 32 ? 0 : codeword >> t;
        length -= t;
        if (this._usedBits < this._maxBits)
          continue;
        this.Bytes.Add((byte)this._pending);
        this._maxBits = this._pending == 0xFF ? 7 : 8;
        this._pending = 0;
        this._usedBits = 0;
      }
    }

    internal void Terminate() {
      if (this._usedBits != 0) {
        var t = this._maxBits - this._usedBits;
        this._pending |= (0xFFu & ((1u << t) - 1)) << this._usedBits;
        if (this._pending != 0xFF)
          this.Bytes.Add((byte)this._pending);
      } else if (this._maxBits == 7)
        this.Bytes.RemoveAt(this.Bytes.Count - 1);
    }
  }

  private static ushort[] _BuildVlcTable(byte[] source) {
    const int Columns = 7; // c_q, rho, u_off, e_k, e_1, cwd, cwd_len
    var rows = source.Length / Columns;
    var table = new ushort[2048];
    for (var i = 0; i < 2048; ++i) {
      int cQ = i >> 8, rho = (i >> 4) & 0xF, emb = i & 0xF;
      if ((emb & rho) != emb || (rho == 0 && cQ == 0))
        continue;

      var best = -1;
      if (emb != 0) {
        var bestOnes = -1;
        for (var j = 0; j < rows; ++j) {
          var r = j * Columns;
          if (source[r] != cQ || source[r + 1] != rho || source[r + 2] != 1 || (emb & source[r + 3]) != source[r + 4])
            continue;
          // The shortest codeword with the most bits set in e_k; later rows win ties, as in OpenJPH.
          var ones = BitOperations.PopCount(source[r + 3]);
          if (ones >= bestOnes) {
            best = j;
            bestOnes = ones;
          }
        }
      } else
        for (var j = 0; j < rows; ++j) {
          var r = j * Columns;
          if (source[r] == cQ && source[r + 1] == rho && source[r + 2] == 0) {
            best = j;
            break;
          }
        }

      if (best < 0)
        throw new InvalidOperationException($"HTJ2K VLC table has no codeword for context {cQ}, rho {rho}, eps {emb}.");
      var row = best * Columns;
      table[i] = (ushort)((source[row + 5] << 8) + (source[row + 6] << 4) + source[row + 3]);
    }
    return table;
  }

  private static (byte, byte, byte, byte)[] _BuildUvlcTable() {
    // u values 0..74; the extension (u > 32) is never needed for 32-bit samples.
    var table = new (byte, byte, byte, byte)[75];
    table[0] = (0, 0, 0, 0);
    table[1] = (1, 1, 0, 0);
    table[2] = (2, 2, 0, 0);
    table[3] = (4, 3, 0, 1);
    table[4] = (4, 3, 1, 1);
    for (var i = 5; i < 33; ++i)
      table[i] = (0, 3, (byte)(i - 5), 5);
    for (var i = 33; i < 75; ++i)
      table[i] = (0, 3, (byte)(28 + (i - 33) % 4), 5);
    return table;
  }
}
