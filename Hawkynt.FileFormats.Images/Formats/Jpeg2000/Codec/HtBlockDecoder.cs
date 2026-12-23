using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Jpeg2000.Codec;

/// <summary>
/// The high-throughput (HT) block decoder of JPEG 2000 Part 15, ITU-T T.814 clause 7: the cleanup
/// pass (MEL, VLC and MagSgn segments) and the optional significance-propagation and
/// magnitude-refinement passes that follow it.
/// </summary>
/// <remarks>
/// Converted from OpenJPH's scalar 32-bit decoder, <c>ojph_block_decoder32.cpp</c> and the table
/// set-up in <c>ojph_block_common.cpp</c> (BSD-2-Clause, Aous Naman, Kakadu Software, UNSW; see
/// THIRD-PARTY-NOTICE.OpenJPH.txt). OpenJPH reads its four bit-streams four bytes at a time, with
/// alignment tricks that do not change a single decoded bit; here each stream is a small reader that
/// takes one byte at a time and applies the same unstuffing rule, which is the part that matters.
/// <para/>
/// Samples come back in OpenJPH's sign-magnitude form, sign in bit 31 and the magnitude with its
/// bin-centre bit sitting so that the band's most significant magnitude bit is bit 30. The caller
/// turns that into the doubled-magnitude convention the Part 1 block coder hands out.
/// </remarks>
internal static class HtBlockDecoder {

  private static readonly ushort[] _vlcTable0 = _BuildVlcTable(HtVlcTables.Initial);
  private static readonly ushort[] _vlcTable1 = _BuildVlcTable(HtVlcTables.NonInitial);
  private static readonly ushort[] _uvlcTable0 = new ushort[256 + 64];
  private static readonly ushort[] _uvlcTable1 = new ushort[256];

  static HtBlockDecoder() => _BuildUvlcTables();

  /// <summary>
  /// Decodes one HT code-block into signed, doubled magnitudes: the integer coefficient times two,
  /// plus one where the reconstruction sits at the middle of its last interval.
  /// </summary>
  /// <param name="data">The cleanup segment followed by the refinement segment.</param>
  /// <param name="cleanupLength">Lcup, the cleanup segment's length.</param>
  /// <param name="refinementLength">The SigProp and MagRef segment's length.</param>
  /// <param name="passes">1, 2 or 3 coding passes.</param>
  /// <param name="missingMsbs">The signalled zero bit-planes, placeholder passes included.</param>
  /// <param name="magnitudeBits">The band's Mb (K_max).</param>
  /// <param name="stripeCausal">Whether code-block style 0x08 is set.</param>
  internal static int[] Decode(
    byte[] data,
    int cleanupLength,
    int refinementLength,
    int passes,
    int missingMsbs,
    int magnitudeBits,
    int width,
    int height,
    bool stripeCausal
  ) {
    var result = new int[width * height];
    if (width <= 0 || height <= 0 || passes <= 0 || cleanupLength <= 0)
      return result;

    if (magnitudeBits > 30)
      throw new NotSupportedException($"An HTJ2K band with {magnitudeBits} magnitude bit-planes needs more than 32-bit samples.");
    if (passes > 1 && refinementLength == 0)
      passes = 1;
    if (passes > 3)
      throw new InvalidDataException($"An HTJ2K code-block set holds at most three passes, not {passes}.");
    if (missingMsbs >= 30)
      throw new NotSupportedException("An HTJ2K code-block whose cleanup pass sits below bit-plane one is not implemented.");
    if (missingMsbs == 29)
      passes = 1;
    if (cleanupLength < 2 || cleanupLength + refinementLength > data.Length)
      throw new InvalidDataException("An HTJ2K code-block's segment lengths do not match its data.");

    var p = 30 - missingMsbs;
    var lcup = cleanupLength;
    var scup = (data[lcup - 1] << 4) + (data[lcup - 2] & 0xF);
    if (scup < 2 || scup > lcup || scup > 4079)
      throw new InvalidDataException("An HTJ2K cleanup segment states an impossible MEL and VLC length.");

    var stride = width;
    var decoded = new uint[stride * (height + 4)];
    var quadRows = (height + 1) / 2 + 2;
    var sstr = (int)(((uint)width + 2 + 7) & ~7u);
    var scratch = new ushort[sstr * quadRows + 8];
    var mmsbp2 = (uint)missingMsbs + 2;

    _DecodeVlcAndMel(data, lcup, scup, width, height, sstr, scratch);
    _DecodeMagSgn(data, lcup - scup, width, height, sstr, scratch, decoded, stride, p, mmsbp2);

    if (passes > 1) {
      var mstr = (int)((((uint)width + 3) >> 2) + 2 + 7 & ~7u);
      var sigma = new ushort[mstr * ((height + 3) / 4 + 2) + 8];
      _BuildSigma(width, height, sstr, scratch, mstr, sigma);
      _SignificancePropagation(data, lcup, refinementLength, width, height, stride, decoded, mstr, sigma, p, stripeCausal);
      if (passes > 2)
        _MagnitudeRefinement(data, lcup, refinementLength, width, height, stride, decoded, mstr, sigma, p);
    }

    var shift = 30 - magnitudeBits;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var value = decoded[y * stride + x];
        var magnitude = (int)((value & 0x7FFFFFFFu) >> shift);
        result[y * width + x] = (value & 0x80000000u) != 0 ? -magnitude : magnitude;
      }

