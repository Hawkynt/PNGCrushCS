using System;
using System.IO;

namespace FileFormat.Qoir;

/// <summary>QOIR's per-tile virtual machine ops: the decoder and the encoder of qoir.h.</summary>
/// <remarks>
/// Converted from <c>qoir_private_decode_tile_ops</c> and <c>qoir_private_encode_tile_ops</c> in
/// nigeltao/qoir (Apache-2.0). Pixels are four bytes, B, G, R, A. Every tile starts with an opaque
/// black previous pixel and a colour cache of 64 opaque blacks. The opcode layouts, the hash and
/// the distance table are copied exactly; see SPEC.md for the op list.
/// </remarks>
internal static class QoirTileCodec {

  public const int TileSize = 64;

  /// <summary>The most bytes the encoder can spend on one tile: a five-byte op for each of 4096 pixels.</summary>
  public const int MaxOpsLength = 5 * TileSize * TileSize + 64;

  /// <summary>Hash-table size of the encoder's colour-cache lookup (QOIR_HASH_TABLE_SHIFT).</summary>
  private const int _HASH_TABLE_SHIFT = 10;

  /// <summary>Knuth's multiplicative hash constant, as qoir.h uses it.</summary>
  private const uint _KNUTH = 2654435761u;

  // The log2 distance from nought with modular arithmetic; generated upstream by script/gen_table_dists.go.
  private static ReadOnlySpan<byte> _Dists => [
    0x00, 0x02, 0x04, 0x04, 0x08, 0x08, 0x08, 0x08,
    0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x10,
    0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20,
    0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40, 0x40,
    0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20,
    0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20,
    0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x10,
    0x08, 0x08, 0x08, 0x08, 0x04, 0x04, 0x02, 0x01,
  ];

  /// <summary>Runs the ops of one tile, which must produce exactly <paramref name="pixels"/>'s length and consume every op byte.</summary>
  public static void Decode(ReadOnlySpan<byte> ops, Span<byte> pixels) {
    Span<byte> cache = stackalloc byte[256];
    for (var i = 0; i < 256; i += 4)
      cache[i + 3] = 0xFF;

    var next = 0;
    byte b = 0, g = 0, r = 0, a = 0xFF;
    var sp = 0;
    var dp = 0;
    while (dp < pixels.Length) {
      if (sp >= ops.Length)
        throw new InvalidDataException("A QOIR tile's ops end before its pixels do.");

      var op = ops[sp];
      int length;
      var cached = true;
      var runs = 0;
      if (op == 0xF7) { // BGR8
        length = 4;
        _Need(ops, sp, length);
        b += ops[sp + 1];
        g += ops[sp + 2];
        r += ops[sp + 3];
      } else if ((op & 0x03) == 0) { // INDEX
        length = 1;
        b = cache[op];
        g = cache[op + 1];
        r = cache[op + 2];
        a = cache[op + 3];
        cached = false;
      } else if ((op & 0x03) == 1) { // BGR2
        length = 1;
        b += (byte)(((op >> 2) & 3) - 2);
        g += (byte)(((op >> 4) & 3) - 2);
        r += (byte)(((op >> 6) & 3) - 2);
      } else if ((op & 0x03) == 2) { // LUMA
        length = 2;
        _Need(ops, sp, length);
        var deltaG = (byte)((op >> 2) - 32);
        var second = ops[sp + 1];
        b += (byte)(deltaG - 8 + (second & 0x0F));
        g += deltaG;
        r += (byte)(deltaG - 8 + (second >> 4));
      } else if ((op & 0x07) == 3) { // BGR7
        length = 3;
        _Need(ops, sp, length);
        var bits = op | ops[sp + 1] << 8 | ops[sp + 2] << 16;
        b += (byte)(((bits >> 3) & 0x7F) - 64);
        g += (byte)(((bits >> 10) & 0x7F) - 64);
        r += (byte)(((bits >> 17) & 0x7F) - 64);
      } else if (op < 0xD7) { // RUNS
        length = 1;
        runs = (op >> 3) + 1;
      } else if (op == 0xD7) { // RUNL
        length = 2;
        _Need(ops, sp, length);
        runs = ops[sp + 1] + 1;
      } else if (op == 0xDF) { // BGRA2
        length = 2;
        _Need(ops, sp, length);
        var d = ops[sp + 1];
        b += (byte)((d & 3) - 2);
        g += (byte)(((d >> 2) & 3) - 2);
        r += (byte)(((d >> 4) & 3) - 2);
        a += (byte)(((d >> 6) & 3) - 2);
      } else if (op == 0xE7) { // BGRA4
        length = 3;
        _Need(ops, sp, length);
        b += (byte)((ops[sp + 1] & 0x0F) - 8);
        g += (byte)((ops[sp + 1] >> 4) - 8);
        r += (byte)((ops[sp + 2] & 0x0F) - 8);
        a += (byte)((ops[sp + 2] >> 4) - 8);
      } else if (op == 0xEF) { // BGRA8
        length = 5;
        _Need(ops, sp, length);
        b += ops[sp + 1];
        g += ops[sp + 2];
        r += ops[sp + 3];
        a += ops[sp + 4];
      } else if (op == 0xFF) { // A8
        length = 2;
        _Need(ops, sp, length);
        a += ops[sp + 1];
      } else
        throw new InvalidDataException($"QOIR op 0x{op:X2} is not defined.");

      sp += length;
      if (runs > 0) {
        if (pixels.Length - dp < runs * 4)
          throw new InvalidDataException("A QOIR run goes past the end of its tile.");

        for (var i = 0; i < runs; ++i, dp += 4)
          _Put(pixels, dp, b, g, r, a);
        continue;
      }

      if (cached) {
        _Put(cache, next, b, g, r, a);
        next = (next + 4) & 0xFF;
      }

      _Put(pixels, dp, b, g, r, a);
      dp += 4;
    }

    if (sp != ops.Length)
      throw new InvalidDataException("A QOIR tile's ops carry on past its last pixel.");
  }

