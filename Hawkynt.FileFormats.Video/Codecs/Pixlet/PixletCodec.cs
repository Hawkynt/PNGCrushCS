using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace FileFormat.Codecs.Pixlet;

/// <summary>A most-significant-bit-first reader that reads zeros past its end, with FFmpeg's show/skip pair.</summary>
internal struct PixletBitReader(byte[] data, int start, int length) {
  private readonly byte[] _data = data;
  private readonly int _start = start;
  private readonly long _end = (long)Math.Max(length, 0) * 8;
  private long _position;

  public readonly long Position => this._position;

  private readonly int _Bit(long at) => at < this._end ? (this._data[this._start + (int)(at >> 3)] >> (7 - (int)(at & 7))) & 1 : 0;

  public readonly uint Show(int count) {
    uint value = 0;
    for (var i = 0; i < count; ++i)
      value = (value << 1) | (uint)this._Bit(this._position + i);
    return value;
  }

  public void Skip(int count) => this._position += count;

  public uint Read(int count) {
    var value = this.Show(count);
    this._position += count;
    return value;
  }

  /// <summary>FFmpeg's <c>get_unary(gb, 0, limit)</c>: ones counted up to a zero, at most <paramref name="limit"/>.</summary>
  public int Unary(int limit) {
    var count = 0;
    while (count < limit && this._Bit(this._position++) != 0)
      ++count;
    return count;
  }

  public void Align() => this._position = (this._position + 7) & ~7L;
}

/// <summary>A most-significant-bit-first writer.</summary>
internal sealed class PixletBitWriter {
  private readonly List<byte> _bytes = [];
  private int _accumulator;
  private int _count;

  public void Bit(int bit) {
    this._accumulator = (this._accumulator << 1) | (bit & 1);
    if (++this._count == 8) {
      this._bytes.Add((byte)this._accumulator);
      this._accumulator = 0;
      this._count = 0;
    }
  }

  public void Bits(uint value, int count) {
    for (var i = count - 1; i >= 0; --i)
      this.Bit((int)(value >> i) & 1);
  }

  public void Ones(int count) {
    for (var i = 0; i < count; ++i)
      this.Bit(1);
  }

  public void Align() {
    while (this._count != 0)
      this.Bit(0);
  }

  public byte[] ToArray() {
    this.Align();
    return [.. this._bytes];
  }
}

/// <summary>Where a subband sits in its plane.</summary>
internal readonly record struct PixletBand(int Width, int Height, int X, int Y);

/// <summary>Apple Pixlet's fixed geometry and arithmetic, shared by its decoder and encoder.</summary>
internal static class PixletLayout {

  internal const int Levels = 4;
  internal const uint Magic = 0xDEADBEEF;

  /// <summary>The coded picture is a multiple of 32 in both directions.</summary>
  internal static int Align(int value) => (value + 31) & ~31;

  /// <summary>
  /// A plane's thirteen subbands: the low band, then three detail bands a level from the coarsest level
  /// out — right, below, diagonal.
  /// </summary>
  internal static PixletBand[] Bands(int width, int height) {
    var bands = new PixletBand[Levels * 3 + 1];
    bands[0] = new(width >> Levels, height >> Levels, 0, 0);
    for (var i = 0; i < Levels * 3; ++i) {
      var scale = Levels - i / 3;
      var w = width >> scale;
      var h = height >> scale;
      bands[i + 1] = new(w, h, (i + 1) % 3 != 2 ? w : 0, (i + 1) % 3 != 1 ? h : 0);
    }
    return bands;
  }

  /// <summary>Floor of the base-2 logarithm of a 32-bit value, with FFmpeg's <c>ff_clz(x) ^ 0x1F</c>.</summary>
  internal static int Log2(uint value) => BitOperations.LeadingZeroCount(value) ^ 0x1F;

  /// <summary>The width of the codes that count a run of zeros, from the adaptation state.</summary>
  internal static int RunBits(long state) => (int)(((state + 8) >> 5) + (state != 0 ? BitOperations.LeadingZeroCount((uint)state) : 32) - 24);

  /// <summary>The scale a header value of a level's gain gives: 10^6 * 2^32 / value, unsigned.</summary>
  internal static long Scale(int value) => (long)((1000000UL << 32) / unchecked((ulong)(long)value));

  // The synthesis filter taps, in units of 2^-32.
  internal const long EvenLowOuter = -325392907;
  internal const long EvenLowCentre = 3687786320;
  internal const long EvenHigh = 1518500249;
  internal const long OddLowOuter = -65078576;
  internal const long OddLowInner = 1583578880;
  internal const long OddHighOuter = 303700064;
  internal const long OddHighCentre = -3644400640;
}

/// <summary>A decoded Pixlet picture: three planes of 16-bit samples at the coded size.</summary>
internal sealed record PixletPicture(int Width, int Height, int CodedWidth, int CodedHeight, ushort[] Y, ushort[] U, ushort[] V);

