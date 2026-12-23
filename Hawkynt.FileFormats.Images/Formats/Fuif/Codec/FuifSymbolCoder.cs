using System;
using System.Numerics;

namespace FileFormat.Fuif.Codec;

/// <summary>The adaptation table of 12-bit bit chances: next chance after a 0 or a 1.</summary>
/// <remarks>Converted from FUIF's maniac/chance.cpp (Jon Sneyers, Pieter Wuille; MIT).</remarks>
internal sealed class FuifChanceTable {

  private readonly ushort[] _next = new ushort[4096 * 2];

  public FuifChanceTable(int cut, uint alpha) {
    const long one = 1L << 32;
    const int size = 4096;
    var maxP = size - cut;
    long p = one / 2;
    uint lastP8 = 0;
    for (var i = 0; i < size / 2; ++i) {
      var p8 = (uint)((size * p + one / 2) >> 32);
      if (p8 <= lastP8)
        p8 = lastP8 + 1;

      if (lastP8 != 0 && lastP8 < size && p8 <= maxP)
        this._next[lastP8 * 2 + 1] = (ushort)p8;

      p += ((one - p) * alpha + one / 2) >> 32;
      lastP8 = p8;
    }

    for (var i = size - maxP; i <= maxP; ++i) {
      if (this._next[i * 2 + 1] != 0)
        continue;

      p = (i * one + size / 2) / size;
      p += ((one - p) * alpha + one / 2) >> 32;
      var p8 = (uint)((size * p + one / 2) >> 32);
      if (p8 <= i)
        p8 = (uint)i + 1;

      if (p8 > maxP)
        p8 = (uint)maxP;

      this._next[i * 2 + 1] = (ushort)p8;
    }

    for (var i = 1; i < size; ++i)
      this._next[i * 2] = (ushort)(size - this._next[(size - i) * 2 + 1]);
  }

  public ushort Next(int chance, bool bit) => this._next[chance * 2 + (bit ? 1 : 0)];
}

/// <summary>The chances of one context: zero flag, sign, exponent and mantissa bits.</summary>
/// <remarks>Converted from FUIF's maniac/symbol.h (Jon Sneyers, Pieter Wuille; MIT).</remarks>
internal sealed class FuifSymbolChances {

  /// <summary>Largest magnitude bit count; FUIF's default build codes 15-bit numbers.</summary>
  public const int Bits = 15;

  public int Zero;
  public int Sign = 0x800;
  public readonly int[] Exponent = new int[Bits - 1];
  public readonly int[] Mantissa = new int[Bits];

  public FuifSymbolChances(int zeroChance) {
    this.Zero = zeroChance;
    ulong rp = (ulong)(0x1000 - zeroChance);
    for (var i = 0; i < Bits - 1; ++i) {
      rp = Math.Clamp(rp, 0x100UL, 0xF00UL);
      this.Exponent[i] = (int)(0x1000 - rp);
      rp = (rp * rp + 0x800) >> 12;
    }

    Array.Fill(this.Mantissa, 1024);
  }
}

/// <summary>Reads and writes integers as zero flag, sign, unary exponent and mantissa bits.</summary>
/// <remarks>Converted from FUIF's maniac/symbol.h and symbol_enc.h (Jon Sneyers, Pieter Wuille; MIT).</remarks>
internal static class FuifSymbolCoder {

  public static int Log2(int value) => value <= 0 ? 0 : BitOperations.Log2((uint)value);

  private static bool _Read(FuifRangeDecoder rac, FuifChanceTable table, ref int chance) {
    var bit = rac.ReadChance(chance);
    chance = table.Next(chance, bit);
    return bit;
  }

  private static void _Write(FuifRangeEncoder rac, FuifChanceTable table, ref int chance, bool bit) {
    rac.WriteChance(chance, bit);
    chance = table.Next(chance, bit);
  }

  public static int Read(FuifRangeDecoder rac, FuifChanceTable table, FuifSymbolChances ctx, int min, int max) {
    if (min == max)
      return min;

    if (_Read(rac, table, ref ctx.Zero))
      return 0;

    bool sign;
    if (min < 0)
      sign = max > 0 && _Read(rac, table, ref ctx.Sign);
    else
      sign = true;

    var amax = sign ? max : -min;
    var emax = Log2(amax);
    var e = 0;
    for (; e < emax && e < FuifSymbolChances.Bits - 1; ++e)
      if (_Read(rac, table, ref ctx.Exponent[e]))
        break;

    var have = 1 << e;
    for (var pos = e; pos > 0;) {
      --pos;
      var withBit = have | (1 << pos);
      if (withBit > amax)
        continue;

      if (_Read(rac, table, ref ctx.Mantissa[pos]))
        have = withBit;
    }

    return sign ? have : -have;
  }

  public static void Write(FuifRangeEncoder rac, FuifChanceTable table, FuifSymbolChances ctx, int min, int max, int value) {
    if (min == max)
      return;

    if (value == 0) {
      _Write(rac, table, ref ctx.Zero, true);
      return;
    }

    _Write(rac, table, ref ctx.Zero, false);
    var sign = value > 0;
    if (max > 0 && min < 0)
      _Write(rac, table, ref ctx.Sign, sign);

    var a = Math.Abs(value);
    var e = Log2(a);
    var amax = sign ? Math.Abs(max) : Math.Abs(min);
    var emax = Log2(amax);
    for (var i = 0; i < emax; ++i) {
      _Write(rac, table, ref ctx.Exponent[i], i == e);
      if (i == e)
        break;
    }

    var have = 1 << e;
    for (var pos = e; pos > 0;) {
      --pos;
      var withBit = have | (1 << pos);
      if (withBit > amax)
        continue;

      var bit = (a >> pos) & 1;
      _Write(rac, table, ref ctx.Mantissa[pos], bit != 0);
      have |= bit << pos;
    }
  }

  /// <summary>An integer in min..min+length split by halving with equiprobable bits, for uncompressed channels.</summary>
  public static int ReadUniform(FuifRangeDecoder rac, int min, int length) {
    while (length > 0) {
      var half = length / 2;
      if (rac.ReadBit()) {
        min += half + 1;
        length -= half + 1;
      } else
        length = half;
    }

    return min;
  }
}
