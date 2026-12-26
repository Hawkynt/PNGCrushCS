using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Fits;

/// <summary>The decoder of the HCOMPRESS_1 tile codec (R. White's H-transform coder).</summary>
/// <remarks>
/// Converted from CFITSIO's <c>fits_hdecompress.c</c> (Copyright (c) 1993 Association of
/// Universities for Research in Astronomy, produced under NASA contract NAS5-26555; NASA licence,
/// see THIRD-PARTY-NOTICE.Cfitsio.txt). A tile is a quadtree-coded set of bit planes of
/// H-transform coefficients, then sign bits; the coefficients are multiplied back by the scale and
/// the transform is inverted, optionally smoothing the coefficients towards their neighbours.
/// <para>
/// CFITSIO runs 8- and 16-bit images through 32-bit arithmetic and 32-bit images through 64-bit
/// arithmetic, and the two do not agree once a lossy scale makes sums overflow, so the whole
/// decoder is generic over the integer type and the caller picks the width CFITSIO would.
/// </para>
/// </remarks>
internal static class FitsHcompressDecoder {

  private const byte _MAGIC0 = 0xDD;
  private const byte _MAGIC1 = 0x99;

  /// <summary>Decodes one tile.</summary>
  /// <typeparam name="T"><see cref="int"/> for 8- and 16-bit images, <see cref="long"/> for 32-bit ones.</typeparam>
  /// <param name="input">The compressed bytes.</param>
  /// <param name="smooth">Whether to smooth during the inverse transform (ZVAL2).</param>
  /// <param name="pixelCount">The number of pixels the tile must have.</param>
  /// <returns>The tile's pixels in raster order.</returns>
  internal static T[] Decode<T>(ReadOnlySpan<byte> input, bool smooth, int pixelCount) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var reader = new Reader(input);
    if (reader.Byte() != _MAGIC0 || reader.Byte() != _MAGIC1)
      throw new InvalidDataException("HCOMPRESS_1 tile does not start with the DD 99 magic.");

    // CFITSIO's nx and ny are swapped against FITS: ny is the fastest-varying axis.
    var nx = reader.Int32();
    var ny = reader.Int32();
    var scale = reader.Int32();
    if (nx <= 0 || ny <= 0)
      throw new InvalidDataException("HCOMPRESS_1 tile has a zero or negative size.");
    if ((long)nx * ny != pixelCount)
      throw new InvalidDataException($"HCOMPRESS_1 tile is {ny}x{nx}, not the {pixelCount} pixels the table says.");

    var sum = reader.Int64();
    int[] planes = [reader.Byte(), reader.Byte(), reader.Byte()];

    var a = new T[pixelCount];
    _DecodeQuadrants(ref reader, a, nx, ny, planes);
    a[0] = T.CreateTruncating(sum);

    // Undigitise: multiply by the scale.
    if (scale > 1) {
      var factor = T.CreateTruncating(scale);
      for (var i = 0; i < a.Length; ++i)
        a[i] *= factor;
    }