/// <summary>
/// Apple Pixlet (<c>pxlt</c>): intra-only four-level wavelet pictures in 4:2:0 at up to fifteen bits,
/// the low band predicted in two dimensions and every band entropy-coded with an adaptive Rice-like
/// code and zero runs; luma is stored on a square-root scale.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/pixlet.c</c> (Paul B Mahol), LGPL-2.1-or-later; see
/// <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. The synthesis filter keeps FFmpeg's scratch row between calls:
/// a 1-wide subband (chroma of a picture 32 samples across or down) reads two of its edge values from
/// whatever the previous call left there, and matching FFmpeg means leaving the same thing there.
/// </remarks>
internal sealed class PixletDecoder {

  /// <summary>
  /// The largest picture area decoded: sixteen megasamples. Zero runs let a small packet describe a
  /// picture of any size, so a larger one is taken for damage.
  /// </summary>
  internal const long MaximumArea = 4096L * 4096;

  private readonly ushort[] _lut = new ushort[65536];
  private int _depth;
  private short[] _scratch = [];

  /// <summary>The 32-bit word after each plane's gains, which FFmpeg skips; kept for this package's tests.</summary>
  internal uint[] PlaneWords { get; } = new uint[3];

  /// <summary>The two 32-bit words after the depth, which FFmpeg skips.</summary>
  internal (uint First, uint Second) HeaderWords { get; private set; }

  internal PixletPicture Decode(byte[] packet) {
    ArgumentNullException.ThrowIfNull(packet);
    var at = 0;
    uint Be32() {
      if (packet.Length - at < 4) {
        at = packet.Length;
        return 0;
      }
      var value = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(at));
      at += 4;
      return value;
    }

    var size = Be32();
    if (size <= 44 + (PixletLayout.Levels * 8 + 6) * 3 || size - 4 > (uint)(packet.Length - at))
      throw new InvalidDataException($"Pixlet packet size {size} is invalid for a packet of {packet.Length} bytes.");
    at += 4; // version, little-endian, 1 in every sample; FFmpeg only asks for a sample of any other
    at += 4;
    if (Be32() != 1)
      throw new InvalidDataException("Pixlet header word 3 is not 1.");
    at += 4;
    var width = Be32();
    var height = Be32();
    if (width == 0 || height == 0 || width > 16384 || height > 16384 || (long)width * height > MaximumArea)
      throw new InvalidDataException($"Pixlet picture size {width}x{height} is unusable or larger than {MaximumArea} samples.");
    var codedWidth = PixletLayout.Align((int)width);
    var codedHeight = PixletLayout.Align((int)height);
    if (Be32() != PixletLayout.Levels)
      throw new InvalidDataException("Pixlet pictures have four wavelet levels.");
    var depth = Be32();
    if (depth is < 8 or > 15)
      throw new NotSupportedException($"Pixlet depth {depth} is outside the 8 to 15 bits FFmpeg reads.");
    this._BuildLut((int)depth);
    this.HeaderWords = (Be32(), Be32());

    var scratchSize = Math.Max(codedWidth, codedHeight) + 16;
    if (this._scratch.Length != scratchSize)
      this._scratch = new short[scratchSize];

    var planes = new short[3][];
    for (var plane = 0; plane < 3; ++plane) {
      var shift = plane > 0 ? 1 : 0;
      planes[plane] = new short[(codedWidth >> shift) * (codedHeight >> shift)];
      at = this._DecodePlane(packet, at, plane, planes[plane], codedWidth >> shift, codedHeight >> shift);
    }

    var max = (1 << (int)depth) - 1;
    var y = new ushort[planes[0].Length];
    for (var i = 0; i < y.Length; ++i) {
      var value = planes[0][i];
      y[i] = value <= 0 ? (ushort)0 : value > max ? (ushort)65535 : this._lut[value];
    }
    var add = 1 << ((int)depth - 1);
    var chromaShift = 16 - (int)depth;
    var u = new ushort[planes[1].Length];
    var v = new ushort[planes[2].Length];
    for (var i = 0; i < u.Length; ++i) {
      u[i] = (ushort)(Math.Clamp(add + planes[1][i], 0, max) << chromaShift);
      v[i] = (ushort)(Math.Clamp(add + planes[2][i], 0, max) << chromaShift);
    }

