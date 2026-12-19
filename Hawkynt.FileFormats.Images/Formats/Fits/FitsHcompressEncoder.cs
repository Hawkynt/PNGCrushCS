using System;
using System.Collections.Generic;
using System.Numerics;

namespace FileFormat.Fits;

/// <summary>The lossless encoder of the HCOMPRESS_1 tile codec.</summary>
/// <remarks>
/// Converted from CFITSIO's <c>fits_hcompress.c</c> (Copyright (c) 1993 Association of
/// Universities for Research in Astronomy, produced under NASA contract NAS5-26555; NASA licence,
/// see THIRD-PARTY-NOTICE.Cfitsio.txt). The tile is H-transformed, the coefficients' magnitudes
/// are coded bit plane by bit plane with a quadtree in each of three quadrant groups, and the signs
/// follow as a plain bit map. Only scale 0 (lossless) is written, so the digitising step is the
/// identity. As in CFITSIO, 8- and 16-bit tiles run in 32-bit arithmetic and 32-bit tiles in 64-bit.
/// </remarks>
internal static class FitsHcompressEncoder {

  private static ReadOnlySpan<int> _Code => [0x3e, 0x00, 0x01, 0x08, 0x02, 0x09, 0x1a, 0x1b, 0x03, 0x1c, 0x0a, 0x1d, 0x0b, 0x1e, 0x3f, 0x0c];
  private static ReadOnlySpan<int> _CodeLength => [6, 3, 3, 4, 3, 4, 5, 5, 3, 5, 4, 5, 4, 5, 6, 4];

  /// <summary>Encodes one tile.</summary>
  /// <param name="pixels">The tile in raster order.</param>
  /// <param name="nx">The slower axis (tile rows); CFITSIO's naming, swapped against FITS.</param>
  /// <param name="ny">The faster axis (tile columns).</param>
  internal static byte[] Encode<T>(ReadOnlySpan<long> pixels, int nx, int ny) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var a = new T[nx * ny];
    for (var i = 0; i < a.Length; ++i)
      a[i] = T.CreateTruncating(pixels[i]);

    _Transform(a, nx, ny);

    var output = new Writer();
    output.Byte(0xDD);
    output.Byte(0x99);
    output.Int32(nx);
    output.Int32(ny);
    output.Int32(0);
    output.Int64(long.CreateTruncating(a[0]));
    a[0] = T.Zero;

    // Signs, one bit for each non-zero coefficient, most significant first.
    var signs = new List<byte>();
    int signByte = 0, signBits = 0;
    for (var i = 0; i < a.Length; ++i) {
      if (a[i] == T.Zero)
        continue;
      signByte = signByte << 1 | (a[i] < T.Zero ? 1 : 0);
      if (a[i] < T.Zero)
        a[i] = -a[i];
      if (++signBits == 8) {
        signs.Add((byte)signByte);
        signByte = 0;
        signBits = 0;
      }
    }
    if (signBits > 0)
      signs.Add((byte)(signByte << (8 - signBits)));

    // Bit planes needed in each quadrant group: 0 the low-low quadrant, 1 the two mixed ones, 2 the high-high one.
    var nx2 = (nx + 1) / 2;
    var ny2 = (ny + 1) / 2;
    Span<T> maximum = [T.Zero, T.Zero, T.Zero];
    for (int i = 0, column = 0, row = 0; i < a.Length; ++i) {
      var q = (column >= ny2 ? 1 : 0) + (row >= nx2 ? 1 : 0);
      if (maximum[q] < a[i])
        maximum[q] = a[i];
      if (++column >= ny) {
        column = 0;
        ++row;
      }
    }

    Span<int> planes = stackalloc int[3];
    for (var q = 0; q < 3; ++q)
      for (var value = maximum[q]; value > T.Zero; value >>= 1)
        ++planes[q];
    for (var q = 0; q < 3; ++q)
      output.Byte(planes[q]);

    output.StartBits();
    _QuadtreeEncode(output, a, 0, ny, nx2, ny2, planes[0]);
    _QuadtreeEncode(output, a, ny2, ny, nx2, ny / 2, planes[1]);
    _QuadtreeEncode(output, a, ny * nx2, ny, nx / 2, ny2, planes[1]);
    _QuadtreeEncode(output, a, ny * nx2 + ny2, ny, nx / 2, ny / 2, planes[2]);
    output.Bits(0, 4);
    output.FlushBits();