    _InverseTransform(a, nx, ny, smooth, scale);
    return a;
  }

  private static void _DecodeQuadrants<T>(ref Reader reader, T[] a, int nx, int ny, ReadOnlySpan<int> planes) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var nx2 = (nx + 1) / 2;
    var ny2 = (ny + 1) / 2;

    reader.StartBits();
    _QuadtreeDecode(ref reader, a, 0, ny, nx2, ny2, planes[0]);
    _QuadtreeDecode(ref reader, a, ny2, ny, nx2, ny / 2, planes[1]);
    _QuadtreeDecode(ref reader, a, ny * nx2, ny, nx / 2, ny2, planes[1]);
    _QuadtreeDecode(ref reader, a, ny * nx2 + ny2, ny, nx / 2, ny / 2, planes[2]);

    if (reader.Nybble() != 0)
      throw new InvalidDataException("HCOMPRESS_1 bit planes do not end with the end code.");

    // Sign bits, one for each non-zero coefficient.
    reader.StartBits();
    for (var i = 0; i < a.Length; ++i)
      if (a[i] != T.Zero && reader.Bit() != 0)
        a[i] = -a[i];
  }

  /// <summary>Reads the bit planes of one quadrant of <paramref name="a"/>, starting at <paramref name="origin"/>.</summary>
  private static void _QuadtreeDecode<T>(ref Reader reader, T[] a, int origin, int n, int nqx, int nqy, int planeCount) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    if (planeCount > _BitWidth<T>())
      throw new InvalidDataException($"HCOMPRESS_1 quadrant claims {planeCount} bit planes.");
    if (nqx <= 0 || nqy <= 0) {
      // An empty quadrant still carries its plane headers only when it has planes; CFITSIO reads
      // them anyway, so the format code of each plane is consumed here too.
      for (var bit = planeCount - 1; bit >= 0; --bit) {
        var code = reader.Nybble();
        if (code == 0xF)
          reader.Huffman();
        else if (code != 0)
          throw new InvalidDataException("HCOMPRESS_1 bit plane has an unknown format code.");
      }
      return;
    }

    var maximum = Math.Max(nqx, nqy);
    var log2n = Log2Ceiling(maximum);
    var scratch = new byte[(nqx + 1) / 2 * ((nqy + 1) / 2)];

    for (var bit = planeCount - 1; bit >= 0; --bit) {
      var code = reader.Nybble();
      if (code == 0) {
        // The plane was written directly, four pixels a nybble.
        for (var i = 0; i < scratch.Length; ++i)
          scratch[i] = (byte)reader.Nybble();
        _InsertBits(scratch, nqx, nqy, a, origin, n, bit);
        continue;
      }

      if (code != 0xF)
        throw new InvalidDataException("HCOMPRESS_1 bit plane has an unknown format code.");

      scratch[0] = (byte)reader.Huffman();
      int x = 1, y = 1, fx = nqx, fy = nqy, c = 1 << log2n;
      for (var k = 1; k < log2n; ++k) {
        // Generates n[k-1] = (n[k] + 1) / 2 where n[log2n] is nqx or nqy.
        c >>= 1;
        x <<= 1;
        y <<= 1;
        if (fx <= c)
          --x;
        else
          fx -= c;
        if (fy <= c)
          --y;
        else
          fy -= c;
        _Expand(ref reader, scratch, x, y);
      }

      _InsertBits(scratch, nqx, nqy, a, origin, n, bit);
    }
  }

  /// <summary>Spreads each 4-bit code of the coarser level over its 2x2 block, then reads a new code for every non-zero cell.</summary>
  private static void _Expand(ref Reader reader, byte[] b, int nx, int ny) {
    var nx2 = (nx + 1) / 2;
    var ny2 = (ny + 1) / 2;

    // Move the codes to the even positions, last first, because source and target share the array.
    var k = ny2 * (nx2 - 1) + ny2 - 1;
    for (var i = nx2 - 1; i >= 0; --i) {
      var s00 = 2 * (ny * i + ny2 - 1);
      for (var j = ny2 - 1; j >= 0; --j) {
        b[s00] = b[k--];
        s00 -= 2;
      }
    }

    int row;
    for (row = 0; row < nx - 1; row += 2) {
      var s00 = ny * row;
      var s10 = s00 + ny;
      int column;
      for (column = 0; column < ny - 1; column += 2) {
        var value = b[s00];
        b[s10 + 1] = (byte)(value & 1);
        b[s10] = (byte)(value >> 1 & 1);
        b[s00 + 1] = (byte)(value >> 2 & 1);
        b[s00] = (byte)(value >> 3 & 1);
        s00 += 2;
        s10 += 2;
      }

      if (column < ny) {
        var value = b[s00];
        b[s10] = (byte)(value >> 1 & 1);
        b[s00] = (byte)(value >> 3 & 1);
      }
    }

    if (row < nx) {
      var s00 = ny * row;
      int column;
      for (column = 0; column < ny - 1; column += 2) {
        var value = b[s00];
        b[s00 + 1] = (byte)(value >> 2 & 1);
        b[s00] = (byte)(value >> 3 & 1);
        s00 += 2;
      }

      if (column < ny)
        b[s00] = (byte)(b[s00] >> 3 & 1);
    }

    for (var i = nx * ny - 1; i >= 0; --i)
      if (b[i] != 0)
        b[i] = (byte)reader.Huffman();
  }

  /// <summary>Sets bit <paramref name="bit"/> of the quadrant from the 4-bit codes, each covering a 2x2 block.</summary>
  private static void _InsertBits<T>(byte[] codes, int nx, int ny, T[] b, int origin, int n, int bit) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var plane = T.One << bit;
    var k = 0;
    int i;
    for (i = 0; i < nx - 1; i += 2) {
      var s00 = origin + n * i;
      int j;
      for (j = 0; j < ny - 1; j += 2) {
        var code = codes[k++];
        if ((code & 8) != 0) b[s00] |= plane;
        if ((code & 4) != 0) b[s00 + 1] |= plane;
        if ((code & 2) != 0) b[s00 + n] |= plane;
        if ((code & 1) != 0) b[s00 + n + 1] |= plane;
        s00 += 2;
      }

      if (j < ny) {
        var code = codes[k++];
        if ((code & 8) != 0) b[s00] |= plane;
        if ((code & 2) != 0) b[s00 + n] |= plane;
      }
    }

    if (i < nx) {
      var s00 = origin + n * i;
      int j;
      for (j = 0; j < ny - 1; j += 2) {
        var code = codes[k++];
        if ((code & 8) != 0) b[s00] |= plane;
        if ((code & 4) != 0) b[s00 + 1] |= plane;
        s00 += 2;
      }

      if (j < ny && (codes[k] & 8) != 0)
        b[s00] |= plane;
    }
  }

  private static void _InverseTransform<T>(T[] a, int nx, int ny, bool smooth, int scale) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var log2n = Log2Ceiling(Math.Max(nx, ny));
    var tmp = new T[(Math.Max(nx, ny) + 1) / 2];

    var shift = 1;
    var bit0 = T.One << (log2n - 1);
    var bit1 = bit0 << 1;
    var bit2 = bit0 << 2;
    var mask0 = -bit0;
    var mask1 = mask0 << 1;
    var mask2 = mask0 << 2;
    var prnd0 = bit0 >> 1;
    var prnd1 = bit1 >> 1;
    var prnd2 = bit2 >> 1;
    var nrnd0 = prnd0 - T.One;
    var nrnd1 = prnd1 - T.One;
    var nrnd2 = prnd2 - T.One;

    // Round h0 to a multiple of bit2.
    a[0] = (a[0] + (a[0] >= T.Zero ? prnd2 : nrnd2)) & mask2;

    int nxtop = 1, nytop = 1, nxf = nx, nyf = ny, c = 1 << log2n;
    for (var k = log2n - 1; k >= 0; --k) {
      c >>= 1;
      nxtop <<= 1;
      nytop <<= 1;
      if (nxf <= c)
        --nxtop;
      else
        nxf -= c;
      if (nyf <= c)
        --nytop;
      else
        nyf -= c;

      // The last pass shifts twice and has no negative rounding (prnd0 is zero by then).
      if (k == 0) {
        nrnd0 = T.Zero;
        shift = 2;
      }

      for (var i = 0; i < nxtop; ++i)
        _Unshuffle(a, ny * i, nytop, 1, tmp);
      for (var j = 0; j < nytop; ++j)
        _Unshuffle(a, j, nxtop, ny, tmp);

      if (smooth)
        _Smooth(a, nxtop, nytop, ny, scale);

      var oddx = nxtop % 2;
      var oddy = nytop % 2;
      int row;
      for (row = 0; row < nxtop - oddx; row += 2) {
        var s00 = ny * row;
        var s10 = s00 + ny;
        for (var j = 0; j < nytop - oddy; j += 2) {
          var h0 = a[s00];
          var hx = a[s10];
          var hy = a[s00 + 1];
          var hc = a[s10 + 1];

          // Round hx and hy to multiples of bit1 and hc to a multiple of bit0; h0 already is one of bit2.
          hx = (hx + (hx >= T.Zero ? prnd1 : nrnd1)) & mask1;
          hy = (hy + (hy >= T.Zero ? prnd1 : nrnd1)) & mask1;
          hc = (hc + (hc >= T.Zero ? prnd0 : nrnd0)) & mask0;

          // Propagate bit0 of hc to hx and hy, then bits 0 and 1 of hc, hx, hy to h0; keeping
          // the sign symmetric is what keeps the inversion lossless for negative pixels.
          var lowbit0 = hc & bit0;
          hx = hx >= T.Zero ? hx - lowbit0 : hx + lowbit0;
          hy = hy >= T.Zero ? hy - lowbit0 : hy + lowbit0;
          var lowbit1 = (hc ^ hx ^ hy) & bit1;
          h0 = h0 >= T.Zero
            ? h0 + lowbit0 - lowbit1
            : h0 + (lowbit0 == T.Zero ? lowbit1 : lowbit0 - lowbit1);

          a[s10 + 1] = (h0 + hx + hy + hc) >> shift;
          a[s10] = (h0 + hx - hy - hc) >> shift;
          a[s00 + 1] = (h0 - hx + hy - hc) >> shift;
          a[s00] = (h0 - hx - hy + hc) >> shift;
          s00 += 2;
          s10 += 2;
        }

        if (oddy != 0) {
          var h0 = a[s00];
          var hx = a[s10];
          hx = (hx >= T.Zero ? hx + prnd1 : hx + nrnd1) & mask1;
          var lowbit1 = hx & bit1;
          h0 = h0 >= T.Zero ? h0 - lowbit1 : h0 + lowbit1;
          a[s10] = (h0 + hx) >> shift;
          a[s00] = (h0 - hx) >> shift;
        }
      }

      if (oddx != 0) {
        var s00 = ny * row;
        int j;
        for (j = 0; j < nytop - oddy; j += 2) {
          var h0 = a[s00];
          var hy = a[s00 + 1];
          hy = (hy >= T.Zero ? hy + prnd1 : hy + nrnd1) & mask1;
          var lowbit1 = hy & bit1;
          h0 = h0 >= T.Zero ? h0 - lowbit1 : h0 + lowbit1;
          a[s00 + 1] = (h0 + hy) >> shift;
          a[s00] = (h0 - hy) >> shift;
          s00 += 2;
        }

        if (oddy != 0)
          a[s00] >>= shift;
      }

      bit2 = bit1;
      bit1 = bit0;
      bit0 >>= 1;
      mask1 = mask0;
      mask0 >>= 1;
      prnd1 = prnd0;
      prnd0 >>= 1;
      nrnd1 = nrnd0;
      nrnd0 = prnd0 - T.One;
    }
  }

  /// <summary>Interleaves the two halves of a strided run: the first half to the even places, the second to the odd ones.</summary>
  private static void _Unshuffle<T>(T[] a, int start, int n, int stride, T[] tmp) {
    var half = (n + 1) >> 1;
    for (int i = half, p = start + stride * half, t = 0; i < n; ++i, p += stride)
      tmp[t++] = a[p];
    for (int i = half - 1, from = start + stride * (half - 1), to = start + (stride * (half - 1) << 1); i >= 0; --i, from -= stride, to -= stride * 2)
      a[to] = a[from];
    for (int i = 1, p = start + stride, t = 0; i < n; i += 2, p += stride * 2)
      a[p] = tmp[t++];
  }

  /// <summary>Adjusts the difference coefficients towards values interpolated from the neighbouring means, limited to half the scale.</summary>
  private static void _Smooth<T>(T[] a, int nxtop, int nytop, int ny, int scale) where T : struct, IBinaryInteger<T>, ISignedNumber<T> {
    var smax = T.CreateTruncating(scale >> 1);
    if (smax <= T.Zero)
      return;

    var ny2 = ny << 1;
    // The x differences hx.
    for (var i = 2; i < nxtop - 2; i += 2) {
      var s00 = ny * i;
      var s10 = s00 + ny;
      for (var j = 0; j < nytop; j += 2) {
        var hm = a[s00 - ny2];
        var h0 = a[s00];
        var hp = a[s00 + ny2];
        var diff = hp - hm;
        var dmax = T.Max(T.Min(hp - h0, h0 - hm), T.Zero) << 2;
        var dmin = T.Min(T.Max(hp - h0, h0 - hm), T.Zero) << 2;
        if (dmin < dmax) {
          diff = T.Max(T.Min(diff, dmax), dmin);
          var s = diff - (a[s10] << 3);
          s = s >= T.Zero ? s >> 3 : (s + T.CreateTruncating(7)) >> 3;
          s = T.Max(T.Min(s, smax), -smax);
          a[s10] += s;
        }
        s00 += 2;
        s10 += 2;
      }
    }

    // The y differences hy.
    for (var i = 0; i < nxtop; i += 2) {
      var s00 = ny * i + 2;
      for (var j = 2; j < nytop - 2; j += 2) {
        var hm = a[s00 - 2];
        var h0 = a[s00];
        var hp = a[s00 + 2];
        var diff = hp - hm;
        var dmax = T.Max(T.Min(hp - h0, h0 - hm), T.Zero) << 2;
        var dmin = T.Min(T.Max(hp - h0, h0 - hm), T.Zero) << 2;
        if (dmin < dmax) {
          diff = T.Max(T.Min(diff, dmax), dmin);
          var s = diff - (a[s00 + 1] << 3);
          s = s >= T.Zero ? s >> 3 : (s + T.CreateTruncating(7)) >> 3;
          s = T.Max(T.Min(s, smax), -smax);
          a[s00 + 1] += s;
        }
        s00 += 2;
      }
    }

    // The curvature differences hc.
    for (var i = 2; i < nxtop - 2; i += 2) {
      var s00 = ny * i + 2;
      var s10 = s00 + ny;
      for (var j = 2; j < nytop - 2; j += 2) {
        var hmm = a[s00 - ny2 - 2];
        var hpm = a[s00 + ny2 - 2];
        var hmp = a[s00 - ny2 + 2];
        var hpp = a[s00 + ny2 + 2];
        var h0 = a[s00];
        var diff = hpp + hmm - hmp - hpm;
        var hx2 = a[s10] << 1;
        var hy2 = a[s00 + 1] << 1;
        var m1 = T.Min(T.Max(hpp - h0, T.Zero) - hx2 - hy2, T.Max(h0 - hpm, T.Zero) + hx2 - hy2);
        var m2 = T.Min(T.Max(h0 - hmp, T.Zero) - hx2 + hy2, T.Max(hmm - h0, T.Zero) + hx2 + hy2);
        var dmax = T.Min(m1, m2) << 4;
        m1 = T.Max(T.Min(hpp - h0, T.Zero) - hx2 - hy2, T.Min(h0 - hpm, T.Zero) + hx2 - hy2);
        m2 = T.Max(T.Min(h0 - hmp, T.Zero) - hx2 + hy2, T.Min(hmm - h0, T.Zero) + hx2 + hy2);
        var dmin = T.Max(m1, m2) << 4;
        if (dmin < dmax) {
          diff = T.Max(T.Min(diff, dmax), dmin);
          var s = diff - (a[s10 + 1] << 6);
          s = s >= T.Zero ? s >> 6 : (s + T.CreateTruncating(63)) >> 6;
          s = T.Max(T.Min(s, smax), -smax);
          a[s10 + 1] += s;
        }
        s00 += 2;
        s10 += 2;
      }
    }

  }

  /// <summary>log2 of n rounded up, computed the way CFITSIO does (through a float logarithm).</summary>
  internal static int Log2Ceiling(int n) {
    var log2n = (int)(Math.Log((float)n) / Math.Log(2.0) + 0.5);
    if (n > 1 << log2n)
      ++log2n;
    return log2n;
  }

  private static int _BitWidth<T>() where T : struct, IBinaryInteger<T> => T.Zero.GetByteCount() * 8;

  /// <summary>Byte and bit input over the compressed tile; reading past its end is an error.</summary>
  private ref struct Reader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _position;
    private int _buffer;
    private int _bitsToGo;

    internal int Byte() => this._position < this._data.Length
      ? this._data[this._position++]
      : throw new InvalidDataException("HCOMPRESS_1 tile is truncated.");

    internal int Int32() {
      var value = 0;
      for (var i = 0; i < 4; ++i)
        value = value << 8 | this.Byte();
      return value;
    }

    internal long Int64() {
      var value = 0L;
      for (var i = 0; i < 8; ++i)
        value = value << 8 | (long)this.Byte();
      return value;
    }

    internal void StartBits() => this._bitsToGo = 0;

    internal int Bit() {
      if (this._bitsToGo == 0) {
        this._buffer = this.Byte();
        this._bitsToGo = 8;
      }
      --this._bitsToGo;
      return this._buffer >> this._bitsToGo & 1;
    }

    internal int Bits(int n) {
      if (this._bitsToGo < n) {
        this._buffer = this._buffer << 8 | this.Byte();
        this._bitsToGo += 8;
      }
      this._bitsToGo -= n;
      return this._buffer >> this._bitsToGo & ((1 << n) - 1);
    }

    internal int Nybble() => this.Bits(4);

    /// <summary>Reads one quadtree code; the code table is R. White's fixed Huffman code for the 16 nybbles.</summary>
    internal int Huffman() {
      var c = this.Bits(3);
      if (c < 4)
        return 1 << c;
      c = this.Bit() | c << 1;
      switch (c) {
        case 8: return 3;
        case 9: return 5;
        case 10: return 10;
        case 11: return 12;
        case 12: return 15;
      }
      c = this.Bit() | c << 1;
      switch (c) {
        case 26: return 6;
        case 27: return 7;
        case 28: return 9;
        case 29: return 11;
        case 30: return 13;
      }
      c = this.Bit() | c << 1;
      return c == 62 ? 0 : 14;
    }
  }
}