    return new((int)width, (int)height, codedWidth, codedHeight, y, u, v);
  }

  private void _BuildLut(int depth) {
    if (this._depth == depth)
      return;
    this._depth = depth;
    long max = (1 << depth) - 1;
    for (var i = 0; i < this._lut.Length; ++i)
      this._lut[i] = unchecked((ushort)((long)i * i * 65535L / max / max));
  }

  private int _DecodePlane(byte[] packet, int at, int plane, short[] destination, int width, int height) {
    var scaleH = new long[PixletLayout.Levels];
    var scaleV = new long[PixletLayout.Levels];
    for (var i = PixletLayout.Levels - 1; i >= 0; --i) {
      if (packet.Length - at < 8)
        throw new InvalidDataException("Pixlet plane header is cut short.");
      var h = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at));
      var v = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at + 4));
      at += 8;
      if (h == 0 || v == 0)
        throw new InvalidDataException("Pixlet level gain is zero.");
      scaleH[i] = PixletLayout.Scale(h);
      scaleV[i] = PixletLayout.Scale(v);
    }
    if (packet.Length - at < 6)
      throw new InvalidDataException("Pixlet plane header is cut short.");
    this.PlaneWords[plane] = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(at));
    at += 4;
    destination[0] = BinaryPrimitives.ReadInt16BigEndian(packet.AsSpan(at));
    at += 2;

    var bands = PixletLayout.Bands(width, height);
    var low = bands[0];
    var bits = new PixletBitReader(packet, at, packet.Length - at);
    _LowCoefficients(ref bits, destination, 1, low.Width - 1, low.Width - 1, 0);
    _LowCoefficients(ref bits, destination, width, low.Height - 1, 1, width);
    _LowCoefficients(ref bits, destination, width + 1, (low.Width - 1) * (low.Height - 1), low.Width - 1, width);
    at += (int)(bits.Position >> 3);
    if (at >= packet.Length)
      throw new InvalidDataException("Pixlet plane ends after its low band.");

    for (var i = 0; i < PixletLayout.Levels * 3; ++i) {
      if (packet.Length - at < 20)
        throw new InvalidDataException("Pixlet band header is cut short.");
      var a = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at));
      var b = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at + 4));
      var c = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at + 8));
      var d = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at + 12));
      var magic = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(at + 16));
      at += 20;
      if (magic != PixletLayout.Magic)
        throw new InvalidDataException($"Pixlet band {i} of plane {plane} has the wrong magic number 0x{magic:X8}.");
      if (a == int.MinValue)
        throw new InvalidDataException("Pixlet band range is out of range.");
      var band = bands[i + 1];
      var high = new PixletBitReader(packet, at, packet.Length - at);
      _HighCoefficients(ref high, destination, band.Y * width + band.X, band.Width * band.Height, c, b >= Math.Abs(a) ? b : a, d, band.Width, width);
      at += (int)(high.Position >> 3);
    }

    _LowPrediction(destination, low.Width, low.Height, width);
    this._Reconstruct(destination, width, height, scaleH, scaleV);
    return at;
  }

  private static void _LowCoefficients(ref PixletBitReader bits, short[] destination, int start, int size, int width, int stride) {
    long state = 3;
    int flag = 0, i = 0, j = 0, row = start;
    while (i < size) {
      var nbits = Math.Min(PixletLayout.Log2(unchecked((uint)((state >> 8) + 3))), 14);
      var count = bits.Unary(8);
      int escape;
      if (count < 8) {
        var value = (int)bits.Show(nbits);
        if (value <= 1) {
          bits.Skip(nbits - 1);
          escape = ((1 << nbits) - 1) * count;
        } else {
          bits.Skip(nbits);
          escape = value + ((1 << nbits) - 1) * count - 1;
        }
      } else {
        escape = (int)bits.Read(16);
      }

      var sign = -((escape + flag) & 1) | 1;
      destination[row + j++] = unchecked((short)(sign * ((escape + flag + 1) >> 1)));
      ++i;
      if (j == width) {
        j = 0;
        row += stride;
      }
      state = 120 * (escape + flag) + state - (120 * state >> 8);
      flag = 0;

      if (state * 4 > 0xFF || i >= size)
        continue;

      nbits = PixletLayout.RunBits(state);
      var unit = 16383 & ((1 << nbits) - 1);
      count = bits.Unary(8);
      int run;
      if (count > 7) {
        run = (int)bits.Read(16);
      } else {
        var value = (int)bits.Show(nbits);
        if (value > 1) {
          bits.Skip(nbits);
          run = value + unit * count - 1;
        } else {
          bits.Skip(nbits - 1);
          run = unit * count;
        }
      }
      if (run > size - i)
        throw new InvalidDataException("Pixlet low-band zero run passes the end of its band.");
      i += run;
      for (var k = 0; k < run; ++k) {
        destination[row + j++] = 0;
        if (j == width) {
          j = 0;
          row += stride;
        }
      }
      state = 0;
      flag = run < 0xFFFF ? 1 : 0;
    }
    bits.Align();
  }

  private static void _HighCoefficients(ref PixletBitReader bits, short[] destination, int start, int size, int c, int a, int d, int width, int stride) {
    int nbits;
    if ((a ^ (a >> 31)) != 0) {
      nbits = 33 - BitOperations.LeadingZeroCount((uint)(a ^ (a >> 31)));
      if (nbits > 16)
        throw new InvalidDataException("Pixlet band range needs more than sixteen bits.");
    } else {
      nbits = 1;
    }
    var length = 25 - nbits;
    long state = 3;
    int flag = 0, i = 0, j = 0, row = start;

    while (i < size) {
      var probe = unchecked((uint)((state >> 8) + 3));
      var log = (probe & 0xFFFFFFF) != 0 ? PixletLayout.Log2(probe) : -1;
      var count = bits.Unary(length);
      if (count >= length) {
        count = (int)bits.Read(nbits);
      } else {
        var prefix = Math.Min(log, 14);
        if (prefix < 1)
          throw new InvalidDataException("Pixlet adaptation state is out of range.");
        count *= (1 << prefix) - 1;
        var shown = (int)bits.Show(prefix);
        if (shown <= 1) {
          bits.Skip(prefix - 1);
        } else {
          bits.Skip(prefix);
          count += shown - 1;
        }
      }

      var n = flag + count;
      int value;
      if (n == 0) {
        value = 0;
      } else {
        var odd = n & 1;
        var magnitude = (long)c * ((n + 1) >> 1) + (c >> 1);
        value = unchecked((int)(odd + (magnitude ^ -odd)));
      }
      ++i;
      destination[row + j++] = unchecked((short)value);
      if (j == width) {
        j = 0;
        row += stride;
      }
      state = unchecked(state + (long)d * n - ((long)d * state >> 8));
      flag = 0;

      if ((ulong)state > 0xFF / 4 || i >= size)
        continue;

      var runBits = PixletLayout.RunBits(state);
      var unit = 16383 & ((1 << runBits) - 1);
      count = bits.Unary(8);
      int run;
      if (count < 8) {
        if (runBits is < 1 or > 25)
          throw new InvalidDataException("Pixlet zero-run code width is out of range.");
        var shown = (int)bits.Show(runBits);
        if (shown > 1) {
          bits.Skip(runBits);
          run = shown + unit * count - 1;
        } else {
          bits.Skip(runBits - 1);
          run = unit * count;
        }
      } else {
        var wide = bits.Read(1) != 0;
        run = (int)bits.Read(wide ? 16 : 8) + 8 * unit;
      }
      if (run > 0xFFFF || i + run > size)
        throw new InvalidDataException("Pixlet zero run passes the end of its band.");
      i += run;
      for (var k = 0; k < run; ++k) {
        destination[row + j++] = 0;
        if (j == width) {
          j = 0;
          row += stride;
        }
      }
      state = 0;
      flag = run < 0xFFFF ? 1 : 0;
    }
    bits.Align();
  }

  /// <summary>Undoes the low band's prediction: a running sum down each column, then along each row.</summary>
  private static void _LowPrediction(short[] plane, int width, int height, int stride) {
    var prediction = new short[width];
    for (var i = 0; i < height; ++i) {
      var row = i * stride;
      prediction[0] = unchecked((short)(prediction[0] + plane[row]));
      plane[row] = prediction[0];
      for (var j = 1; j < width; ++j) {
        prediction[j] = unchecked((short)(prediction[j] + plane[row + j]));
        plane[row + j] = unchecked((short)(prediction[j] + plane[row + j - 1]));
      }
    }
  }

  private void _Reconstruct(short[] plane, int width, int height, long[] scaleH, long[] scaleV) {
    var scaledWidth = width >> PixletLayout.Levels;
    var scaledHeight = height >> PixletLayout.Levels;
    var column = new short[height];
    for (var level = 0; level < PixletLayout.Levels; ++level) {
      scaledWidth <<= 1;
      scaledHeight <<= 1;
      for (var j = 0; j < scaledHeight; ++j)
        Synthesise(plane.AsSpan(j * width, scaledWidth), this._scratch, scaleV[level]);
      for (var j = 0; j < scaledWidth; ++j) {
        for (var k = 0; k < scaledHeight; ++k)
          column[k] = plane[k * width + j];
        Synthesise(column.AsSpan(0, scaledHeight), this._scratch, scaleH[level]);
        for (var k = 0; k < scaledHeight; ++k)
          plane[k * width + j] = column[k];
      }
    }
  }

  /// <summary>
  /// FFmpeg's <c>filterfn</c>: one line's low half and high half, mirrored four samples past each end
  /// inside <paramref name="scratch"/>, recombined into interleaved samples.
  /// </summary>
  internal static void Synthesise(Span<short> line, short[] scratch, long scale) {
    var size = line.Length;
    var half = size >> 1;
    const int lowAt = 4;
    var highAt = lowAt + half + 8;
    line[..half].CopyTo(scratch.AsSpan(lowAt));
    line[half..].CopyTo(scratch.AsSpan(highAt));
    for (var n = 0; n < 4; ++n) {
      int i = 4 - n, j = 2 + n;
      scratch[lowAt + i - 5] = scratch[lowAt + j - 1];
      scratch[lowAt + half + n] = scratch[lowAt + half - n - 1];
      scratch[highAt + i - 5] = scratch[highAt + j - 2];
      scratch[highAt + half + n] = scratch[highAt + half - n - 2];
    }

    for (var i = 0; i < half; ++i) {
      var value = scratch[lowAt + i + 1] * PixletLayout.EvenLowOuter
                  + scratch[lowAt + i] * PixletLayout.EvenLowCentre
                  + scratch[lowAt + i - 1] * PixletLayout.EvenLowOuter
                  + scratch[highAt + i] * PixletLayout.EvenHigh
                  + scratch[highAt + i - 1] * PixletLayout.EvenHigh;
      line[i * 2] = _Clip(value, scale);
    }
    for (var i = 0; i < half; ++i) {
      var value = scratch[lowAt + i + 2] * PixletLayout.OddLowOuter
                  + scratch[lowAt + i + 1] * PixletLayout.OddLowInner
                  + scratch[lowAt + i] * PixletLayout.OddLowInner
                  + scratch[lowAt + i - 1] * PixletLayout.OddLowOuter
                  + scratch[highAt + i + 1] * PixletLayout.OddHighOuter
                  + scratch[highAt + i] * PixletLayout.OddHighCentre
                  + scratch[highAt + i - 1] * PixletLayout.OddHighOuter;
      line[i * 2 + 1] = _Clip(value, scale);
    }
  }

  private static short _Clip(long value, long scale) {
    var product = unchecked((int)(((ulong)(value >> 32) * (ulong)scale) >> 32));
    return product < short.MinValue ? short.MinValue : product > short.MaxValue ? short.MaxValue : (short)product;
  }
}