    return result;
  }

  private static void _DecodeVlcAndMel(byte[] data, int lcup, int scup, int width, int height, int sstr, ushort[] scratch) {
    var mel = new MelReader(data, lcup - scup, scup - 1);
    var vlc = new ReverseReader(data, lcup, scup);
    var run = mel.GetRun();
    uint cq = 0;
    var sp = 0;

    for (var x = 0; x < width; sp += 4) {
      var vlcValue = vlc.Fetch();
      var t0 = _vlcTable0[cq + (vlcValue & 0x7F)];
      if (cq == 0) {
        run -= 2;
        t0 = run == -1 ? t0 : (ushort)0;
        if (run < 0)
          run = mel.GetRun();
      }
      scratch[sp] = t0;
      x += 2;

      cq = ((t0 & 0x10u) << 3) | ((t0 & 0xE0u) << 2);
      vlcValue = vlc.Advance(t0 & 0x7);

      var t1 = _vlcTable0[cq + (vlcValue & 0x7F)];
      if (cq == 0 && x < width) {
        run -= 2;
        t1 = run == -1 ? t1 : (ushort)0;
        if (run < 0)
          run = mel.GetRun();
      }
      t1 = x < width ? t1 : (ushort)0;
      scratch[sp + 2] = t1;
      x += 2;

      cq = ((t1 & 0x10u) << 3) | ((t1 & 0xE0u) << 2);
      vlcValue = vlc.Advance(t1 & 0x7);

      var uvlcMode = ((t0 & 0x8u) << 3) | ((t1 & 0x8u) << 4);
      if (uvlcMode == 0xC0) {
        run -= 2;
        uvlcMode += run == -1 ? 0x40u : 0;
        if (run < 0)
          run = mel.GetRun();
      }

      uint entry = _uvlcTable0[uvlcMode + (vlcValue & 0x3F)];
      vlcValue = vlc.Advance(entry & 0x7);
      entry >>= 3;
      var length = entry & 0xF;
      var suffix = vlcValue & ((1u << (int)length) - 1);
      vlc.Advance(length);
      entry >>= 4;
      length = entry & 0x7;
      entry >>= 3;
      scratch[sp + 1] = (ushort)(1 + (entry & 7) + (suffix & ~(0xFFu << (int)length)));
      scratch[sp + 3] = (ushort)(1 + (entry >> 3) + (suffix >> (int)length));
    }
    scratch[sp] = scratch[sp + 1] = 0;

    for (var y = 2; y < height; y += 2) {
      cq = 0;
      sp = (y >> 1) * sstr;
      for (var x = 0; x < width; sp += 4) {
        cq |= (scratch[sp - sstr] & 0xA0u) << 2;
        cq |= (scratch[sp + 2 - sstr] & 0x20u) << 4;

        var vlcValue = vlc.Fetch();
        var t0 = _vlcTable1[cq + (vlcValue & 0x7F)];
        if (cq == 0) {
          run -= 2;
          t0 = run == -1 ? t0 : (ushort)0;
          if (run < 0)
            run = mel.GetRun();
        }
        scratch[sp] = t0;
        x += 2;

        cq = ((t0 & 0x40u) << 2) | ((t0 & 0x80u) << 1);
        cq |= scratch[sp - sstr] & 0x80u;
        cq |= (scratch[sp + 2 - sstr] & 0xA0u) << 2;
        cq |= (scratch[sp + 4 - sstr] & 0x20u) << 4;
        vlcValue = vlc.Advance(t0 & 0x7);

        var t1 = _vlcTable1[cq + (vlcValue & 0x7F)];
        if (cq == 0 && x < width) {
          run -= 2;
          t1 = run == -1 ? t1 : (ushort)0;
          if (run < 0)
            run = mel.GetRun();
        }
        t1 = x < width ? t1 : (ushort)0;
        scratch[sp + 2] = t1;
        x += 2;

        cq = ((t1 & 0x40u) << 2) | ((t1 & 0x80u) << 1);
        cq |= scratch[sp + 2 - sstr] & 0x80u;
        vlcValue = vlc.Advance(t1 & 0x7);

        var uvlcMode = ((t0 & 0x8u) << 3) | ((t1 & 0x8u) << 4);
        uint entry = _uvlcTable1[uvlcMode + (vlcValue & 0x3F)];
        vlcValue = vlc.Advance(entry & 0x7);
        entry >>= 3;
        var length = entry & 0xF;
        var suffix = vlcValue & ((1u << (int)length) - 1);
        vlc.Advance(length);
        entry >>= 4;
        length = entry & 0x7;
        entry >>= 3;
        scratch[sp + 1] = (ushort)((entry & 7) + (suffix & ~(0xFFu << (int)length)));
        scratch[sp + 3] = (ushort)((entry >> 3) + (suffix >> (int)length));
      }
      scratch[sp] = scratch[sp + 1] = 0;
    }
  }

  private static void _DecodeMagSgn(
    byte[] data,
    int length,
    int width,
    int height,
    int sstr,
    ushort[] scratch,
    uint[] decoded,
    int stride,
    int p,
    uint mmsbp2
  ) {
    var vn = new uint[width / 2 + 8];
    var magsgn = new ForwardReader(data, 0, length, 0xFF);

    uint Sample(uint inf, uint uq, int bit, ref uint v) {
      v = 0;
      if ((inf & (1u << (4 + bit))) == 0)
        return 0;

      var ms = magsgn.Fetch();
      var mn = (int)uq - (int)((inf >> (12 + bit)) & 1);
      if (mn is < 0 or > 31)
        throw new InvalidDataException("An HTJ2K sample codes an impossible number of magnitude bits.");
      magsgn.Advance(mn);
      var value = ms << 31;
      v = ms & (uint)((1UL << mn) - 1);
      v |= ((inf >> (8 + bit)) & 1) << mn;
      v |= 1;
      return value | ((v + 2) << (p - 1));
    }

    for (var y = 0; y < height; y += 2) {
      var sp = (y >> 1) * sstr;
      var vp = 0;
      var dp = y * stride;
      uint previous = 0;
      for (var x = 0; x < width; sp += 2, ++vp) {
        uint inf = scratch[sp];
        uint uq = scratch[sp + 1];
        if (y > 0) {
          var gamma = inf & 0xF0;
          gamma &= gamma - 0x10;
          var emax = (uint)BitOperations.Log2(vn[vp] | vn[vp + 1] | 2);
          var kappa = gamma != 0 ? emax : 1;
          uq += kappa;
        }
        if (uq > mmsbp2)
          throw new InvalidDataException("An HTJ2K quad codes more magnitude bits than its band has.");

        uint v = 0;
        decoded[dp] = Sample(inf, uq, 0, ref v);
        decoded[dp + stride] = Sample(inf, uq, 1, ref v);
        vn[vp] = previous | v;
        previous = 0;
        ++dp;
        if (++x >= width) {
          ++vp;
          break;
        }

        decoded[dp] = Sample(inf, uq, 2, ref v);
        decoded[dp + stride] = Sample(inf, uq, 3, ref v);
        previous = v;
        ++dp;
        ++x;
      }
      vn[vp] = previous;
    }
  }

  private static void _BuildSigma(int width, int height, int sstr, ushort[] scratch, int mstr, ushort[] sigma) {
    for (var y = 0; y < height; y += 4) {
      var sp = (y >> 1) * sstr;
      var dp = (y >> 2) * mstr;
      for (var x = 0; x < width; x += 4, sp += 4, ++dp) {
        uint t0 = ((scratch[sp] & 0x30u) >> 4) | ((scratch[sp] & 0xC0u) >> 2);
        t0 |= ((scratch[sp + 2] & 0x30u) << 4) | ((scratch[sp + 2] & 0xC0u) << 6);
        uint t1 = ((scratch[sp + sstr] & 0x30u) >> 2) | (scratch[sp + sstr] & 0xC0u);
        t1 |= ((scratch[sp + 2 + sstr] & 0x30u) << 6) | ((scratch[sp + 2 + sstr] & 0xC0u) << 8);
        sigma[dp] = (ushort)(t0 | t1);
      }
    }
  }

  private static void _SignificancePropagation(
    byte[] data,
    int lcup,
    int length,
    int width,
    int height,
    int stride,
    uint[] decoded,
    int mstr,
    ushort[] sigma,
    int p,
    bool stripeCausal
  ) {
    var previousRow = new ushort[(width + 3) / 4 + 8];
    var sigprop = new ForwardReader(data, lcup, length, 0);

    for (var y = 0; y < height; y += 4) {
      var pattern = 0xFFFFu;
      if (height - y < 4) {
        pattern = 0x7777u;
        if (height - y < 3) {
          pattern = 0x3333u;
          if (height - y < 2)
            pattern = 0x1111u;
        }
      }

      uint previous = 0;
      var prevSig = 0;
      var curSig = (y >> 2) * mstr;
      var dpp = y * stride;
      for (var x = 0; x < width; x += 4, ++curSig, ++prevSig) {
        var s = Math.Max(x + 4 - width, 0);
        pattern >>= s * 4;

        var ps = previousRow[prevSig] | ((uint)previousRow[prevSig + 1] << 16);
        var ns = sigma[curSig + mstr] | ((uint)sigma[curSig + mstr + 1] << 16);
        var u = (ps & 0x88888888u) >> 3;
        if (!stripeCausal)
          u |= (ns & 0x11111111u) << 3;

        var cs = sigma[curSig] | ((uint)sigma[curSig + 1] << 16);
        var mbr = cs;
        mbr |= (cs & 0x77777777u) << 1;
        mbr |= (cs & 0xEEEEEEEEu) >> 1;
        mbr |= u;
        var t = mbr;
        mbr |= t << 4;
        mbr |= t >> 4;
        mbr |= previous >> 12;
        mbr &= pattern;
        mbr &= ~cs;

        var newSig = mbr;
        if (newSig != 0) {
          var cwd = sigprop.Fetch();
          var count = 0;
          var columnMask = 0xFu;
          var inverseSig = ~cs & pattern;
          for (var i = 0; i < 16; i += 4, columnMask <<= 4) {
            if ((columnMask & newSig) == 0)
              continue;

            ReadOnlySpan<uint> spread = [0x33u, 0x76u, 0xECu, 0xC8u];
            var sampleMask = 0x1111u & columnMask;
            for (var row = 0; row < 4; ++row, sampleMask <<= 1) {
              if ((newSig & sampleMask) == 0)
                continue;
              newSig &= ~sampleMask;
              if ((cwd & 1) != 0)
                newSig |= (spread[row] << i) & inverseSig;
              cwd >>= 1;
              ++count;
            }
          }

          if (newSig != 0) {
            var dp = dpp + x;
            var value = 3u << (p - 2);
            columnMask = 0xFu;
            for (var i = 0; i < 4; ++i, ++dp, columnMask <<= 4) {
              if ((columnMask & newSig) == 0)
                continue;
              var sampleMask = 0x1111u & columnMask;
              for (var row = 0; row < 4; ++row, sampleMask += sampleMask) {
                if ((newSig & sampleMask) == 0)
                  continue;
                decoded[dp + row * stride] = (cwd << 31) | value;
                cwd >>= 1;
                ++count;
              }
            }
          }

          sigprop.Advance(count);
        }

        newSig |= cs;
        previousRow[prevSig] = (ushort)newSig;
        t = newSig;
        newSig |= (t & 0x7777u) << 1;
        newSig |= (t & 0xEEEEu) >> 1;
        previous = (newSig | u) & 0xF000u;
      }
    }
  }

  private static void _MagnitudeRefinement(
    byte[] data,
    int lcup,
    int length,
    int width,
    int height,
    int stride,
    uint[] decoded,
    int mstr,
    ushort[] sigma,
    int p
  ) {
    var magref = new ReverseReader(data, lcup + length - 1, length, refinement: true);
    var half = 1u << (p - 2);
    for (var y = 0; y < height; y += 4) {
      var curSig = (y >> 2) * mstr;
      var dpp = y * stride;
      for (var i = 0; i < width; i += 8, curSig += 2) {
        var cwd = magref.Fetch();
        var sig = sigma[curSig] | ((uint)sigma[curSig + 1] << 16);
        var columnMask = 0xFu;
        if (sig != 0)
          for (var j = 0; j < 8; ++j, columnMask <<= 4) {
            if ((sig & columnMask) == 0)
              continue;
            var dp = dpp + i + j;
            var sampleMask = 0x11111111u & columnMask;
            for (var k = 0; k < 4; ++k, sampleMask += sampleMask, dp += stride) {
              if ((sig & sampleMask) == 0)
                continue;
              var symbol = (1 - (cwd & 1)) << (p - 1);
              symbol |= half;
              decoded[dp] ^= symbol;
              cwd >>= 1;
            }
          }

        magref.Advance(BitOperations.PopCount(sig));
      }
    }
  }

  private static ushort[] _BuildVlcTable(byte[] source) {
    var table = new ushort[1024];
    for (var i = 0; i < 1024; ++i) {
      var cwd = i & 0x7F;
      var cq = i >> 7;
      for (var j = 0; j + 7 <= source.Length; j += 7) {
        if (source[j] != cq)
          continue;
        var length = source[j + 6];
        if (source[j + 5] != (cwd & ((1 << length) - 1)))
          continue;
        table[i] = (ushort)((source[j + 1] << 4) | (source[j + 2] << 3) | (source[j + 3] << 12) | (source[j + 4] << 8) | length);
      }
    }
    return table;
  }

  private static void _BuildUvlcTables() {
    // Index: the prefix codeword's low three bits. Entry: prefix length (2 bits), suffix length
    // (3 bits), u prefix value (3 bits) — ITU-T T.814 Table 3.
    ReadOnlySpan<byte> dec = [
      3 | (5 << 2) | (5 << 5),
      1 | (0 << 2) | (1 << 5),
      2 | (0 << 2) | (2 << 5),
      1 | (0 << 2) | (1 << 5),
      3 | (1 << 2) | (3 << 5),
      1 | (0 << 2) | (1 << 5),
      2 | (0 << 2) | (2 << 5),
      1 | (0 << 2) | (1 << 5),
    ];

    static ushort Pack(uint prefix, uint suffix, uint suffix0, uint u0, uint u1)
      => (ushort)(prefix | (suffix << 3) | (suffix0 << 7) | (u0 << 10) | (u1 << 13));

    for (uint i = 0; i < 256 + 64; ++i) {
      var mode = i >> 6;
      var vlc = i & 0x3F;
      if (mode == 0)
        continue;

      if (mode <= 2) {
        uint d = dec[(int)(vlc & 7)];
        var suffix = (d >> 2) & 7;
        var entry = Pack(d & 3, suffix, mode == 1 ? suffix : 0, mode == 1 ? d >> 5 : 0, mode == 1 ? 0 : d >> 5);
        _uvlcTable0[i] = entry;
        if (i < 256)
          _uvlcTable1[i] = entry;
        continue;
      }

      uint d0 = dec[(int)(vlc & 7)];
      var rest = vlc >> (int)(d0 & 3);
      uint d1 = dec[(int)(rest & 7)];
      var bothPrefix = (d0 & 3) + (d1 & 3);
      var suffix0 = (d0 >> 2) & 7;
      var bothSuffix = suffix0 + ((d1 >> 2) & 7);

      if (mode == 3) {
        _uvlcTable1[i] = Pack(bothPrefix, bothSuffix, suffix0, d0 >> 5, d1 >> 5);
        // Initial row, MEL event 0: when quad 0's prefix is the long one, quad 1's u is 1 or 2
        // from a single bit.
        _uvlcTable0[i] = (d0 & 3) == 3
          ? Pack((d0 & 3) + 1, suffix0, suffix0, d0 >> 5, (rest & 1) + 1)
          : Pack(bothPrefix, bothSuffix, suffix0, d0 >> 5, d1 >> 5);
      } else {
        _uvlcTable0[i] = Pack(bothPrefix, bothSuffix, suffix0, (d0 >> 5) + 2, (d1 >> 5) + 2);
      }
    }
  }

  /// <summary>The MEL segment: forward, MSB first; a byte after 0xFF gives up its top bit.</summary>
  private sealed class MelReader(byte[] data, int start, int size) {
    private static readonly int[] _exponents = [0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 5];
    private int _position = start;
    private int _size = size;
    private int _current;
    private int _bits;
    private bool _unstuff;
    private int _k;

    private int _Bit() {
      if (this._bits == 0) {
        var d = this._size > 0 ? data[this._position++] : 0xFF;
        if (this._size == 1)
          d |= 0xF;
        if (this._size > 0)
          --this._size;
        this._bits = this._unstuff ? 7 : 8;
        this._current = d;
        this._unstuff = d == 0xFF;
      }
      return (this._current >> --this._bits) & 1;
    }

    /// <summary>One run, coded as OpenJPH stores it: twice the zero events, plus one when a one event ends it.</summary>
    internal int GetRun() {
      var exponent = _exponents[this._k];
      if (this._Bit() == 1) {
        this._k = Math.Min(this._k + 1, 12);
        return ((1 << exponent) - 1) << 1;
      }

      var run = 0;
      for (var i = 0; i < exponent; ++i)
        run = (run << 1) | this._Bit();
      this._k = Math.Max(this._k - 1, 0);
      return (run << 1) + 1;
    }
  }

  /// <summary>A segment read backwards, LSB first: the VLC segment, or the MagRef segment.</summary>
  private sealed class ReverseReader {
    private readonly byte[] _data;
    private int _position;
    private int _size;
    private ulong _buffer;
    private int _bits;
    private bool _unstuff;

    /// <summary>The VLC segment, whose last byte's low nibble and the byte before carry scup.</summary>
    internal ReverseReader(byte[] data, int lcup, int scup) {
      this._data = data;
      this._position = lcup - 2;
      this._size = scup - 2;
      int d = data[this._position--];
      var nibble = d >> 4;
      var bits = 4 - ((nibble & 7) == 7 ? 1 : 0);
      this._buffer = (ulong)(nibble & ((1 << bits) - 1));
      this._bits = bits;
      this._unstuff = (d | 0xF) > 0x8F;
    }

    /// <summary>The MagRef segment, read from its last byte down.</summary>
    internal ReverseReader(byte[] data, int last, int size, bool refinement) {
      _ = refinement;
      this._data = data;
      this._position = last;
      this._size = size;
      this._unstuff = true;
    }

    internal uint Fetch() {
      while (this._bits < 32) {
        var d = 0;
        if (this._size > 0) {
          d = this._data[this._position--];
          --this._size;
        }
        var bits = this._unstuff && (d & 0x7F) == 0x7F ? 7 : 8;
        this._buffer |= (ulong)(d & ((1 << bits) - 1)) << this._bits;
        this._bits += bits;
        this._unstuff = d > 0x8F;
      }
      return (uint)this._buffer;
    }

    internal uint Advance(uint count) => this.Advance((int)count);

    internal uint Advance(int count) {
      if (count > this._bits)
        this.Fetch();
      this._buffer >>= count;
      this._bits -= count;
      return (uint)this._buffer;
    }
  }

  /// <summary>A segment read forwards, LSB first: MagSgn (padded with 0xFF) or SigProp (padded with zero).</summary>
  private sealed class ForwardReader(byte[] data, int start, int size, int fill) {
    private int _position = start;
    private int _size = size;
    private ulong _buffer;
    private int _bits;
    private bool _unstuff;

    internal uint Fetch() {
      while (this._bits < 32) {
        var d = fill;
        if (this._size > 0) {
          d = data[this._position++];
          --this._size;
        }
        var bits = this._unstuff ? 7 : 8;
        this._buffer |= (ulong)(d & ((1 << bits) - 1)) << this._bits;
        this._bits += bits;
        this._unstuff = d == 0xFF;
      }
      return (uint)this._buffer;
    }

    internal void Advance(int count) {
      if (count > this._bits)
        this.Fetch();
      this._buffer >>= count;
      this._bits -= count;
    }
  }
}