  private static void _Need(ReadOnlySpan<byte> ops, int at, int length) {
    if (ops.Length - at < length)
      throw new InvalidDataException("A QOIR op runs past the end of its tile.");
  }

  private static void _Put(Span<byte> target, int at, byte b, byte g, byte r, byte a) {
    target[at] = b;
    target[at + 1] = g;
    target[at + 2] = r;
    target[at + 3] = a;
  }

  /// <summary>Encodes one tile's BGRA pixels as ops; <paramref name="hasAlpha"/> false ignores the fourth byte.</summary>
  /// <returns>The number of op bytes written to <paramref name="ops"/>, which must hold <see cref="MaxOpsLength"/>.</returns>
  public static int Encode(ReadOnlySpan<byte> pixels, Span<byte> ops, bool hasAlpha) {
    var dists = _Dists;
    Span<byte> cache = stackalloc byte[256];
    for (var i = 0; i < 256; i += 4)
      cache[i + 3] = 0xFF;

    Span<byte> indexes = stackalloc byte[1 << _HASH_TABLE_SHIFT];
    indexes.Clear();
    var next = 0;
    var run = 0;
    var dp = 0;
    uint previous = 0xFF000000;
    for (var sp = 0; sp < pixels.Length; sp += 4) {
      var current = (uint)(pixels[sp] | pixels[sp + 1] << 8 | pixels[sp + 2] << 16 | pixels[sp + 3] << 24);
      if (current == previous) {
        if (++run == 256) {
          ops[dp++] = 0xD7;
          ops[dp++] = 0xFF;
          run = 0;
        }

        continue;
      }

      dp = _FlushRun(ops, dp, ref run);

      var hash = (int)((current * _KNUTH) >> (32 - _HASH_TABLE_SHIFT));
      var index = indexes[hash];
      if (cache[index] == pixels[sp] && cache[index + 1] == pixels[sp + 1] && cache[index + 2] == pixels[sp + 2] && cache[index + 3] == pixels[sp + 3]) {
        ops[dp++] = index;
        previous = current;
        continue;
      }

      indexes[hash] = (byte)next;
      pixels.Slice(sp, 4).CopyTo(cache[next..]);
      next = (next + 4) & 0xFF;

      var d0 = (byte)(current - previous);
      var d1 = (byte)((current >> 8) - (previous >> 8));
      var d2 = (byte)((current >> 16) - (previous >> 16));
      var d3 = (byte)((current >> 24) - (previous >> 24));
      previous = current;

      if (!hasAlpha || d3 == 0) {
        var dist1 = dists[d1];
        var dist = dists[d0] | dists[d2] | dist1;
        var d0d1 = (byte)(d0 - d1);
        var d2d1 = (byte)(d2 - d1);
        if (dist < 0x04)
          ops[dp++] = (byte)(0x01 | (byte)(d0 + 2) << 2 | (byte)(d1 + 2) << 4 | (byte)(d2 + 2) << 6);
        else if (((dist1 >> 6) | (dists[d0d1] >> 4) | (dists[d2d1] >> 4)) == 0) {
          ops[dp++] = (byte)(0x02 | (byte)(d1 + 0x20) << 2);
          ops[dp++] = (byte)((byte)(d0d1 + 8) | (byte)(d2d1 + 8) << 4);
        } else if (dist < 0x80) {
          var bits = 0x03u | (uint)(byte)(d0 + 0x40) << 3 | (uint)(byte)(d1 + 0x40) << 10 | (uint)(byte)(d2 + 0x40) << 17;
          ops[dp++] = (byte)bits;
          ops[dp++] = (byte)(bits >> 8);
          ops[dp++] = (byte)(bits >> 16);
        } else {
          ops[dp++] = 0xF7;
          ops[dp++] = d0;
          ops[dp++] = d1;
          ops[dp++] = d2;
        }
      } else if ((d0 | d1 | d2) == 0) {
        ops[dp++] = 0xFF;
        ops[dp++] = d3;
      } else {
        var dist = dists[d0] | dists[d1] | dists[d2] | dists[d3];
        if (dist < 0x04) {
          ops[dp++] = 0xDF;
          ops[dp++] = (byte)((byte)(d0 + 2) | (byte)(d1 + 2) << 2 | (byte)(d2 + 2) << 4 | (byte)(d3 + 2) << 6);
        } else if (dist < 0x10) {
          ops[dp++] = 0xE7;
          ops[dp++] = (byte)((byte)(d0 + 8) | (byte)(d1 + 8) << 4);
          ops[dp++] = (byte)((byte)(d2 + 8) | (byte)(d3 + 8) << 4);
        } else {
          ops[dp++] = 0xEF;
          ops[dp++] = d0;
          ops[dp++] = d1;
          ops[dp++] = d2;
          ops[dp++] = d3;
        }
      }
    }

    return _FlushRun(ops, dp, ref run);
  }

  private static int _FlushRun(Span<byte> ops, int dp, ref int run) {
    if (run == 0)
      return dp;

    if (run <= 26)
      ops[dp++] = (byte)(0x07 | (run - 1) << 3);
    else {
      ops[dp++] = 0xD7;
      ops[dp++] = (byte)(run - 1);
    }

    run = 0;
    return dp;
  }
}