/// <summary>
/// Writes Apple Pixlet pictures: the four-level analysis that inverts the decoder's synthesis, the
/// vendor's own quantiser steps and adaptation rates, and the decoder's entropy code run backwards.
/// </summary>
/// <remarks>
/// This package's own encoder: FFmpeg has none and Apple's is the only other. The analysis is not a
/// filter of its own but the exact inverse of the synthesis matrix — the decoder's taps and its mirrored
/// edges — solved line by line, so encoder and decoder share one transform. Each level's gain is
/// written as 707107, which makes the synthesis's DC gain one. The quantiser steps and adaptation rates
/// are the ones Apple's encoder wrote into <c>aletrekpixhigh.mov</c>. The picture is coded at fifteen
/// bits, as every sample examined is. Lossy by construction: the low band is rounded to whole values and
/// the detail bands to their quantiser steps. Pictures under 33 samples across or down are refused: their
/// chroma's coarsest subband is one sample wide, and the decoder then reads two filter taps from whatever
/// its previous line left behind, which no encoder can plan for.
/// </remarks>
internal sealed class PixletEncoder {

  internal const int Depth = 15;
  internal const int Gain = 707107;

  /// <summary>The quantiser step of each detail band, coarsest level first, from Apple's "high" encode.</summary>
  internal static readonly int[] Steps = [91, 91, 126, 174, 174, 242, 335, 335, 464, 644, 644, 892];