    foreach (var value in signs)
      output.Byte(value);
    return output.ToArray();
  }

  private static void _Transform<T>(T[] a, int nx, int ny) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var maximum = Math.Max(nx, ny);
    var log2n = FitsHcompressDecoder.Log2Ceiling(maximum);
    var tmp = new T[(maximum + 1) / 2];

    var shift = 0;
    var mask = -(T.One + T.One);
    var mask2 = mask << 1;
    var prnd = T.One;
    var prnd2 = prnd << 1;
    var nrnd2 = prnd2 - T.One;
    int nxtop = nx, nytop = ny;

    for (var k = 0; k < log2n; ++k) {
      var oddx = nxtop % 2;
      var oddy = nytop % 2;
      int i;
      for (i = 0; i < nxtop - oddx; i += 2) {
        var s00 = i * ny;
        var s10 = s00 + ny;
        for (var j = 0; j < nytop - oddy; j += 2) {
          // Sums and differences, halved after the first level; low bits are dropped with symmetric rounding.
          var h0 = (a[s10 + 1] + a[s10] + a[s00 + 1] + a[s00]) >> shift;
          var hx = (a[s10 + 1] + a[s10] - a[s00 + 1] - a[s00]) >> shift;
          var hy = (a[s10 + 1] - a[s10] + a[s00 + 1] - a[s00]) >> shift;
          var hc = (a[s10 + 1] - a[s10] - a[s00 + 1] + a[s00]) >> shift;
          a[s10 + 1] = hc;
          a[s10] = (hx >= T.Zero ? hx + prnd : hx) & mask;
          a[s00 + 1] = (hy >= T.Zero ? hy + prnd : hy) & mask;
          a[s00] = (h0 >= T.Zero ? h0 + prnd2 : h0 + nrnd2) & mask2;
          s00 += 2;
          s10 += 2;
        }

        if (oddy != 0) {
          var h0 = (a[s10] + a[s00]) << (1 - shift);
          var hx = (a[s10] - a[s00]) << (1 - shift);
          a[s10] = (hx >= T.Zero ? hx + prnd : hx) & mask;
          a[s00] = (h0 >= T.Zero ? h0 + prnd2 : h0 + nrnd2) & mask2;
        }
      }

      if (oddx != 0) {
        var s00 = i * ny;
        int j;
        for (j = 0; j < nytop - oddy; j += 2) {
          var h0 = (a[s00 + 1] + a[s00]) << (1 - shift);
          var hy = (a[s00 + 1] - a[s00]) << (1 - shift);
          a[s00 + 1] = (hy >= T.Zero ? hy + prnd : hy) & mask;
          a[s00] = (h0 >= T.Zero ? h0 + prnd2 : h0 + nrnd2) & mask2;
          s00 += 2;
        }

        if (oddy != 0) {
          var h0 = a[s00] << (2 - shift);
          a[s00] = (h0 >= T.Zero ? h0 + prnd2 : h0 + nrnd2) & mask2;
        }
      }

      for (i = 0; i < nxtop; ++i)
        _Shuffle(a, ny * i, nytop, 1, tmp);
      for (var j = 0; j < nytop; ++j)
        _Shuffle(a, j, nxtop, ny, tmp);

      nxtop = (nxtop + 1) >> 1;
      nytop = (nytop + 1) >> 1;
      shift = 1;
      mask = mask2;
      prnd = prnd2;
      mask2 <<= 1;
      prnd2 <<= 1;
      nrnd2 = prnd2 - T.One;
    }
  }

  /// <summary>Gathers the even places of a strided run into its first half and the odd places into its second.</summary>
  private static void _Shuffle<T>(T[] a, int start, int n, int stride, T[] tmp) {
    var t = 0;
    for (int i = 1, p = start + stride; i < n; i += 2, p += stride * 2)
      tmp[t++] = a[p];
    var target = start + stride;
    for (int i = 2, p = start + stride * 2; i < n; i += 2, p += stride * 2, target += stride)
      a[target] = a[p];
    t = 0;
    for (var i = 1; i < n; i += 2, target += stride)
      a[target] = tmp[t++];
  }

  private static void _QuadtreeEncode<T>(Writer output, T[] a, int origin, int n, int nqx, int nqy, int planeCount) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var log2n = nqx <= 0 || nqy <= 0 ? 0 : FitsHcompressDecoder.Log2Ceiling(Math.Max(nqx, nqy));
    var nqx2 = (nqx + 1) / 2;
    var nqy2 = (nqy + 1) / 2;
    var bmax = (nqx2 * nqy2 + 1) / 2;
    var scratch = new byte[Math.Max(2 * bmax, nqx2 * nqy2)];
    var buffer = new byte[Math.Max(bmax, 1)];

    for (var bit = planeCount - 1; bit >= 0; --bit) {
      var codes = new CodeBuffer(buffer, bmax);
      _OneBit(a, origin, n, nqx, nqy, scratch, bit);
      var x = (nqx + 1) >> 1;
      var y = (nqy + 1) >> 1;
      var direct = !codes.Copy(scratch, x * y);
      for (var k = 1; !direct && k < log2n; ++k) {
        _Reduce(scratch, y, x, y);
        x = (x + 1) >> 1;
        y = (y + 1) >> 1;
        direct = !codes.Copy(scratch, x * y);
      }

      if (direct) {
        // The quadtree would be longer than the bit map: write the map four pixels a nybble.
        output.Bits(0, 4);
        _OneBit(a, origin, n, nqx, nqy, scratch, bit);
        for (var i = 0; i < nqx2 * nqy2; ++i)
          output.Bits(scratch[i], 4);
        continue;
      }

      // The codes were collected least significant first; written backwards they read most significant first.
      output.Bits(0xF, 4);
      if (codes.Count == 0 && codes.PendingBits == 0)
        output.Bits(_Code[0], _CodeLength[0]);
      else {
        if (codes.PendingBits > 0)
          output.Bits(codes.Pending & ((1 << codes.PendingBits) - 1), codes.PendingBits);
        for (var i = codes.Count - 1; i >= 0; --i)
          output.Bits(buffer[i], 8);
      }
    }
  }

  /// <summary>Gathers bit <paramref name="bit"/> of each 2x2 block of the quadrant into a 4-bit code.</summary>
  private static void _OneBit<T>(T[] a, int origin, int n, int nx, int ny, byte[] b, int bit) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    int Get(int index) => int.CreateTruncating(a[index] >> bit) & 1;

    var k = 0;
    int i;
    for (i = 0; i < nx - 1; i += 2) {
      var s00 = origin + n * i;
      var s10 = s00 + n;
      int j;
      for (j = 0; j < ny - 1; j += 2) {
        b[k++] = (byte)(Get(s10 + 1) | Get(s10) << 1 | Get(s00 + 1) << 2 | Get(s00) << 3);
        s00 += 2;
        s10 += 2;
      }
      if (j < ny)
        b[k++] = (byte)(Get(s10) << 1 | Get(s00) << 3);
    }

    if (i < nx) {
      var s00 = origin + n * i;
      int j;
      for (j = 0; j < ny - 1; j += 2) {
        b[k++] = (byte)(Get(s00 + 1) << 2 | Get(s00) << 3);
        s00 += 2;
      }
      if (j < ny)
        b[k] = (byte)(Get(s00) << 3);
    }
  }

  /// <summary>One quadtree reduction: each 2x2 block becomes a 4-bit code of which cells are non-zero.</summary>
  private static void _Reduce(byte[] a, int n, int nx, int ny) {
    int Get(int index) => a[index] != 0 ? 1 : 0;

    var k = 0;
    int i;
    for (i = 0; i < nx - 1; i += 2) {
      var s00 = n * i;
      var s10 = s00 + n;
      int j;
      for (j = 0; j < ny - 1; j += 2) {
        a[k++] = (byte)(Get(s10 + 1) | Get(s10) << 1 | Get(s00 + 1) << 2 | Get(s00) << 3);
        s00 += 2;
        s10 += 2;
      }
      if (j < ny)
        a[k++] = (byte)(Get(s10) << 1 | Get(s00) << 3);
    }

    if (i < nx) {
      var s00 = n * i;
      int j;
      for (j = 0; j < ny - 1; j += 2) {
        a[k++] = (byte)(Get(s00 + 1) << 2 | Get(s00) << 3);
        s00 += 2;
      }
      if (j < ny)
        a[k] = (byte)(Get(s00) << 3);
    }
  }

  /// <summary>Collects the Huffman codes of the non-zero cells, least significant bit first, until the bit map would be shorter.</summary>
  private ref struct CodeBuffer(byte[] buffer, int limit) {
    private readonly byte[] _buffer = buffer;
    private readonly int _limit = limit;

    internal int Count { get; private set; }
    internal int Pending { get; private set; }
    internal int PendingBits { get; private set; }

    /// <summary>Adds the codes of <paramref name="cells"/>; <c>false</c> once the buffer is full.</summary>
    internal bool Copy(byte[] cells, int count) {
      for (var i = 0; i < count; ++i) {
        if (cells[i] == 0)
          continue;
        this.Pending |= _Code[cells[i]] << this.PendingBits;
        this.PendingBits += _CodeLength[cells[i]];
        if (this.PendingBits < 8)
          continue;
        this._buffer[this.Count++] = (byte)this.Pending;
        if (this.Count >= this._limit)
          return false;
        this.Pending >>= 8;
        this.PendingBits -= 8;
      }
      return true;
    }
  }

  /// <summary>Byte and most-significant-first bit output.</summary>
  private sealed class Writer {
    private readonly List<byte> _bytes = [];
    private int _buffer;
    private int _free = 8;

    internal void Byte(int value) => this._bytes.Add((byte)value);

    internal void Int32(int value) {
      for (var shift = 24; shift >= 0; shift -= 8)
        this.Byte(value >> shift);
    }

    internal void Int64(long value) {
      for (var shift = 56; shift >= 0; shift -= 8)
        this.Byte((int)(value >> shift));
    }

    internal void StartBits() {
      this._buffer = 0;
      this._free = 8;
    }

    /// <summary>Writes up to 8 bits.</summary>
    internal void Bits(int value, int count) {
      this._buffer = this._buffer << count | (value & ((1 << count) - 1));
      this._free -= count;
      if (this._free > 0)
        return;
      this.Byte(this._buffer >> -this._free);
      this._free += 8;
    }

    internal void FlushBits() {
      if (this._free < 8)
        this.Byte(this._buffer << this._free);
      this._free = 8;
    }

    internal byte[] ToArray() => [.. this._bytes];
  }
}