  /// <summary>The adaptation rate of each detail band, as every Apple-written sample carries it.</summary>
  internal static readonly int[] Rates = [105, 115, 125, 135, 145, 155, 165, 175, 185, 195, 205, 215];

  private readonly int _width;
  private readonly int _height;
  private readonly int _codedWidth;
  private readonly int _codedHeight;
  private readonly Dictionary<int, BandedSolver> _solvers = [];

  internal PixletEncoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._codedWidth = PixletLayout.Align(width);
    this._codedHeight = PixletLayout.Align(height);
  }

  /// <summary>Encodes 16-bit 4:2:0 planes of the picture's own size.</summary>
  internal byte[] Encode(ushort[] y, ushort[] u, ushort[] v) {
    var max = (1 << Depth) - 1;
    var lut = new long[max + 1];
    for (var i = 0; i <= max; ++i)
      lut[i] = (long)i * i * 65535L / max / max;

    var chromaWidth = (this._width + 1) / 2;
    var chromaHeight = (this._height + 1) / 2;
    var lumaPlane = _Pad(y, this._width, this._height, this._codedWidth, this._codedHeight, value => _Root(value, lut, max));
    var add = 1 << (Depth - 1);
    var shift = 16 - Depth;
    double Chroma(ushort value) => Math.Clamp((value + (1 << (shift - 1))) >> shift, 0, max) - add;
    var uPlane = _Pad(u, chromaWidth, chromaHeight, this._codedWidth / 2, this._codedHeight / 2, Chroma);
    var vPlane = _Pad(v, chromaWidth, chromaHeight, this._codedWidth / 2, this._codedHeight / 2, Chroma);

    var planes = new[] {
      this._Plane(lumaPlane, this._codedWidth, this._codedHeight),
      this._Plane(uPlane, this._codedWidth / 2, this._codedHeight / 2),
      this._Plane(vPlane, this._codedWidth / 2, this._codedHeight / 2),
    };

    var output = new List<byte>();
    void Be32(uint value) {
      output.Add((byte)(value >> 24));
      output.Add((byte)(value >> 16));
      output.Add((byte)(value >> 8));
      output.Add((byte)value);
    }
    Be32(0); // the packet size, filled in below
    output.AddRange([1, 0, 0, 0]); // version 1, little-endian
    Be32(4);
    Be32(1);
    Be32(0);
    Be32((uint)this._width);
    Be32((uint)this._height);
    Be32(PixletLayout.Levels);
    Be32(Depth);
    Be32(1000);
    Be32((uint)planes[0].Length); // the luma plane's length in bytes, as every Apple-written sample has it
    foreach (var plane in planes)
      output.AddRange(plane);

    var packet = output.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)packet.Length);
    return packet;
  }

  /// <summary>The luma code whose square, as the decoder's table maps it, lies nearest a 16-bit sample.</summary>
  private static double _Root(ushort value, long[] lut, int max) {
    var guess = (int)Math.Clamp(Math.Round(Math.Sqrt(value / 65535d) * max), 0, max);
    var best = guess;
    for (var candidate = Math.Max(guess - 2, 0); candidate <= Math.Min(guess + 2, max); ++candidate)
      if (Math.Abs(lut[candidate] - value) < Math.Abs(lut[best] - value))
        best = candidate;
    return best;
  }

  private static double[] _Pad(ushort[] source, int width, int height, int codedWidth, int codedHeight, Func<ushort, double> map) {
    var plane = new double[codedWidth * codedHeight];
    for (var y = 0; y < codedHeight; ++y)
      for (var x = 0; x < codedWidth; ++x)
        plane[y * codedWidth + x] = map(source[Math.Min(y, height - 1) * width + Math.Min(x, width - 1)]);
    return plane;
  }

  private byte[] _Plane(double[] plane, int width, int height) {
    // Analysis: each level's columns, then its rows, finest level first — the synthesis in reverse.
    for (var level = PixletLayout.Levels - 1; level >= 0; --level) {
      var scaledWidth = width >> (PixletLayout.Levels - 1 - level);
      var scaledHeight = height >> (PixletLayout.Levels - 1 - level);
      var line = new double[Math.Max(scaledWidth, scaledHeight)];
      var columnSolver = this._Solver(scaledHeight);
      for (var j = 0; j < scaledWidth; ++j) {
        for (var k = 0; k < scaledHeight; ++k)
          line[k] = plane[k * width + j];
        var split = columnSolver.Analyse(line.AsSpan(0, scaledHeight));
        for (var k = 0; k < scaledHeight; ++k)
          plane[k * width + j] = split[k];
      }
      var rowSolver = this._Solver(scaledWidth);
      for (var j = 0; j < scaledHeight; ++j) {
        var split = rowSolver.Analyse(plane.AsSpan(j * width, scaledWidth));
        split.CopyTo(plane.AsSpan(j * width));
      }
    }

    var output = new List<byte>();
    void Be32(int value) {
      output.Add((byte)(value >> 24));
      output.Add((byte)(value >> 16));
      output.Add((byte)(value >> 8));
      output.Add((byte)value);
    }
    for (var i = 0; i < PixletLayout.Levels; ++i) {
      Be32(Gain);
      Be32(Gain);
    }
    Be32(0); // a word FFmpeg skips and Apple's samples fill with a value whose meaning is not known

    // The low band, rounded, then differenced in two dimensions as the decoder's running sums undo.
    var bands = PixletLayout.Bands(width, height);
    var low = bands[0];
    var values = new short[low.Width * low.Height];
    for (var y = 0; y < low.Height; ++y)
      for (var x = 0; x < low.Width; ++x)
        values[y * low.Width + x] = (short)Math.Clamp(Math.Round(plane[y * width + x]), short.MinValue, short.MaxValue);
    var residual = new short[values.Length];
    for (var y = 0; y < low.Height; ++y)
      for (var x = 0; x < low.Width; ++x) {
        int Value(int yy, int xx) => yy < 0 || xx < 0 ? 0 : values[yy * low.Width + xx];
        residual[y * low.Width + x] = unchecked((short)(Value(y, x) - Value(y - 1, x) - Value(y, x - 1) + Value(y - 1, x - 1)));
      }
    output.Add((byte)(residual[0] >> 8));
    output.Add((byte)residual[0]);

    var bits = new PixletBitWriter();
    var top = new int[low.Width - 1];
    for (var x = 1; x < low.Width; ++x)
      top[x - 1] = residual[x];
    _LowCoefficients(bits, top);
    var left = new int[low.Height - 1];
    for (var y = 1; y < low.Height; ++y)
      left[y - 1] = residual[y * low.Width];
    _LowCoefficients(bits, left);
    var rest = new int[(low.Width - 1) * (low.Height - 1)];
    for (var y = 1; y < low.Height; ++y)
      for (var x = 1; x < low.Width; ++x)
        rest[(y - 1) * (low.Width - 1) + x - 1] = residual[y * low.Width + x];
    _LowCoefficients(bits, rest);
    output.AddRange(bits.ToArray());

    for (var i = 0; i < PixletLayout.Levels * 3; ++i) {
      var band = bands[i + 1];
      var step = Steps[i];
      var codes = new int[band.Width * band.Height];
      int minimum = 0, maximum = 0;
      for (var y = 0; y < band.Height; ++y)
        for (var x = 0; x < band.Width; ++x) {
          var coefficient = plane[(band.Y + y) * width + band.X + x];
          var code = _Quantise(coefficient, step);
          codes[y * band.Width + x] = code;
          var value = _Reconstruction(code, step);
          minimum = Math.Min(minimum, value);
          maximum = Math.Max(maximum, value);
        }
      Be32(minimum);
      Be32(maximum);
      Be32(step);
      Be32(Rates[i]);
      Be32(unchecked((int)PixletLayout.Magic));
      var high = new PixletBitWriter();
      _HighCoefficients(high, codes, step, maximum >= Math.Abs(minimum) ? maximum : minimum, Rates[i]);
      output.AddRange(high.ToArray());
    }

    return output.ToArray();
  }

  private BandedSolver _Solver(int size) {
    if (!this._solvers.TryGetValue(size, out var solver))
      this._solvers[size] = solver = new(size, PixletLayout.Scale(Gain));
    return solver;
  }

  /// <summary>The decoder's code for a detail coefficient: 2k for +(ck + c/2), 2k - 1 for its negative, 0 for zero.</summary>
  private static int _Quantise(double coefficient, int step) {
    var magnitude = Math.Abs(coefficient);
    var half = step >> 1;
    var k = (int)Math.Floor((magnitude - half) / step + 0.5);
    if (k < 1)
      k = magnitude > (step + half) / 2.0 ? 1 : 0;
    k = Math.Min(k, (short.MaxValue - half) / step);
    if (k == 0)
      return 0;
    return coefficient > 0 ? 2 * k : 2 * k - 1;
  }

  private static int _Reconstruction(int code, int step) {
    if (code == 0)
      return 0;
    var magnitude = step * ((code + 1) >> 1) + (step >> 1);
    return (code & 1) != 0 ? -magnitude : magnitude;
  }

  /// <summary>Writes a value as the decoder reads it: a unary count of (2^width - 1)-sized steps, then the remainder.</summary>
  private static bool _TryRice(PixletBitWriter bits, int value, int width, int limit) {
    var unit = (1 << width) - 1;
    var quotient = value / unit;
    if (quotient >= limit)
      return false;
    var remainder = value % unit;
    bits.Ones(quotient);
    bits.Bit(0);
    if (remainder == 0)
      bits.Bits(0, width - 1);
    else
      bits.Bits((uint)(remainder + 1), width);
    return true;
  }

  private static int _Zeros(int[] values, int from) {
    var count = 0;
    while (from + count < values.Length && values[from + count] == 0)
      ++count;
    return count;
  }

  private static void _LowCoefficients(PixletBitWriter bits, int[] values) {
    long state = 3;
    int flag = 0, i = 0;
    while (i < values.Length) {
      var value = values[i];
      var n = value > 0 ? 2 * value : value < 0 ? -2 * value - 1 : 0;
      var escape = n - flag;
      var width = Math.Min(PixletLayout.Log2(unchecked((uint)((state >> 8) + 3))), 14);
      if (!_TryRice(bits, escape, width, 8)) {
        bits.Ones(8);
        bits.Bits((uint)escape, 16);
      }
      ++i;
      state = 120 * (escape + flag) + state - (120 * state >> 8);
      flag = 0;
      if (state * 4 > 0xFF || i >= values.Length)
        continue;

      var run = Math.Min(_Zeros(values, i), 0xFFFF);
      var runWidth = PixletLayout.RunBits(state);
      var unit = 16383 & ((1 << runWidth) - 1);
      if (run / unit < 8) {
        _TryRice(bits, run, runWidth, 8);
      } else {
        bits.Ones(8);
        bits.Bits((uint)run, 16);
      }
      i += run;
      state = 0;
      flag = run < 0xFFFF ? 1 : 0;
    }
    bits.Align();
  }

  private static void _HighCoefficients(PixletBitWriter bits, int[] codes, int step, int range, int rate) {
    var rawBits = (range ^ (range >> 31)) != 0 ? 33 - BitOperations.LeadingZeroCount((uint)(range ^ (range >> 31))) : 1;
    var length = 25 - rawBits;
    long state = 3;
    int flag = 0, i = 0;
    while (i < codes.Length) {
      var n = codes[i];
      var escape = n - flag;
      var prefix = Math.Min(PixletLayout.Log2(unchecked((uint)((state >> 8) + 3))), 14);
      if (!_TryRice(bits, escape, prefix, length)) {
        bits.Ones(length);
        bits.Bits((uint)escape, rawBits);
      }
      ++i;
      state = unchecked(state + (long)rate * n - ((long)rate * state >> 8));
      flag = 0;
      if ((ulong)state > 0xFF / 4 || i >= codes.Length)
        continue;

      var run = Math.Min(_Zeros(codes, i), 0xFFFF);
      var runWidth = PixletLayout.RunBits(state);
      var unit = 16383 & ((1 << runWidth) - 1);
      if (run / unit < 8) {
        _TryRice(bits, run, runWidth, 8);
      } else {
        bits.Ones(8);
        var rest = run - 8 * unit;
        if (rest < 256) {
          bits.Bit(0);
          bits.Bits((uint)rest, 8);
        } else {
          bits.Bit(1);
          bits.Bits((uint)rest, 16);
        }
      }
      i += run;
      state = 0;
      flag = run < 0xFFFF ? 1 : 0;
    }
    bits.Align();
  }
}

/// <summary>
/// The decoder's one-dimensional synthesis as a banded matrix — mirrored edges included — factorised
/// once per line length so that a line's subbands can be solved for exactly.
/// </summary>
internal sealed class BandedSolver {

  private const int _BAND = 6;

  private readonly int _size;
  private readonly double[,] _matrix;
  private readonly int[] _pivots;

  internal BandedSolver(int size, long scale) {
    if (size < 4 || size % 2 != 0)
      throw new ArgumentOutOfRangeException(nameof(size), "Pixlet lines are coded in even lengths of at least four.");
    this._size = size;
    var half = size >> 1;
    // Columns are interleaved: low k at 2k, high k at 2k + 1, so the matrix stays banded.
    var dense = new Dictionary<(int Row, int Column), double>();
    var lowSource = _Mirror(half, low: true);
    var highSource = _Mirror(half, low: false);
    var gain = scale / 4294967296.0 / 4294967296.0;
    void Add(int row, int column, long tap) {
      dense.TryGetValue((row, column), out var current);
      dense[(row, column)] = current + tap * gain;
    }
    int L(int k) => 2 * lowSource[k + 4];
    int H(int k) => 2 * highSource[k + 4] + 1;
    for (var i = 0; i < half; ++i) {
      Add(2 * i, L(i + 1), PixletLayout.EvenLowOuter);
      Add(2 * i, L(i), PixletLayout.EvenLowCentre);
      Add(2 * i, L(i - 1), PixletLayout.EvenLowOuter);
      Add(2 * i, H(i), PixletLayout.EvenHigh);
      Add(2 * i, H(i - 1), PixletLayout.EvenHigh);
      Add(2 * i + 1, L(i + 2), PixletLayout.OddLowOuter);
      Add(2 * i + 1, L(i + 1), PixletLayout.OddLowInner);
      Add(2 * i + 1, L(i), PixletLayout.OddLowInner);
      Add(2 * i + 1, L(i - 1), PixletLayout.OddLowOuter);
      Add(2 * i + 1, H(i + 1), PixletLayout.OddHighOuter);
      Add(2 * i + 1, H(i), PixletLayout.OddHighCentre);
      Add(2 * i + 1, H(i - 1), PixletLayout.OddHighOuter);
    }

    // Row r keeps columns r - BAND .. r + 2 * BAND, room for the fill partial pivoting brings.
    this._matrix = new double[size, 3 * _BAND + 1];
    foreach (var ((row, column), value) in dense) {
      if (Math.Abs(column - row) > _BAND)
        throw new InvalidOperationException("Pixlet synthesis is wider than its band.");
      this._matrix[row, column - row + _BAND] += value;
    }
    this._pivots = new int[size];
    this._Factorise();
  }

  /// <summary>Where each extended position of a half-line reads from, following FFmpeg's mirroring step by step.</summary>
  private static int[] _Mirror(int half, bool low) {
    var source = new int[half + 8];
    Array.Fill(source, -1);
    for (var k = 0; k < half; ++k)
      source[k + 4] = k;
    for (var n = 0; n < 4; ++n) {
      int i = 4 - n, j = 2 + n;
      if (low) {
        source[4 + i - 5] = source[4 + j - 1];
        source[4 + half + n] = source[4 + half - n - 1];
      } else {
        source[4 + i - 5] = source[4 + j - 2];
        source[4 + half + n] = source[4 + half - n - 2];
      }
    }
    if (Array.IndexOf(source, -1) >= 0)
      throw new ArgumentOutOfRangeException(nameof(half), "A Pixlet half-line this short mirrors values it does not hold.");
    return source;
  }

  private ref double _At(int row, int column) => ref this._matrix[row, column - row + _BAND];

  private void _Factorise() {
    for (var k = 0; k < this._size; ++k) {
      var last = Math.Min(k + _BAND, this._size - 1);
      var pivot = k;
      for (var r = k + 1; r <= last; ++r)
        if (Math.Abs(this._At(r, k)) > Math.Abs(this._At(pivot, k)))
          pivot = r;
      this._pivots[k] = pivot;
      var right = Math.Min(k + 2 * _BAND, this._size - 1);
      if (pivot != k)
        for (var c = k; c <= right; ++c)
          (this._At(k, c), this._At(pivot, c)) = (this._At(pivot, c), this._At(k, c));
      var diagonal = this._At(k, k);
      for (var r = k + 1; r <= last; ++r) {
        var factor = this._At(r, k) / diagonal;
        this._At(r, k) = factor;
        if (factor == 0)
          continue;
        for (var c = k + 1; c <= right; ++c)
          this._At(r, c) -= factor * this._At(k, c);
      }
    }
  }

  /// <summary>Solves for the low half and high half of a line whose synthesis is <paramref name="line"/>.</summary>
  internal double[] Analyse(ReadOnlySpan<double> line) {
    var x = line.ToArray();
    for (var k = 0; k < this._size; ++k) {
      var pivot = this._pivots[k];
      if (pivot != k)
        (x[k], x[pivot]) = (x[pivot], x[k]);
      var last = Math.Min(k + _BAND, this._size - 1);
      for (var r = k + 1; r <= last; ++r)
        x[r] -= this._At(r, k) * x[k];
    }
    for (var k = this._size - 1; k >= 0; --k) {
      var sum = x[k];
      var right = Math.Min(k + 2 * _BAND, this._size - 1);
      for (var c = k + 1; c <= right; ++c)
        sum -= this._At(k, c) * x[c];
      x[k] = sum / this._At(k, k);
    }
    var split = new double[this._size];
    var half = this._size >> 1;
    for (var k = 0; k < half; ++k) {
      split[k] = x[2 * k];
      split[half + k] = x[2 * k + 1];
    }
    return split;
  }
}
